// Copyright (C) 2015-2027 The Neo Project.
//
// UT_ApplicationEngine.Contract.cs file belongs to the neo project and is free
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
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using System.Collections;
using System.Linq;
using System.Reflection;

namespace Neo.UnitTests.SmartContract
{
    public partial class UT_ApplicationEngine
    {
        private NeoSystem _system;
        private DataCache _snapshotCache;

        [TestInitialize]
        public void TestSetup()
        {
            _system = TestBlockchain.GetSystem();
            _snapshotCache = _system.GetSnapshotCache();
        }

        private static int? PendingContractTasks(ApplicationEngine engine)
        {
            var field = typeof(ApplicationEngine).GetField("contractTasks", BindingFlags.Instance | BindingFlags.NonPublic)!;
            return ((IDictionary)field.GetValue(engine))?.Count;
        }

        [TestMethod]
        public void ScriptWithoutNativeCallsDoesNotAllocateContractTasks()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshotCache.CloneCache(), settings: TestProtocolSettings.Default);
            engine.LoadScript(new byte[] { (byte)OpCode.PUSH1, (byte)OpCode.RET });

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(1, (int)engine.ResultStack.Pop().GetInteger());
            Assert.IsNull(PendingContractTasks(engine));
        }

        [TestMethod]
        public void NativeCallCompletesVoidTaskAndRemovesAwaiter()
        {
            var snapshot = _snapshotCache.CloneCache();
            var contract = TestUtils.GetContract(new byte[] { (byte)OpCode.RET }, TestUtils.CreateManifest("callback", ContractParameterType.Void));
            snapshot.AddContract(contract.Hash, contract);
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            engine.LoadScript(new byte[] { (byte)OpCode.RET });

            var awaiter = engine.CallFromNativeContractAsync(NativeContract.GAS.Hash, contract.Hash, "callback").GetAwaiter();
            Assert.IsFalse(awaiter.IsCompleted);
            Assert.AreEqual(1, PendingContractTasks(engine));

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsTrue(awaiter.IsCompleted);
            Assert.AreEqual(0, PendingContractTasks(engine));
            Assert.AreEqual(0, engine.ResultStack.Count);
        }

        [TestMethod]
        public void NativeCallReturnsValueAndRemovesAwaiter()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshotCache.CloneCache(), settings: TestProtocolSettings.Default);
            engine.LoadScript(new byte[] { (byte)OpCode.RET });

            var awaiter = engine.CallFromNativeContractAsync<int>(NativeContract.NEO.Hash, NativeContract.GAS.Hash, "decimals").GetAwaiter();
            Assert.IsFalse(awaiter.IsCompleted);
            Assert.AreEqual(1, PendingContractTasks(engine));

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsTrue(awaiter.IsCompleted);
            Assert.AreEqual(8, awaiter.GetResult());
            Assert.AreEqual(0, PendingContractTasks(engine));
            Assert.AreEqual(0, engine.ResultStack.Count);
        }

        [TestMethod]
        public void TestCreateStandardAccount()
        {
            var snapshot = _snapshotCache.CloneCache();
            var settings = TestProtocolSettings.Default;
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 1100_00000000);

            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Contract_CreateStandardAccount, settings.StandbyCommittee[0].EncodePoint(true));
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());

            var result = engine.ResultStack.Pop();
            Assert.AreEqual(Contract.CreateSignatureRedeemScript(settings.StandbyCommittee[0]).ToScriptHash(), new UInt160(result.GetSpan()));
        }

        [TestMethod]
        public void TestCreateStandardMultisigAccount()
        {
            var snapshot = _snapshotCache.CloneCache();
            var settings = TestProtocolSettings.Default;
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default, gas: 1100_00000000);

            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Contract_CreateMultisigAccount, new object[]
            {
                2,
                3,
                settings.StandbyCommittee[0].EncodePoint(true),
                settings.StandbyCommittee[1].EncodePoint(true),
                settings.StandbyCommittee[2].EncodePoint(true)
            });
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());

            var result = engine.ResultStack.Pop();
            Assert.AreEqual(Contract.CreateMultiSigRedeemScript(2, settings.StandbyCommittee.Take(3).ToArray()).ToScriptHash(), new UInt160(result.GetSpan()));
        }
    }
}
