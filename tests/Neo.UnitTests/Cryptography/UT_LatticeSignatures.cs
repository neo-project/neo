// Copyright (C) 2015-2026 The Neo Project.
//
// UT_LatticeSignatures.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.PostQuantum;
using Neo.SmartContract.Native;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Pqc.Crypto.Falcon;
using Org.BouncyCastle.Security;
using System;
using System.Numerics;

namespace Neo.UnitTests.Cryptography
{
    // Self-contained managed signing round trips (no JSON fixture); these run in the regular CI jobs.
    [TestClass]
    public class UT_LatticeSignatures
    {
        [TestMethod]
        [DataRow(18, 7)] // BC 2.7.0 puts the final terminator in the high bit.
        [DataRow(20, 0)] // The terminator ends exactly on the byte boundary.
        public void FalconPreservesFinalCoefficient(int firstByte, int unusedBits)
        {
            var message = new byte[32];
            message[0] = (byte)firstByte;
            var random = SecureRandom.GetInstance("SHA256PRNG", false);
            random.SetSeed("Neo Falcon-1024 interoperability"u8.ToArray());
            var generator = new FalconKeyPairGenerator();
            generator.Init(new FalconKeyGenerationParameters(random, FalconParameters.falcon_1024));
            var pair = generator.GenerateKeyPair();
            var signer = new FalconSigner();
            signer.Init(true, new ParametersWithRandom(pair.Private, random));
            var raw = signer.GenerateSignature(message);
            signer.Init(false, pair.Public);
            Assert.IsTrue(signer.VerifySignature(message, raw));

            // The last coefficient ends in a one bit, even with seven unused low bits.
            Assert.AreEqual(unusedBits, BitOperations.TrailingZeroCount((uint)raw[^1]));
            var padded = new byte[1280];
            Assert.IsLessThanOrEqualTo(padded.Length, raw.Length);
            raw.CopyTo(padded, 0);
            byte[] publicKey = [0x0a, .. ((FalconPublicKeyParameters)pair.Public).GetEncoded()];
            Assert.IsTrue(LatticeSignatures.VerifyFalconPadded1024(message, publicKey, padded));

            // CryptoLib can receive a key at a nonzero offset in a larger VM buffer.
            byte[] buffer = [0xff, .. publicKey, 0xff];
            var key = buffer.AsMemory(1, publicKey.Length);
            Assert.IsTrue(CryptoLib.VerifyWithFalconPadded1024(message, key, padded));
            Assert.IsFalse(LatticeSignatures.VerifyFalconPadded1024(null, publicKey, padded));
            Assert.IsFalse(CryptoLib.VerifyWithFalconPadded1024(null, key, padded));
            padded[raw.Length - 1] = 0;
            Assert.IsFalse(LatticeSignatures.VerifyFalconPadded1024(message, publicKey, padded));
            Assert.IsFalse(CryptoLib.VerifyWithFalconPadded1024(message, key, padded));
        }

        [TestMethod]
        public void FalconAcceptsMessagesUpToTheCap()
        {
            var random = SecureRandom.GetInstance("SHA256PRNG", false);
            random.SetSeed("Neo Falcon-1024 message lengths"u8.ToArray());
            var generator = new FalconKeyPairGenerator();
            generator.Init(new FalconKeyGenerationParameters(random, FalconParameters.falcon_1024));
            var pair = generator.GenerateKeyPair();
            byte[] publicKey = [0x0a, .. ((FalconPublicKeyParameters)pair.Public).GetEncoded()];

            // CryptoLib caps the message; the library itself accepts any length.
            foreach (var length in new[] { 0, 36, CryptoLib.MaxPostQuantumMessageBytes, CryptoLib.MaxPostQuantumMessageBytes + 1 })
            {
                var message = new byte[length];
                for (var i = 0; i < message.Length; i++)
                    message[i] = (byte)i;

                var signer = new FalconSigner();
                signer.Init(true, new ParametersWithRandom(pair.Private, random));
                var padded = new byte[1280];
                var raw = signer.GenerateSignature(message);
                Assert.IsTrue(raw.Length <= padded.Length, $"signature length {raw.Length}");
                raw.CopyTo(padded, 0);

                Assert.IsTrue(LatticeSignatures.VerifyFalconPadded1024(message, publicKey, padded), $"library, {length} bytes");
                ReadOnlyMemory<byte> input = length == 0 ? ReadOnlyMemory<byte>.Empty : message;
                Assert.AreEqual(length <= CryptoLib.MaxPostQuantumMessageBytes,
                    CryptoLib.VerifyWithFalconPadded1024(input, publicKey, padded), $"CryptoLib, {length} bytes");
            }
        }

