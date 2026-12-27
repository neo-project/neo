// Copyright (C) 2015-2026 The Neo Project.
//
// UT_PreverifiedWitness.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Linq;
using System.Numerics;

namespace Neo.UnitTests.Network.P2P.Payloads
{
    [TestClass]
    public class UT_PreverifiedWitness
    {
        [TestMethod]
        public void CacheCompatibilityChecksNetworkAndEntryCount()
        {
            var witness = Witness.Empty;
            var entry = new PreverifiedWitness.Signature(UInt160.Zero, witness);
            var cache = new PreverifiedWitnessCache(TestProtocolSettings.Default.Network, [entry, null]);

            Assert.IsTrue(cache.IsCompatible(TestProtocolSettings.Default.Network, 2));
            Assert.IsFalse(cache.IsCompatible(TestProtocolSettings.Default.Network + 1, 2));
            Assert.IsFalse(cache.IsCompatible(TestProtocolSettings.Default.Network, 1));
            Assert.AreSame(entry, cache.Entries[0]);
            Assert.IsNull(cache.Entries[1]);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void EntryMatchesAccountAndWitnessContent(bool multisig)
        {
            var invocationBytes = new byte[] { 1, 2, 3 };
            var witness = new Witness
            {
                InvocationScript = invocationBytes,
                VerificationScript = multisig
                    ? Contract.CreateMultiSigRedeemScript(1, [CreateKey(1).PublicKey])
                    : ReadOnlyMemory<byte>.Empty
            };
            var account = new UInt160(Enumerable.Repeat((byte)1, UInt160.Length).ToArray());
            PreverifiedWitness entry = multisig
                ? new PreverifiedWitness.MultiSignature(account, witness, 1, 1)
                : new PreverifiedWitness.Signature(account, witness);

            Assert.IsTrue(entry.Matches(account, witness));
            Assert.IsFalse(entry.Matches(UInt160.Zero, witness));
            Assert.IsTrue(entry.Matches(account, witness.Clone()));
            Assert.IsFalse(entry.Matches(account, new Witness
            {
                InvocationScript = new byte[] { 4, 5, 6 },
                VerificationScript = witness.VerificationScript
            }));
            Assert.IsFalse(entry.Matches(account, null));
            invocationBytes[0] = 4;
            // Changing the backing array still requires Transaction.InvalidateCaches().
            Assert.IsTrue(entry.Matches(account, witness));
        }

        [TestMethod]
        public void CheckMacOSWitnessFixture()
        {
            if (!OperatingSystem.IsMacOS()) return;
            for (int i = 0; i < 1500; i++)
                CreateStandardTransaction(TestProtocolSettings.Default, 7, 10);
        }

        [TestMethod]
        public void CachedFeeMatchesWitnessExecutionAcrossForksAndMultisigShapes()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks
                    .SetItem(Hardfork.HF_Faun, 5).SetItem(Hardfork.HF_Huyao, 10)
            };
            using var baseline = TestBlockchain.GetTestSnapshotCache();
            var shapes = new (int M, int N)[]
            {
                (0, 0), (1, 1), (1, 3), (2, 3), (7, 10), (1, 17), (15, 20), (1, 28)
            };
            foreach (var (m, n) in shapes)
            {
                var (tx, account, entry) = CreateStandardTransaction(settings, m, n);
                // Faun activation is covered by ApplicationEngine tests.
                foreach (uint height in new uint[] { 3, 5, 9, 10, 11 })
                {
                    BigInteger[] storedFactors = height < 5
                        ? [30]
                        : [300000, 305001, 1, 9999999];
                    foreach (var storedFactor in storedFactors)
                    {
                        var snapshot = baseline.CloneCache();
                        snapshot.GetAndChange(StorageKey.Create(NativeContract.Ledger.Id, 12))!
                            .GetInteroperable<HashIndexState>().Index = height;
                        snapshot.GetAndChange(StorageKey.Create(NativeContract.Policy.Id, 18))!.Set(storedFactor);

                        Assert.IsTrue(tx.VerifyWitness(settings, snapshot, account, tx.Witnesses[0],
                            ApplicationEngine.TestModeGas, out var executionFee),
                            $"VerifyWitness failed for m={m}, n={n}, height={height}, factor={storedFactor}");
                        var fees = new WitnessFeeContext(settings, snapshot, height);
                        Assert.AreEqual(executionFee, entry.GetFee(ref fees),
                            $"m={m}, n={n}, height={height}, factor={storedFactor}");
                    }
                }
            }
        }

        [TestMethod]
        public void SignatureFeeIsSharedOnlyBySingleSignaturesWithinOneVerification()
        {
            var settings = TestProtocolSettings.Default;
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            var height = NativeContract.Ledger.CurrentIndex(snapshot);
            var fees = new WitnessFeeContext(settings, snapshot, height);
            var (_, _, signature) = CreateStandardTransaction(settings, 0, 0);
            var (_, _, multisig) = CreateStandardTransaction(settings, 2, 3);

            Assert.IsNull(fees.SignatureFee);
            var fee = signature.GetFee(ref fees);
            Assert.IsNotNull(fee);
            Assert.AreEqual(fee, fees.SignatureFee);
            Assert.AreNotEqual(fee, multisig.GetFee(ref fees));
            Assert.AreEqual(fee, signature.GetFee(ref fees));

            snapshot.GetAndChange(StorageKey.Create(NativeContract.Policy.Id, 18))!.Set(fees.StandardFactor * 2);
            var next = new WitnessFeeContext(settings, snapshot, height);
            Assert.IsNull(next.SignatureFee);
            Assert.AreNotEqual(fee, signature.GetFee(ref next));
        }

