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

using Akka.Actor;
using Akka.Routing;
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
using System.Threading.Tasks;

namespace Neo.UnitTests.Ledger
{
    [TestClass]
    public class UT_TransactionRouter
    {
        public TestContext TestContext { get; set; }

        private const long Fee = 1_0000_0000L;
        private static readonly KeyPair Key = new(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(), ECCurve.Secp256r1);
        private static readonly KeyPair OtherKey = new(Enumerable.Range(33, 32).Select(i => (byte)i).ToArray(), ECCurve.Secp256r1);

        private static Transaction CreateTransaction(
            uint validUntilBlock,
            long networkFee = Fee,
            bool validSignature = false,
            long systemFee = 0,
            TransactionAttribute[] attributes = null,
            byte[] script = null)
        {
            var contract = Contract.CreateSignatureContract(Key.PublicKey);
            byte[] verificationScript = contract.Script;
            var tx = new Transaction
            {
                Attributes = attributes ?? [],
                NetworkFee = networkFee,
                Nonce = 1,
                Script = script ?? [(byte)OpCode.RET],
                Signers = [new Signer { Account = contract.ScriptHash }],
                SystemFee = systemFee,
                ValidUntilBlock = validUntilBlock,
                Witnesses = []
            };
            SignTransaction(tx, verificationScript, validSignature);
            return tx;
        }

        private static void SignTransaction(Transaction tx, byte[] verificationScript, bool validSignature)
        {
            byte[] signature = Crypto.Sign(tx.GetSignData(TestProtocolSettings.Default.Network), validSignature ? Key : OtherKey);
            tx.Witnesses = [new Witness
            {
                VerificationScript = verificationScript,
                InvocationScript = new byte[] { (byte)OpCode.PUSHDATA1, 64 }.Concat(signature).ToArray()
            }];
        }

        [TestMethod]
        public void Verify_OverSize()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            uint height = NativeContract.Ledger.CurrentIndex(snapshot);
            var tx = CreateTransaction(height, networkFee: 0, script: new byte[Transaction.MaxTransactionSize]);