        [TestMethod]
        public void FalconRejectsMalformedEncodings()
        {
            var message = new byte[32];
            var random = SecureRandom.GetInstance("SHA256PRNG", false);
            random.SetSeed("Neo Falcon-1024 encodings"u8.ToArray());
            var generator = new FalconKeyPairGenerator();
            generator.Init(new FalconKeyGenerationParameters(random, FalconParameters.falcon_1024));
            var pair = generator.GenerateKeyPair();
            byte[] publicKey = [0x0a, .. ((FalconPublicKeyParameters)pair.Public).GetEncoded()];

            var signer = new FalconSigner();
            signer.Init(true, new ParametersWithRandom(pair.Private, random));
            var padded = new byte[1280];
            signer.GenerateSignature(message).CopyTo(padded, 0);

            // Key and signature lengths and the fixed header bytes are checked before decoding.
            Assert.IsFalse(LatticeSignatures.VerifyFalconPadded1024(message, publicKey[..^1], padded));
            Assert.IsFalse(LatticeSignatures.VerifyFalconPadded1024(message, publicKey, padded[..^1]));
            var badKey = (byte[])publicKey.Clone();
            badKey[0] = 0x09;
            Assert.IsFalse(LatticeSignatures.VerifyFalconPadded1024(message, badKey, padded));
            var badSignature = (byte[])padded.Clone();
            badSignature[0] = 0x39;
            Assert.IsFalse(LatticeSignatures.VerifyFalconPadded1024(message, publicKey, badSignature));

            // Trailing zero bytes are stripped, so a signature that is mostly padding is too
            // short to hold 1,024 coefficients of at least nine bits each.
            var truncated = new byte[1280];
            truncated[0] = 0x3a;
            Assert.IsFalse(LatticeSignatures.VerifyFalconPadded1024(message, publicKey, truncated));
        }

        [TestMethod]
        public void FalconPublicKeyChecksEveryFourteenBitLane()
        {
            static void SetCoeff(byte[] key, int index, int value)
            {
                int bitOffset = index * 14;
                for (int b = 0; b < 14; b++)
                {
                    int pos = bitOffset + b;
                    int byteIdx = 1 + (pos >> 3);
                    int bitMask = 1 << (7 - (pos & 7));
                    if (((value >> (13 - b)) & 1) != 0)
                        key[byteIdx] |= (byte)bitMask;
                    else
                        key[byteIdx] &= (byte)~bitMask;
                }
            }

            var message = new byte[32];
            var padded = new byte[1280];
            padded[0] = 0x3a;
            padded.AsSpan(41).Fill(0x01);

            var key = new byte[1793];
            key[0] = 0x0a;
            Assert.IsTrue(LatticeSignatures.IsValidPublicKey(key));

            foreach (int coeff in new[] { 0, 1, 2, 3, 4, 511, 512, 1020, 1021, 1022, 1023 })
            {
                SetCoeff(key, coeff, 12288);
                Assert.IsTrue(LatticeSignatures.IsValidPublicKey(key), $"coeff {coeff} = 12288");

                SetCoeff(key, coeff, 12289);
                Assert.IsFalse(LatticeSignatures.IsValidPublicKey(key), $"coeff {coeff} = 12289");
                Assert.IsFalse(LatticeSignatures.VerifyFalconPadded1024(message, key, padded), $"verify coeff {coeff} = 12289");

                SetCoeff(key, coeff, 16383);
                Assert.IsFalse(LatticeSignatures.IsValidPublicKey(key), $"coeff {coeff} = 16383");

                SetCoeff(key, coeff, 0);
            }
        }
    }
}
