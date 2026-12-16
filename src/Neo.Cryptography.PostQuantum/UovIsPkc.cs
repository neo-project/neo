// Copyright (C) 2015-2026 The Neo Project.
//
// UovIsPkc.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Public map adapted from https://github.com/r3e-network/uov-is-pkc
// at 3e88bb71457f446fac66a65e1e5c78a89c51b4d0, Copyright (c) 2026 r3e-network (MIT).

using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;
using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using Aes = System.Runtime.Intrinsics.X86.Aes;

namespace Neo.Cryptography.PostQuantum
{
    /// <summary>Verification for compressed UOV-Is-pkc, OV(16,160,64).</summary>
    public static class UovIsPkc
    {
        private const int Vinegar = 96;
        private const int Oil = 64;
        private const int Variables = Vinegar + Oil;
        private const int VectorBytes = Oil / 2;
        private const int SeedBytes = 16;
        private const int SaltBytes = 16;
        private const int GeneratedTerms = Vinegar * (Vinegar + 1) / 2 + Vinegar * Oil;
        private const int StoredTerms = Oil * (Oil + 1) / 2;

        // Field tables depend only on the parameter set. All operands in verification are public.
        private static readonly byte[] s_products = CreateProducts();
        private static readonly ulong[] s_matrices = CreateMatrices();

        private enum Path { Portable, X86, Managed }

        // The x86 path batches the AES blocks and scales with AVX2. Every other platform backs
        // System.Security.Cryptography.Aes with hardware AES, so the software evaluator below only
        // runs as the reference implementation the tests cross-check against.
        private static Path GetPath() => Aes.IsSupported && Avx2.IsSupported ? Path.X86 : Path.Managed;

        /// <summary>
        /// Verifies a 96-byte signature over a 32-byte digest with a 66,576-byte compressed key.
        /// The seed regenerates the first two parts of the public map on every call.
        /// </summary>
        public static bool Verify(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature)
            => VerifyCore(digest, publicKey, signature, GetPath());

        internal static bool VerifyPortable(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature)
            => VerifyCore(digest, publicKey, signature, Path.Portable);

        internal static bool VerifyManaged(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature)
            => VerifyCore(digest, publicKey, signature, Path.Managed);

