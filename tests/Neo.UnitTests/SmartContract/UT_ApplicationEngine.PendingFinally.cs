// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine.PendingFinally.cs file belongs to the neo project and is free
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
using System.Linq;

namespace Neo.UnitTests.SmartContract
{
    public partial class UT_ApplicationEngine
    {
        [TestMethod]
        public void ReturnWithoutSnapshot()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, null);
            engine.LoadScript(new byte[] { (byte)OpCode.PUSH1, (byte)OpCode.RET });

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.AreEqual(1, (int)engine.ResultStack.Peek().GetInteger());
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public void PendingFinallyReturnCannotDiscardLaterContractChanges(bool nestedCatch, bool implicitReturn)
        {
            foreach (bool iaraEnabled in new[] { false, true })
            {
                using var root = TestBlockchain.GetTestSnapshotCache();
                var snapshot = root.CloneCache();
                EnablePendingFinallyFork(snapshot, iaraEnabled);
                using var calleeScript = new ScriptBuilder();
                EmitPendingFinallyWrite(calleeScript);
                calleeScript.Emit(OpCode.TRY, new byte[] { 0, 5 });
                calleeScript.Emit(OpCode.PUSH1);
                calleeScript.Emit(OpCode.THROW);
                if (nestedCatch)
                {
                    calleeScript.Emit(OpCode.TRY, new byte[] { 5, 0 });
                    calleeScript.Emit(OpCode.PUSH2);
                    calleeScript.Emit(OpCode.THROW);
                    calleeScript.Emit(OpCode.DROP);
                    calleeScript.Emit(OpCode.ENDTRY, new byte[] { 2 });
                }
                if (!implicitReturn) calleeScript.Emit(OpCode.RET);
                var callee = AddPendingFinallyContract(snapshot, calleeScript.ToArray(), 1001);

                using var writerScript = new ScriptBuilder();
                EmitPendingFinallyWrite(writerScript);
                writerScript.Emit(OpCode.PUSH1);
                writerScript.Emit(OpCode.RET);
                var writer = AddPendingFinallyContract(snapshot, writerScript.ToArray(), 1002, ContractParameterType.Boolean);
                using var caller = new ScriptBuilder();
                caller.EmitDynamicCall(callee.Hash, "testMethod");
                caller.EmitDynamicCall(writer.Hash, "testMethod");
                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                    settings: TestProtocolSettings.Default, gas: 100_00000000);
                engine.LoadScript(caller.ToArray());

                Assert.AreEqual(iaraEnabled, engine.IsHardforkEnabled(Hardfork.HF_Iara));
                Assert.AreEqual(iaraEnabled ? VMState.FAULT : VMState.HALT, engine.Execute());
                Assert.IsFalse(snapshot.Contains(StorageKey.Create(callee.Id, 1)));
                Assert.IsFalse(snapshot.Contains(StorageKey.Create(writer.Id, 1)));
                Assert.IsFalse(engine.Notifications.Any(p => p.ScriptHash == writer.Hash));
                if (iaraEnabled)
                {
                    Assert.IsInstanceOfType<InvalidOperationException>(engine.FaultException);
                    Assert.AreEqual("Cannot return from a finally block while an exception is pending.", engine.FaultException.Message);
                    Assert.AreEqual(callee.Hash, engine.CurrentContext.GetState<ExecutionContextState>().Contract.Hash);
                }
                else
                {
                    // Legacy execution returns true even though the writer's changes were discarded.
                    Assert.IsTrue(engine.ResultStack.Peek().GetBoolean());
                    Assert.IsEmpty(engine.Notifications);
                }
            }
        }

        [TestMethod]
        public void NormalFinallyReturnStillCommitsContractChanges()
        {
            using var root = TestBlockchain.GetTestSnapshotCache();
            var snapshot = root.CloneCache();
            EnablePendingFinallyFork(snapshot, true);
            using var calleeScript = new ScriptBuilder();
            EmitPendingFinallyWrite(calleeScript);
            calleeScript.Emit(OpCode.TRY, new byte[] { 0, 5 });
            calleeScript.Emit(OpCode.ENDTRY, new byte[] { 3 });
            calleeScript.Emit(OpCode.RET);
            calleeScript.Emit(OpCode.RET);
            var callee = AddPendingFinallyContract(snapshot, calleeScript.ToArray(), 1001);
            using var caller = new ScriptBuilder();
            caller.EmitDynamicCall(callee.Hash, "testMethod");
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                settings: TestProtocolSettings.Default, gas: 100_00000000);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsNull(engine.UncaughtException);
            Assert.IsTrue(engine.SnapshotCache.Contains(StorageKey.Create(callee.Id, 1)));
            Assert.HasCount(1, engine.Notifications);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void EndFinallyStillPropagatesToCallerCatchAndLaterWritesCommit(bool callHelper)
        {
            using var root = TestBlockchain.GetTestSnapshotCache();
            var snapshot = root.CloneCache();
            EnablePendingFinallyFork(snapshot, true);
            byte[] calleeScript = callHelper
                ? [(byte)OpCode.TRY, 0, 5, (byte)OpCode.PUSH1, (byte)OpCode.THROW,
                    (byte)OpCode.CALL, 3, (byte)OpCode.ENDFINALLY,
                    (byte)OpCode.TRY, 0, 5, (byte)OpCode.ENDTRY, 3, (byte)OpCode.RET, (byte)OpCode.RET]
                : [(byte)OpCode.TRY, 0, 5, (byte)OpCode.PUSH1, (byte)OpCode.THROW, (byte)OpCode.ENDFINALLY];
            var callee = AddPendingFinallyContract(snapshot, calleeScript, 1001);
            using var writerScript = new ScriptBuilder();
            EmitPendingFinallyWrite(writerScript);
            var writer = AddPendingFinallyContract(snapshot, writerScript.ToArray(), 1002);
            using var call = new ScriptBuilder();
            call.EmitDynamicCall(callee.Hash, "testMethod");
            using var caller = new ScriptBuilder();
            caller.Emit(OpCode.TRY, new byte[] { checked((byte)(3 + call.Length + 1)), 0 });
            caller.EmitRaw(call.ToArray());
            caller.Emit(OpCode.RET); // The exceptional call must reach the catch instead.
            caller.Emit(OpCode.DROP);
            caller.Emit(OpCode.ENDTRY, new byte[] { 2 });
            caller.EmitDynamicCall(writer.Hash, "testMethod");
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                settings: TestProtocolSettings.Default, gas: 100_00000000);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsNull(engine.UncaughtException);
            Assert.IsTrue(engine.SnapshotCache.Contains(StorageKey.Create(writer.Id, 1)));
            Assert.HasCount(1, engine.Notifications);
        }

        private static void EnablePendingFinallyFork(DataCache snapshot, bool enabled)
        {
            if (enabled)
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));
        }

        private static ContractState AddPendingFinallyContract(DataCache snapshot, byte[] script, int id,
            ContractParameterType returnType = ContractParameterType.Void)
        {
            var manifest = TestUtils.CreateDefaultManifest();
            manifest.Abi.Methods[0].Safe = false;
            manifest.Abi.Methods[0].ReturnType = returnType;
            manifest.Abi.Events = [new ContractEventDescriptor { Name = "Written", Parameters = [] }];
            var contract = TestUtils.GetContract(script, manifest);
            contract.Id = id;
            snapshot.AddContract(contract.Hash, contract);
            return contract;
        }

        private static void EmitPendingFinallyWrite(ScriptBuilder script)
        {
            script.EmitPush(new byte[] { 42 });
            script.EmitPush(new byte[] { 1 });
            script.EmitSysCall(ApplicationEngine.System_Storage_GetContext);
            script.EmitSysCall(ApplicationEngine.System_Storage_Put);
            script.Emit(OpCode.NEWARRAY0);
            script.EmitPush("Written");
            script.EmitSysCall(ApplicationEngine.System_Runtime_Notify);
        }
    }
}
