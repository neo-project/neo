// Copyright (C) 2015-2026 The Neo Project.
//
// UT_TransactionRouter.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Linq;

namespace Neo.UnitTests.Ledger
{
    [TestClass]
    public class UT_TransactionRouter
    {
        private const long Fee = 1_0000_0000L;
        private static readonly KeyPair Key = new(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(), ECCurve.Secp256r1);
        private static readonly KeyPair OtherKey = new(Enumerable.Range(33, 32).Select(i => (byte)i).ToArray(), ECCurve.Secp256r1);

        private static Transaction CreateTransaction(uint validUntilBlock, long networkFee, bool validSignature)
        {
            var contract = Contract.CreateSignatureContract(Key.PublicKey);
            byte[] verificationScript = contract.Script;
            var tx = new Transaction
            {
                Attributes = [],
                NetworkFee = networkFee,
                Nonce = 1,
                Script = Array.Empty<byte>(),
                Signers = [new Signer { Account = contract.ScriptHash }],
                SystemFee = 0,
                ValidUntilBlock = validUntilBlock,
                Witnesses = []
            };
            byte[] signature = Crypto.Sign(tx.GetSignData(TestProtocolSettings.Default.Network), validSignature ? Key : OtherKey);
            tx.Witnesses = [new Witness { VerificationScript = verificationScript, InvocationScript = new byte[] { (byte)OpCode.PUSHDATA1, 64 }.Concat(signature).ToArray() }];
            return tx;
        }

        [TestMethod]
        public void Verify_ExpiredTransactionIsRejectedBeforeSignatureCheck()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var tx = CreateTransaction(NativeContract.Ledger.CurrentIndex(snapshot), Fee, false);

            Assert.AreEqual(VerifyResult.InvalidSignature, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.Expired, TransactionRouter.Verify(tx, TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void Verify_UnderpaidTransactionIsRejectedBeforeSignatureCheck()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var tx = CreateTransaction(NativeContract.Ledger.CurrentIndex(snapshot) + 1, 0, false);

            Assert.AreEqual(VerifyResult.InvalidSignature, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.InsufficientFunds, TransactionRouter.Verify(tx, TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void Verify_StateValidTransactionChecksSignature()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            uint validUntilBlock = NativeContract.Ledger.CurrentIndex(snapshot) + 1;

            Assert.AreEqual(VerifyResult.InvalidSignature, TransactionRouter.Verify(CreateTransaction(validUntilBlock, Fee, false), TestProtocolSettings.Default, snapshot));
            Assert.AreEqual(VerifyResult.Succeed, TransactionRouter.Verify(CreateTransaction(validUntilBlock, Fee, true), TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void VerifyStateDependentPrecheck_MatchesVerifyStateDependent()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var tx = CreateTransaction(NativeContract.Ledger.CurrentIndex(snapshot) + 1, Fee, true);

            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependentPrecheck(TestProtocolSettings.Default, snapshot, out UInt160[] hashes, out long attributesFee));
            Assert.AreEqual(1, hashes.Length);
            Assert.AreEqual(tx.Sender, hashes[0]);
            Assert.AreEqual(0, attributesFee);
        }
    }
}
