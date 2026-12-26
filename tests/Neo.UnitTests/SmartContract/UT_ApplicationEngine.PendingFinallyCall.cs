// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine.PendingFinallyCall.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using System.Linq;

namespace Neo.UnitTests.SmartContract
{
    public partial class UT_ApplicationEngine
    {
        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public void CallInsidePendingFinallyCommitsSuccessfulPayment(bool iaraEnabled, bool implicitReturn)
        {
            using var root = TestBlockchain.GetTestSnapshotCache();
            var snapshot = root.CloneCache();
            EnablePendingFinallyFork(snapshot, iaraEnabled);
            using var paymentScript = new ScriptBuilder();
            EmitPendingFinallyWrite(paymentScript);
            paymentScript.Emit(OpCode.PUSH1);
            if (!implicitReturn) paymentScript.Emit(OpCode.RET);
            var payment = AddPendingFinallyContract(snapshot, paymentScript.ToArray(), 1001, ContractParameterType.Boolean);
            using var deliveryScript = new ScriptBuilder();
            EmitPendingFinallyWrite(deliveryScript);
            var delivery = AddPendingFinallyContract(snapshot, deliveryScript.ToArray(), 1002);
            using var victimScript = new ScriptBuilder();
            victimScript.EmitDynamicCall(payment.Hash, "testMethod");
            victimScript.Emit(OpCode.ASSERT);
            // A locally caught exception clears the global field, allowing the delivery
            // to persist even when the previous successful payment was discarded.
            victimScript.Emit(OpCode.TRY, new byte[] { 5, 0 });
            victimScript.Emit(OpCode.PUSH2);
            victimScript.Emit(OpCode.THROW);
            victimScript.Emit(OpCode.DROP);
            victimScript.Emit(OpCode.ENDTRY, new byte[] { 2 });
            victimScript.EmitDynamicCall(delivery.Hash, "testMethod");
            victimScript.Emit(OpCode.DROP);
            var victim = AddPendingFinallyContract(snapshot, victimScript.ToArray(), 1003);
            using var call = new ScriptBuilder();
            call.EmitDynamicCall(victim.Hash, "testMethod");
            using var caller = new ScriptBuilder();
            caller.Emit(OpCode.TRY, new byte[] { checked((byte)(9 + call.Length)), 0 });
            caller.Emit(OpCode.TRY, new byte[] { 0, 5 });
            caller.Emit(OpCode.PUSH1);
            caller.Emit(OpCode.THROW);
            caller.EmitRaw(call.ToArray());
            caller.Emit(OpCode.ENDFINALLY);
            caller.Emit(OpCode.DROP);
            caller.Emit(OpCode.ENDTRY, new byte[] { 2 });
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                settings: TestProtocolSettings.Default, gas: 100_00000000);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.IsNull(engine.UncaughtException);
            Assert.IsTrue(snapshot.Contains(StorageKey.Create(delivery.Id, 1)));
            Assert.IsTrue(engine.Notifications.Any(p => p.ScriptHash == delivery.Hash));
            Assert.AreEqual(iaraEnabled, snapshot.Contains(StorageKey.Create(payment.Id, 1)),
                "The payment returned true but was not saved.");
            Assert.AreEqual(iaraEnabled, engine.Notifications.Any(p => p.ScriptHash == payment.Hash));
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public void NativeCallbackInsidePendingFinallyCompletesNormally(bool iaraEnabled, bool nestedCatch)
        {
            using var root = TestBlockchain.GetTestSnapshotCache();
            var snapshot = root.CloneCache();
            EnablePendingFinallyFork(snapshot, iaraEnabled);
            using var callback = new ScriptBuilder();
            EmitPendingFinallyWrite(callback);
            if (nestedCatch)
            {
                callback.Emit(OpCode.TRY, new byte[] { 5, 0 });
                callback.Emit(OpCode.PUSH2);
                callback.Emit(OpCode.THROW);
                callback.Emit(OpCode.DROP);
                callback.Emit(OpCode.ENDTRY, new byte[] { 2 });
            }
            callback.Emit(OpCode.PUSH1);
            var contract = AddPendingFinallyContract(snapshot, callback.ToArray(), 1001, ContractParameterType.Boolean);
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                settings: TestProtocolSettings.Default, gas: 100_00000000);
            engine.LoadScript(new byte[] { (byte)OpCode.TRY, 9, 0,
                (byte)OpCode.TRY, 0, 5, (byte)OpCode.PUSH1, (byte)OpCode.THROW,
                (byte)OpCode.ENDFINALLY, (byte)OpCode.DROP, (byte)OpCode.ENDTRY, 2, (byte)OpCode.RET });
            var debugger = new Debugger(engine);
            for (int i = 0; i < 4; i++)
                Assert.AreEqual(VMState.BREAK, debugger.StepInto());
            Assert.IsNotNull(engine.UncaughtException);
            var task = engine.CallFromNativeContractAsync<bool>(NativeContract.GAS.Hash, contract.Hash, "testMethod");

