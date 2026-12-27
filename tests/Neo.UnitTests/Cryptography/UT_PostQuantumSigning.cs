// Copyright (C) 2015-2026 The Neo Project.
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
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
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
                FalconPadded1024.Verify, CryptoLib.VerifyWithFalconPadded1024);
        }

        [TestMethod]
        public void UovIsPkcSigning()
        {
            var pair = UovIsPkc.GenerateKeyPair();
            CheckSigning(pair, 66576, 96, UovIsPkc.GetPublicKey, UovIsPkc.Sign,
                UovIsPkc.Verify, CryptoLib.VerifyWithUovIsPkc);
        }

        [TestMethod]
        public void SqiSignISigning()
        {
            var pair = SqiSignI.GenerateKeyPair();
            CheckSigning(pair, 83, 200, SqiSignI.GetPublicKey, SqiSignI.Sign,
                SqiSignI.Verify, CryptoLib.VerifyWithSQIsignI);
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
                var signature = SqiSignI.Sign(privateKey, message, Convert.FromHexString(signingEntropy));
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
                    Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.Sign(privateKey, [], entropy));
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }

        private static void CheckSigning((byte[] PublicKey, byte[] PrivateKey) pair, int keySize, int signatureSize,
            Func<ReadOnlySpan<byte>, byte[]> getPublicKey,
            Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, byte[]> sign,
            Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, ReadOnlySpan<byte>, bool> verify,
            Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, bool> verifyWithCryptoLib)
        {
            var (publicKey, privateKey) = pair;
            try
            {
                Assert.AreEqual(keySize, publicKey.Length);
                Assert.AreSequenceEqual(publicKey, getPublicKey(privateKey));
                var tx = new Transaction
                {
                    Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.CalledByEntry }],
                    Attributes = [],
                    Script = new byte[] { (byte)OpCode.PUSH1 },
                    Witnesses = []
                };
                uint network = TestProtocolSettings.Default.Network;
                byte[] data = tx.GetSignData(network);
                var proof = sign(privateKey, data);
                Assert.AreEqual(36, data.Length);
                Assert.IsTrue(verifyWithCryptoLib(data, publicKey, proof));
                Assert.IsFalse(verifyWithCryptoLib(tx.GetSignData(network ^ 1), publicKey, proof));
                tx.Nonce++;
                Assert.IsFalse(verifyWithCryptoLib(tx.GetSignData(network), publicKey, proof));

                foreach (int size in new[] { 0, 32, 4096, 4097 })
                {
                    byte[] buffer = RandomNumberGenerator.GetBytes(size + 2);
                    var message = buffer.AsSpan(1, size);
                    var signature = sign(privateKey, message);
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

        [TestMethod]
        public void SqiSignIRejectsInvalidPrivateKeys()
        {
            Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.GetPublicKey(new byte[269]));
            Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.Sign(new byte[270], []));

            // A public key alone does not supply the required private key fields.
            var key = new byte[270];
            Convert.FromBase64String(PostQuantumGeneralVectors.SqiSignPublicKey).CopyTo(key, 0);
            Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.GetPublicKey(key));

            // Exercise the managed public-key checks independently of the norm check.
            key[83] = 1;
            key[82] ^= 1;
            Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.GetPublicKey(key));
            key[82] = 1;
            Assert.ThrowsExactly<ArgumentException>(() => SqiSignI.GetPublicKey(key));
        }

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
                Assert.ThrowsExactly<ArgumentException>(() => FalconPadded1024.Sign(encoded, []));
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
                var signature = FalconPadded1024.Sign(privateKey, message);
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
        public void UovSigningMatchesPqovReferenceVector()
        {
            // The seed and the final 16 bytes of the reference signature reproduce this vector.
            byte[] seed = Convert.FromHexString("7c9935a0b07694aa0c6d10e4db6b1add2fd81a25ccb148032dcd739936737f2d");
            byte[] message = Convert.FromHexString(PostQuantumOfficialKat.KatDigest);
            byte[] expected = Convert.FromHexString(PostQuantumOfficialKat.KatSignature);
            var (publicKey, privateKey) = UovIsPkc.GenerateKeyPair(seed);
            Assert.AreSequenceEqual(Convert.FromBase64String(PostQuantumOfficialKat.KatPublicKey), publicKey);
            Assert.AreSequenceEqual(expected, UovIsPkc.Sign(privateKey, message, expected.AsSpan(^16)));

            var first = UovIsPkc.Sign(privateKey, message);
            var second = UovIsPkc.Sign(privateKey, message);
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
        public void UovSigningRejectsInvalidKeyAndSaltLengths()
        {
            Assert.ThrowsExactly<ArgumentException>(() => UovIsPkc.GenerateKeyPair(new byte[31]));
            foreach (int length in new[] { 0, 32, 348703, 348705 })
            {
                var key = new byte[length];
                Assert.ThrowsExactly<ArgumentException>(() => UovIsPkc.GetPublicKey(key));
                Assert.ThrowsExactly<ArgumentException>(() => UovIsPkc.Sign(key, []));
            }
            Assert.ThrowsExactly<ArgumentException>(() => UovIsPkc.Sign(new byte[348704], [], new byte[15]));
        }
    }
}
