// Copyright (C) 2015-2027 The Neo Project.
//
// UT_PostQuantumSigning.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.PostQuantum;
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Pqc.Crypto.Falcon;
using Org.BouncyCastle.Pqc.Crypto.Utilities;
using Org.BouncyCastle.Security;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace Neo.UnitTests.Cryptography
{
    [TestClass]
    [TestCategory("PostQuantum")]
    public class UT_PostQuantumSigning
    {
        [TestMethod]
        public void FalconPadded1024Signing()
        {
            var pair = FalconPadded1024.GenerateKeyPair();
            CheckSigning(pair, 1793, 1280, FalconPadded1024.GetPublicKey, FalconPadded1024.Sign,
                FalconPadded1024.Verify, CryptoLib.VerifyWithFalconPadded1024, "verifyWithFalconPadded1024");
        }

        [TestMethod]
        public void UovIsPkcSigning()
        {
            var pair = UovIsPkc.GenerateKeyPair();
            CheckSigning(pair, 66576, 96, UovIsPkc.GetPublicKey, UovIsPkc.Sign,
                UovIsPkc.Verify, CryptoLib.VerifyWithUovIsPkc, "verifyWithUovIsPkc");
        }

#pragma warning disable NEOEXP001 // Exercise the experimental SQIsign signing API.
        [TestMethod]
        public void SqiSignISigning()
        {
            var pair = SqiSignI.GenerateKeyPair();
            CheckSigning(pair, 83, 200, SqiSignI.GetPublicKey, SqiSignI.Sign,
                SqiSignI.Verify, CryptoLib.VerifyWithSQIsignI, "verifyWithSQIsignI");
        }

        // SQISign/the-sqisign 6d017708, PQCsignKAT_270_SQIsign_p324_3.rsp.
        // Each KAT seed initializes CTR-DRBG. Its first two 48-byte draws feed key generation and signing.
        [TestMethod]
        [DataRow(0,
            "7c9935a0b07694aa0c6d10e4db6b1add2fd81a25ccb148032dcd739936737f2db505d7cfad1b497499323c8686325e47",
            "33b3c07507e4201748494d832b6ee2a6c93bff9b0ee343b550d1f85a3d0de0d704c6d178429513091274d64588b4f18b",
            "31cb4b6a164de5087c995f5a3a0761151215ddb815484bf89f52529be8030455")]
        [DataRow(99,
            "690482bff6c1d0ba6c071dd395adf69e55e1bfc4e0992a8650ffb5e60a02b1724b19e84c64f239ddbeb87b1e5272fd9c",
            "2b32f0bc77e652f9f228bab513cf843b6e23c8580cb88d267d0cec21aab444099ed53080f08e7dcfa16439470b859165",
            "32b60a56a28b88b70b1e0dbbbb046e13afb0cdf58ca88607d9b88abd2b42de69")]
        public void SqiSignIMatchesReferenceVector(int index, string keyEntropy, string signingEntropy, string privateKeyHash)
        {
            using var corpus = JsonDocument.Parse(File.ReadAllBytes(
                Path.Combine("SmartContract", "Native", "TestFile", "sqisign-p324-3.json")));
            var vector = corpus.RootElement.GetProperty("KnownAnswers")[index];
            var message = vector.GetProperty("Message").GetBytesFromBase64();
            var (publicKey, privateKey) = SqiSignI.GenerateKeyPair(Convert.FromHexString(keyEntropy));
            try
            {
                Assert.AreSequenceEqual(vector.GetProperty("PublicKey").GetBytesFromBase64(), publicKey);
                Assert.AreEqual(privateKeyHash, Convert.ToHexStringLower(SHA256.HashData(privateKey)));
                var signature = SqiSignI.Sign(message, privateKey, Convert.FromHexString(signingEntropy));
                Assert.AreSequenceEqual(vector.GetProperty("Signature").GetBytesFromBase64(), signature);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }

        [TestMethod]
        public void SqiSignIRejectsInvalidEntropyLengths()
        {
            var (_, privateKey) = SqiSignI.GenerateKeyPair();
            try
            {
                foreach (int length in new[] { 47, 49 })
                {
                    var entropy = new byte[length];
                    Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.GenerateKeyPair(entropy));
                    var ex = Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.Sign([], privateKey, entropy));
                    Assert.AreEqual("entropy", ex.ParamName);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }
#pragma warning restore NEOEXP001

        private static void CheckSigning((byte[] PublicKey, byte[] PrivateKey) pair, int keySize, int signatureSize,
            Func<ReadOnlySpan<byte>, byte[]> getPublicKey,
            Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, byte[]> sign,
            Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, ReadOnlySpan<byte>, bool> verify,
            Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, bool> verifyWithCryptoLib, string method)
        {
            var (publicKey, privateKey) = pair;
            try
            {
                Assert.AreEqual(keySize, publicKey.Length);
                Assert.AreSequenceEqual(publicKey, getPublicKey(privateKey));
                CheckParallelSigning(publicKey, privateKey, sign, verify);
                CheckTransactionWitness(method, publicKey, privateKey, sign, verifyWithCryptoLib);

                foreach (int size in new[] { 0, 32, 4096, 4097 })
                {
                    byte[] buffer = RandomNumberGenerator.GetBytes(size + 2);
                    var message = buffer.AsSpan(1, size);
                    var signature = sign(message, privateKey);
                    Assert.AreEqual(signatureSize, signature.Length);
                    Assert.IsTrue(verify(message, publicKey, signature));
                    Assert.IsFalse(verify(buffer, publicKey, signature));
                    Assert.AreEqual(size <= CryptoLib.MaxPostQuantumMessageBytes,
                        verifyWithCryptoLib(buffer.AsMemory(1, size), publicKey, signature));
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }

        private static void CheckParallelSigning(byte[] publicKey, byte[] privateKey,
            Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, byte[]> sign,
            Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, ReadOnlySpan<byte>, bool> verify)
        {
            byte[][] messages = [[0], [1], [2], [3]];
            var signatures = new byte[messages.Length][];
            var keyHash = SHA256.HashData(privateKey);
            Parallel.For(0, messages.Length, i => signatures[i] = sign(messages[i], privateKey));

            Assert.AreSequenceEqual(keyHash, SHA256.HashData(privateKey));
            for (int i = 0; i < messages.Length; i++)
            {
                Assert.IsTrue(verify(messages[i], publicKey, signatures[i]));
                Assert.IsFalse(verify(messages[(i + 1) % messages.Length], publicKey, signatures[i]));
            }
        }

        private static void CheckTransactionWitness(string method, byte[] publicKey, byte[] privateKey,
            Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, byte[]> sign,
            Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, bool> verifyWithCryptoLib)
        {
            using var system = TestBlockchain.GetSystem();
            using var snapshot = system.GetSnapshotCache();
            var settings = system.Settings;
            const long gas = Neo.SmartContract.Helper.MaxVerificationGas;
            var before = TestUtils.MakeBlock(snapshot, NativeContract.Ledger.CurrentHash(snapshot), 0);
            var verifier = CreateVerifier(snapshot, method, publicKey);
            var tx = new Transaction
            {
                Signers = [new Signer { Account = verifier.ScriptHash, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                NetworkFee = gas,
                ValidUntilBlock = before.Index + 2,
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Witnesses = []
            };
            byte[] data = tx.GetSignData(settings.Network);
            var proof = sign(data, privateKey);
            Assert.AreEqual(36, data.Length);
            Assert.IsTrue(verifyWithCryptoLib(data, publicKey, proof));
            var context = new ContractParametersContext(snapshot, tx, settings.Network);
            Assert.IsTrue(context.Add(verifier, proof));
            tx.Witnesses = context.GetWitnesses();
            Assert.AreEqual(publicKey.Length > Witness.MaxVerificationScript, tx.Witnesses[0].VerificationScript.IsEmpty);

            // Verification uses the next block height. Check H-1, H and H+1 with the same witness.
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8), new StorageItem(before.Index + 1));
            Assert.IsFalse(tx.VerifyWitnesses(settings, snapshot, gas));
            TestUtils.BlocksAdd(snapshot, before.Hash, before);
            var activation = TestUtils.MakeBlock(snapshot, before.Hash, 0);
            activation.Header.Version = 1;
            Persist(TriggerType.OnPersist, ApplicationEngine.System_Contract_NativeOnPersist);
            Assert.IsTrue(tx.VerifyWitnesses(settings, snapshot, gas));
            Persist(TriggerType.PostPersist, ApplicationEngine.System_Contract_NativePostPersist);
            Assert.IsTrue(tx.VerifyWitnesses(settings, snapshot, gas));

            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(settings, snapshot, null!, []));

            var otherNetwork = settings with { Network = settings.Network ^ 1 };
            Assert.IsFalse(verifyWithCryptoLib(tx.GetSignData(otherNetwork.Network), publicKey, proof));
            Assert.IsFalse(tx.VerifyWitnesses(otherNetwork, snapshot, gas));
            tx.Nonce++;
            Assert.IsFalse(verifyWithCryptoLib(tx.GetSignData(settings.Network), publicKey, proof));
            Assert.IsFalse(tx.VerifyWitnesses(settings, snapshot, gas));

            void Persist(TriggerType trigger, uint syscall)
            {
                using var script = new ScriptBuilder();
                script.EmitSysCall(syscall);
                using var engine = ApplicationEngine.Create(trigger, null, snapshot, activation, settings);
                engine.LoadScript(script.ToArray());
                Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            }
        }

        private static Contract CreateVerifier(DataCache snapshot, string method, byte[] publicKey)
        {
            using var script = new ScriptBuilder();
            bool deployed = publicKey.Length > Witness.MaxVerificationScript;
            if (deployed)
            {
                // The UOV public key is too large for a verification script.
                script.Emit(OpCode.PUSH1);
                script.EmitSysCall(ApplicationEngine.System_Storage_GetReadOnlyContext);
                script.EmitSysCall(ApplicationEngine.System_Storage_Get);
            }
            else
            {
                script.EmitPush(publicKey);
            }

            // Reconstruct GetSignData in the VM, preserving all four little-endian network bytes.
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetNetwork);
            script.EmitPush(1L << 32);
            script.Emit(OpCode.ADD, OpCode.PUSH4, OpCode.LEFT);
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetScriptContainer);
            script.Emit(OpCode.PUSH0, OpCode.PICKITEM, OpCode.CAT, OpCode.PUSH3, OpCode.PACK);
            script.EmitPush((byte)CallFlags.None);
            script.EmitPush(method);
            script.EmitPush(NativeContract.CryptoLib.Hash);
            script.EmitSysCall(ApplicationEngine.System_Contract_Call);

            if (!deployed)
                return Contract.Create([ContractParameterType.ByteArray], script.ToArray());

            var manifest = TestUtils.CreateManifest(ContractBasicMethod.Verify, ContractParameterType.Boolean, ContractParameterType.ByteArray);
            var contract = TestUtils.GetContract(script.ToArray(), manifest);
            snapshot.AddContract(contract.Hash, contract);
            snapshot.Add(StorageKey.Create(contract.Id, 1), new StorageItem(publicKey));
            return new DeployedContract(contract);
        }

#pragma warning disable NEOEXP001 // Exercise the experimental SQIsign signing API.
        [TestMethod]
        public void SqiSignIRejectsInvalidPrivateKeys()
        {
            Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.GetPublicKey(new byte[269]));
            Assert.AreEqual("privateKey", Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.Sign([], new byte[270])).ParamName);

            // Change one part of a generated key at a time, leaving the other checks intact.
            var (_, privateKey) = SqiSignI.GenerateKeyPair(new byte[48]);
            try
            {
                const int norm = 83, x = norm + 41, y = x + 41, matrix = y + 41;
                Check(key => key[82] ^= 1);
                Check(key => key[82] = 1);
                Check(key => key[norm..].Clear());
                Check(key => key[norm] &= 0xfe);
                Check(key => key[norm..x].CopyTo(key[x..y]));
                Check(key => key[norm..x].CopyTo(key[y..matrix]));
                Check(key => key[x..matrix].Clear());
                Check(key => key[matrix..].Clear());
                Check(key => key[matrix..(matrix + 32)].CopyTo(key[(matrix + 32)..]));
                Check(key => key[matrix + 15] |= 0x80);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }

            void Check(Action<Span<byte>> corrupt)
            {
                var invalid = (byte[])privateKey.Clone();
                try
                {
                    corrupt(invalid);
                    Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.GetPublicKey(invalid));
                    Assert.AreEqual("privateKey", Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.Sign([], invalid)).ParamName);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(invalid);
                }
            }
        }