            bool succeeds = iaraEnabled || nestedCatch;
            Assert.AreEqual(succeeds ? VMState.HALT : VMState.FAULT, engine.Execute(), engine.FaultException?.ToString());
            Assert.AreEqual(succeeds, task.GetAwaiter().IsCompleted);
            if (succeeds)
            {
                Assert.IsTrue(task.GetAwaiter().GetResult());
                Assert.IsTrue(snapshot.Contains(StorageKey.Create(contract.Id, 1)));
                Assert.HasCount(1, engine.Notifications);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void UnwindingPendingFinallyAlsoRollsBackSuccessfulChildren(bool iaraEnabled)
        {
            using var root = TestBlockchain.GetTestSnapshotCache();
            var snapshot = root.CloneCache();
            EnablePendingFinallyFork(snapshot, iaraEnabled);
            using var writerScript = new ScriptBuilder();
            EmitPendingFinallyWrite(writerScript);
            writerScript.Emit(OpCode.PUSH1);
            var writer = AddPendingFinallyContract(snapshot, writerScript.ToArray(), 1001, ContractParameterType.Boolean);
            using var wrapperScript = new ScriptBuilder();
            wrapperScript.Emit(OpCode.TRY, new byte[] { 0, 5 });
            wrapperScript.Emit(OpCode.PUSH1);
            wrapperScript.Emit(OpCode.THROW);
            wrapperScript.EmitDynamicCall(writer.Hash, "testMethod");
            wrapperScript.Emit(OpCode.ASSERT);
            wrapperScript.Emit(OpCode.ENDFINALLY);
            var wrapper = AddPendingFinallyContract(snapshot, wrapperScript.ToArray(), 1002);
            using var call = new ScriptBuilder();
            call.EmitDynamicCall(wrapper.Hash, "testMethod");
            using var caller = new ScriptBuilder();
            caller.Emit(OpCode.TRY, new byte[] { checked((byte)(4 + call.Length)), 0 });
            caller.EmitRaw(call.ToArray());
            caller.Emit(OpCode.ABORT);
            caller.Emit(OpCode.DROP);
            caller.Emit(OpCode.ENDTRY, new byte[] { 2 });
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                settings: TestProtocolSettings.Default, gas: 100_00000000);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.IsFalse(snapshot.Contains(StorageKey.Create(writer.Id, 1)));
            Assert.IsEmpty(engine.Notifications);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ThrowingCallInsidePendingFinallyRollsBackItsChanges(bool iaraEnabled)
        {
            using var root = TestBlockchain.GetTestSnapshotCache();
            var snapshot = root.CloneCache();
            EnablePendingFinallyFork(snapshot, iaraEnabled);
            using var throwingScript = new ScriptBuilder();
            EmitPendingFinallyWrite(throwingScript);
            throwingScript.Emit(OpCode.PUSH2);
            throwingScript.Emit(OpCode.THROW);
            var throwing = AddPendingFinallyContract(snapshot, throwingScript.ToArray(), 1001);
            using var call = new ScriptBuilder();
            call.EmitDynamicCall(throwing.Hash, "testMethod");
            using var caller = new ScriptBuilder();
            caller.Emit(OpCode.TRY, new byte[] { checked((byte)(9 + call.Length)), 0 });
            caller.Emit(OpCode.TRY, new byte[] { 0, 5 });
            caller.Emit(OpCode.PUSH1);
            caller.Emit(OpCode.THROW);
            caller.EmitRaw(call.ToArray());
            caller.Emit(OpCode.ENDFINALLY);
            caller.Emit(OpCode.DROP);
            caller.Emit(OpCode.ENDTRY, new byte[] { 2 });
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                settings: TestProtocolSettings.Default, gas: 100_00000000);
            engine.LoadScript(caller.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsFalse(snapshot.Contains(StorageKey.Create(throwing.Id, 1)));
            Assert.IsEmpty(engine.Notifications);
        }
    }
}
