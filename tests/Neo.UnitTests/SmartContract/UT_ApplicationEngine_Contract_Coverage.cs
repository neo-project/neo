// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine_Contract_Coverage.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.ECC;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using Array = Neo.VM.Types.Array;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_ApplicationEngine_Contract_Coverage
    {
        private DataCache _snapshot;

        [TestInitialize]
        public void Setup()
        {
            _snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
        }

        [TestMethod]
        public void CallContract_UnderscoreMethod_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP });
            Assert.ThrowsExactly<ArgumentException>(() =>
                engine.CallContract(NativeContract.NEO.Hash, "_hidden", CallFlags.All, new Array()));
        }

        [TestMethod]
        public void CallContract_InvalidCallFlags_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP });
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                engine.CallContract(NativeContract.NEO.Hash, "symbol", (CallFlags)0xFF, new Array()));
        }

        [TestMethod]
        public void CallContract_MissingContract_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP });
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                engine.CallContract(UInt160.Zero, "symbol", CallFlags.ReadOnly, new Array()));
        }

        [TestMethod]
        public void CallContract_MissingMethod_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP });
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                engine.CallContract(NativeContract.NEO.Hash, "methodThatDoesNotExist", CallFlags.ReadOnly, new Array()));
        }

        [TestMethod]
        public void CallNativeContract_FromNonNative_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP });
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.CallNativeContract(0));
        }

        [TestMethod]
        public void CreateStandardAccount_MatchesContractHelper()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP }, gas: 100_0000_0000);
            var pub = TestProtocolSettings.Default.StandbyCommittee[0];
            var hash = engine.CreateStandardAccount(pub.EncodePoint(true));
            Assert.AreEqual(Contract.CreateSignatureRedeemScript(pub).ToScriptHash(), hash);
        }

        [TestMethod]
        public void CreateStandardAccount_DoesNotChargeLegacyDynamicFee()
        {
            Assert.AreEqual(typeof(ReadOnlyMemory<byte>), ApplicationEngine.System_Contract_CreateStandardAccount.Parameters[0].Type);
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, uint.MaxValue)
            };
            using var engine = TestEngineRunner.Create(_snapshot, gas: 0, settings: settings);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            var pub = settings.StandbyCommittee[0];
            var before = engine.FeeConsumed;
            Assert.AreEqual(Contract.CreateSignatureRedeemScript(pub).ToScriptHash(),
                engine.CreateStandardAccount(pub.EncodePoint(true)));
            Assert.AreEqual(before, engine.FeeConsumed);
        }

        [TestMethod]
        public void CreateMultisigAccount_MatchesContractHelper()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP }, gas: 100_0000_0000);
            ECPoint[] keys =
            [
                TestProtocolSettings.Default.StandbyCommittee[0],
                TestProtocolSettings.Default.StandbyCommittee[1],
                TestProtocolSettings.Default.StandbyCommittee[2]
            ];
            var hash = engine.CreateMultisigAccount(2,
            [
                keys[0].EncodePoint(true),
                keys[1].EncodePoint(true),
                keys[2].EncodePoint(true)
            ]);
            Assert.AreEqual(Contract.CreateMultiSigRedeemScript(2, keys).ToScriptHash(), hash);
        }

        [TestMethod]
        public void CreateMultisigAccount_ChargesBeforeDecodingPublicKeys()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, uint.MaxValue)
            };
            using var engine = TestEngineRunner.Create(_snapshot, gas: 0, settings: settings);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });

            var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
                engine.CreateMultisigAccount(1, [new byte[] { 0x00 }]));

            Assert.AreEqual("Insufficient GAS.", exception.Message);
        }

        [TestMethod]
        public void CreateMultisigAccount_RejectsInvalidSignatureCountBeforeDecodingPublicKeys()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP });

            Assert.ThrowsExactly<ArgumentException>(() => engine.CreateMultisigAccount(0, [new byte[] { 0x00 }]));
            Assert.ThrowsExactly<ArgumentException>(() => engine.CreateMultisigAccount(2, [new byte[] { 0x00 }]));
        }

        [TestMethod]
        public void CreateMultisigAccount_ValidatesKeyCountBeforeConversion()
        {
            var pubKeys = ApplicationEngine.System_Contract_CreateMultisigAccount.Parameters[1];
            Assert.AreEqual(typeof(ReadOnlyMemory<byte>[]), pubKeys.Type);
            pubKeys.Validate(new Array());
            pubKeys.Validate(new Neo.VM.Types.Integer(1024));

            Assert.ThrowsExactly<InvalidOperationException>(() =>
                pubKeys.Validate(new Neo.VM.Types.Integer(1025)));
        }

        [TestMethod]
        public void NativeOnPersist_WrongTrigger_Faults()
        {
            using var engine = TestEngineRunner.Create(_snapshot, trigger: TriggerType.Application);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            engine.NativeOnPersistAsync();
            // async fault is queued; execute to observe FAULT
            Assert.AreEqual(VMState.FAULT, engine.Execute());
        }
    }
}
