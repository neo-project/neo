// Copyright (C) 2015-2027 The Neo Project.
//
// UT_Crypto.cs file belongs to the neo project and is free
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
using Neo.IO.Caching;
using Neo.SmartContract.Native;
using Neo.Wallets;
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ECCurve = Neo.Cryptography.ECC.ECCurve;
using ECPoint = Neo.Cryptography.ECC.ECPoint;
using HashAlgorithm = Neo.Cryptography.HashAlgorithm;

namespace Neo.UnitTests.Cryptography
{
    [TestClass]
    public class UT_Crypto
    {
        private KeyPair _key = null;

        [TestMethod]
        [DataRow("", "5df6e0e2761359d30a8275058e299fcc0381534545f55cf43e41983f5d4c9456")]
        [DataRow("616263", "4f8b42c22dd3729b519ba6f68d2da7cc5b2d606d05daed5ad5128cc03e6c6358")]
        public void Hash256_KnownVector(string inputHex, string expectedHex)
        {
            byte[] input = Convert.FromHexString(inputHex);
            byte[] expected = Convert.FromHexString(expectedHex);
            Assert.AreSequenceEqual(expected, Crypto.Hash256(input));

            Span<byte> hash = stackalloc byte[UInt256.Length];
            Crypto.Hash256(input, hash);
            Assert.IsTrue(hash.SequenceEqual(expected));
        }

        [TestMethod]
        public void ECDsaCacheEvictionPreservesBorrowedInstance()
        {
            var message = Encoding.UTF8.GetBytes("ecdsa-cache-eviction");
            var secondKey = GenerateCertainKey(32);
            using var first = CreateSigningEcdsa(Secp256r1Key);
            using var second = CreateSigningEcdsa(secondKey);
            var signature = first.SignData(message, HashAlgorithmName.SHA256);
            using var cache = new ECDsaCache(1)
            {
                new ECDsaCacheItem(Secp256r1Key.PublicKey.AsSealed(), first)
            };
            Assert.IsTrue(cache.TryGet(Secp256r1Key.PublicKey, out var borrowed));
            Assert.IsTrue(borrowed.Value.VerifyData(message, signature, HashAlgorithmName.SHA256));

            // Reproduce an eviction between a caller's cache lookup and signature verification.
            cache.Add(new ECDsaCacheItem(secondKey.PublicKey.AsSealed(), second));
            Assert.IsFalse(cache.TryGet(Secp256r1Key.PublicKey, out _));
            Assert.AreEqual(1, cache.Count);
            Assert.IsTrue(borrowed.Value.VerifyData(message, signature, HashAlgorithmName.SHA256));
            Assert.IsTrue(borrowed.Value.VerifyHash(SHA256.HashData(message), signature));
            Assert.IsFalse(borrowed.Value.VerifyData(Encoding.UTF8.GetBytes("different-message"), signature, HashAlgorithmName.SHA256));
        }
        private static readonly byte[] s_secp256r1Priv =
            "aabbccdd11223344556677889900112233445566778899001122334455667788".HexToBytes();
        private static readonly byte[] s_secp256k1Priv =
            "7177f0d04c79fa0b8c91fe90c1cf1d44772d1fba6e5eb9b281a22cd3aafb51fe".HexToBytes();
        private static readonly KeyPair Secp256r1Key = new(s_secp256r1Priv, ECCurve.Secp256r1);
        private static readonly KeyPair Secp256k1Key = new(s_secp256k1Priv, ECCurve.Secp256k1);

        private static byte[] GetFormatValidButInvalidSecp256r1PubKey()
        {
            return (
                "04" +
                "0000000000000000000000000000000000000000000000000000000000000001" +
                "0000000000000000000000000000000000000000000000000000000000000001")
                .HexToBytes();
        }

        public static KeyPair GenerateKey(int privateKeyLength)
        {
            var privateKey = new byte[privateKeyLength];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(privateKey);
            }
            return new KeyPair(privateKey);
        }

        public static KeyPair GenerateCertainKey(int privateKeyLength)
        {
            var privateKey = new byte[privateKeyLength];
            for (var i = 0; i < privateKeyLength; i++)
            {
                privateKey[i] = (byte)((byte)i % byte.MaxValue);
            }
            return new KeyPair(privateKey);
        }

        [TestInitialize]
        public void TestSetup()
        {
            _key = GenerateKey(32);
        }

