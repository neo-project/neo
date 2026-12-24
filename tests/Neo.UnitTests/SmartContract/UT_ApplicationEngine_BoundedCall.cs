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
using VMArray = Neo.VM.Types.Array;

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
            Assert.IsLessThan(100L, engine.GasLeft);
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
            Assert.IsLessThan(100L, engine.GasLeft);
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

        [TestMethod]
        public void CallWithGasLimit_GasLeftReturnsBoundedBudgetRemaining()
        {
            const long txGas = 1000_00000000L;
            const long budgetLimit = 1_000_000L;
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            using var calleeScript = new ScriptBuilder();
            calleeScript.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
            calleeScript.Emit(OpCode.RET);
            var callee = AddContract(snapshot, calleeScript.ToArray(), "left", ContractParameterType.Integer);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: txGas);
            using var caller = new ScriptBuilder();
            EmitBoundedCall(caller, callee.Hash, "left", CallFlags.ReadOnly, budgetLimit);
            caller.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.AreEqual(2, engine.ResultStack.Count);
            long callerGasLeft = (long)engine.ResultStack.Pop().GetInteger();
            long calleeGasLeft = (long)engine.ResultStack.Pop().GetInteger();

            Assert.IsGreaterThan(0L, calleeGasLeft);
            Assert.IsLessThan(budgetLimit, calleeGasLeft);
            Assert.IsGreaterThan(999_00000000L, callerGasLeft);
        }

        [TestMethod]
        public void CallWithGasLimit_GasLeftNestedInnerLimitSmallerThanOuterRemaining()
        {
            const long txGas = 1000_00000000L;
            const long outerBudget = 2_000_000L;
            const long innerBudget = 500_000L;
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());

            using var innerScript = new ScriptBuilder();
            innerScript.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
            innerScript.Emit(OpCode.RET);
            var inner = AddContract(snapshot, innerScript.ToArray(), "left", ContractParameterType.Integer);

            using var outerScript = new ScriptBuilder();
            EmitBoundedCall(outerScript, inner.Hash, "left", CallFlags.ReadOnly, innerBudget);
            outerScript.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
            outerScript.EmitPush(2);
            outerScript.Emit(OpCode.PACK);
            outerScript.Emit(OpCode.RET);
            var outer = AddContract(snapshot, outerScript.ToArray(), "nested", ContractParameterType.Array);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: txGas);
            using var root = new ScriptBuilder();
            EmitBoundedCall(root, outer.Hash, "nested", CallFlags.ReadOnly, outerBudget);
            root.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
            engine.LoadScript(root.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.AreEqual(2, engine.ResultStack.Count);
            long rootGasLeft = (long)engine.ResultStack.Pop().GetInteger();
            var nestedResults = (VMArray)engine.ResultStack.Pop();
            Assert.AreEqual(2, nestedResults.Count);
            // PACK pops LIFO: outerGasLeft is index 0, innerGasLeft is index 1.
            long outerGasLeft = (long)nestedResults[0].GetInteger();
            long innerGasLeft = (long)nestedResults[1].GetInteger();

            Assert.IsGreaterThan(0L, innerGasLeft);
            Assert.IsLessThan(innerBudget, innerGasLeft);
            Assert.IsGreaterThan(innerBudget, outerGasLeft);
            Assert.IsLessThan(outerBudget, outerGasLeft);
            Assert.IsGreaterThan(999_00000000L, rootGasLeft);
        }

        [TestMethod]
        public void CallWithGasLimit_GasLeftRespectsSmallestRemainingAcrossParentChainAndTransaction()
        {
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());
            BigInteger datoshiToFemto = ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier;

            // Case 1: Outer remaining < inner limit (direct budget chain + GasLeft syscall).
            using (var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), settings: TestProtocolSettings.Default, gas: 1000_00000000L))
            {
                using var script = new ScriptBuilder();
                script.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
                script.Emit(OpCode.RET);
                engine.LoadScript(script.ToArray());

                var outer = new ContractCallGasBudget(new BigInteger(500_000L) * datoshiToFemto, null)
                {
                    Consumed = new BigInteger(200_000L) * datoshiToFemto
                };
                var inner = new ContractCallGasBudget(new BigInteger(1_000_000L) * datoshiToFemto, outer);
                engine.CurrentContext.GetState<ExecutionContextState>().ContractCallGasBudget = inner;

                // Before executing anything: outer remaining (300_000) < inner remaining (1_000_000) < tx remaining.
                Assert.AreEqual(300_000L, engine.GasLeft);

                Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
                long observedGasLeft = (long)engine.ResultStack.Pop().GetInteger();
                Assert.IsGreaterThan(0L, observedGasLeft);
                Assert.IsLessThan(300_000L, observedGasLeft);
            }

            // Case 2: Inner remaining < outer remaining < tx remaining.
            using (var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), settings: TestProtocolSettings.Default, gas: 1000_00000000L))
            {
                engine.LoadScript(new byte[] { (byte)OpCode.NOP });
                var outer = new ContractCallGasBudget(new BigInteger(1_000_000L) * datoshiToFemto, null);
                var inner = new ContractCallGasBudget(new BigInteger(250_000L) * datoshiToFemto, outer);
                engine.CurrentContext.GetState<ExecutionContextState>().ContractCallGasBudget = inner;

                Assert.AreEqual(250_000L, engine.GasLeft);
            }

            // Case 3: Transaction remaining < both outer and inner remaining.
            using (var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), settings: TestProtocolSettings.Default, gas: 50_000L))
            {
                engine.LoadScript(new byte[] { (byte)OpCode.NOP });
                var outer = new ContractCallGasBudget(new BigInteger(500_000L) * datoshiToFemto, null);
                var inner = new ContractCallGasBudget(new BigInteger(250_000L) * datoshiToFemto, outer);
                engine.CurrentContext.GetState<ExecutionContextState>().ContractCallGasBudget = inner;

                Assert.AreEqual(50_000L, engine.GasLeft);
            }

            // Case 4: Sub-datoshi remainder floors to whole datoshi; exhausted ancestor clamps to 0.
            using (var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), settings: TestProtocolSettings.Default, gas: 1000_00000000L))
            {
                engine.LoadScript(new byte[] { (byte)OpCode.NOP });
                var outer = new ContractCallGasBudget(new BigInteger(10L) * datoshiToFemto, null)
                {
                    Consumed = BigInteger.One
                };
                var inner = new ContractCallGasBudget(new BigInteger(100L) * datoshiToFemto, outer);
                engine.CurrentContext.GetState<ExecutionContextState>().ContractCallGasBudget = inner;

                // 10 datoshi - 1 femtoGAS floors to 9 datoshi.
                Assert.AreEqual(9L, engine.GasLeft);

                outer.Consumed = outer.Limit - BigInteger.One;
                Assert.AreEqual(0L, engine.GasLeft);

                outer.Consumed = outer.Limit + BigInteger.One;
                Assert.AreEqual(0L, engine.GasLeft);
            }

            // Case 5: Nested CallWithGasLimit rejects inner limit > outer remaining at syscall time.
            var innerCallee = AddContract(snapshot, [(byte)OpCode.PUSH1, (byte)OpCode.RET], "value", ContractParameterType.Boolean);
            using var outerCallerScript = new ScriptBuilder();
            EmitBoundedCall(outerCallerScript, innerCallee.Hash, "value", CallFlags.ReadOnly, 900_000L);
            var outerCaller = AddContract(snapshot, outerCallerScript.ToArray(), "call", ContractParameterType.Boolean);

            using (var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), settings: TestProtocolSettings.Default, gas: 1000_00000000L))
            using (var root = new ScriptBuilder())
            {
                // Outer budget is 1_000_000; after outer pays CallWithGasLimit dispatch + disk read (~270k),
                // remaining outer budget (~730k) is less than inner limit (900_000).
                EmitBoundedCall(root, outerCaller.Hash, "call", CallFlags.ReadOnly, 1_000_000L);
                engine.LoadScript(root.ToArray());

                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.Contains("The bounded contract call gas limit exceeds its parent gas limit.", engine.FaultException?.ToString() ?? string.Empty);
            }
        }

        [TestMethod]
        public void CallWithGasLimit_CalleeLoopingWhileGasLeftAboveReserveHaltsCleanly()
        {
            const long txGas = 1000_00000000L;
            const long boundedBudget = 5_000_000L;
            const long reserve = 100_000L;
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());

            // Callee:
            //   long iterations = 0;
            //   while (Runtime.GasLeft >= reserve) iterations++;
            //   return [Runtime.GasLeft, iterations];
            using var calleeScript = new ScriptBuilder();
            calleeScript.Emit(OpCode.INITSLOT, [1, 0]);
            calleeScript.Emit(OpCode.PUSH0);
            calleeScript.Emit(OpCode.STLOC0);
            int loopStart = calleeScript.Length;
            calleeScript.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
            calleeScript.EmitPush(reserve);
            calleeScript.Emit(OpCode.LT);
            // Jump over: JMPIF (2) + LDLOC0 (1) + INC (1) + STLOC0 (1) + JMP (2) = 7 bytes.
            calleeScript.Emit(OpCode.JMPIF, [7]);
            calleeScript.Emit(OpCode.LDLOC0);
            calleeScript.Emit(OpCode.INC);
            calleeScript.Emit(OpCode.STLOC0);
            sbyte backOffset = checked((sbyte)(loopStart - calleeScript.Length));
            calleeScript.Emit(OpCode.JMP, [unchecked((byte)backOffset)]);
            calleeScript.Emit(OpCode.LDLOC0);
            calleeScript.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
            calleeScript.EmitPush(2);
            calleeScript.Emit(OpCode.PACK);
            calleeScript.Emit(OpCode.RET);
            var callee = AddContract(snapshot, calleeScript.ToArray(), "work", ContractParameterType.Array);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: txGas);
            using var caller = new ScriptBuilder();
            EmitBoundedCall(caller, callee.Hash, "work", CallFlags.ReadOnly, boundedBudget);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            var results = (VMArray)engine.ResultStack.Pop();
            Assert.AreEqual(2, results.Count);
            // PACK pops LIFO: finalGasLeft is index 0, iterations is index 1.
            long finalGasLeft = (long)results[0].GetInteger();
            long iterations = (long)results[1].GetInteger();

            Assert.IsGreaterThan(100L, iterations);
            Assert.IsGreaterThanOrEqualTo(0L, finalGasLeft);
            Assert.IsLessThan(reserve, finalGasLeft);
            Assert.IsLessThan(boundedBudget + 1_000_000L, engine.FeeConsumed);
        }

        [TestMethod]
        public void CallWithGasLimit_GasLeftPropagatesToOrdinaryChildAndLoadedScript()
        {
            const long txGas = 1000_00000000L;
            const long boundedBudget = 2_000_000L;
            var snapshot = ActivateSmartAccount(TestBlockchain.GetTestSnapshotCache());

            using var leafScript = new ScriptBuilder();
            leafScript.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
            leafScript.Emit(OpCode.RET);
            byte[] leafBytes = leafScript.ToArray();
            var leaf = AddContract(snapshot, leafBytes, "left", ContractParameterType.Integer);

            using var middleScript = new ScriptBuilder();
            EmitOrdinaryCall(middleScript, leaf.Hash, "left", CallFlags.ReadOnly);
            EmitLoadedScript(middleScript, leafBytes, emitRet: false);
            middleScript.EmitPush(2);
            middleScript.Emit(OpCode.PACK);
            middleScript.Emit(OpCode.RET);
            var middle = AddContract(snapshot, middleScript.ToArray(), "dispatch", ContractParameterType.Array);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: txGas);
            using var caller = new ScriptBuilder();
            EmitBoundedCall(caller, middle.Hash, "dispatch", CallFlags.ReadOnly, boundedBudget);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            var results = (VMArray)engine.ResultStack.Pop();
            Assert.AreEqual(2, results.Count);
            long loadedScriptGasLeft = (long)results[0].GetInteger();
            long ordinaryChildGasLeft = (long)results[1].GetInteger();

            Assert.IsGreaterThan(0L, ordinaryChildGasLeft);
            Assert.IsLessThan(boundedBudget, ordinaryChildGasLeft);
            Assert.IsGreaterThan(0L, loadedScriptGasLeft);
            Assert.IsLessThan(ordinaryChildGasLeft, loadedScriptGasLeft);
        }

        [TestMethod]
        public void GasLeft_BeforeSmartAccountActivation_Unchanged()
        {
            const long txGas = 100_000_000L;
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: txGas);
            engine.LoadScript(script.ToArray());

            Assert.IsFalse(engine.IsHardforkEnabled(Hardfork.HF_SmartAccountV1));
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            long observedGasLeft = (long)engine.ResultStack.Pop().GetInteger();
            Assert.AreEqual(txGas - engine.FeeConsumed, observedGasLeft);
        }

        private static void EmitLoadedScript(ScriptBuilder script, byte[] loadedScript, bool emitRet = true)
        {
            script.Emit(OpCode.PUSH0);
            script.Emit(OpCode.PACK);
            script.EmitPush(CallFlags.ReadOnly);
            script.EmitPush(loadedScript);
            script.EmitSysCall(ApplicationEngine.System_Runtime_LoadScript);
            if (emitRet)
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
