// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine_NativeRawCall.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Linq;
using System.Numerics;
using Array = Neo.VM.Types.Array;

namespace Neo.UnitTests.SmartContract
{
    /// <summary>
    /// The one native-to-contract dispatch helper the SmartAccount core uses for module callbacks and target
    /// dispatch: exact return types, caller-chosen call flags, the ordinary System.Contract.Call price and
    /// the whitelist policy of the dispatching native frame. There is no per-call gas limit: a callback runs
    /// inside the declared system fee of the transaction and an overspend faults the whole engine.
    /// </summary>
    [TestClass]
    public class UT_ApplicationEngine_NativeRawCall
    {
        private static readonly UInt160 Caller = NativeContract.ContractManagement.Hash;
        private static ProtocolSettings Settings(bool huyao = false) => TestProtocolSettings.Default with
        {
            Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_SmartAccountV1, 0)
                .SetItem(Hardfork.HF_Huyao, huyao ? 0U : uint.MaxValue)
        };
        private static Block BlockAt(uint index) => new()
        {
            Header = new Header
            {
                Index = index,
                PrevHash = UInt256.Zero,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = ReadOnlyMemory<byte>.Empty }
            },
            Transactions = []
        };
        private static ContractState Add(DataCache snapshot, byte[] script, ContractParameterType result = ContractParameterType.Any, bool safe = false)
        {
            var contract = TestUtils.GetContract(script, TestUtils.CreateManifest("call", result));
            contract.Manifest.Abi.Methods[0].Safe = safe;
            snapshot.DeleteContract(contract.Hash);
            snapshot.AddContract(contract.Hash, contract);
            return contract;
        }
        private static ApplicationEngine Engine(DataCache snapshot, bool huyao = false, CallFlags flags = CallFlags.All, TriggerType trigger = TriggerType.Application)
        {
            var engine = ApplicationEngine.Create(trigger, null, snapshot, settings: Settings(huyao), gas: 100_000_000);
            engine.LoadScript(new byte[] { (byte)OpCode.RET }, configureState: state => { state.ScriptHash = Caller; state.CallFlags = flags; });
            return engine;
        }
        private static ContractTask<StackItem> Call(ApplicationEngine engine, ContractState target, CallFlags flags = CallFlags.All) =>
            engine.CallFromNativeContractRawAsync(Caller, target.Hash, "call", flags);

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void RawDispatchRetainsExactReturnsAndIsDeliveredOnce(bool huyao)
        {
            foreach (var (opcode, declared, expected) in new[] {
                (OpCode.PUSHF, ContractParameterType.Boolean, StackItemType.Boolean),
                (OpCode.PUSH1, ContractParameterType.Any, StackItemType.Integer),
                (OpCode.PUSHNULL, ContractParameterType.Any, StackItemType.Any),
                (OpCode.RET, ContractParameterType.Void, StackItemType.Any) })
            {
                var snapshot = TestBlockchain.GetTestSnapshotCache();
                var target = Add(snapshot, [(byte)opcode, (byte)OpCode.RET], declared);
                using var engine = Engine(snapshot, huyao, CallFlags.ReadOnly);
                var task = Call(engine, target);
                Assert.IsFalse(task.GetAwaiter().IsCompleted);
                // The dispatching native frame keeps its own flags and identity throughout.
                Assert.AreEqual(CallFlags.ReadOnly, engine.GetCallFlags());
                Assert.AreEqual(Caller, engine.CallingScriptHash);
                int continued = 0;
                task.GetAwaiter().OnCompleted(() => { continued++; Assert.AreEqual(Caller, engine.CurrentScriptHash); });
                Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
                Assert.AreEqual(1, continued);
                Assert.AreEqual(expected, task.GetAwaiter().GetResult().Type);
                Assert.AreEqual(0, engine.ResultStack.Count, "a callback result never leaks onto the result stack");
            }
        }

        private sealed class EngineWithoutLedger : ApplicationEngine
        {
            internal EngineWithoutLedger(ProtocolSettings settings) : base(TriggerType.Verification, null, null, null, settings, 10_000_000) { }
        }

        [TestMethod]
        public void MissingSettingsOrLedgerCannotActivateSmartAccount()
        {
            using var unknownSettings = new EngineWithoutLedger(null);
            Assert.IsFalse(unknownSettings.IsHardforkEnabled(Hardfork.HF_SmartAccountV1));
            using var unknownHeight = new EngineWithoutLedger(Settings());
            Assert.IsFalse(unknownHeight.IsHardforkEnabled(Hardfork.HF_SmartAccountV1));
        }

        [TestMethod]
        public void NativeDiagnosticIsNotifiedOfDispatchOnce()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache(); var target = Add(snapshot, [(byte)OpCode.PUSHT, (byte)OpCode.RET]);
            var diagnostic = new Mock<IDiagnostic>();
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: Settings(), diagnostic: diagnostic.Object);
            engine.LoadScript(new byte[] { (byte)OpCode.RET }, configureState: state => state.ScriptHash = Caller);
            var task = Call(engine, target);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsTrue(task.GetAwaiter().GetResult().GetBoolean());
            diagnostic.Verify(d => d.CallFromNative(target.Hash, "call", It.Is<StackItem[]>(args => args.Length == 0)), Times.Once);
        }

        [TestMethod]
        public void CallerIdentityAndArgumentOrderReachCallback()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetCallingScriptHash);
            script.EmitPush(3).Emit(OpCode.PACK).Emit(OpCode.RET);
            var target = Add(snapshot, script.ToArray(), ContractParameterType.Array);
            target.Manifest.Abi.Methods[0].Parameters = [new() { Name = "a", Type = ContractParameterType.Integer }, new() { Name = "b", Type = ContractParameterType.Integer }];
            snapshot.DeleteContract(target.Hash); snapshot.AddContract(target.Hash, target);
            using var engine = Engine(snapshot);
            var task = engine.CallFromNativeContractRawAsync(Caller, target.Hash, "call", CallFlags.ReadOnly, 11, 22);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            var result = (Array)task.GetAwaiter().GetResult();
            Assert.AreSequenceEqual(Caller.ToArray(), result[0].GetSpan().ToArray());
            Assert.AreEqual(new BigInteger(11), result[1].GetInteger());
            Assert.AreEqual(new BigInteger(22), result[2].GetInteger());
        }

        [TestMethod]
        public void RemovedBoundedSyscallIsNoLongerRegistered()
        {
            Assert.IsFalse(ApplicationEngine.Services.Values.Any(descriptor => descriptor.Name == "System.Contract.CallWithGasLimit"),
                "System.Contract.CallWithGasLimit was removed together with the per-call gas budgets");
        }

        [TestMethod]
        public void RawAdmissionRequiresActivationIdentityFlagsAndAnExistingTarget()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var target = Add(snapshot, [(byte)OpCode.RET], ContractParameterType.Void);
            var blocked = Add(snapshot, [(byte)OpCode.PUSH2, (byte)OpCode.RET]);
            var committee = NativeContract.NEO.GetCommittee(snapshot);
            var committeeHash = Contract.CreateMultiSigContract(committee.Length / 2 + 1, committee).ScriptHash;
            NativeContract.Policy.Call(snapshot, new Nep17NativeContractExtensions.ManualWitness(committeeHash), BlockAt(1),
                "blockAccount", new ContractParameter(ContractParameterType.Hash160) { Value = blocked.Hash });
            using var engine = Engine(snapshot); var root = engine.CurrentContext;
            ContractTask<StackItem> Raw(UInt160 caller, UInt160 hash, string name, CallFlags flags = CallFlags.All) =>
                engine.CallFromNativeContractRawAsync(caller, hash, name, flags);
            // Null host arguments fail closed before anything is read.
            Assert.ThrowsExactly<ArgumentNullException>(() => engine.CallFromNativeContractRawAsync(null, target.Hash, "call", CallFlags.All));
            Assert.ThrowsExactly<ArgumentNullException>(() => engine.CallFromNativeContractRawAsync(Caller, null, "call", CallFlags.All));
            Assert.ThrowsExactly<ArgumentNullException>(() => engine.CallFromNativeContractRawAsync(Caller, target.Hash, "call", CallFlags.All, null));
            Assert.ThrowsExactly<InvalidOperationException>(() => Raw(NativeContract.GAS.Hash, target.Hash, "call"));
            foreach (string name in new[] { null, "", "_initialize" })
                Assert.ThrowsExactly<ArgumentException>(() => Raw(Caller, target.Hash, name));
            Assert.ThrowsExactly<ArgumentException>(() => Raw(Caller, target.Hash, "call", (CallFlags)16));
            Assert.ThrowsExactly<InvalidOperationException>(() => Raw(Caller, UInt160.Zero, "call"));
            Assert.ThrowsExactly<InvalidOperationException>(() => Raw(Caller, target.Hash, "missing"));
            Assert.ThrowsExactly<InvalidOperationException>(() => Raw(Caller, blocked.Hash, "call"));
            engine.CurrentContext.GetState<ExecutionContextState>().ScriptHash = target.Hash;
            Assert.ThrowsExactly<InvalidOperationException>(() => Raw(target.Hash, target.Hash, "call"));
            Assert.AreSame(root, engine.CurrentContext, "a refused dispatch schedules no code");
            foreach (CallFlags flags in new[] { CallFlags.None, CallFlags.ReadStates, CallFlags.AllowCall })
            {
                using var limited = Engine(snapshot.CloneCache(), flags: flags);
                var original = limited.CurrentContext;
                Assert.ThrowsExactly<InvalidOperationException>(() => Call(limited, target));
                Assert.AreSame(original, limited.CurrentContext);
            }
            foreach (var settings in new[] { TestProtocolSettings.Default, Settings() with { Hardforks = Settings().Hardforks.SetItem(Hardfork.HF_SmartAccountV1, uint.MaxValue) } })
            {
                using var inactive = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), settings: settings);
                var original = inactive.LoadScript(new byte[] { (byte)OpCode.RET }, configureState: s => s.ScriptHash = Caller);
                Assert.ThrowsExactly<InvalidOperationException>(() => inactive.CallFromNativeContractRawAsync(Caller, target.Hash, "call", CallFlags.All));
                Assert.AreSame(original, inactive.CurrentContext);
            }
        }

        [TestMethod]
        public void ActivationUsesLedgerOrPersistingIndexWithoutChangingLegacyRules()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            uint height = NativeContract.Ledger.CurrentIndex(snapshot);
            foreach (uint activation in new[] { height, height + 1 })
            {
                var settings = Settings() with { Hardforks = Settings().Hardforks.SetItem(Hardfork.HF_SmartAccountV1, activation) };
                using var engine = ApplicationEngine.Create(TriggerType.Verification, null, snapshot.CloneCache(), settings: settings);
                Assert.AreEqual(activation == height, engine.IsHardforkEnabled(Hardfork.HF_SmartAccountV1));
                // Legacy no-block hardfork behavior is deliberately not altered by this profile.
                Assert.IsTrue(engine.IsHardforkEnabled(Hardfork.HF_Huyao));
                using var atBlock = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(),
                    BlockAt(activation), settings);
                Assert.IsTrue(atBlock.IsHardforkEnabled(Hardfork.HF_SmartAccountV1));
                if (activation > 0)
                {
                    using var beforeBlock = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(),
                        BlockAt(activation - 1), settings);
                    Assert.IsFalse(beforeBlock.IsHardforkEnabled(Hardfork.HF_SmartAccountV1));
                }
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ReadOnlyAndSafeDispatchCannotPublishStorage(bool safe)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var script = new ScriptBuilder();
            script.EmitPush(1).EmitPush(new byte[] { 7 }).EmitSysCall(ApplicationEngine.System_Storage_GetContext)
                .EmitSysCall(ApplicationEngine.System_Storage_Put).Emit(OpCode.RET);
            var target = Add(snapshot, script.ToArray(), ContractParameterType.Void, safe);
            using var engine = Engine(snapshot, flags: safe ? CallFlags.All : CallFlags.ReadOnly);
            var task = Call(engine, target, safe ? CallFlags.All : CallFlags.ReadOnly);
            Assert.AreEqual(CallFlags.ReadOnly, engine.GetCallFlags());
            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.IsFalse(task.GetAwaiter().IsCompleted);
            Assert.IsNull(snapshot.TryGet(new StorageKey { Id = target.Id, Key = new byte[] { 7 } }));
        }

        [TestMethod]
        public void CallerPermissionsAreNeverElevatedAndVerificationWorks()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var script = new ScriptBuilder(); script.EmitSysCall(ApplicationEngine.System_Contract_GetCallFlags).Emit(OpCode.RET);
            var target = Add(snapshot, script.ToArray(), ContractParameterType.Integer);
            using var engine = Engine(snapshot, flags: CallFlags.ReadOnly, trigger: TriggerType.Verification);
            var task = Call(engine, target, flags: CallFlags.All);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(new BigInteger((byte)CallFlags.ReadOnly), task.GetAwaiter().GetResult().GetInteger());
        }

        [TestMethod]
        public void CallbackStateAndContinuationStateRollBackTogether()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var script = new ScriptBuilder();
            script.EmitPush(1).EmitPush(new byte[] { 9 }).EmitSysCall(ApplicationEngine.System_Storage_GetContext).EmitSysCall(ApplicationEngine.System_Storage_Put);
            script.Emit(OpCode.RET);
            var target = Add(snapshot, script.ToArray(), ContractParameterType.Void);
            using var engine = Engine(snapshot);
            var key = new StorageKey { Id = NativeContract.ContractManagement.Id, Key = new byte[] { 99 } };
            bool continued = false;
            var task = Call(engine, target);
            task.GetAwaiter().OnCompleted(() =>
            {
                continued = true;
                engine.SnapshotCache.Add(key, new StorageItem(1));
                engine.SendNotification(Caller, "Continuation", new Array());
                engine.Throw(new InvalidOperationException("Rejected post-callback result"));
            });
            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.IsTrue(continued);
            Assert.IsNull(snapshot.TryGet(key));
            Assert.IsNull(snapshot.TryGet(new StorageKey { Id = target.Id, Key = new byte[] { 9 } }));
            Assert.AreEqual(0, engine.Notifications.Count);
            Assert.IsGreaterThan(0L, engine.FeeConsumed);
        }

        private static void Whitelist(DataCache snapshot, ContractState contract)
        {
            var committee = NativeContract.NEO.GetCommittee(snapshot);
            var committeeHash = Contract.CreateMultiSigContract(committee.Length / 2 + 1, committee).ScriptHash;
            using var engine = ApplicationEngine.Create(TriggerType.Application,
                new Nep17NativeContractExtensions.ManualWitness(committeeHash), snapshot, settings: Settings());
            engine.LoadScript(new byte[] { (byte)OpCode.RET });
            NativeContract.Policy.SetWhitelistFeeContract(engine, contract.Hash, "call", 0, 0);
            engine.SnapshotCache.Commit();
        }
        private static long DispatchPrice(ApplicationEngine engine) =>
            (long)(ApplicationEngine.System_Contract_Call.FixedPrice * engine.ExecFeePicoFactor / ApplicationEngine.FeeFactor);

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ResumedNativeDispatchUsesCallerNotCompletedChildWhitelist(bool huyao)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var first = Add(snapshot, [(byte)OpCode.PUSH1, (byte)OpCode.RET]);
            var second = Add(snapshot, [(byte)OpCode.PUSH2, (byte)OpCode.RET]);
            Whitelist(snapshot, first);
            using var engine = Engine(snapshot, huyao);
            var task = Call(engine, first);
            long dispatch = -1;
            ContractTask<StackItem> next = null;
            task.GetAwaiter().OnCompleted(() =>
            {
                long before = engine.FeeConsumed;
                next = Call(engine, second);
                dispatch = engine.FeeConsumed - before;
            });
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            // A whitelisted child never whitelists the native frame that resumes after it: the next dispatch pays the
            // ordinary System.Contract.Call price.
            Assert.AreEqual(DispatchPrice(engine), dispatch);
            Assert.AreEqual(BigInteger.One, task.GetAwaiter().GetResult().GetInteger());
            Assert.AreEqual(new BigInteger(2), next.GetAwaiter().GetResult().GetInteger());
            Assert.AreEqual(0, engine.ResultStack.Count);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void RawFailedContinuationRestoresReturningWhitelistPolicy(bool huyao)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var first = Add(snapshot, [(byte)OpCode.PUSH1, (byte)OpCode.RET]); Whitelist(snapshot, first);
            using var baseline = Engine(snapshot.CloneCache(), huyao);
            _ = Call(baseline, first);
            Assert.AreEqual(VMState.HALT, baseline.Execute());
            using var engine = Engine(snapshot.CloneCache(), huyao);
            var task = Call(engine, first);
            task.GetAwaiter().OnCompleted(() => Assert.ThrowsExactly<InvalidOperationException>(() =>
                engine.CallFromNativeContractRawAsync(Caller, first.Hash, "missing", CallFlags.All)));
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            // The refused dispatch charged its price before failing, exactly once.
            Assert.AreEqual(baseline.FeeConsumed + DispatchPrice(engine), engine.FeeConsumed);
        }

        [TestMethod]
        public void InitializerObservesNativeCallerAndReadOnlyFlags()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetCallingScriptHash).EmitPush(Caller).Emit(OpCode.EQUAL).Emit(OpCode.ASSERT);
            script.EmitSysCall(ApplicationEngine.System_Contract_GetCallFlags).EmitPush(CallFlags.ReadOnly).Emit(OpCode.EQUAL).Emit(OpCode.ASSERT).Emit(OpCode.RET);
            int offset = script.Length;
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetCallingScriptHash).Emit(OpCode.RET);
            var target = Add(snapshot, script.ToArray(), ContractParameterType.Hash160);
            target.Manifest.Abi.Methods[0].Offset = offset;
            target.Manifest.Abi.Methods = [.. target.Manifest.Abi.Methods, new() { Name = "_initialize", Parameters = [], ReturnType = ContractParameterType.Void, Offset = 0, Safe = false }];
            snapshot.DeleteContract(target.Hash); snapshot.AddContract(target.Hash, target);
            using var engine = Engine(snapshot);
            var task = Call(engine, target, flags: CallFlags.ReadOnly);
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.AreSequenceEqual(Caller.ToArray(), task.GetAwaiter().GetResult().GetSpan().ToArray());
        }

        [TestMethod]
        public void AFaultingNativeContinuationRollsBackTheTransfer()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            UInt160 sender = UInt160.Parse("0x0101010101010101010101010101010101010101");
            var recipient = Add(snapshot, [(byte)OpCode.ABORT], ContractParameterType.Void);
            var descriptor = recipient.Manifest.Abi.Methods[0]; descriptor.Name = "onNEP17Payment";
            descriptor.Parameters = [new() { Name = "from", Type = ContractParameterType.Hash160 }, new() { Name = "amount", Type = ContractParameterType.Integer }, new() { Name = "data", Type = ContractParameterType.Any }];
            snapshot.DeleteContract(recipient.Hash); snapshot.AddContract(recipient.Hash, recipient);
            snapshot.Add(new KeyBuilder(NativeContract.GAS.Id, 20).Add(sender), new StorageItem(new AccountState { Balance = 1 }));
            using var engine = ApplicationEngine.Create(TriggerType.Application,
                new Nep17NativeContractExtensions.ManualWitness(sender), snapshot, settings: Settings(), gas: 100_000_000);
            engine.LoadScript(new byte[] { (byte)OpCode.RET }, configureState: state => state.ScriptHash = Caller);
            _ = engine.CallFromNativeContractRawAsync(Caller, NativeContract.GAS.Hash, "transfer", CallFlags.All,
                sender.ToArray(), recipient.Hash.ToArray(), 1, StackItem.Null);
            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.AreEqual(recipient.Hash, engine.CurrentScriptHash, engine.FaultException?.ToString());
            Assert.AreEqual(BigInteger.One, NativeContract.GAS.BalanceOf(snapshot, sender));
            Assert.AreEqual(BigInteger.Zero, NativeContract.GAS.BalanceOf(snapshot, recipient.Hash));
            Assert.AreEqual(0, engine.Notifications.Count);
        }
    }
}