        [TestMethod]
        public void VerifyMacOSWitnessSignature()
        {
            // A valid tx.Sign output rejected by the native macOS verifier in the witness fee test.
            var message = Convert.FromHexString("4E454F3302B4D0E138461E5EE08B7524314CD61EDBBC2E1E6701BCFFD1E0D97D0F91588F");
            var publicKey = ECPoint.DecodePoint(Convert.FromHexString(
                "0251590b7a515140d2d784c85608668fdfef8c82fd1f5be52421554a0dc3d033ed"), ECCurve.Secp256r1);
            var signature = Convert.FromHexString(
                "31FDA2B284B93B836954613724CA3C6D36BF22A6C57ED1A4D238F7AAE5509335" +
                "574C04AC46997C7461DF3FFE012A3695A892EA262E764932DF77C7E893038CA2");

            Assert.IsTrue(Crypto.VerifySignature(message, signature, publicKey));
            Assert.IsTrue(Crypto.VerifySignatureV0(message, signature, publicKey));

            message[0] ^= 1;
            Assert.IsFalse(Crypto.VerifySignature(message, signature, publicKey));
            Assert.IsFalse(Crypto.VerifySignatureV0(message, signature, publicKey));
        }

        [TestMethod]
        public void TestVerifySignature()
        {
            var message = Encoding.Default.GetBytes("HelloWorld");
            var signature = Crypto.Sign(message, _key);
            Assert.IsTrue(Crypto.VerifySignature(message, signature, _key.PublicKey));

            var wrongKey2 = new byte[36];
            var wrongKey = new byte[33];
            wrongKey[0] = 0x02;
            Assert.IsFalse(Crypto.VerifySignature(message, signature, wrongKey, ECCurve.Secp256r1));

            wrongKey[0] = 0x03;
            for (int i = 1; i < 33; i++) wrongKey[i] = byte.MaxValue;
            Assert.ThrowsExactly<ArgumentException>(() => _ = Crypto.VerifySignature(message, signature, wrongKey, ECCurve.Secp256r1));

            Assert.ThrowsExactly<FormatException>(() => _ = Crypto.VerifySignature(message, signature, wrongKey2, ECCurve.Secp256r1));
        }

        [TestMethod]
        public void TestSecp256k1()
        {
            byte[] privkey = "7177f0d04c79fa0b8c91fe90c1cf1d44772d1fba6e5eb9b281a22cd3aafb51fe".HexToBytes();
            KeyPair key = new(privkey, ECCurve.Secp256k1);
            byte[] message = "2d46a712699bae19a634563d74d04cc2da497b841456da270dccb75ac2f7c4e7".HexToBytes();
            var signature = Crypto.Sign(message, key);

            byte[] pubKey = ("04" + "fd0a8c1ce5ae5570fdd46e7599c16b175bf0ebdfe9c178f1ab848fb16dac74a5" +
                "d301b0534c7bcf1b3760881f0c420d17084907edd771e1c9c8e941bbf6ff9108").HexToBytes();
            Assert.IsTrue(Crypto.VerifySignature(message, signature, pubKey, ECCurve.Secp256k1));

            message = Encoding.Default.GetBytes("world");
            signature = Crypto.Sign(message, key);

            Assert.IsTrue(Crypto.VerifySignature(message, signature, pubKey, ECCurve.Secp256k1));

            message = Encoding.Default.GetBytes("中文");
            signature = ("b8cba1ff42304d74d083e87706058f59cdd4f755b995926d2cd80a734c5a3c37" +
                "e4583bfd4339ac762c1c91eee3782660a6baf62cd29e407eccd3da3e9de55a02").HexToBytes();
            pubKey = "03661b86d54eb3a8e7ea2399e0db36ab65753f95fff661da53ae0121278b881ad0".HexToBytes();

            Assert.IsTrue(Crypto.VerifySignature(message, signature, pubKey, ECCurve.Secp256k1));
        }