        private static bool VerifyCore(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> publicKey,
            ReadOnlySpan<byte> signature, Path path)
        {
            if (digest.Length != 32 || publicKey.Length != SeedBytes + StoredTerms * VectorBytes ||
                signature.Length != Variables / 2 + SaltBytes)
                return false;

            Span<byte> terms = stackalloc byte[GeneratedTerms + StoredTerms + VectorBytes - 1];
            Monomials(signature[..(Variables / 2)], terms, path == Path.X86);
            ReadOnlySpan<byte> seed = publicKey[..SeedBytes];
            ReadOnlySpan<byte> p3 = publicKey[SeedBytes..];
            Span<byte> actual = stackalloc byte[VectorBytes];
            switch (path)
            {
                case Path.X86:
                    EvaluateX86(seed, p3, terms).CopyTo(actual);
                    break;
                case Path.Managed:
                    EvaluateManaged(seed, p3, terms, actual);
                    break;
                default:
                    EvaluatePortable(seed, p3, terms, actual);
                    break;
            }

            Span<byte> expected = stackalloc byte[VectorBytes];
            var shake = new ShakeDigest(256);
            shake.BlockUpdate(digest);
            shake.BlockUpdate(signature[^SaltBytes..]);
            shake.OutputFinal(expected);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        private static void Monomials(ReadOnlySpan<byte> signature, Span<byte> terms, bool accelerated)
        {
            Span<byte> x = stackalloc byte[Variables + VectorBytes - 1];
            x[Variables..].Clear();
            for (int i = 0; i < signature.Length; i++)
            {
                x[2 * i] = (byte)(signature[i] & 15);
                x[2 * i + 1] = (byte)(signature[i] >> 4);
            }

            // P1 and P3 are upper triangles including the diagonal. P2 is a rectangle.
            int offset = 0;
            for (int i = 0; i < Vinegar; i++)
                offset += ScaleRow(x[i], x[i..], Vinegar - i, terms[offset..], accelerated);
            for (int i = 0; i < Vinegar; i++)
                offset += ScaleRow(x[i], x[Vinegar..], Oil, terms[offset..], accelerated);
            for (int i = Vinegar; i < Variables; i++)
                offset += ScaleRow(x[i], x[i..], Variables - i, terms[offset..], accelerated);
        }

        private static int ScaleRow(byte factor, ReadOnlySpan<byte> row, int count, Span<byte> terms, bool accelerated)
        {
            if (accelerated)
            {
                // Both spans have 31 padding bytes. The next row overwrites any excess.
                for (int i = 0; i < count; i += VectorBytes)
                    Scale(Vector256.Create(row[i..]), factor).CopyTo(terms[i..]);
            }
            else
            {
                ReadOnlySpan<byte> products = s_products.AsSpan(factor << 8, 256);
                for (int i = 0; i < count; i++)
                    terms[i] = products[row[i]];
            }
            return count;
        }

        private static void EvaluatePortable(ReadOnlySpan<byte> seed, ReadOnlySpan<byte> p3,
            ReadOnlySpan<byte> terms, Span<byte> result)
        {
            var aes = new AesEngine();
            aes.Init(true, new KeyParameter(seed));
            Span<byte> counter = stackalloc byte[16];
            counter.Clear();
            Span<byte> coefficient = stackalloc byte[VectorBytes];
            result.Clear();
            for (int i = 0; i < GeneratedTerms; i++)
            {
                // Counters are addressed directly, so a zero monomial needs no AES blocks.
                if (terms[i] == 0) continue;
                BinaryPrimitives.WriteUInt32BigEndian(counter[12..], (uint)(2 * i));
                aes.ProcessBlock(counter, coefficient);
                counter[15]++; // The first block of each pair has an even counter.
                aes.ProcessBlock(counter, coefficient[16..]);
                AddScaled(result, coefficient, terms[i]);
            }
            for (int i = 0; i < StoredTerms; i++)
                AddScaled(result, p3[(i * VectorBytes)..], terms[GeneratedTerms + i]);
        }

        // Every supported platform backs System.Security.Cryptography.Aes with hardware AES, so this
        // path replaces the software blocks of the reference evaluator. It needs neither AVX2 nor
        // GFNI, so the x86 batching and its table scaling do not apply. Counters are compacted, so a
        // zero monomial costs no AES block.
        private static void EvaluateManaged(ReadOnlySpan<byte> seed, ReadOnlySpan<byte> p3,
            ReadOnlySpan<byte> terms, Span<byte> result)
        {
            const int Batch = 128; // monomials per batch, two consecutive AES blocks each
            Span<byte> counter = stackalloc byte[Batch * 32];
            Span<byte> cipher = stackalloc byte[Batch * 32];
            Span<int> indices = stackalloc int[Batch];
            counter.Clear();
            using var aes = System.Security.Cryptography.Aes.Create();
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            aes.Key = seed.ToArray();
            result.Clear();
            int count = 0;
            for (int i = 0; i < GeneratedTerms; i++)
            {
                if (terms[i] == 0) continue;
                BinaryPrimitives.WriteUInt32BigEndian(counter.Slice(count * 32 + 12, 4), (uint)(2 * i));
                BinaryPrimitives.WriteUInt32BigEndian(counter.Slice(count * 32 + 28, 4), (uint)(2 * i + 1));
                indices[count++] = i;
                if (count == Batch)
                {
                    AddBatch(aes, counter, cipher, indices, count, terms, result);
                    count = 0;
                }
            }
            AddBatch(aes, counter, cipher, indices, count, terms, result);
            for (int i = 0; i < StoredTerms; i++)
                AddScaled(result, p3[(i * VectorBytes)..], terms[GeneratedTerms + i]);
        }

        private static void AddBatch(System.Security.Cryptography.Aes aes, ReadOnlySpan<byte> counter,
            Span<byte> cipher, ReadOnlySpan<int> indices, int count, ReadOnlySpan<byte> terms, Span<byte> result)
        {
            if (count == 0) return;
            aes.EncryptEcb(counter[..(count * 32)], cipher, PaddingMode.None);
            Span<byte> coefficient = stackalloc byte[VectorBytes];
            for (int n = 0; n < count; n++)
            {
                cipher.Slice(n * 32, VectorBytes).CopyTo(coefficient);
                AddScaled(result, coefficient, terms[indices[n]]);
            }
        }

        private static void AddScaled(Span<byte> result, ReadOnlySpan<byte> coefficient, byte factor)
        {
            ReadOnlySpan<byte> products = s_products.AsSpan(factor << 8, 256);
            for (int i = 0; i < VectorBytes; i++)
                result[i] ^= products[coefficient[i]];
        }

        // A multiplication table for both GF(16) nibbles of one byte, modulo x^4 + x + 1.
        private static byte[] CreateProducts()
        {
            var table = new byte[16 * 256];
            for (int factor = 0; factor < 16; factor++)
                for (int value = 0; value < 256; value++)
                {
                    int product = 0;
                    int x = value;
                    for (int b = factor; b != 0; b >>= 1)
                    {
                        if ((b & 1) != 0) product ^= x;
                        x = ((x & 0x77) << 1) ^ (((x & 0x88) >> 3) * 3);
                    }
                    table[(factor << 8) | value] = (byte)product;
                }
            return table;
        }

        // GFNI encodes an 8-by-8 binary matrix with the low output bit in the high byte.
        private static ulong[] CreateMatrices()
        {
            var matrices = new ulong[16];
            for (int factor = 0; factor < 16; factor++)
                for (int column = 0; column < 8; column++)
                {
                    int product = s_products[(factor << 8) | (1 << column)];
                    for (int row = 0; row < 8; row++)
                        if ((product & (1 << row)) != 0)
                            matrices[factor] |= 1UL << ((7 - row) * 8 + column);
                }
            return matrices;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<byte> Scale(Vector256<byte> data, byte factor)
        {
            if (Gfni.V256.IsSupported)
                return Gfni.V256.GaloisFieldAffineTransform(data, Vector256.Create(s_matrices[factor]).AsByte(), 0);

            var table = Vector256.Create(Vector128.Create<byte>(s_products.AsSpan(factor << 8)));
            var mask = Vector256.Create((byte)15);
            var low = Avx2.Shuffle(table, data & mask);
            var high = Avx2.Shuffle(table, Avx2.ShiftRightLogical(data.AsUInt16(), 4).AsByte() & mask);
            return low | Avx2.ShiftLeftLogical(high.AsUInt16(), 4).AsByte();
        }

        private static Vector128<byte> NextKey(Vector128<byte> key, Vector128<byte> assist)
        {
            key ^= Sse2.ShiftLeftLogical128BitLane(key, 4);
            key ^= Sse2.ShiftLeftLogical128BitLane(key, 8);
            return key ^ Sse2.Shuffle(assist.AsUInt32(), 0xff).AsByte();
        }

        private static void ExpandKey(ReadOnlySpan<byte> seed, Span<Vector128<byte>> keys)
        {
            keys[0] = Vector128.Create(seed);
            keys[1] = NextKey(keys[0], Aes.KeygenAssist(keys[0], 0x01));
            keys[2] = NextKey(keys[1], Aes.KeygenAssist(keys[1], 0x02));
            keys[3] = NextKey(keys[2], Aes.KeygenAssist(keys[2], 0x04));
            keys[4] = NextKey(keys[3], Aes.KeygenAssist(keys[3], 0x08));
            keys[5] = NextKey(keys[4], Aes.KeygenAssist(keys[4], 0x10));
            keys[6] = NextKey(keys[5], Aes.KeygenAssist(keys[5], 0x20));
            keys[7] = NextKey(keys[6], Aes.KeygenAssist(keys[6], 0x40));
            keys[8] = NextKey(keys[7], Aes.KeygenAssist(keys[7], 0x80));
            keys[9] = NextKey(keys[8], Aes.KeygenAssist(keys[8], 0x1b));
            keys[10] = NextKey(keys[9], Aes.KeygenAssist(keys[9], 0x36));
        }

        private static Vector128<byte> FirstTwoRounds(ReadOnlySpan<Vector128<byte>> keys, ulong suffix)
        {
            var block = keys[0] ^ Vector128.Create(0UL, suffix).AsByte();
            return Aes.Encrypt(Aes.Encrypt(block, keys[1]), keys[2]);
        }

        private static Vector256<byte> LastRound(Vector128<byte> left, Vector128<byte> right, Vector128<byte> key)
            => Vector256.Create(Aes.EncryptLast(left, key), Aes.EncryptLast(right, key));

        private static Vector256<byte> EvaluateX86(ReadOnlySpan<byte> seed, ReadOnlySpan<byte> p3, ReadOnlySpan<byte> terms)
        {
            Span<Vector128<byte>> keys = stackalloc Vector128<byte>[11];
            ExpandKey(seed, keys);

            // The 21,600 big-endian AES counters vary in just two bytes. ShiftRows moves
            // them into separate columns in round one. Their round-two SubBytes inputs
            // are disjoint, then the linear layers combine their effects by XOR.
            // R2(h,l) = R2(h,0) XOR R2(0,0) XOR R2(0,l).
            Span<Vector128<byte>> low = stackalloc Vector128<byte>[256];
            for (int i = 0; i < low.Length; i++)
                low[i] = FirstTwoRounds(keys, (ulong)i << 56);

            var result = Vector256<byte>.Zero;
            for (int start = 0; start < GeneratedTerms; start += 128)
            {
                var high = low[0] ^ FirstTwoRounds(keys, (ulong)(start / 128) << 48);
                int count = Math.Min(GeneratedTerms - start, 128);
                for (int i = 0; i < count; i += 4)
                {
                    // Four 32-byte coefficients, two consecutive AES blocks each.
                    var blocks = low.Slice(2 * i, 8);
                    var b0 = blocks[0] ^ high;
                    var b1 = blocks[1] ^ high;
                    var b2 = blocks[2] ^ high;
                    var b3 = blocks[3] ^ high;
                    var b4 = blocks[4] ^ high;
                    var b5 = blocks[5] ^ high;
                    var b6 = blocks[6] ^ high;
                    var b7 = blocks[7] ^ high;
                    for (int round = 3; round < 10; round++)
                    {
                        var k = keys[round];
                        b0 = Aes.Encrypt(b0, k);
                        b1 = Aes.Encrypt(b1, k);
                        b2 = Aes.Encrypt(b2, k);
                        b3 = Aes.Encrypt(b3, k);
                        b4 = Aes.Encrypt(b4, k);
                        b5 = Aes.Encrypt(b5, k);
                        b6 = Aes.Encrypt(b6, k);
                        b7 = Aes.Encrypt(b7, k);
                    }
                    var factors = terms.Slice(start + i, 4);
                    var last = keys[10];
                    result ^= Scale(LastRound(b0, b1, last), factors[0]);
                    result ^= Scale(LastRound(b2, b3, last), factors[1]);
                    result ^= Scale(LastRound(b4, b5, last), factors[2]);
                    result ^= Scale(LastRound(b6, b7, last), factors[3]);
                }
            }
            for (int i = 0; i < StoredTerms; i++)
                result ^= Scale(Vector256.Create(p3[(i * VectorBytes)..]), terms[GeneratedTerms + i]);
            return result;
        }
    }
}
