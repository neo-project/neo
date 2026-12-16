// Copyright (C) 2015-2026 The Neo Project.
//
// UT_UovIsPkc.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.PostQuantum;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Neo.UnitTests.Cryptography
{
    [TestClass]
    [TestCategory("PostQuantum")]
    public class UT_UovIsPkc
    {
        private sealed record Vector(byte[] Digest, byte[] PublicKey, byte[] Signature);

        // r3e-network/uov-is-pkc 0.1.3, OV(16,160,64)-pkc. For vector i, the digest is
        // SHA3-256 of the 64 bytes j * i mod 256 (j = 0..63). Its salt is 16 copies of 0x5a + i.
        // The fixture contains only the three public verification inputs, encoded in Base64.
        private static Vector[] ReadVectors()
        {
            var path = Path.Combine("SmartContract", "Native", "TestFile", "uov-is-pkc.json");
            var vectors = JsonSerializer.Deserialize<Vector[]>(File.ReadAllBytes(path));
            Assert.HasCount(16, vectors);
            return vectors;
        }

        private static void Check(Vector vector, int index, bool expected, string change)
        {
            var (digest, key, signature) = vector;
            Assert.AreEqual(expected, UovIsPkc.Verify(digest, key, signature), $"Vector {index}, default, {change}");
            Assert.AreEqual(expected, UovIsPkc.VerifyManaged(digest, key, signature), $"Vector {index}, managed, {change}");
            Assert.AreEqual(expected, UovIsPkc.VerifyPortable(digest, key, signature), $"Vector {index}, portable, {change}");
        }

        [TestMethod]
        public void VerifyIndependentSignatures()
        {
            var vectors = ReadVectors();
            for (int i = 0; i < vectors.Length; i++)
            {
                var (digest, key, signature) = vectors[i];
                Check(vectors[i], i, true, "original");

                // Cover the public seed, both variable sets and the salt at their boundaries.
                byte mask = (byte)(1 << (i % 8));
                foreach (var (field, offset) in new[]
                {
                    (digest, i), (digest, i + 16), (key, 0), (key, 15),
                    (signature, 0), (signature, 47), (signature, 48), (signature, 79),
                    (signature, 80 + i)
                })
                {
                    field[offset] ^= mask;
                    Check(vectors[i], i, false, $"input length {field.Length}, byte {offset}");
                    field[offset] ^= mask;
                }
            }
        }

        [TestMethod]
        public void ManagedVerificationIsolatesConcurrentKeys()
        {
            var vectors = ReadVectors();
            Parallel.For(0, vectors.Length * 4, i =>
            {
                var (digest, key, signature) = vectors[i % vectors.Length];
                var otherKey = vectors[(i + 1) % vectors.Length].PublicKey;
                Assert.IsTrue(UovIsPkc.VerifyManaged(digest, key, signature));
                Assert.IsFalse(UovIsPkc.VerifyManaged(digest, otherKey, signature));
            });
        }

        [TestMethod]
        public void PublicKeyChangesFollowMonomialWeights()
        {
            var vectors = ReadVectors();
            // P3 stores the upper triangle of the 64 oil variables in row order.
            // A one-bit edit to a coefficient changes the map iff both factors are nonzero.
            static int Oil(byte[] signature, int position) =>
                (signature[48 + position / 2] >> (4 * (position % 2))) & 15;

            var term = 0;
            for (var row = 0; row < 64; row++)
            {
                for (var column = row; column < 64; column++, term++)
                {
                    var index = term % vectors.Length;
                    var (_, key, signature) = vectors[index];
                    var offset = 16 + 32 * term + (term / vectors.Length) % 32;
                    var unchanged = Oil(signature, row) == 0 || Oil(signature, column) == 0;
                    key[offset] ^= 1;
                    Check(vectors[index], index, unchanged, $"P3[{row},{column}]");
                    key[offset] ^= 1;
                }
            }

            // Three reference signatures have a zero final variable. In those cases
            // even changing the very last key byte must leave the result unchanged.
            var zeroLast = 0;
            for (var i = 0; i < vectors.Length; i++)
            {
                var (_, key, signature) = vectors[i];
                var unchanged = Oil(signature, 63) == 0;
                if (unchanged) zeroLast++;
                key[^1] ^= 1;
                Check(vectors[i], i, unchanged, "last public key byte");
            }
            Assert.AreEqual(3, zeroLast);
        }
    }
}