        [TestMethod]
        public void TestECRecover()
        {
            // Test case 1
            var message1 = ("5c868fedb8026979ebd26f1ba07c27eedf4ff6d10443505a96ecaf21ba8c4f09" +
                "37b3cd23ffdc3dd429d4cd1905fb8dbcceeff1350020e18b58d2ba70887baa3a" +
                "9b783ad30d3fbf210331cdd7df8d77defa398cdacdfc2e359c7ba4cae46bb744" +
                "01deb417f8b912a1aa966aeeba9c39c7dd22479ae2b30719dca2f2206c5eb4b7").HexToBytes();
            var messageHash1 = "5ae8317d34d1e595e3fa7247db80c0af4320cce1116de187f8f7e2e099c0d8d0".HexToBytes();

            var signature1 = ("45c0b7f8c09a9e1f1cea0c25785594427b6bf8f9f878a8af0b1abbb48e16d092" +
                "0d8becd0c220f67c51217eecfd7184ef0732481c843857e6bc7fc095c4f6b78801").HexToBytes();
            var expectedPubKey1 = "034a071e8a6e10aada2b8cf39fa3b5fb3400b04e99ea8ae64ceea1a977dbeaf5d5".HexToBytes();

            var recoveredKey1 = Crypto.ECRecover(signature1, messageHash1);
            Assert.AreSequenceEqual(expectedPubKey1, recoveredKey1.EncodePoint(true));

            // Test with Bitcoin magic offset
            signature1[64] += 27;
            recoveredKey1 = Crypto.ECRecover(signature1, messageHash1);
            Assert.AreSequenceEqual(expectedPubKey1, recoveredKey1.EncodePoint(true));

            // Test case 2
            var message2 = ("17cd4a74d724d55355b6fb2b0759ca095298e3fd1856b87ca1cb2df540905802" +
                "2736d21be071d820b16dfc441be97fbcea5df787edc886e759475469e2128b22" +
                "f26b82ca993be6695ab190e673285d561d3b6d42fcc1edd6d12db12dcda0823e" +
                "9d6079e7bc5ff54cd452dad308d52a15ce9c7edd6ef3dad6a27becd8e001e80f").HexToBytes();
            var messageHash2 = "586052916fb6f746e1d417766cceffbe1baf95579bab67ad49addaaa6e798862".HexToBytes();

            var signature2 = ("4e0ea79d4a476276e4b067facdec7460d2c98c8a65326a6e5c998fd7c6506114" +
                "0e45aea5034af973410e65cf97651b3f2b976e3fc79c6a93065ed7cb69a2ab5a01").HexToBytes();
            var expectedPubKey2 = "02dbf1f4092deb3cfd4246b2011f7b24840bc5dbedae02f28471ce5b3bfbf06e71".HexToBytes();

            var recoveredKey2 = Crypto.ECRecover(signature2, messageHash2);
            Assert.AreSequenceEqual(expectedPubKey2, recoveredKey2.EncodePoint(true));

            // Test case 3 - recovery param 0
            var message3 = ("db0d31717b04802adbbae1997487da8773440923c09b869e12a57c36dda34af1" +
                "1b8897f266cd81c02a762c6b74ea6aaf45aaa3c52867eb8f270f5092a36b498f" +
                "88b65b2ebda24afe675da6f25379d1e194d093e7a2f66e450568dbdffebff97c" +
                "4597a00c96a5be9ba26deefcca8761c1354429622c8db269d6a0ec0cc7a8585c").HexToBytes();
            var messageHash3 = "c36d0ecf4bfd178835c97aae7585f6a87de7dfa23cc927944f99a8d60feff68b".HexToBytes();

            var signature3 = ("f25b86e1d8a11d72475b3ed273b0781c7d7f6f9e1dae0dd5d3ee9b84f3fab891" +
                "63d9c4e1391de077244583e9a6e3d8e8e1f236a3bf5963735353b93b1a3ba93500").HexToBytes();
            var expectedPubKey3 = "03414549fd05bfb7803ae507ff86b99becd36f8d66037a7f5ba612792841d42eb9".HexToBytes();

            var recoveredKey3 = Crypto.ECRecover(signature3, messageHash3);
            Assert.AreSequenceEqual(expectedPubKey3, recoveredKey3.EncodePoint(true));

            // Test invalid cases
            var invalidSignature = new byte[65];
            Assert.ThrowsExactly<ArgumentException>(() => _ = Crypto.ECRecover(invalidSignature, messageHash1));

            // Test with invalid recovery value
            var invalidRecoverySignature = signature1.ToArray();
            invalidRecoverySignature[64]++; // The original is 1 or 27 (with bitcoin offset), this makes it 2.
            Assert.ThrowsExactly<ArgumentException>(() => _ = Crypto.ECRecover(invalidRecoverySignature, messageHash1));

            // Test with invalid "compressed" recovery value
            invalidRecoverySignature[64] = 32; // The original is 1, this one is 31 + 1.
            Assert.ThrowsExactly<ArgumentException>(() => _ = Crypto.ECRecover(invalidRecoverySignature, messageHash1));

            // Test with wrong message hash
            var recoveredWrongHash = Crypto.ECRecover(signature1, messageHash2);
            Assert.AreNotSequenceEqual(expectedPubKey1, recoveredWrongHash.EncodePoint(true), SequenceOrder.InAnyOrder);

            // Zero S can't be valid.
            var invalidSSignature = signature1.ToArray();
            Array.Copy(invalidSignature, 0, invalidSSignature, 32, 32); // Zero out S.
            Assert.ThrowsExactly<ArgumentException>(() => _ = Crypto.ECRecover(invalidSSignature, messageHash1));
            // But compatibility code still allows for that.
            _ = Crypto.ECRecoverV0(invalidSSignature, messageHash1);
        }

