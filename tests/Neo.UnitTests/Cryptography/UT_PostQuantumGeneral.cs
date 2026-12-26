// Copyright (C) 2015-2026 The Neo Project.
//
// UT_PostQuantumGeneral.cs file belongs to the neo project and is free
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
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Threading.Tasks;
using Fp = Neo.Cryptography.PostQuantum.SqiSignI.Fp;
using Fp2 = Neo.Cryptography.PostQuantum.SqiSignI.Fp2;

namespace Neo.UnitTests.Cryptography
{
    // General post-quantum checks that run in the regular CI jobs (no PostQuantum category).
    // They exercise every CryptoLib verifier and the SQIsign field arithmetic against fixed
    // public vectors embedded in PostQuantumGeneralVectors, so they need no JSON fixture at run
    // time. The exhaustive vector sweeps stay in the PostQuantum category for manual dispatch.
    [TestClass]
    public class UT_PostQuantumGeneral
    {
        private static byte[] Bytes(string base64) => Convert.FromBase64String(base64);

        [TestMethod]
        public void SqiSignDetachedSignature()
        {
            var digest = Bytes(PostQuantumGeneralVectors.SqiSignDigest);
            var key = Bytes(PostQuantumGeneralVectors.SqiSignPublicKey);
            var signature = Bytes(PostQuantumGeneralVectors.SqiSignSignature);
            Assert.HasCount(32, digest);
            Assert.HasCount(83, key);
            Assert.HasCount(200, signature);
            Assert.IsTrue(SqiSignI.Verify(digest, key, signature));
            Assert.IsTrue(CryptoLib.VerifyWithSQIsignI(digest, key, signature));

            // Wrong key and signature lengths are rejected before any arithmetic; a shortened
            // message is a different message and fails the final comparison.
            Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(digest[..^1], key, signature));
            Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(digest, key[..^1], signature));
            Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(digest, key, signature[..^1]));
            Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(null, key, signature));

            // A changed digest changes the challenge; a changed public basis hint fails the order check.
            var changedDigest = digest.ToArray();
            changedDigest[0] ^= 1;
            Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(changedDigest, key, signature));
            var changedKey = key.ToArray();
            changedKey[^1] ^= 1;
            Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(digest, changedKey, signature));
            var changedSignature = signature.ToArray();
            changedSignature[182] ^= 1;
            Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(digest, key, changedSignature));
        }

        [TestMethod]
        public void SqiSignRejectsNonDirectHints()
        {
            // The restricted profile is a consensus rule: hints 0 and 1 are rejected before any
            // arithmetic, at the last public key byte and the last two signature bytes.
            var digest = Bytes(PostQuantumGeneralVectors.SqiSignDigest);
            var key = Bytes(PostQuantumGeneralVectors.SqiSignPublicKey);
            var signature = Bytes(PostQuantumGeneralVectors.SqiSignSignature);
            foreach (var (input, index) in new[] { (key, 82), (signature, 198), (signature, 199) })
            {
                var original = input[index];
                for (byte hint = 0; hint < 2; hint++)
                {
                    input[index] = hint;
                    Assert.IsFalse(SqiSignI.Verify(digest, key, signature), $"hint {hint} at byte {index}");
                }
                input[index] = original;
            }
            Assert.IsTrue(SqiSignI.Verify(digest, key, signature));
        }

        [TestMethod]
        public void SqiSignRejectsMalformedCurvesAndMatrices()
        {
            var digest = Bytes(PostQuantumGeneralVectors.SqiSignDigest);
            var key = Bytes(PostQuantumGeneralVectors.SqiSignPublicKey);
            var signature = Bytes(PostQuantumGeneralVectors.SqiSignSignature);

            // Curve coefficients at or above p are rejected before any arithmetic.
            var wideKey = key.ToArray();
            wideKey.AsSpan(0, 41).Fill(0xff);
            Assert.IsFalse(SqiSignI.Verify(digest, wideKey, signature));
            wideKey = key.ToArray();
            wideKey.AsSpan(41, 41).Fill(0xff);
            Assert.IsFalse(SqiSignI.Verify(digest, wideKey, signature));

            // The encoded matrix is normalized modulo 2^198, so entries at or above that bound
            // are rejected, and so is an entry above 2^197 before the sign has been fixed.
            var wideMatrix = signature.ToArray();
            wideMatrix.AsSpan(82, 25).Fill(0xff);
            Assert.IsFalse(SqiSignI.Verify(digest, key, wideMatrix));

            var unnormalized = signature.ToArray();
            unnormalized.AsSpan(82, 25).Clear();
            unnormalized[82] = 1;
            unnormalized[106] = 0x20; // 2^197 + 1
            Assert.IsFalse(SqiSignI.Verify(digest, key, unnormalized));

            // Only the last entry is nonzero, which keeps the matrix normalized and leaves the
            // first linear combination without a scalar.
            var zeroMatrix = signature.ToArray();
            zeroMatrix.AsSpan(82, 100).Clear();
            zeroMatrix[181] = 1;
            Assert.IsFalse(SqiSignI.Verify(digest, key, zeroMatrix));

            // A zero auxiliary curve coefficient selects the fixed base curve generators.
            var baseCurve = signature.ToArray();
            baseCurve.AsSpan(0, 82).Clear();
            Assert.IsFalse(SqiSignI.Verify(digest, key, baseCurve));
        }

        [TestMethod]
        public void SqiSignRejectsMutatedVectors()
        {
            var digest = Bytes(PostQuantumGeneralVectors.SqiSignDigest);
            var key = Bytes(PostQuantumGeneralVectors.SqiSignPublicKey);
            var signature = Bytes(PostQuantumGeneralVectors.SqiSignSignature);

            // Sampled single-bit mutations of the key and the signature are rejected. The bits
            // this vector accepts are covered by SqiSignAcceptsMalleableBitFlips, so a random
            // sample does not prove that every bit is checked.
            var random = new Random(4929);
            for (var i = 0; i < 128; i++)
            {
                var input = random.Next(2) == 0 ? key : signature;
                var index = random.Next(input.Length);
                var original = input[index];
                input[index] = (byte)(original ^ (1 << random.Next(8)));
                Assert.IsFalse(SqiSignI.Verify(digest, key, signature), $"byte {index} of {input.Length}");
                input[index] = original;
            }
            Assert.IsTrue(SqiSignI.Verify(digest, key, signature));
        }

        [TestMethod]
        public void SqiSignAcceptsMalleableBitFlips()
        {
            var digest = Bytes(PostQuantumGeneralVectors.SqiSignDigest);
            var key = Bytes(PostQuantumGeneralVectors.SqiSignPublicKey);
            var signature = Bytes(PostQuantumGeneralVectors.SqiSignSignature);

            // Bit 196 of matrix entry 0 and bit 197 of entries 1 to 3 do not change the
            // reconstructed commitment, so this signature has 16 encodings that all verify. The
            // reference implementation accepts the same variants. Contracts must not use SQIsign
            // signature bytes as replay or deduplication keys.
            int[] indices = [106, 131, 156, 181];
            byte[] masks = [0x10, 0x20, 0x20, 0x20];
            for (var combination = 0; combination < 1 << indices.Length; combination++)
            {
                var mutated = signature.ToArray();
                for (var i = 0; i < indices.Length; i++)
                    if ((combination & (1 << i)) != 0)
                        mutated[indices[i]] ^= masks[i];

                Assert.IsTrue(SqiSignI.Verify(digest, key, mutated), $"combination {combination}");
                Assert.IsTrue(CryptoLib.VerifyWithSQIsignI(digest, key, mutated), $"combination {combination}");
            }
        }

        [TestMethod]
        public void UovDetachedSignature()
        {
            var digest = Bytes(PostQuantumGeneralVectors.UovDigest);
            var key = Bytes(PostQuantumGeneralVectors.UovPublicKey);
            var signature = Bytes(PostQuantumGeneralVectors.UovSignature);
            Assert.HasCount(32, digest);
            Assert.HasCount(66576, key);
            Assert.HasCount(96, signature);
            Assert.IsTrue(UovIsPkc.Verify(digest, key, signature));
            Assert.IsTrue(UovIsPkc.VerifyManaged(digest, key, signature));
            Assert.IsTrue(UovIsPkc.VerifyPortable(digest, key, signature));
            Assert.IsTrue(CryptoLib.VerifyWithUovIsPkc(digest, key, signature));

            // Wrong key and signature lengths are rejected before the public map is regenerated; a
            // shortened message is a different message and fails the final comparison.
            Assert.IsFalse(CryptoLib.VerifyWithUovIsPkc(digest[..^1], key, signature));
            Assert.IsFalse(CryptoLib.VerifyWithUovIsPkc(digest, key[..^1], signature));
            Assert.IsFalse(CryptoLib.VerifyWithUovIsPkc(digest, key, signature[..^1]));
            Assert.IsFalse(CryptoLib.VerifyWithUovIsPkc(null, key, signature));

            // Cover the digest, the public seed, the stored map and the salt at their boundaries.
            foreach (var (input, index) in new[] { (digest, 0), (digest, 31), (key, 0), (key, 15),
                (key, 16), (key, key.Length - 1), (signature, 0), (signature, 79), (signature, 80),
                (signature, 95) })
            {
                input[index] ^= 1;
                Assert.IsFalse(UovIsPkc.Verify(digest, key, signature), $"byte {index} of {input.Length}");
                Assert.IsFalse(UovIsPkc.VerifyManaged(digest, key, signature), $"managed byte {index}");
                Assert.IsFalse(UovIsPkc.VerifyPortable(digest, key, signature), $"portable byte {index}");
                input[index] ^= 1;
            }
            Assert.IsTrue(CryptoLib.VerifyWithUovIsPkc(digest, key, signature));
        }

        [TestMethod]
        public void UovEqualWeightChangesCancel()
        {
            var digest = Bytes(PostQuantumGeneralVectors.UovDigest);
            var key = Bytes(PostQuantumGeneralVectors.UovPublicKey);
            var signature = Bytes(PostQuantumGeneralVectors.UovSignature);

            // In this vector oil[0] = 10 and oil[1] = oil[5] = 8. The first row of P3
            // starts after the 16-byte seed, so entries 1 and 5 have the same nonzero weight.
            for (var i = 0; i < 32; i++)
                key[16 + 1 * 32 + i] ^= 0xa5;
            Assert.IsFalse(UovIsPkc.Verify(digest, key, signature));

            for (var i = 0; i < 32; i++)
                key[16 + 5 * 32 + i] ^= 0xa5;
            Assert.IsTrue(UovIsPkc.Verify(digest, key, signature));
            Assert.IsTrue(UovIsPkc.VerifyManaged(digest, key, signature));
            Assert.IsTrue(UovIsPkc.VerifyPortable(digest, key, signature));
        }

        [TestMethod]
        public void UovOfficialPqovKatVector()
        {
            // Official pqov NIST round-3 KAT count 0 key pair; the signature is over the 32-byte
            // SHA3-256 digest of the KAT message (see PostQuantumOfficialKat for the provenance).
            var digest = Convert.FromHexString(PostQuantumOfficialKat.KatDigest);
            var key = Convert.FromBase64String(PostQuantumOfficialKat.KatPublicKey);
            var signature = Convert.FromHexString(PostQuantumOfficialKat.KatSignature);
            Assert.IsTrue(UovIsPkc.Verify(digest, key, signature));
            Assert.IsTrue(UovIsPkc.VerifyManaged(digest, key, signature));
            Assert.IsTrue(UovIsPkc.VerifyPortable(digest, key, signature));
            Assert.IsTrue(CryptoLib.VerifyWithUovIsPkc(digest, key, signature));

            var badSignature = signature.ToArray();
            badSignature[0] ^= 1;
            Assert.IsFalse(CryptoLib.VerifyWithUovIsPkc(digest, key, badSignature));
            var badDigest = digest.ToArray();
            badDigest[0] ^= 1;
            Assert.IsFalse(CryptoLib.VerifyWithUovIsPkc(badDigest, key, signature));
        }

        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "EvaluateX86")]
        private static extern Vector256<byte> CallUovEvaluateX86(
            [UnsafeAccessorType("Neo.Cryptography.PostQuantum.UovIsPkc, Neo.Cryptography.PostQuantum")] object target,
            ReadOnlySpan<byte> seed, ReadOnlySpan<byte> p3, ReadOnlySpan<byte> terms);

        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "EvaluateManaged")]
        private static extern void CallUovEvaluateManaged(
            [UnsafeAccessorType("Neo.Cryptography.PostQuantum.UovIsPkc, Neo.Cryptography.PostQuantum")] object target,
            ReadOnlySpan<byte> seed, ReadOnlySpan<byte> p3, ReadOnlySpan<byte> terms, Span<byte> result);

        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "EvaluatePortable")]
        private static extern void CallUovEvaluatePortable(
            [UnsafeAccessorType("Neo.Cryptography.PostQuantum.UovIsPkc, Neo.Cryptography.PostQuantum")] object target,
            ReadOnlySpan<byte> seed, ReadOnlySpan<byte> p3, ReadOnlySpan<byte> terms, Span<byte> result);

        [TestMethod]
        public void UovZeroSkipsMatchPortableAcrossSparseDenseAndBoundarySignatures()
        {
            var digest = Convert.FromHexString(PostQuantumOfficialKat.KatDigest);
            var key = Convert.FromBase64String(PostQuantumOfficialKat.KatPublicKey);
            var validSig = Convert.FromHexString(PostQuantumOfficialKat.KatSignature);
            var products = (byte[])typeof(UovIsPkc)
                .GetField("s_products", BindingFlags.NonPublic | BindingFlags.Static)!
                .GetValue(null)!;

            void AssertRawEvaluatorsMatch(ReadOnlySpan<byte> sig, string label)
            {
                Span<byte> x = stackalloc byte[160];
                for (int i = 0; i < 80; i++)
                {
                    x[2 * i] = (byte)(sig[i] & 0x0f);
                    x[2 * i + 1] = (byte)(sig[i] >> 4);
                }
                Span<byte> terms = stackalloc byte[10800 + 2080 + 31];
                int offset = 0;
                for (int i = 0; i < 96; i++)
                    for (int j = i; j < 96; j++)
                        terms[offset++] = products[(x[i] << 8) | x[j]];
                for (int i = 0; i < 96; i++)
                    for (int j = 96; j < 160; j++)
                        terms[offset++] = products[(x[i] << 8) | x[j]];
                for (int i = 96; i < 160; i++)
                    for (int j = i; j < 160; j++)
                        terms[offset++] = products[(x[i] << 8) | x[j]];

                ReadOnlySpan<byte> seed = key.AsSpan(0, 16);
                ReadOnlySpan<byte> p3 = key.AsSpan(16);
                Span<byte> portable = stackalloc byte[32];
                Span<byte> managed = stackalloc byte[32];
                CallUovEvaluatePortable(null, seed, p3, terms, portable);
                CallUovEvaluateManaged(null, seed, p3, terms, managed);
                Assert.IsTrue(portable.SequenceEqual(managed), $"managed vs portable: {label}");

                if (Aes.IsSupported && Avx2.IsSupported
                    && !(OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture == Architecture.Arm64))
                {
                    Span<byte> x86 = stackalloc byte[32];
                    CallUovEvaluateX86(null, seed, p3, terms).CopyTo(x86);
                    Assert.IsTrue(portable.SequenceEqual(x86), $"x86 vs portable: {label}");
                }

                bool expected = UovIsPkc.VerifyPortable(digest, key, sig);
                Assert.AreEqual(expected, UovIsPkc.Verify(digest, key, sig), $"verify: {label}");
                Assert.AreEqual(expected, UovIsPkc.VerifyManaged(digest, key, sig), $"verify managed: {label}");
            }

            var allZero = new byte[96];
            var allOnes = new byte[96];
            allOnes.AsSpan().Fill(0xff);
            AssertRawEvaluatorsMatch(validSig, "valid-kat");
            AssertRawEvaluatorsMatch(allZero, "all-0x00");
            AssertRawEvaluatorsMatch(allOnes, "all-0xFF");

            foreach (int nibble in new[] { 0, 1, 2, 3, 94, 95, 96, 97, 158, 159 })
            {
                var sparse = new byte[96];
                sparse[nibble >> 1] = (nibble & 1) == 0 ? (byte)0x0a : (byte)0xa0;
                AssertRawEvaluatorsMatch(sparse, $"single-nibble-{nibble}");
            }

            foreach (var (a, b) in new[] { (95, 111), (95, 112), (95, 159), (158, 159), (0, 95) })
            {
                var pair = new byte[96];
                pair[a >> 1] |= (a & 1) == 0 ? (byte)0x07 : (byte)0x70;
                pair[b >> 1] |= (b & 1) == 0 ? (byte)0x0d : (byte)0xd0;
                AssertRawEvaluatorsMatch(pair, $"pair-{a}-{b}");
            }
        }

        [TestMethod]
        public void ParallelVerificationIsolatesThreadStaticDigests()
        {
            var uovDigest = Convert.FromHexString(PostQuantumOfficialKat.KatDigest);
            var uovKey = Convert.FromBase64String(PostQuantumOfficialKat.KatPublicKey);
            var uovSig = Convert.FromHexString(PostQuantumOfficialKat.KatSignature);
            var uovBad = uovSig.ToArray();
            uovBad[0] ^= 1;

            var sqiDigest = Bytes(PostQuantumGeneralVectors.SqiSignDigest);
            var sqiKey = Bytes(PostQuantumGeneralVectors.SqiSignPublicKey);
            var sqiSig = Bytes(PostQuantumGeneralVectors.SqiSignSignature);
            var sqiBad = sqiSig.ToArray();
            sqiBad[182] ^= 1;

            Parallel.For(0, 64, i =>
            {
                bool valid = (i & 1) == 0;
                Assert.AreEqual(valid, UovIsPkc.Verify(uovDigest, uovKey, valid ? uovSig : uovBad));
            });

            Parallel.For(0, 16, i =>
            {
                bool valid = (i & 1) == 0;
                Assert.AreEqual(valid, SqiSignI.Verify(sqiDigest, sqiKey, valid ? sqiSig : sqiBad));
            });
        }

        private static readonly BigInteger s_prime = (new BigInteger(3) << 324) - 1;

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
        public void SqiSignMontgomeryCarryBoundaries()
        {
            // Construct raw Montgomery residues so the carry reaches every 55-bit limb.
            const ulong mask = (1UL << 55) - 1;
            var last = new Fp(mask - 1, mask, mask, mask, mask, (3UL << 49) - 1); // p - 1
            var low = new Fp(1, 0, 0, 0, 0, 0);
            var high = new Fp(0, 0, 0, 0, 0, 1);
            Assert.AreEqual(default(Fp), last + low);
            Assert.AreEqual(high, last + (high + low));
            Assert.AreEqual(last, default(Fp) - low);
            Assert.AreEqual(default(Fp), last - last);

            // Both multiplication operands can have 56-bit limbs before normalization.
            var sum = Fp.UnreducedSum(last, last);
            var difference = Fp.UnreducedDifference(last, default);
            Assert.AreEqual((last + last) * last, sum * difference);
            Assert.AreEqual((last + last) * (last + last), sum * sum);
        }

        [TestMethod]
        public void FpComparisonOrdersEveryLimb()
        {
            // CompareValue walks the limbs from the top, so each pair differs in exactly one limb.
            var one = Fp.FromInteger(1);
            for (var limb = 0; limb < 6; limb++)
            {
                var bigger = Fp.FromInteger(BigInteger.One + (BigInteger.One << (55 * limb)));
                Assert.IsTrue(one.CompareValue(bigger) < 0, $"limb {limb}");
                Assert.IsTrue(bigger.CompareValue(one) > 0, $"limb {limb}");
            }
            Assert.AreEqual(0, one.CompareValue(Fp.FromInteger(1)));

            // FromInteger reduces negative inputs modulo p.
            Assert.AreEqual(Fp.FromInteger(s_prime - 1), Fp.FromInteger(-1));
        }

        [TestMethod]
        public void Fp2SmallIntegerConversions()
        {
            Assert.AreEqual(default(Fp2), (Fp2)0);
            Assert.AreEqual(BigInteger.One, ((Fp2)1).Re);
            Assert.AreEqual(new BigInteger(2), ((Fp2)2).Re);
            Assert.AreEqual(s_prime - 2, ((Fp2)(-2)).Re);
            Assert.AreEqual(new BigInteger(3), ((Fp2)3).Re);
            Assert.AreEqual(s_prime - 1, ((Fp2)(-1)).Re);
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
        public void SquareRootsMatchEulerCriterionAndReferenceSign()
        {
            foreach (var (a, b) in Elements())
            {
                var x = new Fp2(a, b);
                var norm = Mod(a * a + b * b);
                var isSquare = norm.IsZero || BigInteger.ModPow(norm, (s_prime - 1) / 2, s_prime).IsOne;
                Assert.AreEqual(isSquare, x.IsSquare());
                Assert.AreEqual(isSquare, x.TrySqrt(out var root));
                if (!isSquare) continue;
                AssertValue(root.Re * root.Re - root.Im * root.Im, 2 * root.Re * root.Im, x);

                // Basis reconstruction needs the exact root selected by fp2_sqrt.
                var delta = b.IsZero ? a : BigInteger.ModPow(norm, (s_prime + 1) / 4, s_prime);
                var sum = Mod(delta + a);
                var twice = Mod(2 * sum);
                var factor = BigInteger.ModPow(twice, (s_prime - 3) / 4, s_prime);
                var re = Mod(sum * factor);
                var im = Mod(b * factor);
                if (Mod(4 * re * re) == twice)
                    AssertValue(re, im, root);
                else
                    AssertValue(im, -re, root);
            }
        }
    }
}
