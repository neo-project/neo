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
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Pqc.Crypto.Falcon;
using Org.BouncyCastle.Security;
using System.Numerics;
using System.Security.Cryptography;

namespace Neo.UnitTests.Cryptography
{
    // Self-contained managed signing round trips (no JSON fixture); these run in the regular CI jobs.
    [TestClass]
    public class UT_LatticeSignatures
    {
        [TestMethod]
        public void MLDsa65RequiresEmptyContext()
        {
            var digest = new byte[32];
            var parameters = MLDsaParameters.ml_dsa_65;
            var key = MLDsaPrivateKeyParameters.FromSeed(parameters, SHA256.HashData("Neo ML-DSA-65 interoperability"u8));
            var publicKey = key.GetPublicKeyEncoded();
            var signer = new MLDsaSigner(parameters, true);
            signer.Init(true, key);
            signer.BlockUpdate(digest);
            Assert.IsTrue(LatticeSignatures.VerifyMLDsa65(digest, publicKey, signer.GenerateSignature()));

            signer.Init(true, new ParametersWithContext(key, "Neo"u8));
            signer.BlockUpdate(digest);
            var signature = signer.GenerateSignature();
            signer.Init(false, new ParametersWithContext(key.GetPublicKey(), "Neo"u8));
            signer.BlockUpdate(digest);
            Assert.IsTrue(signer.VerifySignature(signature));
            Assert.IsFalse(LatticeSignatures.VerifyMLDsa65(digest, publicKey, signature));
        }

        [TestMethod]
        [DataRow(18, 7)] // BC 2.7.0 puts the final terminator in the high bit.
        [DataRow(20, 0)] // The terminator ends exactly on the byte boundary.
        public void FalconPreservesFinalCoefficient(int firstByte, int unusedBits)
        {
            var digest = new byte[32];
            digest[0] = (byte)firstByte;
            var random = SecureRandom.GetInstance("SHA256PRNG", false);
            random.SetSeed("Neo Falcon-1024 interoperability"u8.ToArray());
            var generator = new FalconKeyPairGenerator();
            generator.Init(new FalconKeyGenerationParameters(random, FalconParameters.falcon_1024));
            var pair = generator.GenerateKeyPair();
            var signer = new FalconSigner();
            signer.Init(true, new ParametersWithRandom(pair.Private, random));
            var raw = signer.GenerateSignature(digest);
            signer.Init(false, pair.Public);
            Assert.IsTrue(signer.VerifySignature(digest, raw));

            // The last coefficient ends in a one bit, even with seven unused low bits.
            Assert.AreEqual(unusedBits, BitOperations.TrailingZeroCount((uint)raw[^1]));
            var padded = new byte[1280];
            Assert.IsLessThanOrEqualTo(padded.Length, raw.Length);
            raw.CopyTo(padded, 0);
            byte[] publicKey = [0x0a, .. ((FalconPublicKeyParameters)pair.Public).GetEncoded()];
            Assert.IsTrue(LatticeSignatures.VerifyFalconPadded1024(digest, publicKey, padded));
            padded[raw.Length - 1] = 0;
            Assert.IsFalse(LatticeSignatures.VerifyFalconPadded1024(digest, publicKey, padded));
        }
    }
}
