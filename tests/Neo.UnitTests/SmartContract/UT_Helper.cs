// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Helper.cs file belongs to the neo project and is free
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
using Neo.Extensions;
using Neo.Extensions.Factories;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static Neo.SmartContract.Helper;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_Helper
    {
        private KeyPair _key;
        private DataCache _snapshotCache;

        [TestInitialize]
        public void TestSetup()
        {
            _snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var pk = RandomNumberFactory.NextBytes(32);
            _key = new KeyPair(pk);
        }

        [TestMethod]
        public void VerifyWitnesses_NullWitnessReturnsFalse()
        {
            var payload = new ExtensiblePayload { Category = "dBFT", Sender = UInt160.Zero, Witness = null! };
            Assert.IsFalse(payload.VerifyWitnesses(TestProtocolSettings.Default, _snapshotCache, 150000000));
            Assert.IsFalse(payload.VerifyWitness(TestProtocolSettings.Default, _snapshotCache, UInt160.Zero, null!, 150000000, out var fee));
            Assert.AreEqual(0L, fee);
        }

        [TestMethod]
        public void TestGetContractHash()
        {
            var nef = new NefFile()
            {
                Compiler = "test",
                Source = string.Empty,
                Tokens = Array.Empty<MethodToken>(),
                Script = new byte[] { 1, 2, 3 }
            };
            nef.CheckSum = NefFile.ComputeChecksum(nef);

            Assert.AreEqual("0x9b9628e4f1611af90e761eea8cc21372380c74b6", GetContractHash(UInt160.Zero, nef.CheckSum, "").ToString());
            Assert.AreEqual("0x66eec404d86b918d084e62a29ac9990e3b6f4286", GetContractHash(UInt160.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff01"), nef.CheckSum, "").ToString());
        }

        [TestMethod]
        public void Script_ToScriptHash_MatchesBytes()
        {
            byte[] bytes = [(byte)OpCode.PUSH1, (byte)OpCode.RET];
            Script script = new(bytes);

            Assert.AreEqual(bytes.ToScriptHash(), script.ToScriptHash());
        }

        [TestMethod]
        public void TestIsMultiSigContract()
        {
            var case1 = new byte[]
            {
                0, 2, 12, 33, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221,
                221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 221, 12, 33, 255, 255, 255, 255,
                255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
                255, 255, 255, 255, 255, 255, 255, 255, 0,
            };
            Assert.IsFalse(IsMultiSigContract(case1));

            var case2 = new byte[]
            {
                18, 12, 33, 2, 111, 240, 59, 148, 146, 65, 206, 29, 173, 212, 53, 25, 230, 150, 14, 10, 133, 180, 26,
                105, 160, 92, 50, 129, 3, 170, 43, 206, 21, 148, 202, 22, 12, 33, 2, 111, 240, 59, 148, 146, 65, 206,
                29, 173, 212, 53, 25, 230, 150, 14, 10, 133, 180, 26, 105, 160, 92, 50, 129, 3, 170, 43, 206, 21, 148,
                202, 22, 18
            };
            Assert.IsFalse(IsMultiSigContract(case2));
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(4)]
        public void TestIsMultiSigContract_InvalidPublicKey(int prefix)
        {
            var publicKey = new byte[33];
            publicKey[0] = (byte)prefix;
            using var sb = new ScriptBuilder();
            sb.EmitPush(1);
            sb.EmitPush(publicKey);
            sb.EmitPush(1);
            sb.EmitSysCall(ApplicationEngine.System_Crypto_CheckMultisig);
            var script = sb.ToArray();

            Assert.IsFalse(IsMultiSigContract(script, out _, out ECPoint[] _));
            Assert.IsFalse(IsMultiSigContract(script, out int _, out int _));
            Assert.IsFalse(IsMultiSigContract(script));
        }

        [TestMethod]
        public void TestIsMultiSigContract_SignedPushIntBounds()
        {
            var encodedPubKey = _key.PublicKey.EncodePoint(true);

            static byte[] BuildRawMultiSigScript(ReadOnlySpan<byte> mBytes, ReadOnlySpan<byte> pubKey, int keyCount, ReadOnlySpan<byte> nBytes)
            {
                using var sb = new ScriptBuilder();
                sb.Emit((OpCode)mBytes[0], mBytes[1..]);
                for (int i = 0; i < keyCount; i++)
                    sb.EmitPush(pubKey);
                sb.Emit((OpCode)nBytes[0], nBytes[1..]);
                sb.EmitSysCall(ApplicationEngine.System_Crypto_CheckMultisig);
                return sb.ToArray();
            }

            static void AssertValidMultiSig(byte[] script, int expectedM, int expectedN, OpCode expectedMOp, OpCode expectedNOp)
            {
                Assert.IsTrue(IsMultiSigContract(script));
                Assert.IsTrue(IsStandardContract(script));
                Assert.IsTrue(IsMultiSigContract(script, out int m, out int n));
                Assert.AreEqual(expectedM, m);
                Assert.AreEqual(expectedN, n);
                Assert.IsTrue(IsMultiSigContract(script, out int mPts, out ECPoint[] points));
                Assert.AreEqual(expectedM, mPts);
                Assert.HasCount(expectedN, points);
                Assert.IsTrue(IsMultiSigContract(script, out MultiSigContractParameters parameters));
                Assert.AreEqual(expectedM, parameters.M);
                Assert.AreEqual(expectedN, parameters.N);
                Assert.AreEqual(expectedMOp, parameters.MOpcode);
                Assert.AreEqual(expectedNOp, parameters.NOpcode);
            }

            static void AssertInvalidMultiSig(byte[] script)
            {
                Assert.IsFalse(IsMultiSigContract(script));
                Assert.IsFalse(IsStandardContract(script));
                Assert.IsFalse(IsMultiSigContract(script, out int mPts, out ECPoint[] points));
                Assert.AreEqual(0, mPts);
                Assert.IsNull(points);
                Assert.IsFalse(IsMultiSigContract(script, out int m, out int n));
                Assert.AreEqual(0, m);
                Assert.AreEqual(0, n);
                Assert.IsFalse(IsMultiSigContract(script, out MultiSigContractParameters parameters));
                Assert.AreEqual(default, parameters);
            }

            // Valid positive boundaries across PUSHINT8 (127) and PUSHINT16 (128, 1024).
            AssertValidMultiSig(
                BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 127, [(byte)OpCode.PUSHINT8, 0x7F]),
                1, 127, OpCode.PUSH1, OpCode.PUSHINT8);
            AssertValidMultiSig(
                BuildRawMultiSigScript([(byte)OpCode.PUSHINT8, 0x7F], encodedPubKey, 127, [(byte)OpCode.PUSHINT8, 0x7F]),
                127, 127, OpCode.PUSHINT8, OpCode.PUSHINT8);
            AssertValidMultiSig(
                BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 128, [(byte)OpCode.PUSHINT16, 0x80, 0x00]),
                1, 128, OpCode.PUSH1, OpCode.PUSHINT16);
            AssertValidMultiSig(
                BuildRawMultiSigScript([(byte)OpCode.PUSHINT16, 0x80, 0x00], encodedPubKey, 128, [(byte)OpCode.PUSHINT16, 0x80, 0x00]),
                128, 128, OpCode.PUSHINT16, OpCode.PUSHINT16);
            AssertValidMultiSig(
                BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 1024, [(byte)OpCode.PUSHINT16, 0x00, 0x04]),
                1, 1024, OpCode.PUSH1, OpCode.PUSHINT16);
            AssertValidMultiSig(
                BuildRawMultiSigScript([(byte)OpCode.PUSHINT16, 0x00, 0x04], encodedPubKey, 1024, [(byte)OpCode.PUSHINT16, 0x00, 0x04]),
                1024, 1024, OpCode.PUSHINT16, OpCode.PUSHINT16);

            // Isolated m invalid cases (while n is valid): kills any regression in m's PUSHINT8 / PUSHINT16 / >1024 decoding.
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSHINT8, 0x80], encodedPubKey, 128, [(byte)OpCode.PUSHINT16, 0x80, 0x00]));
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSHINT8, 0xFF], encodedPubKey, 255, [(byte)OpCode.PUSHINT16, 0xFF, 0x00]));
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSHINT8, 0x00], encodedPubKey, 1, [(byte)OpCode.PUSH1]));
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSHINT16, 0xFF, 0xFF], encodedPubKey, 1, [(byte)OpCode.PUSH1]));
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSHINT16, 0x00, 0x80], encodedPubKey, 1, [(byte)OpCode.PUSH1]));
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSHINT16, 0x01, 0x04], encodedPubKey, 1024, [(byte)OpCode.PUSHINT16, 0x00, 0x04]));

            // Isolated n invalid cases (while m is valid PUSH1): kills any regression in n's PUSHINT8 / PUSHINT16 / >1024 bounds.
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 128, [(byte)OpCode.PUSHINT8, 0x80]));
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 255, [(byte)OpCode.PUSHINT8, 0xFF]));
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 1, [(byte)OpCode.PUSHINT8, 0x00]));
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 1, [(byte)OpCode.PUSHINT16, 0xFF, 0xFF]));
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 1, [(byte)OpCode.PUSHINT16, 0x00, 0x80]));
            // 1,025 VALID pubkeys kills any mutation weakening or deleting the n >= 1024 loop cap.
            AssertInvalidMultiSig(BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 1025, [(byte)OpCode.PUSHINT16, 0x01, 0x04]));

            // Truncated PUSHINT8 / PUSHINT16 operands for n must return false cleanly (no IndexOutOfRangeException).
            using (var truncatedInt8 = new ScriptBuilder())
            {
                truncatedInt8.Emit(OpCode.PUSH1);
                truncatedInt8.EmitPush(encodedPubKey);
                truncatedInt8.EmitPush(encodedPubKey);
                truncatedInt8.Emit(OpCode.PUSHINT8);
                AssertInvalidMultiSig(truncatedInt8.ToArray());
            }
            using (var truncatedInt16 = new ScriptBuilder())
            {
                truncatedInt16.Emit(OpCode.PUSH1);
                truncatedInt16.EmitPush(encodedPubKey);
                truncatedInt16.EmitPush(encodedPubKey);
                truncatedInt16.Emit(OpCode.PUSHINT16, new byte[] { 0x02 });
                AssertInvalidMultiSig(truncatedInt16.ToArray());
            }

            // In-process API consistency between fast-path Transaction.Verify and NeoVM VerifyWitnesses
            // (note: wire deserialization caps Witness.VerificationScript at Witness.MaxVerificationScript = 1024 bytes).
            var invalidN128 = BuildRawMultiSigScript([(byte)OpCode.PUSH1], encodedPubKey, 128, [(byte)OpCode.PUSHINT8, 0x80]);
            var snapshot = _snapshotCache.CloneCache();
            var account = invalidN128.ToScriptHash();
            var tx = TestUtils.CreateRandomHashTransaction();
            tx.Script = new byte[] { (byte)OpCode.RET };
            tx.Signers = [new Signer { Account = account, Scopes = WitnessScope.CalledByEntry }];
            tx.NetworkFee = 1_00000000;
            tx.SystemFee = 0;
            tx.ValidUntilBlock = NativeContract.Ledger.CurrentIndex(snapshot) + 10;

            // Even with a dummy 64-byte signature, VerifyStateIndependent defers non-standard scripts (Succeed rather than InvalidSignature).
            using (ScriptBuilder dummyInv = new())
            {
                dummyInv.EmitPush(new byte[64]);
                tx.Witnesses = [new Witness { InvocationScript = dummyInv.ToArray(), VerificationScript = invalidN128 }];
                Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            }

            // With a real cryptographic signature, VM verification, state-dependent verification, full Verify, and MemoryPool all reject.
            using ScriptBuilder inv = new();
            inv.EmitPush(Neo.Wallets.Helper.Sign(tx, _key, TestProtocolSettings.Default.Network));
            tx.Witnesses = [new Witness { InvocationScript = inv.ToArray(), VerificationScript = invalidN128 }];

            var key = NativeContract.GAS.CreateStorageKey(20, account);
            snapshot.Add(key, new StorageItem(new AccountState { Balance = 10_00000000 }));

            Assert.IsFalse(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshot, 1_00000000));
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new TransactionVerificationContext(), []));
            Assert.AreEqual(VerifyResult.Invalid, tx.Verify(TestProtocolSettings.Default, snapshot, new TransactionVerificationContext(), []));

            var memPool = new MemoryPool(new TestBlockchain.TestNeoSystem(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.Invalid, memPool.TryAdd(tx, snapshot));
        }

        [TestMethod]
        // TestIsMultiSigContract_WrongCurve checks that multisignature verification script based on points
        // not from Secp256r1 curve fails IsMultiSigContract check without any exception.
        public void TestIsMultiSigContract_WrongCurve()
        {
            // A set of points on Koblitz curve in uncompressed representation. One of the points
            // (the first one) is specially selected, this point can't be restored on Secp256r1
            // from compressed form, whereas three other points can be restored on both Secp256r1
            // and Koblitz curves.
            var pubs = new List<ECPoint>()
            {
                ECPoint.Parse("047b4e72ae854b6a0955b3e02d92651ab7fa641a936066776ad438f95bb674a269a63ff98544691663d91a6cfcd215831f01bfb7a226363a6c5c67ef14541dba07", ECCurve.Secp256k1),
                ECPoint.Parse("040486468683c112125978ffe876245b2006bfe739aca8539b67335079262cb27ad0dedc9e5583f99b61c6f46bf80b97eaec3654b87add0e5bd7106c69922a229d", ECCurve.Secp256k1),
                ECPoint.Parse("040d26fc2ad3b1aae20f040b5f83380670f8ef5c2b2ac921ba3bdd79fd0af0525177715fd4370b1012ddd10579698d186ab342c223da3e884ece9cab9b6638c7bb", ECCurve.Secp256k1),
                ECPoint.Parse("04a114d72fe2997cdac67427b6f39ea08ed46213c8bb6a461bbac2a6212cf43fb510f8adf59b0b087a7859f96d0288e5e94800eab8388f30f03f92b2e4d807dfce", ECCurve.Secp256k1)
            };
            const int m = 3;

            var badScript = Contract.CreateMultiSigRedeemScript(m, pubs);
            Assert.IsFalse(IsMultiSigContract(badScript, out _, out ECPoint[] _));
            Assert.IsFalse(IsMultiSigContract(badScript));
            Assert.IsFalse(IsMultiSigContract(badScript, out int _, out int _));

            // Exclude the first special point and check one more time; all overloads should return true.
            var goodScript = Contract.CreateMultiSigRedeemScript(m, pubs.Skip(1).ToArray());
            Assert.IsTrue(IsMultiSigContract(goodScript, out _, out ECPoint[] _));
            Assert.IsTrue(IsMultiSigContract(goodScript));
            Assert.IsTrue(IsMultiSigContract(goodScript, out int _, out int _));
        }

        [TestMethod]
        // TestIsSignatureContract_WrongCurve checks that signature verification script based on point
        // not from Secp256r1 curve passes IsSignatureContract check without any exception.
        public void TestIsSignatureContract_WrongCurve()
        {
            // A special point on Koblitz curve that can't be restored at Secp256r1 from compressed form.
            var pub = ECPoint.Parse("047b4e72ae854b6a0955b3e02d92651ab7fa641a936066776ad438f95bb674a269a63ff98544691663d91a6cfcd215831f01bfb7a226363a6c5c67ef14541dba07", ECCurve.Secp256k1);
            var script = Contract.CreateSignatureRedeemScript(pub);

            // IsSignatureContract should pass since it doesn't perform ECPoint decoding.
            Assert.IsTrue(IsSignatureContract(script));
        }

        [TestMethod]
        public void TestSignatureContractCost()
        {
            var snapshot = _snapshotCache.CloneCache();
            var contract = Contract.CreateSignatureContract(_key.PublicKey);

            var tx = TestUtils.CreateRandomHashTransaction();
            tx.Signers[0].Account = contract.ScriptHash;

            using ScriptBuilder invocationScript = new();
            invocationScript.EmitPush(Neo.Wallets.Helper.Sign(tx, _key, TestProtocolSettings.Default.Network));
            tx.Witnesses = new Witness[] { new Witness() { InvocationScript = invocationScript.ToArray(), VerificationScript = contract.Script } };

            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Gorgon, 1).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
            };
            using var engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshot, null, settings);
            engine.LoadScript(contract.Script);
            engine.LoadScript(new Script(invocationScript.ToArray(), true), configureState: p => p.CallFlags = CallFlags.None);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());

            Assert.AreEqual(SignatureContractCost(settings, engine.GetPersistingIndex(), PolicyContract.DefaultExecFeeFactor * ApplicationEngine.FeeFactor), engine.FeeConsumed);
        }

        [TestMethod]
        public void TestMultiSignatureContractCost()
        {
            var snapshot = _snapshotCache.CloneCache();
            var contract = Contract.CreateMultiSigContract(1, new ECPoint[] { _key.PublicKey });

            var tx = TestUtils.CreateRandomHashTransaction();
            tx.Signers[0].Account = contract.ScriptHash;

            using ScriptBuilder invocationScript = new();
            invocationScript.EmitPush(Neo.Wallets.Helper.Sign(tx, _key, TestProtocolSettings.Default.Network));

            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Gorgon, 1).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
            };
            using var engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshot, null, settings);
            engine.LoadScript(contract.Script);
            engine.LoadScript(new Script(invocationScript.ToArray(), true), configureState: p => p.CallFlags = CallFlags.None);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());

            Assert.AreEqual(CalculateMultiSigCost(settings, engine.GetPersistingIndex(), PolicyContract.DefaultExecFeeFactor * ApplicationEngine.FeeFactor, contract.Script), engine.FeeConsumed);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void TestContractCostWithFractionalExecFeeFactor(bool huyao)
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, huyao ? 0 : uint.MaxValue)
            };
            // 30.5001 with the decimals defined in ApplicationEngine.FeeFactor.
            BigInteger execFeeFactor = 305001;

            // Before Huyao: (8.000 * 2 + 0 + 32768.000) * 30.5001 = 999915.2784000, rounded up.
            // Since Huyao: (1.685 * 2 + 0 + 232.6967) * 30.5001 = 71075.5115337, rounded up.
            Assert.AreEqual(huyao ? 71076 : 999916, SignatureContractCost(settings, 1, execFeeFactor));
            // Before Huyao: (8.000 * 5 + 1.000 * 2 + 0 + 32768.000 * 3) * 30.5001 = 2999562.8346000, rounded up.
            // Since Huyao: (1.685 * 5 + 2.187 * 2 + 0 + 232.6967 * 3) * 30.5001 = 213308.54937, rounded up.
            var multisig = CreateMultiSigScript(2, 3);
            Assert.AreEqual(huyao ? 213309 : 2999563, CalculateMultiSigCost(settings, 1, execFeeFactor, multisig));
            if (!huyao)
            {
                // An integer factor gives the same result as multiplying the legacy prices by it.
                Assert.AreEqual(30 * 32784, SignatureContractCost(settings, 1, 30 * ApplicationEngine.FeeFactor));
                Assert.AreEqual(30 * 98346, CalculateMultiSigCost(settings, 1, 30 * ApplicationEngine.FeeFactor, multisig));
            }
        }

        [TestMethod]
        [DataRow(false, 9u, 300000)]
        [DataRow(false, 10u, 300000)]
        [DataRow(false, 11u, 300000)]
        [DataRow(true, 9u, 300000)]
        [DataRow(true, 10u, 300000)]
        [DataRow(true, 11u, 300000)]
        [DataRow(false, 9u, 305001)]
        [DataRow(false, 10u, 305001)]
        [DataRow(true, 9u, 305001)]
        [DataRow(true, 10u, 305001)]
        public void TestContractCostMatchesWitnessExecutionAcrossHuyao(bool multisig, uint verificationHeight, int execFeeFactor)
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Faun, 0).SetItem(Hardfork.HF_Huyao, 10)
            };
            var snapshot = CreateSnapshot(verificationHeight - 1, execFeeFactor);
            var (tx, verification, signWitness) = CreateStandardTransaction(settings, verificationHeight, multisig);
            var account = verification.ToScriptHash();

            Assert.IsTrue(tx.VerifyWitness(settings, snapshot, account, tx.Witnesses[0], ApplicationEngine.TestModeGas, out var executionFee));
            var requiredFee = executionFee + tx.Size * NativeContract.Policy.GetFeePerByte(snapshot);

            Assert.AreEqual(requiredFee, tx.CalculateNetworkFee(snapshot, settings, hash => hash.Equals(account) ? verification : null));
            AssertNetworkFeeIsExact(settings, snapshot, tx, signWitness, requiredFee);
        }

        // The Faun block itself (10) isn't covered: its verification engine reads the stored factor without
        // decimals, and every network is past it.
        [TestMethod]
        [DataRow(9u)]
        [DataRow(11u)]
        public void TestCalculateNetworkFeeMatchesVerificationAcrossFaun(uint verificationHeight)
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Faun, 10).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
            };
            var persistedHeight = verificationHeight - 1;
            // The factor is stored with the decimals only after OnPersist of the Faun block.
            var snapshot = CreateSnapshot(persistedHeight,
                settings.IsHardforkEnabled(Hardfork.HF_Faun, persistedHeight) ? 30 * ApplicationEngine.FeeFactor : 30);
            var (tx, verification, signWitness) = CreateStandardTransaction(settings, verificationHeight, false);
            var account = verification.ToScriptHash();

            var networkFee = tx.CalculateNetworkFee(snapshot, settings, hash => hash.Equals(account) ? verification : null);
            // (8.000 * 2 + 0 + 32768.000) * 30.0000 = 983520.0000000.
            Assert.AreEqual(983520 + tx.Size * NativeContract.Policy.GetFeePerByte(snapshot), networkFee);
            AssertNetworkFeeIsExact(settings, snapshot, tx, signWitness, networkFee);
        }

        [TestMethod]
        public void TestCalculateNetworkFeeForNonStandardVerificationScript()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = _snapshotCache.CloneCache();
            var key = new KeyPair("7177f0d04c79fa0b8c91fe90c1cf1d44772d1fba6e5eb9b281a22cd3aafb51fe".HexToBytes(), ECCurve.Secp256k1);

            // Koblitz/Keccak256 single-signature verification script, as in UT_CryptoLib (#3209).
            using var vrf = new ScriptBuilder();
            vrf.EmitPush((byte)NamedCurveHash.secp256k1Keccak256);
            vrf.Emit(OpCode.SWAP);
            vrf.EmitPush(key.PublicKey.EncodePoint(true));
            vrf.EmitSysCall(ApplicationEngine.System_Runtime_GetNetwork);
            vrf.EmitPush(0x100000000);
            vrf.Emit(OpCode.ADD, OpCode.PUSH4, OpCode.LEFT);
            vrf.EmitSysCall(ApplicationEngine.System_Runtime_GetScriptContainer);
            vrf.Emit(OpCode.PUSH0, OpCode.PICKITEM, OpCode.CAT, OpCode.PUSH4, OpCode.PACK);
            vrf.EmitPush((byte)CallFlags.None);
            vrf.EmitPush("verifyWithECDsa");
            vrf.EmitPush(NativeContract.CryptoLib.Hash);
            vrf.EmitSysCall(ApplicationEngine.System_Contract_Call);
            var verification = vrf.ToArray();
            var account = verification.ToScriptHash();

            var tx = new Transaction
            {
                Script = new[] { (byte)OpCode.PUSH1 },
                Signers = [new Signer { Account = account, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                ValidUntilBlock = 10,
                Witnesses = []
            };

            Witness SignWitness()
            {
                using var inv = new ScriptBuilder();
                inv.EmitPush(Crypto.Sign(tx.GetSignData(settings.Network), key, HashAlgorithm.Keccak256));
                return new Witness { InvocationScript = inv.ToArray(), VerificationScript = verification };
            }

            // Signed witness.
            tx.Witnesses = [SignWitness()];
            var networkFee = tx.CalculateNetworkFee(snapshot, settings, (Func<UInt160, byte[]>)null);
            tx.NetworkFee = networkFee;
            tx.Witnesses = [SignWitness()];
            Assert.IsTrue(tx.VerifyWitness(settings, snapshot, account, tx.Witnesses[0], ApplicationEngine.TestModeGas, out var executionFee));
            Assert.AreEqual(executionFee + tx.Size * NativeContract.Policy.GetFeePerByte(snapshot), networkFee);
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(settings, snapshot, null!, []));
            tx.NetworkFee = networkFee - 1;
            tx.Witnesses = [SignWitness()];
            Assert.AreNotEqual(VerifyResult.Succeed, tx.VerifyStateDependent(settings, snapshot, null!, []));

            // A stub invocation script of the same size gives the same fee, also with the script from the wallet.
            using var stub = new ScriptBuilder();
            stub.EmitPush(new byte[64]);
            tx.Witnesses = [new Witness { InvocationScript = stub.ToArray(), VerificationScript = verification }];
            Assert.AreEqual(networkFee, tx.CalculateNetworkFee(snapshot, settings, (Func<UInt160, byte[]>)null));
            Assert.AreEqual(networkFee, tx.CalculateNetworkFee(snapshot, settings, hash => hash.Equals(account) ? verification : null));

            // Unsigned: the script faults on an empty invocation script, so there is no fee to understate.
            tx.Witnesses = [];
            Assert.ThrowsExactly<ArgumentException>(() => tx.CalculateNetworkFee(snapshot, settings, hash => hash.Equals(account) ? verification : null));
            tx.Witnesses = [null!];
            Assert.ThrowsExactly<ArgumentException>(() => tx.CalculateNetworkFee(snapshot, settings, hash => hash.Equals(account) ? verification : null));
        }

        [TestMethod]
        public void TestCalculateNetworkFeeWithNullWitness()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = _snapshotCache.CloneCache();
            var key = new KeyPair(Enumerable.Repeat((byte)0x01, 32).ToArray());
            var verification = Contract.CreateSignatureRedeemScript(key.PublicKey);
            var account = verification.ToScriptHash();
            var tx = new Transaction
            {
                Script = new[] { (byte)OpCode.PUSH1 },
                Signers = [new Signer { Account = account, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                ValidUntilBlock = 10,
                Witnesses = []
            };
            var expected = tx.CalculateNetworkFee(snapshot, settings, hash => hash.Equals(account) ? verification : null);

            // A null witness slot is treated like a missing one (stub signature), not a NullReferenceException.
            tx.Witnesses = [null!];
            Assert.AreEqual(expected, tx.CalculateNetworkFee(snapshot, settings, hash => hash.Equals(account) ? verification : null));
        }

        private DataCache CreateSnapshot(uint persistedHeight, BigInteger storedExecFeeFactor)
        {
            var snapshot = _snapshotCache.CloneCache();
            snapshot.GetAndChange(StorageKey.Create(NativeContract.Ledger.Id, 12))!
                .GetInteroperable<HashIndexState>().Index = persistedHeight;
            snapshot.GetAndChange(StorageKey.Create(NativeContract.Policy.Id, 18))!.Set(storedExecFeeFactor);
            return snapshot;
        }

        private static byte[] CreateMultiSigScript(int m, int n)
        {
            var keys = Enumerable.Range(1, n).Select(i =>
            {
                var privateKey = new byte[32];
                privateKey[^1] = (byte)i;
                return new KeyPair(privateKey).PublicKey;
            }).ToArray();
            return Contract.CreateMultiSigRedeemScript(m, keys);
        }

        private static long CalculateMultiSigCost(ProtocolSettings settings, uint index, BigInteger factor, byte[] script)
        {
            Assert.IsTrue(IsMultiSigContract(script, out var parameters));
            return MultiSignatureContractCost(settings, index, factor, parameters);
        }

        // Creates a transaction signed by a single-signature or 2-of-3 multi-signature account.
        private static (Transaction Tx, byte[] Verification, Func<Witness> SignWitness) CreateStandardTransaction(
            ProtocolSettings settings, uint verificationHeight, bool multisig)
        {
            var keys = Enumerable.Range(1, multisig ? 3 : 1).Select(i =>
            {
                var privateKey = new byte[32];
                privateKey[^1] = (byte)i;
                return new KeyPair(privateKey);
            }).OrderBy(key => key.PublicKey).ToArray();
            var verification = multisig
                ? Contract.CreateMultiSigRedeemScript(2, keys.Select(key => key.PublicKey).ToArray())
                : Contract.CreateSignatureRedeemScript(keys[0].PublicKey);
            var tx = new Transaction
            {
                Script = new[] { (byte)OpCode.PUSH1 },
                Signers = [new Signer { Account = verification.ToScriptHash(), Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                ValidUntilBlock = verificationHeight,
                Witnesses = []
            };

            Witness SignWitness()
            {
                using var builder = new ScriptBuilder();
                foreach (var key in keys.Take(multisig ? 2 : 1))
                    builder.EmitPush(Neo.Wallets.Helper.Sign(tx, key, settings.Network));
                return new Witness { InvocationScript = builder.ToArray(), VerificationScript = verification };
            }

            tx.Witnesses = [SignWitness()];
            return (tx, verification, SignWitness);
        }

        private static void AssertNetworkFeeIsExact(ProtocolSettings settings, DataCache snapshot, Transaction tx, Func<Witness> signWitness, long networkFee)
        {
            tx.NetworkFee = networkFee;
            tx.Witnesses = [signWitness()];
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(settings, snapshot, null!, []));

            tx.NetworkFee = networkFee - 1;
            tx.Witnesses = [signWitness()];
            Assert.AreEqual(VerifyResult.InsufficientFunds, tx.VerifyStateDependent(settings, snapshot, null!, []));
        }
    }
}
