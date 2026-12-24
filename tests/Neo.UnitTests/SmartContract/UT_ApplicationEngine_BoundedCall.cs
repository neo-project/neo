// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine_BoundedCall.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using System;
using System.Numerics;
using System.Text;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_ApplicationEngine_BoundedCall
    {
        [TestMethod]
        [DataRow(0, false)]
        [DataRow(1, false)]
        [DataRow(3, false)]
        [DataRow(0, true)]
        [DataRow(1, true)]
        [DataRow(3, true)]
        public void AddFemtoGas_DoesNotAllocateForBudgetTraversal(int depth, bool applyFactor)
        {
            const int warmupCount = 256;
            const int chargeCount = 4096;
            // Keep all BigInteger arithmetic inline so this measures traversal allocation.
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 100);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            var state = engine.CurrentContext.GetState<ExecutionContextState>();
            for (int i = 0; i < depth; i++)
                state.ContractCallGasBudget = new ContractCallGasBudget(int.MaxValue, state.ContractCallGasBudget);

            for (int i = 0; i < warmupCount; i++)
                engine.AddFemtoGas(BigInteger.One, applyFactor);
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < chargeCount; i++)
                engine.AddFemtoGas(BigInteger.One, applyFactor);
            long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

            Assert.AreEqual(0L, allocatedBytes, "Fee charging must not allocate a budget iterator, including when no budget is active.");
            BigInteger expected = (warmupCount + chargeCount) * (applyFactor ? ApplicationEngine.FeeFactor : BigInteger.One);
            for (var budget = state.ContractCallGasBudget; budget is not null; budget = budget.Parent)
                Assert.AreEqual(expected, budget.Consumed);
            long expectedFee = (long)expected.DivideCeiling(ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier);
            Assert.AreEqual(expectedFee, engine.FeeConsumed);
        }

        [TestMethod]
        public void AddFemtoGas_RejectsAncestorExhaustionBeforeChargingAnyBudget()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 100);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            var parent = new ContractCallGasBudget(5, null);
            var child = new ContractCallGasBudget(10, parent);
            engine.CurrentContext.GetState<ExecutionContextState>().ContractCallGasBudget = child;
            engine.AddFemtoGas(5, false);
            long feeBefore = engine.FeeConsumed;

            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(1, false));

            Assert.AreEqual("The bounded contract call gas limit has been exhausted.", exception.Message);
            Assert.AreEqual(new BigInteger(5), parent.Consumed);
            Assert.AreEqual(new BigInteger(5), child.Consumed);
            Assert.AreEqual(feeBefore, engine.FeeConsumed);
        }

        [TestMethod]
        public void AddFemtoGas_PreservesBudgetChargesWhenTransactionGasIsExhausted()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 0);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            var parent = new ContractCallGasBudget(10, null);
            var child = new ContractCallGasBudget(10, parent);
            engine.CurrentContext.GetState<ExecutionContextState>().ContractCallGasBudget = child;

            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(1, false));

            Assert.AreEqual("Insufficient GAS.", exception.Message);
            Assert.AreEqual(BigInteger.One, parent.Consumed);
            Assert.AreEqual(BigInteger.One, child.Consumed);
            Assert.AreEqual(1L, engine.FeeConsumed);
        }

        [TestMethod]
        public void CallWithGasLimit_IsInactiveBeforeSmartAccountActivation()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            using var script = new ScriptBuilder();
            EmitBoundedCall(script, UInt160.Zero, "test", CallFlags.ReadOnly, 1L);
            engine.LoadScript(script.ToArray());

            Assert.IsFalse(engine.IsHardforkEnabled(Hardfork.HF_SmartAccountV1));
            Assert.AreEqual(VMState.FAULT, engine.Execute());
        }

        [TestMethod]
        public void CallWithGasLimit_RejectsNonPositiveAndExcessiveLimits()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            var callee = AddContract(snapshot, new byte[] { (byte)OpCode.PUSH1, (byte)OpCode.RET }, "value", ContractParameterType.Boolean);

            foreach (long limit in new[] { 0L, -1L })
            {
                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), settings: TestProtocolSettings.Default, gas: 10_000_000);
                using var script = new ScriptBuilder();
                EmitBoundedCall(script, callee.Hash, "value", CallFlags.ReadOnly, limit);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.Contains("The gas limit must be positive.", engine.FaultException?.ToString() ?? string.Empty);
            }

            using (var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), settings: TestProtocolSettings.Default, gas: 10_000_000))
            using (var script = new ScriptBuilder())
            {
                EmitBoundedCall(script, callee.Hash, "value", CallFlags.ReadOnly, 10_000_001L);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.Contains("The bounded contract call gas limit exceeds the remaining transaction budget.", engine.FaultException?.ToString() ?? string.Empty);
            }
        }

        [TestMethod]
        public void CallWithGasLimit_StopsAnUnboundedCalleeWithoutConsumingTransactionBudget()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            var callee = AddContract(snapshot, new byte[] { (byte)OpCode.JMP, 0 }, "loop", ContractParameterType.Void);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 1000_00000000);
            using var script = new ScriptBuilder();
            EmitBoundedCall(script, callee.Hash, "loop", CallFlags.ReadOnly, 1000L);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.AreEqual("The bounded contract call gas limit has been exhausted.", engine.FaultException?.Message);
            Assert.IsLessThan(1000_00000000L, engine.FeeConsumed);
        }

        [TestMethod]
        public void CallWithGasLimit_PropagatesBudgetThroughAnOrdinaryNestedCall()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            var callee = AddContract(snapshot, new byte[] { (byte)OpCode.JMP, 0 }, "loop", ContractParameterType.Void);
            using var outerScript = new ScriptBuilder();
            EmitOrdinaryCall(outerScript, callee.Hash, "loop", CallFlags.ReadOnly);
            var outer = AddContract(snapshot, outerScript.ToArray(), "call", ContractParameterType.Void);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 1000_00000000);
            using var script = new ScriptBuilder();
            EmitBoundedCall(script, outer.Hash, "call", CallFlags.ReadOnly, 2_000_000L);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.AreEqual("The bounded contract call gas limit has been exhausted.", engine.FaultException?.Message);
            Assert.AreEqual(callee.Hash, engine.CurrentScriptHash);
        }

        [TestMethod]
        public void CallWithGasLimit_PreservesTheCalleeReturnValue()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            var callee = AddContract(snapshot, new byte[] { (byte)OpCode.PUSH1, (byte)OpCode.RET }, "value", ContractParameterType.Boolean);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 1000_00000000);
            using var script = new ScriptBuilder();
            EmitBoundedCall(script, callee.Hash, "value", CallFlags.ReadOnly, 100L);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
        }

        [TestMethod]
        public void CallWithGasLimit_NestedBoundedCallCannotExceedParentBudget()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            var callee = AddContract(snapshot, new byte[] { (byte)OpCode.JMP, 0 }, "loop", ContractParameterType.Void);
            using var outerScript = new ScriptBuilder();
            EmitBoundedCall(outerScript, callee.Hash, "loop", CallFlags.ReadOnly, 2_000_000L);
            var outer = AddContract(snapshot, outerScript.ToArray(), "call", ContractParameterType.Void);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 1000_00000000);
            using var script = new ScriptBuilder();
            EmitBoundedCall(script, outer.Hash, "call", CallFlags.ReadOnly, 2_000_000L);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.Contains("The bounded contract call gas limit exceeds its parent gas limit.", engine.FaultException?.ToString() ?? string.Empty);
        }

        [TestMethod]
        public void CallWithGasLimit_PropagatesBudgetThroughRuntimeLoadScript()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            byte[] loop = [(byte)OpCode.JMP, 0];
            using var outerScript = new ScriptBuilder();
            EmitLoadedScript(outerScript, loop);
            var outer = AddContract(snapshot, outerScript.ToArray(), "call", ContractParameterType.Void);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 5_000_000);
            using var script = new ScriptBuilder();
            EmitBoundedCall(script, outer.Hash, "call", CallFlags.ReadOnly, 2_000_000L);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.AreEqual("The bounded contract call gas limit has been exhausted.", engine.FaultException?.Message);
            Assert.AreEqual(loop.ToScriptHash(), engine.CurrentScriptHash);
            Assert.IsLessThan(5_000_000L, engine.FeeConsumed);
            Assert.IsGreaterThan(0L, engine.GasLeft);
        }

        [TestMethod]
        public void CallWithGasLimit_PreservesLoadedScriptReturnAndCallerBudget()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            using var outerScript = new ScriptBuilder();
            EmitLoadedScript(outerScript, [(byte)OpCode.PUSH1, (byte)OpCode.RET]);
            var outer = AddContract(snapshot, outerScript.ToArray(), "call", ContractParameterType.Boolean);
            var callee = AddContract(snapshot, [(byte)OpCode.PUSH1, (byte)OpCode.RET], "value", ContractParameterType.Boolean);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 10_000_000);
            using var script = new ScriptBuilder();
            EmitBoundedCall(script, outer.Hash, "call", CallFlags.ReadOnly, 2_000_000L);
            EmitOrdinaryCall(script, callee.Hash, "value", CallFlags.ReadOnly);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(2, engine.ResultStack.Count);
            Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
            Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
        }

        [TestMethod]
        public void CallWithGasLimit_PropagatesBudgetThroughContractInitialization()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            byte[] script = [(byte)OpCode.JMP, 0, (byte)OpCode.PUSH1, (byte)OpCode.RET];
            var manifest = new ContractManifest
            {
                Name = "Initialized",
                Groups = [],
                SupportedStandards = [],
                Abi = new ContractAbi
                {
                    Methods =
                    [
                        new ContractMethodDescriptor
                        {
                            Name = ContractBasicMethod.Initialize,
                            Parameters = [],
                            ReturnType = ContractParameterType.Void,
                            Offset = 0,
                            Safe = false
                        },
                        new ContractMethodDescriptor
                        {
                            Name = "call",
                            Parameters = [],
                            ReturnType = ContractParameterType.Void,
                            Offset = 2,
                            Safe = false
                        }
                    ],
                    Events = []
                },
                Permissions = [ContractPermission.DefaultPermission],
                Trusts = WildcardContainer<ContractPermissionDescriptor>.Create(),
                Extra = null
            };
            var callee = AddContract(snapshot, script, manifest);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 5_000_000);
            using var caller = new ScriptBuilder();
            EmitBoundedCall(caller, callee.Hash, "call", CallFlags.ReadOnly, 2_000_000L);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.AreEqual("The bounded contract call gas limit has been exhausted.", engine.FaultException?.Message);
            Assert.IsLessThan(5_000_000L, engine.FeeConsumed);
            Assert.IsGreaterThan(0L, engine.GasLeft);
        }

        [TestMethod]
        public void CallWithGasLimit_BoundsReturnInstructionAfterContextSwitch()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            var callee = AddContract(snapshot, [(byte)OpCode.RET], "return", ContractParameterType.Void);
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 10_000_000);
            using var caller = new ScriptBuilder();
            EmitBoundedCall(caller, callee.Hash, "return", CallFlags.ReadOnly, 1L);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.AreEqual("The bounded contract call gas limit has been exhausted.", engine.FaultException?.Message);
            Assert.IsLessThan(10_000_000L, engine.FeeConsumed);
            Assert.IsGreaterThan(0L, engine.GasLeft);
        }

        private static void EmitLoadedScript(ScriptBuilder script, byte[] loadedScript)
        {
            script.Emit(OpCode.PUSH0);
            script.Emit(OpCode.PACK);
            script.EmitPush(CallFlags.ReadOnly);
            script.EmitPush(loadedScript);
            script.EmitSysCall(ApplicationEngine.System_Runtime_LoadScript);
            script.Emit(OpCode.RET);
        }

        private static DataCache ActivateSmartAccount(DataCache snapshot, uint height = 0)
        {
            var key = StorageKey.Create(
                NativeContract.Policy.Id,
                25 /* Prefix_Hardfork */,
                Encoding.UTF8.GetBytes(Hardforks.GetName(Hardfork.HF_SmartAccountV1)));
            snapshot.GetAndChange(key, () => new StorageItem()).Set(height);
            return snapshot;
        }

        private static ContractState AddContract(DataCache snapshot, byte[] script, string method, ContractParameterType returnType)
        {
            var contract = TestUtils.GetContract(script, TestUtils.CreateManifest(method, returnType));
            snapshot.DeleteContract(contract.Hash);
            snapshot.AddContract(contract.Hash, contract);
            return contract;
        }

        private static ContractState AddContract(DataCache snapshot, byte[] script, ContractManifest manifest)
        {
            var contract = TestUtils.GetContract(script, manifest);
            snapshot.DeleteContract(contract.Hash);
            snapshot.AddContract(contract.Hash, contract);
            return contract;
        }

        private static void EmitBoundedCall(ScriptBuilder script, UInt160 contract, string method, CallFlags flags, long gasLimit)
        {
            script.Emit(OpCode.PUSH0);
            script.Emit(OpCode.PACK);
            script.EmitPush(gasLimit);
            script.EmitPush(flags);
            script.EmitPush(method);
            script.EmitPush(contract);
            script.EmitSysCall(ApplicationEngine.System_Contract_CallWithGasLimit);
        }

        private static void EmitOrdinaryCall(ScriptBuilder script, UInt160 contract, string method, CallFlags flags)
        {
            script.Emit(OpCode.PUSH0);
            script.Emit(OpCode.PACK);
            script.EmitPush(flags);
            script.EmitPush(method);
            script.EmitPush(contract);
            script.EmitSysCall(ApplicationEngine.System_Contract_Call);
        }
    }
}