        [TestMethod]
        public void TestERC2098()
        {
            // Test from https://eips.ethereum.org/EIPS/eip-2098

            // Private Key: 0x1234567890123456789012345678901234567890123456789012345678901234
            // Message: "Hello World"
            // Signature:
            // r:  0x68a020a209d3d56c46f38cc50a33f704f4a9a10a59377f8dd762ac66910e9b90
            // s:  0x7e865ad05c4035ab5792787d4a0297a43617ae897930a6fe4d822b8faea52064
            // v:  27

            var privateKey = "1234567890123456789012345678901234567890123456789012345678901234".HexToBytes();
            var expectedPubKey1 = (ECCurve.Secp256k1.G * privateKey);

            Console.WriteLine($"Expected PubKey: {expectedPubKey1.ToArray().ToHexString()}");
            var message1 = Encoding.UTF8.GetBytes("Hello World");
            var messageHash1 = new byte[] { 0x19 }
                .Concat(Encoding.UTF8.GetBytes($"Ethereum Signed Message:\n{message1.Length}"))
                .Concat(message1)
                .ToArray()
                .Keccak256();
            Console.WriteLine($"Message Hash: {Convert.ToHexString(messageHash1)}");

            // Signature values from EIP-2098 test case
            var r = "68a020a209d3d56c46f38cc50a33f704f4a9a10a59377f8dd762ac66910e9b90".HexToBytes();
            var s = "7e865ad05c4035ab5792787d4a0297a43617ae897930a6fe4d822b8faea52064".HexToBytes();
            var signature1 = new byte[65];
            Array.Copy(r, 0, signature1, 0, 32);
            Array.Copy(s, 0, signature1, 32, 32);
            signature1[64] = 27;

            Console.WriteLine($"r: {Convert.ToHexString(signature1.Take(32).ToArray())}");
            Console.WriteLine($"s: {Convert.ToHexString(signature1.Skip(32).Take(32).ToArray())}");
            Console.WriteLine($"yParity: {(signature1[32] & 0x80) != 0}");

            var recoveredKey1 = Crypto.ECRecover(signature1, messageHash1);
            Assert.AreSequenceEqual(expectedPubKey1.EncodePoint(true), recoveredKey1.EncodePoint(true));

            var sig = "68a020a209d3d56c46f38cc50a33f704f4a9a10a59377f8dd762ac66910e9b90".HexToBytes()
                .Concat("7e865ad05c4035ab5792787d4a0297a43617ae897930a6fe4d822b8faea52064".HexToBytes())
                .Concat(new byte[] { 0x1B })
                .ToArray();

            var pubKey = Crypto.ECRecover(sig, messageHash1);

            Console.WriteLine($"Recovered PubKey: {pubKey.EncodePoint(true).ToHexString()}");
            Console.WriteLine($"Recovered PubKey: {recoveredKey1.EncodePoint(true).ToHexString()}");
            Assert.AreSequenceEqual(expectedPubKey1.EncodePoint(true), pubKey.EncodePoint(true));

            // Private Key: 0x1234567890123456789012345678901234567890123456789012345678901234
            // Message: "It's a small(er) world"
            // Signature:
            // r:  0x9328da16089fcba9bececa81663203989f2df5fe1faa6291a45381c81bd17f76
            // s:  0x139c6d6b623b42da56557e5e734a43dc83345ddfadec52cbe24d0cc64f550793
            // v:  28

            var message2Body = Encoding.UTF8.GetBytes("It's a small(er) world");
            var message2 = new byte[] { 0x19 }
                .Concat(Encoding.UTF8.GetBytes($"Ethereum Signed Message:\n{message2Body.Length}"))
                .Concat(message2Body)
                .ToArray();
            var messageHash2 = message2.Keccak256();
            Console.WriteLine($"\nMessage Hash 2: {Convert.ToHexString(messageHash2)}");

            // Second test case from EIP-2098
            var r2 = "9328da16089fcba9bececa81663203989f2df5fe1faa6291a45381c81bd17f76".HexToBytes();
            var s2 = "939c6d6b623b42da56557e5e734a43dc83345ddfadec52cbe24d0cc64f550793".HexToBytes();
            var signature2 = new byte[64];

            Array.Copy(r2, 0, signature2, 0, 32);
            Array.Copy(s2, 0, signature2, 32, 32);

            Console.WriteLine($"r: {Convert.ToHexString(signature2.Take(32).ToArray())}");
            Console.WriteLine($"s: {Convert.ToHexString(signature2.Skip(32).Take(32).ToArray())}");
            Console.WriteLine($"yParity: {(signature2[31] & 0x80) != 0}");

            var recoveredKey2 = Crypto.ECRecover(signature2, messageHash2);
            Assert.AreSequenceEqual(expectedPubKey1.ToArray(), recoveredKey2.EncodePoint(true));

            // Normal signature without recovery param
            var verifySig = "9328da16089fcba9bececa81663203989f2df5fe1faa6291a45381c81bd17f76".HexToBytes()
                .Concat("139c6d6b623b42da56557e5e734a43dc83345ddfadec52cbe24d0cc64f550793".HexToBytes())
                .ToArray();

            Assert.IsTrue(Crypto.VerifySignature(message2, verifySig, recoveredKey2, Neo.Cryptography.HashAlgorithm.Keccak256));
        }

