// Copyright (C) 2015-2026 The Neo Project.
//
// UT_SqiSignI.cs file belongs to the neo project and is free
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
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Fp2 = Neo.Cryptography.PostQuantum.SqiSignI.Fp2;

namespace Neo.UnitTests.Cryptography
{
    [TestClass]
    [TestCategory("PostQuantum")]
    public class UT_SqiSignI
    {
        private static readonly BigInteger s_prime = (new BigInteger(3) << 324) - 1;

        private sealed record Vector(byte[] Message, byte[] PublicKey, byte[] Signature);
        private sealed record Corpus(Vector[] KnownAnswers, Vector[] ReferenceDigests, Vector[] RustDigests);

        // Only public data from the reference KAT, reference signer and sqisign-rs 0.7.0.
        private static readonly Corpus s_vectors = JsonSerializer.Deserialize<Corpus>(
            File.ReadAllBytes(Path.Combine("SmartContract", "Native", "TestFile", "sqisign-p324-3.json")));

        [TestMethod]
        public void ReferenceMessagesAreValidOutsideTheDigestApi()
        {
            Assert.HasCount(100, s_vectors.KnownAnswers);
            for (var i = 0; i < s_vectors.KnownAnswers.Length; i++)
            {
                var (message, key, signature) = s_vectors.KnownAnswers[i];
                Assert.HasCount(33 * (i + 1), message);
                Assert.IsTrue(SqiSignI.VerifyMessage(message, key, signature), $"KAT {i}");
                Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(message, key, signature), $"KAT {i}");
            }
        }

        [TestMethod]
        public void ReferenceAndRustSignaturesBindTheDigestAndChallenge()
        {
            // Five other digest vectors are already exercised through CryptoLib.
            Assert.HasCount(44, s_vectors.ReferenceDigests);
            Assert.HasCount(16, s_vectors.RustDigests);
            var index = 0;
            foreach (var (message, key, signature) in s_vectors.ReferenceDigests.Concat(s_vectors.RustDigests))
            {
                Assert.HasCount(32, message);
                Assert.IsTrue(SqiSignI.Verify(message, key, signature), $"Vector {index}");
                var changedMessage = message.ToArray();
                changedMessage[0] ^= 1;
                Assert.IsFalse(SqiSignI.Verify(changedMessage, key, signature), $"Digest {index}");
                var changedSignature = signature.ToArray();
                changedSignature[182] ^= 1;
                Assert.IsFalse(SqiSignI.Verify(message, key, changedSignature), $"Challenge {index}");
                index++;
            }
        }

        private static IEnumerable<(BigInteger Real, BigInteger Imaginary)> Elements()
        {
            yield return (0, 0);
            yield return (1, 0);
            yield return (0, 1);
            yield return (s_prime - 1, 0);
            yield return (s_prime - 1, s_prime - 1);
            yield return (1, 2); // Norm 5 is a nonsquare modulo p.
            for (int bit = 55; bit < 324; bit += 55)
                yield return ((BigInteger.One << bit) - 1, (BigInteger.One << bit) + 1);

            var random = new Random(324);
            var bytes = new byte[41];
            BigInteger Next()
            {
                random.NextBytes(bytes);
                return new BigInteger(bytes, isUnsigned: true) % s_prime;
            }
            for (int i = 0; i < 32; i++)
                yield return (Next(), Next());
        }

        private static BigInteger Mod(BigInteger n) => (n % s_prime + s_prime) % s_prime;

        private static void AssertValue(BigInteger real, BigInteger imaginary, Fp2 actual)
        {
            Assert.AreEqual(Mod(real), actual.Re);
            Assert.AreEqual(Mod(imaginary), actual.Im);
        }

        [TestMethod]
        public void MultiplicationMatchesSchoolbookProduct()
        {
            foreach (var (a, b) in Elements())
            {
                var x = new Fp2(a, b);
                AssertValue(a * a - b * b, 2 * a * b, x.Square());
                foreach (var (c, d) in Elements())
                    AssertValue(a * c - b * d, a * d + b * c, x * new Fp2(c, d));
            }
        }

        [TestMethod]
        public void ConjugateAndInverseMatchNormFormula()
        {
            foreach (var (a, b) in Elements())
            {
                var x = new Fp2(a, b);
                AssertValue(a, -b, x.Conjugate());
                if (a.IsZero && b.IsZero) continue;
                var norm = Mod(a * a + b * b);
                var inverse = BigInteger.ModPow(norm, s_prime - 2, s_prime);
                AssertValue(a * inverse, -b * inverse, x.Inverse());
            }
        }

        [TestMethod]
        public void SquareRootsMatchEulerCriterionOnNorm()
        {
            foreach (var (a, b) in Elements())
            {
                var x = new Fp2(a, b);
                var norm = Mod(a * a + b * b);
                var isSquare = norm.IsZero || BigInteger.ModPow(norm, (s_prime - 1) / 2, s_prime).IsOne;
                Assert.AreEqual(isSquare, x.IsSquare());
                Assert.AreEqual(isSquare, x.TrySqrt(out var root));
                if (isSquare)
                    AssertValue(root.Re * root.Re - root.Im * root.Im, 2 * root.Re * root.Im, x);
            }
        }
    }
}