        [TestMethod]
        public void SharedSignatureFeeIsChargedForEachSigner()
        {
            var settings = TestProtocolSettings.Default;
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            var keys = new[] { CreateKey(1), CreateKey(2) };
            var scripts = keys.Select(k => Contract.CreateSignatureRedeemScript(k.PublicKey)).ToArray();
            var tx = new Transaction
            {
                Attributes = [],
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Signers = scripts.Select(s => new Signer { Account = s.ToScriptHash() }).ToArray(),
                ValidUntilBlock = 100,
                Witnesses = scripts.Select(s => new Witness { VerificationScript = s }).ToArray()
            };
            tx.NetworkFee = tx.CalculateNetworkFee(snapshot, settings);
            tx.Witnesses = keys.Select((key, i) =>
            {
                using var invocation = new ScriptBuilder();
                invocation.EmitPush(tx.Sign(key, settings.Network));
                return new Witness { VerificationScript = scripts[i], InvocationScript = invocation.ToArray() };
            }).ToArray();

            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(settings, snapshot, null, []));
            var perByte = NativeContract.Policy.GetFeePerByte(snapshot);
            snapshot.GetAndChange(NativeContract.Policy.CreateStorageKey(10))!.Set(perByte + 1);
            Assert.AreEqual(VerifyResult.InsufficientFunds, tx.VerifyStateDependent(settings, snapshot, null, []));
        }

        [TestMethod]
        public void WitnessFeeContextSharesDecisionsOnlyWithinOneVerification()
        {
            var settings = TestProtocolSettings.Default;
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            var height = NativeContract.Ledger.CurrentIndex(snapshot);
            var fees = new WitnessFeeContext(settings, snapshot, height);
            var expected = new HardforkChecks();
            expected.Record(Hardfork.HF_Iara, false);
            var factor = fees.VmFactor;
            Assert.IsTrue(fees.Matches(expected));

            // Change both values to distinguish a second lookup from a reused decision.
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8), new StorageItem(0));
            snapshot.GetAndChange(StorageKey.Create(NativeContract.Policy.Id, 18))!.Set(factor + 1);
            Assert.IsTrue(fees.Matches(expected));
            Assert.AreEqual(factor, fees.StandardFactor);
            Assert.AreEqual(factor, fees.VmFactor);

            var next = new WitnessFeeContext(settings, snapshot, height);
            Assert.IsFalse(next.Matches(expected));
            Assert.AreEqual(factor + 1, next.VmFactor);
        }

        [TestMethod]
        public void CachedFeeUsesLegacyFactorBeforeFaunActivation()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks
                    .SetItem(Hardfork.HF_Faun, 5).SetItem(Hardfork.HF_Huyao, 10)
            };
            var (_, _, entry) = CreateStandardTransaction(settings, 0, 0);
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            snapshot.GetAndChange(StorageKey.Create(NativeContract.Policy.Id, 18))!.Set((BigInteger)30);

            var fees = new WitnessFeeContext(settings, snapshot, 4);
            Assert.AreEqual(new BigInteger(30), fees.VmFactor);
            Assert.AreEqual(30 * 32784, entry.GetFee(ref fees));
        }

        private static (Transaction Tx, UInt160 Account, PreverifiedWitness Entry) CreateStandardTransaction(
            ProtocolSettings settings, int m, int n)
        {
            var keys = Enumerable.Range(1, n == 0 ? 1 : n)
                .Select(CreateKey).OrderBy(key => key.PublicKey).ToArray();
            var verificationScript = n == 0
                ? Contract.CreateSignatureRedeemScript(keys[0].PublicKey)
                : Contract.CreateMultiSigRedeemScript(m, keys.Select(key => key.PublicKey).ToArray());
            var account = verificationScript.ToScriptHash();
            var tx = new Transaction
            {
                Attributes = [],
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Signers = [new Signer { Account = account }],
                ValidUntilBlock = 100,
                Witnesses = []
            };
            using var invocation = new ScriptBuilder();
            var message = tx.GetSignData(settings.Network);
            foreach (var key in keys.Take(n == 0 ? 1 : m))
            {
                var signature = tx.Sign(key, settings.Network);
                // Check the production signature independently of the VM and its native verifier.
                Assert.AreEqual(64, signature.Length);
                Assert.IsTrue(Crypto.VerifySignatureInternal(message, signature, key.PublicKey),
                    $"Independent verification of tx.Sign failed for m={m}, n={n}, key={key.PublicKey}");
                if (!Crypto.VerifySignature(message, signature, key.PublicKey))
                    Assert.Fail($"Test vector: message={Convert.ToHexString(message)}, publicKey={key.PublicKey}, signature={Convert.ToHexString(signature)}, repeat={Crypto.VerifySignature(message, signature, key.PublicKey)}");
                invocation.EmitPush(signature);
            }
            var witness = new Witness
            {
                InvocationScript = invocation.ToArray(),
                VerificationScript = verificationScript
            };
            tx.Witnesses = [witness];
            PreverifiedWitness entry = n == 0
                ? new PreverifiedWitness.Signature(account, witness)
                : new PreverifiedWitness.MultiSignature(account, witness, m, n);
            return (tx, account, entry);
        }

        private static KeyPair CreateKey(int index)
        {
            var privateKey = new byte[32];
            privateKey[^1] = (byte)index;
            return new KeyPair(privateKey);
        }
    }
}