        [TestMethod]
        public void TestGetMessageHash()
        {
            var sha256Input = Encoding.UTF8.GetBytes("neo-crypto-signverify-sha256");
            Assert.AreSequenceEqual(sha256Input.Sha256(), Crypto.GetMessageHash(sha256Input, HashAlgorithm.SHA256));

            ReadOnlySpan<byte> spanInput = "neo-crypto-span"u8;
            Assert.AreSequenceEqual(spanInput.ToArray().Sha256(), Crypto.GetMessageHash(spanInput, HashAlgorithm.SHA256));

            ReadOnlySpan<byte> sha512Input = "test"u8;
            using var sha512 = SHA512.Create();
            Assert.AreSequenceEqual(sha512.ComputeHash(sha512Input.ToArray()), Crypto.GetMessageHash(sha512Input, HashAlgorithm.SHA512));

            var keccakInput = Encoding.UTF8.GetBytes("abc");
            Assert.AreSequenceEqual(keccakInput.Keccak256(), Crypto.GetMessageHash(keccakInput, HashAlgorithm.Keccak256));
        }

        [TestMethod]
        public void TestGetMessageHashUnsupported()
        {
            Assert.ThrowsExactly<NotSupportedException>(() =>
                Crypto.GetMessageHash(ReadOnlySpan<byte>.Empty, (HashAlgorithm)0xFF));
            Assert.ThrowsExactly<NotSupportedException>(() =>
                Crypto.GetMessageHash(Array.Empty<byte>(), (HashAlgorithm)0xFE));
        }

        [TestMethod]
        public void TestSignWithKeccak256()
        {
            var r1Message = Encoding.UTF8.GetBytes("round-trip-keccak-r1");
            var r1Signature = Crypto.Sign(r1Message, Secp256r1Key, HashAlgorithm.Keccak256);
            Assert.AreEqual(64, r1Signature.Length);
            Assert.IsTrue(Crypto.VerifySignature(r1Message, r1Signature, Secp256r1Key.PublicKey, HashAlgorithm.Keccak256));

            var publicKey = Secp256r1Key.PublicKey.EncodePoint(true);
            Assert.IsTrue(CryptoLib.VerifyWithECDsaV2(r1Message, publicKey, r1Signature, NamedCurveHash.secp256r1Keccak256));
            r1Message[0] ^= 1;
            Assert.IsFalse(CryptoLib.VerifyWithECDsaV2(r1Message, publicKey, r1Signature, NamedCurveHash.secp256r1Keccak256));

            var k1Message = Encoding.UTF8.GetBytes("round-trip-keccak-k1");
            var k1Signature = Crypto.Sign(k1Message, Secp256k1Key, HashAlgorithm.Keccak256);
            Assert.AreEqual(64, k1Signature.Length);
            Assert.IsTrue(Crypto.VerifySignature(k1Message, k1Signature, Secp256k1Key.PublicKey, HashAlgorithm.Keccak256));
        }