#pragma warning restore NEOEXP001

        [TestMethod]
        public void FalconRejectsOtherPrivateKeys()
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CheckInvalidFalconKey(ecdsa.ExportPkcs8PrivateKey());
            var generator = new FalconKeyPairGenerator();
            generator.Init(new FalconKeyGenerationParameters(new SecureRandom(), FalconParameters.falcon_512));
            var pair = generator.GenerateKeyPair();
            CheckInvalidFalconKey(PqcPrivateKeyInfoFactory.CreatePrivateKeyInfo(pair.Private).GetDerEncoded());
            CheckInvalidFalconKey([]);
            CheckInvalidFalconKey([0x30]);
        }

        private static void CheckInvalidFalconKey(byte[] encoded)
        {
            try
            {
                Assert.ThrowsExactly<ArgumentException>(() => FalconPadded1024.GetPublicKey(encoded));
                Assert.AreEqual("privateKey", Assert.ThrowsExactly<ArgumentException>(() => FalconPadded1024.Sign([], encoded)).ParamName);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encoded);
            }
        }

        [TestMethod]
        public void FalconChecksPrivateKeyStructureAndPublicEncoding()
        {
            var (publicKey, privateKey) = FalconPadded1024.GenerateKeyPair();
            try
            {
                var info = PrivateKeyInfo.GetInstance(privateKey);
                var fields = (Asn1Sequence)info.ParsePrivateKey();
                var body = publicKey[1..];
                byte[] message = "Neo"u8.ToArray();
                var signature = FalconPadded1024.Sign(message, privateKey);
                Assert.IsTrue(FalconPadded1024.Verify(message, publicKey, signature));
                Assert.IsFalse(FalconPadded1024.Verify(message.AsSpan(1), publicKey, signature));

                void Check(Asn1Sequence sequence) => CheckInvalidFalconKey(
                    new PrivateKeyInfo(info.PrivateKeyAlgorithm, sequence, null, body).GetDerEncoded());

                Check(new DerSequence(fields[0]));
                for (int i = 1; i < fields.Count; i++)
                {
                    var components = fields.ToArray();
                    components[i] = new DerOctetString(Array.Empty<byte>());
                    Check(new DerSequence(components));
                }
                Array.Fill(body, (byte)0xff);
                Check(fields);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }

        [TestMethod]
        public void FalconRejectsInconsistentSigningKeys()
        {
            var (publicKey, privateKey) = FalconPadded1024.GenerateKeyPair();
            var other = FalconPadded1024.GenerateKeyPair();
            try
            {
                var info = PrivateKeyInfo.GetInstance(privateKey);
                var fields = (Asn1Sequence)info.ParsePrivateKey();
                Check(fields, other.PublicKey);
                var empty = new DerOctetString(new byte[640]);
                Check(new DerSequence(fields[0], empty, empty, new DerOctetString(new byte[1024])), publicKey);

                void Check(Asn1Sequence components, byte[] embeddedKey)
                {
                    var encoded = new PrivateKeyInfo(info.PrivateKeyAlgorithm, components, null, embeddedKey[1..]).GetDerEncoded();
                    try
                    {
                        Assert.AreSequenceEqual(embeddedKey, FalconPadded1024.GetPublicKey(encoded));
                        Assert.ThrowsExactly<CryptographicException>(() => FalconPadded1024.Sign("Neo"u8, encoded));
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(encoded);
                    }
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
                CryptographicOperations.ZeroMemory(other.PrivateKey);
            }
        }

        [TestMethod]
        public void UovSigningMatchesPqovReferenceVector()
        {
            // The seed and the final 16 bytes of the reference signature reproduce this vector.
            byte[] seed = Convert.FromHexString("7c9935a0b07694aa0c6d10e4db6b1add2fd81a25ccb148032dcd739936737f2d");
            byte[] message = Convert.FromHexString(PostQuantumOfficialKat.KatDigest);
            byte[] expected = Convert.FromHexString(PostQuantumOfficialKat.KatSignature);
            var (publicKey, privateKey) = UovIsPkc.GenerateKeyPair(seed);
            Assert.AreSequenceEqual(Convert.FromBase64String(PostQuantumOfficialKat.KatPublicKey), publicKey);
            Assert.AreSequenceEqual(expected, UovIsPkc.Sign(message, privateKey, expected.AsSpan(^16)));

            var first = UovIsPkc.Sign(message, privateKey);
            var second = UovIsPkc.Sign(message, privateKey);
            Assert.IsFalse(first.AsSpan(^16).SequenceEqual(second.AsSpan(^16)));
        }

        [TestMethod]
        public void UovExpandedKeyMatchesPqovEncoding()
        {
            // pqov 33fa5278, OV(16,160,64)-pkc, ascending seed in uov-is-pkc/tests/reference_vectors.rs.
            var seed = Convert.FromHexString("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f");
            var (publicKey, privateKey) = UovIsPkc.GenerateKeyPair(seed);
            Assert.AreEqual("b003777c2f94e72400a6e92d3d05cbd46142f2e73935b888353124e716a6fc9d", Convert.ToHexStringLower(SHA256.HashData(publicKey)));
            Assert.AreEqual("58b9e14df549342318899fff1ab518c2fb9e8ba4aeeeaff7681d26e270569fc0", Convert.ToHexStringLower(SHA256.HashData(privateKey)));
        }

        [TestMethod]
        public void UovSigningRejectsExpandedKeyWithMismatchedSeed()
        {
            var (_, privateKey) = UovIsPkc.GenerateKeyPair(new byte[32]);
            try
            {
                privateKey[0] ^= 1;
                Assert.ThrowsExactly<CryptographicException>(() => UovIsPkc.Sign("Neo"u8, privateKey, new byte[16]));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }

        [TestMethod]
        public void UovSigningRejectsInvalidKeyAndSaltLengths()
        {
            Assert.ThrowsExactly<ArgumentException>(() => UovIsPkc.GenerateKeyPair(new byte[31]));
            foreach (int length in new[] { 0, 32, 348703, 348705 })
            {
                var key = new byte[length];
                Assert.ThrowsExactly<ArgumentException>(() => UovIsPkc.GetPublicKey(key));
                Assert.AreEqual("privateKey", Assert.ThrowsExactly<ArgumentException>(() => UovIsPkc.Sign([], key)).ParamName);
            }
            Assert.AreEqual("salt", Assert.ThrowsExactly<ArgumentException>(() => UovIsPkc.Sign([], new byte[348704], new byte[15])).ParamName);
        }
    }
}