            Assert.AreEqual(VerifyResult.OverSize, TransactionRouter.Verify(tx, TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void Verify_SystemFeeAboveMaxGas()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            uint height = NativeContract.Ledger.CurrentIndex(snapshot);
            var tx = CreateTransaction(height + 1, systemFee: ApplicationEngine.MaxGas + 1);

            Assert.AreEqual(VerifyResult.InvalidSignature, TransactionRouter.Verify(tx, TestProtocolSettings.Default, snapshot));

            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(height + 1));
            Assert.AreEqual(VerifyResult.Invalid, TransactionRouter.Verify(tx, TestProtocolSettings.Default, snapshot));

            var boundaryTx = CreateTransaction(height + 1, systemFee: ApplicationEngine.MaxGas);
            Assert.AreEqual(VerifyResult.InvalidSignature, TransactionRouter.Verify(boundaryTx, TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void Verify_Expired()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var tx = CreateTransaction(NativeContract.Ledger.CurrentIndex(snapshot));

            Assert.AreEqual(VerifyResult.InvalidSignature, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.Expired, TransactionRouter.Verify(tx, TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void Verify_NotYetValid()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            uint height = NativeContract.Ledger.CurrentIndex(snapshot);
            uint maxIncrement = snapshot.GetMaxValidUntilBlockIncrement(TestProtocolSettings.Default);
            var tx = CreateTransaction(height + maxIncrement + 1);

            Assert.AreEqual(VerifyResult.InvalidSignature, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.NotYetValid, TransactionRouter.Verify(tx, TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void Verify_PolicyFail()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var tx = CreateTransaction(NativeContract.Ledger.CurrentIndex(snapshot) + 1);
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 15, tx.Sender), new StorageItem(Array.Empty<byte>()));

            Assert.IsTrue(NativeContract.Policy.IsBlocked(snapshot, tx.Sender));
            Assert.AreEqual(VerifyResult.InvalidSignature, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.PolicyFail, TransactionRouter.Verify(tx, TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void Verify_InvalidAttribute()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var tx = CreateTransaction(NativeContract.Ledger.CurrentIndex(snapshot) + 1, attributes: [new HighPriorityAttribute()]);

            Assert.AreEqual(VerifyResult.InvalidSignature, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.InvalidAttribute, TransactionRouter.Verify(tx, TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void Verify_InsufficientFunds()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            uint validUntilBlock = NativeContract.Ledger.CurrentIndex(snapshot) + 1;

            var underpaidByteFee = CreateTransaction(validUntilBlock, networkFee: 0);
            Assert.AreEqual(VerifyResult.InvalidSignature, underpaidByteFee.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.InsufficientFunds, TransactionRouter.Verify(underpaidByteFee, TestProtocolSettings.Default, snapshot));

            const uint conflictFee = 500_000;
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 20, (byte)TransactionAttributeType.Conflicts), new StorageItem(conflictFee));
            var underpaidAttrFee = CreateTransaction(validUntilBlock, attributes: [new Conflicts { Hash = UInt256.Zero }]);
            underpaidAttrFee.NetworkFee = underpaidAttrFee.Size * NativeContract.Policy.GetFeePerByte(snapshot) + conflictFee - 1;
            SignTransaction(underpaidAttrFee, underpaidAttrFee.Witnesses[0].VerificationScript.ToArray(), validSignature: false);

            Assert.AreEqual(VerifyResult.InvalidSignature, underpaidAttrFee.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.InsufficientFunds, TransactionRouter.Verify(underpaidAttrFee, TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void Verify_ChecksSignatureWhenPrecheckSucceeds()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            uint validUntilBlock = NativeContract.Ledger.CurrentIndex(snapshot) + 1;

            Assert.AreEqual(VerifyResult.InvalidSignature, TransactionRouter.Verify(CreateTransaction(validUntilBlock, validSignature: false), TestProtocolSettings.Default, snapshot));
            Assert.AreEqual(VerifyResult.Succeed, TransactionRouter.Verify(CreateTransaction(validUntilBlock, validSignature: true), TestProtocolSettings.Default, snapshot));
        }

        [TestMethod]
        public void VerifyStateDependentPrecheck_OutputsHashesAndNetFee()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            const uint conflictFee = 500_000;
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 20, (byte)TransactionAttributeType.Conflicts), new StorageItem(conflictFee));

            var tx = CreateTransaction(
                NativeContract.Ledger.CurrentIndex(snapshot) + 1,
                networkFee: Fee,
                validSignature: true,
                attributes: [new Conflicts { Hash = UInt256.Zero }]);

            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependentPrecheck(TestProtocolSettings.Default, snapshot, out UInt160[] hashes, out long netFeeDatoshi));
            Assert.HasCount(1, hashes);
            Assert.AreEqual(tx.Sender, hashes[0]);

            long expectedNetFee = Fee - (tx.Size * NativeContract.Policy.GetFeePerByte(snapshot)) - conflictFee;
            Assert.AreEqual(expectedNetFee, netFeeDatoshi);

            var balanceKey = NativeContract.GAS.CreateStorageKey(20, tx.Sender);
            var balance = snapshot.GetAndChange(balanceKey, () => new StorageItem(new AccountState()));
            balance.GetInteroperable<AccountState>().Balance = Fee;
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new TransactionVerificationContext(), []));
        }

        [TestMethod]
        public async Task Preverify_ActorRoundTrip()
        {
            using var system = TestBlockchain.GetSystem();
            var contract = Contract.CreateSignatureContract(Key.PublicKey);
            using (var snapshot = system.GetSnapshotCache())
            {
                var balanceKey = NativeContract.GAS.CreateStorageKey(20, contract.ScriptHash);
                var balance = snapshot.GetAndChange(balanceKey, () => new StorageItem(new AccountState()));
                balance.GetInteroperable<AccountState>().Balance = 10 * Fee;
                snapshot.Commit();
            }

            system.TxRouter.Tell(new Broadcast(new object()));

            uint height = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var expiredTx = CreateTransaction(height, validSignature: false);
            var expiredReply = await system.TxRouter.Ask<Blockchain.RelayResult>(
                new TransactionRouter.Preverify(expiredTx, Relay: false), TimeSpan.FromSeconds(10), TestContext.CancellationToken);
            Assert.AreSame(expiredTx, expiredReply.Inventory);
            Assert.AreEqual(VerifyResult.Expired, expiredReply.Result);
            Assert.IsFalse(system.MemPool.ContainsKey(expiredTx.Hash));

            var validTx = CreateTransaction(height + 1, validSignature: true);
            var validReply = await system.TxRouter.Ask<Blockchain.RelayResult>(
                new TransactionRouter.Preverify(validTx, Relay: false), TimeSpan.FromSeconds(10), TestContext.CancellationToken);
            Assert.AreSame(validTx, validReply.Inventory);
            Assert.AreEqual(VerifyResult.Succeed, validReply.Result);
            Assert.IsTrue(system.MemPool.ContainsKey(validTx.Hash));
        }
    }
}