        [TestMethod]
        public void TestSignSecp256k1CrossPlatformPath()
        {
            var sha256Message = Encoding.UTF8.GetBytes("k1-sha256-sign-path");
            var sha256Signature = Crypto.Sign(sha256Message, Secp256k1Key, HashAlgorithm.SHA256);
            Assert.AreEqual(64, sha256Signature.Length);
            Assert.IsTrue(Crypto.VerifySignature(sha256Message, sha256Signature, Secp256k1Key.PublicKey, HashAlgorithm.SHA256));

            var keccakMessage = Encoding.UTF8.GetBytes("k1-keccak-sign-path");
            var keccakSignature = Crypto.Sign(keccakMessage, Secp256k1Key, HashAlgorithm.Keccak256);
            Assert.AreEqual(64, keccakSignature.Length);
            Assert.IsTrue(Crypto.VerifySignature(keccakMessage, keccakSignature, Secp256k1Key.PublicKey, HashAlgorithm.Keccak256));
        }

        [TestMethod]
        public void TestSignUnsupportedHashAlgorithm()
        {
            Assert.ThrowsExactly<NotSupportedException>(() =>
                Crypto.Sign(Array.Empty<byte>(), Secp256r1Key, HashAlgorithm.SHA512));
        }

        [TestMethod]
        public void TestVerifySignatureAdditionalCases()
        {
            var message = Encoding.UTF8.GetBytes("message-a");
            var signature = Crypto.Sign(message, Secp256r1Key, HashAlgorithm.SHA256);

            Assert.ThrowsExactly<NotSupportedException>(() =>
                Crypto.VerifySignature(message, new byte[64], Secp256k1Key.PublicKey, (HashAlgorithm)0xFD));
            Assert.ThrowsExactly<NotSupportedException>(() =>
                Crypto.VerifySignature(message, new byte[64], Secp256r1Key.PublicKey, HashAlgorithm.SHA512));

            signature[0] ^= 0x01;
            Assert.IsFalse(Crypto.VerifySignature(message, signature, Secp256r1Key.PublicKey, HashAlgorithm.SHA256));

            var validSignature = Crypto.Sign(message, Secp256r1Key, HashAlgorithm.SHA256);
            Assert.IsFalse(Crypto.VerifySignature(Encoding.UTF8.GetBytes("message-b"), validSignature, Secp256r1Key.PublicKey, HashAlgorithm.SHA256));
        }

        [TestMethod]
        public void TestVerifySignatureAdditionalVectors()
        {
            var message = Encoding.UTF8.GetBytes("span-overload");
            var signature = Crypto.Sign(message, Secp256r1Key);
            var pubBytes = Secp256r1Key.PublicKey.EncodePoint(true);
            Assert.IsTrue(Crypto.VerifySignature(message, signature, pubBytes, ECCurve.Secp256r1, HashAlgorithm.SHA256));
            Assert.IsTrue(Crypto.VerifySignature(message, signature, Secp256r1Key.PublicKey, HashAlgorithm.SHA256));

            var fixedMessage = Encoding.Default.GetBytes("中文");
            var fixedSignature = ("b8cba1ff42304d74d083e87706058f59cdd4f755b995926d2cd80a734c5a3c37" +
                "e4583bfd4339ac762c1c91eee3782660a6baf62cd29e407eccd3da3e9de55a02").HexToBytes();
            var compressedPub = "03661b86d54eb3a8e7ea2399e0db36ab65753f95fff661da53ae0121278b881ad0".HexToBytes();
            var point = ECPoint.DecodePoint(compressedPub, ECCurve.Secp256k1);
            Assert.IsTrue(Crypto.VerifySignature(fixedMessage, fixedSignature, point.EncodePoint(false), ECCurve.Secp256k1, HashAlgorithm.SHA256));
        }

        [TestMethod]
        public void TestCreateECDsa()
        {
            var ecdsaR1First = Crypto.CreateECDsa(Secp256r1Key.PublicKey);
            var ecdsaR1Second = Crypto.CreateECDsa(Secp256r1Key.PublicKey);
            Assert.AreSame(ecdsaR1First, ecdsaR1Second);

            var infinity = new ECPoint();
            Assert.IsTrue(infinity.IsInfinity);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Crypto.CreateECDsa(infinity));
        }

        [TestMethod]
        public void TestVerifySignatureInvalidButFormatValidPubkey()
        {
            var message = Encoding.UTF8.GetBytes("neo-crypto-signverify-sha256");
            var signature = Crypto.Sign(message, Secp256r1Key, HashAlgorithm.SHA256);
            var invalidPubKey = GetFormatValidButInvalidSecp256r1PubKey();

            Assert.ThrowsExactly<FormatException>(() =>
                Crypto.VerifySignature(message, signature, invalidPubKey, ECCurve.Secp256r1, HashAlgorithm.SHA256));
        }

        [TestMethod]
        public void TestVerifyWithECDsaInvalidButFormatValidPubkey()
        {
            var message = Encoding.UTF8.GetBytes("neo-crypto-signverify-sha256");
            var signature = Crypto.Sign(message, Secp256r1Key, HashAlgorithm.SHA256);
            var invalidPubKey = GetFormatValidButInvalidSecp256r1PubKey();

            Assert.ThrowsExactly<FormatException>(() =>
                CryptoLib.VerifyWithECDsaV2(message, invalidPubKey, signature, NamedCurveHash.secp256r1SHA256));
        }

        private static System.Security.Cryptography.ECDsa CreateSigningEcdsa(KeyPair key)
        {
            var curve = Crypto.ResolveECCurve(key.PublicKey.Curve);
            var pubkey = key.PublicKey.EncodePoint(false);
            return System.Security.Cryptography.ECDsa.Create(new System.Security.Cryptography.ECParameters
            {
                Curve = curve,
                D = key.PrivateKey,
                Q = new System.Security.Cryptography.ECPoint
                {
                    X = pubkey[1..33],
                    Y = pubkey[33..]
                }
            });
        }

        [TestMethod]
        public void TestSign_Secp256r1_SHA256()
        {
            var message = Encoding.UTF8.GetBytes("internal-paths-r1-sha256");
            var differentMessage = Encoding.UTF8.GetBytes("internal-paths-r1-sha256-different");

            var bcSignature = Crypto.SignWithBouncyCastle(message, Secp256r1Key.PrivateKey, ECCurve.Secp256r1, HashAlgorithm.SHA256);

            using var ecdsa = CreateSigningEcdsa(Secp256r1Key);
            var nativeSignature = Crypto.SignWithECDsa(ecdsa, message, HashAlgorithm.SHA256);

            Assert.HasCount(64, bcSignature);
            Assert.HasCount(64, nativeSignature);

            Assert.IsTrue(Crypto.VerifySignature(message, bcSignature, Secp256r1Key.PublicKey, HashAlgorithm.SHA256));
            Assert.IsTrue(Crypto.VerifySignature(message, nativeSignature, Secp256r1Key.PublicKey, HashAlgorithm.SHA256));

            Assert.IsFalse(Crypto.VerifySignature(differentMessage, bcSignature, Secp256r1Key.PublicKey, HashAlgorithm.SHA256));
            Assert.IsFalse(Crypto.VerifySignature(differentMessage, nativeSignature, Secp256r1Key.PublicKey, HashAlgorithm.SHA256));

            Assert.IsFalse(Crypto.VerifySignature(message, bcSignature, Secp256r1Key.PublicKey, HashAlgorithm.Keccak256));
            Assert.IsFalse(Crypto.VerifySignature(message, nativeSignature, Secp256r1Key.PublicKey, HashAlgorithm.Keccak256));
        }

        [TestMethod]
        public void TestSign_Secp256r1_Keccak256()
        {
            var message = Encoding.UTF8.GetBytes("internal-paths-r1-keccak256");
            var differentMessage = Encoding.UTF8.GetBytes("internal-paths-r1-keccak256-different");

            var bcSignature = Crypto.SignWithBouncyCastle(message, Secp256r1Key.PrivateKey, ECCurve.Secp256r1, HashAlgorithm.Keccak256);

            using var ecdsa = CreateSigningEcdsa(Secp256r1Key);
            var nativeSignature = Crypto.SignWithECDsa(ecdsa, message, HashAlgorithm.Keccak256);

            Assert.HasCount(64, bcSignature);
            Assert.HasCount(64, nativeSignature);

            Assert.IsTrue(Crypto.VerifySignature(message, bcSignature, Secp256r1Key.PublicKey, HashAlgorithm.Keccak256));
            Assert.IsTrue(Crypto.VerifySignature(message, nativeSignature, Secp256r1Key.PublicKey, HashAlgorithm.Keccak256));

            Assert.IsFalse(Crypto.VerifySignature(differentMessage, bcSignature, Secp256r1Key.PublicKey, HashAlgorithm.Keccak256));
            Assert.IsFalse(Crypto.VerifySignature(differentMessage, nativeSignature, Secp256r1Key.PublicKey, HashAlgorithm.Keccak256));

            Assert.IsFalse(Crypto.VerifySignature(message, bcSignature, Secp256r1Key.PublicKey, HashAlgorithm.SHA256));
            Assert.IsFalse(Crypto.VerifySignature(message, nativeSignature, Secp256r1Key.PublicKey, HashAlgorithm.SHA256));
        }

        [TestMethod]
        public void TestSignWithECDsa_UnsupportedHashAlgorithm()
        {
            var message = Encoding.UTF8.GetBytes("internal-paths-r1-unsupported");
            using var ecdsa = CreateSigningEcdsa(Secp256r1Key);

            Assert.ThrowsExactly<NotSupportedException>(() => Crypto.SignWithECDsa(ecdsa, message, HashAlgorithm.SHA512));
        }

        [TestMethod]
        public void TestIsNativeSecp256k1Supported_FallbackDetection()
        {
            Assert.IsFalse(Crypto.IsNativeSecp256k1Supported(true, _ => throw new InvalidOperationException()));
            Assert.IsFalse(Crypto.IsNativeSecp256k1Supported(false, _ => throw new PlatformNotSupportedException()));
            Assert.IsFalse(Crypto.IsNativeSecp256k1Supported(false, _ => throw new CryptographicException()));
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                Crypto.IsNativeSecp256k1Supported(false, _ => throw new InvalidOperationException()));

            Assert.IsTrue(Crypto.IsNativeSecp256k1Supported(false, parameters =>
            {
                Assert.AreEqual(Crypto.ResolveECCurve(ECCurve.Secp256k1).Oid.Value, parameters.Curve.Oid.Value);
                Assert.IsNull(parameters.D);
                byte[] publicPoint = [4, .. parameters.Q.X, .. parameters.Q.Y];
                Assert.AreSequenceEqual(ECCurve.Secp256k1.G.EncodePoint(false), publicPoint);
                return ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            }));
        }

        [TestMethod]
        public void TestSecp256k1_BouncyCastleParity()
        {
            var publicKey = Secp256k1Key.PublicKey.EncodePoint(true);
            foreach (var hashAlg in new[] { HashAlgorithm.SHA256, HashAlgorithm.Keccak256 })
            {
                var otherAlg = hashAlg == HashAlgorithm.SHA256 ? HashAlgorithm.Keccak256 : HashAlgorithm.SHA256;
                var curve = hashAlg == HashAlgorithm.SHA256 ? NamedCurveHash.secp256k1SHA256 : NamedCurveHash.secp256k1Keccak256;
                var message = Encoding.UTF8.GetBytes($"secp256k1-parity-{hashAlg}");
                var tamperedMessage = Encoding.UTF8.GetBytes($"secp256k1-parity-{hashAlg}-tampered");

                var bcSig = Crypto.SignWithBouncyCastle(message, Secp256k1Key.PrivateKey, ECCurve.Secp256k1, hashAlg);
                var platformSig = Crypto.Sign(message, Secp256k1Key, hashAlg);

                if (hashAlg == HashAlgorithm.SHA256)
                    Assert.IsTrue(CryptoLib.VerifyWithECDsaV0(message, publicKey, bcSig, curve));
                Assert.IsTrue(CryptoLib.VerifyWithECDsaV1(message, publicKey, bcSig, curve));
                Assert.IsTrue(CryptoLib.VerifyWithECDsaV2(message, publicKey, bcSig, curve));
                Assert.IsTrue(Crypto.VerifySignatureInternal(message, platformSig, Secp256k1Key.PublicKey, hashAlg));
                Assert.IsFalse(Crypto.VerifySignatureInternal(tamperedMessage, platformSig, Secp256k1Key.PublicKey, hashAlg));
                Assert.IsFalse(Crypto.VerifySignatureInternal(message, bcSig, Secp256k1Key.PublicKey, otherAlg));

                var tamperedSig = bcSig.ToArray();
                tamperedSig[0] ^= 0x01;
                Assert.IsFalse(Crypto.VerifySignatureInternal(message, tamperedSig, Secp256k1Key.PublicKey, hashAlg));
            }
        }

        [TestMethod]
        public void TestBouncyCastlePaths_RejectUnsupportedHashAndInfinity()
        {
            var message = Encoding.UTF8.GetBytes("secp256k1-bc-errors");
            var sig = new byte[64];

            Assert.ThrowsExactly<NotSupportedException>(() =>
                Crypto.VerifySignatureInternal(message, sig, Secp256k1Key.PublicKey, HashAlgorithm.SHA512));
            Assert.ThrowsExactly<NotSupportedException>(() =>
                Crypto.SignWithBouncyCastle(message, Secp256k1Key.PrivateKey, ECCurve.Secp256k1, HashAlgorithm.SHA512));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                Crypto.VerifySignatureInternal(message, sig, ECCurve.Secp256k1.Infinity, HashAlgorithm.SHA256));
        }
    }
}
