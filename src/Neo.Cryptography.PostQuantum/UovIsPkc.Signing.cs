// Copyright (C) 2015-2026 The Neo Project.
//
// UovIsPkc.Signing.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// UOV-Is-pkc, OV(16,160,64), compatible with https://github.com/r3e-network/uov-is-pkc
// at 3e88bb71457f446fac66a65e1e5c78a89c51b4d0, Copyright (c) 2026 r3e-network (MIT).
// See THIRD-PARTY-NOTICES.txt for the license terms.

using Org.BouncyCastle.Crypto.Digests;
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Security.Cryptography;
using Aes = System.Runtime.Intrinsics.X86.Aes;
using ArmAes = System.Runtime.Intrinsics.Arm.Aes;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class UovIsPkc
    {
        private const int PrivateSeedBytes = 32;
        private const int VinegarBytes = Vinegar / 2;
        private const int OilSpaceBytes = VinegarBytes * Oil;
        private const int P1Bytes = Vinegar * (Vinegar + 1) / 2 * VectorBytes;
        private const int CoefficientBytes = GeneratedTerms * VectorBytes;
        private const int PrivateKeyBytes = PrivateSeedBytes + OilSpaceBytes + CoefficientBytes;
        private const int MaxVinegarAttempts = 256;

        /// <summary>Generates a 66,576-byte public key and a 348,704-byte expanded private key.</summary>
        public static (byte[] PublicKey, byte[] PrivateKey) GenerateKeyPair()
        {
            Span<byte> seed = stackalloc byte[PrivateSeedBytes];
            try
            {
                RandomNumberGenerator.Fill(seed);
                return GenerateKeyPair(seed);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(seed);
            }
        }

        internal static (byte[] PublicKey, byte[] PrivateKey) GenerateKeyPair(ReadOnlySpan<byte> seed)
        {
            if (seed.Length != PrivateSeedBytes)
                throw new ArgumentException($"Expected a {PrivateSeedBytes}-byte UOV-Is-pkc seed.", nameof(seed));

            byte[] privateKey = new byte[PrivateKeyBytes];
            try
            {
                return (ExpandPrivateSeed(seed, privateKey), privateKey);
            }
            catch
            {
                CryptographicOperations.ZeroMemory(privateKey);
                throw;
            }
        }

        /// <summary>Derives the compressed public key from the seed in a UOV-Is-pkc private key.</summary>
        public static byte[] GetPublicKey(ReadOnlySpan<byte> privateKey)
        {
            ValidatePrivateKey(privateKey);
            var scratch = ArrayPool<byte>.Shared.Rent(PrivateKeyBytes);
            try
            {
                return ExpandPrivateSeed(privateKey[..PrivateSeedBytes], scratch.AsSpan(0, PrivateKeyBytes), publicKeyOnly: true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(scratch.AsSpan(0, PrivateKeyBytes));
                ArrayPool<byte>.Shared.Return(scratch);
            }
        }

        /// <summary>Signs the supplied message bytes with a fresh salt and returns a detached 96-byte signature.</summary>
        public static byte[] Sign(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message)
        {
            Span<byte> salt = stackalloc byte[SaltBytes];
            RandomNumberGenerator.Fill(salt);
            return Sign(privateKey, message, salt);
        }

        private static void ValidatePrivateKey(ReadOnlySpan<byte> privateKey)
        {
            if (privateKey.Length != PrivateKeyBytes)
                throw new ArgumentException($"Expected a {PrivateKeyBytes}-byte UOV-Is-pkc private key.", nameof(privateKey));
        }

        // The reference private key stores the seed, oil space, P1 and S in that order.
        private static byte[] ExpandPrivateSeed(ReadOnlySpan<byte> seed, Span<byte> privateKey, bool publicKeyOnly = false)
        {
            byte[] publicKey = new byte[SeedBytes + StoredTerms * VectorBytes];
            Span<byte> material = stackalloc byte[SeedBytes + OilSpaceBytes];
            Span<byte> coefficients = privateKey[^CoefficientBytes..];
            Span<byte> oilT = stackalloc byte[Oil * Vinegar];
            Span<Vector256<byte>> colScratch = stackalloc Vector256<byte>[Vinegar];
            var shake = new ShakeDigest(256);
            try
            {
                shake.BlockUpdate(seed);
                shake.OutputFinal(material);

                var pkSeed = material[..SeedBytes];
                var oilSpace = material[SeedBytes..];
                for (int i = 0; i < Oil; i++)
                {
                    var oilCol = oilSpace.Slice(i * VinegarBytes, VinegarBytes);
                    var dst = oilT.Slice(i * Vinegar, Vinegar);
                    for (int k = 0; k < Vinegar; k++)
                        dst[k] = GetNibble(oilCol, k);
                }

                ExpandCoefficients(pkSeed, coefficients);

                var p1Vecs = MemoryMarshal.Cast<byte, Vector256<byte>>(coefficients[..P1Bytes]);
                var sVecs = MemoryMarshal.Cast<byte, Vector256<byte>>(coefficients[P1Bytes..]);

                // S = P2 + P1 * Oil.
                for (int i = 0; i < Vinegar; i++)
                {
                    int len = Vinegar - i;
                    var p1Row = p1Vecs.Slice(TriIndex(i, i, Vinegar), len);
                    var rowS = sVecs.Slice(i * Oil, Oil);
                    for (int t = 0; t < Oil; t++)
                        rowS[t] ^= DotProductSimd(p1Row, oilT.Slice(t * Vinegar + i, len));
                }

                pkSeed.CopyTo(publicKey);
                var p3Vecs = MemoryMarshal.Cast<byte, Vector256<byte>>(publicKey.AsSpan(SeedBytes));
                // Fold the off-diagonal terms of the public map into its upper triangle.
                for (int j = 0; j < Oil; j++)
                {
                    for (int k = 0; k < Vinegar; k++)
                        colScratch[k] = sVecs[k * Oil + j];
                    for (int i = 0; i < Oil; i++)
                    {
                        int a = i <= j ? i : j;
                        int b = i <= j ? j : i;
                        p3Vecs[TriIndex(a, b, Oil)] ^= DotProductSimd(colScratch, oilT.Slice(i * Vinegar, Vinegar));
                    }
                }
                if (publicKeyOnly) return publicKey;

                seed.CopyTo(privateKey);
                oilSpace.CopyTo(privateKey[PrivateSeedBytes..]);
                // The private map also includes P1 transposed times Oil.
                for (int i = 0; i < Vinegar; i++)
                {
                    int len = i + 1;
                    for (int k = 0; k < len; k++)
                        colScratch[k] = p1Vecs[TriIndex(k, i, Vinegar)];
                    var rowS = sVecs.Slice(i * Oil, Oil);
                    var p1Col = colScratch[..len];
                    for (int t = 0; t < Oil; t++)
                        rowS[t] ^= DotProductSimd(p1Col, oilT.Slice(t * Vinegar, len));
                }
                return publicKey;
            }
            finally
            {
                shake.Reset();
                CryptographicOperations.ZeroMemory(material);
                CryptographicOperations.ZeroMemory(oilT);
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(colScratch));
            }
        }

        // Only reference tests supply the salt. The public entry point always generates it.
        internal static byte[] Sign(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> salt)
        {
            ValidatePrivateKey(privateKey);
            if (salt.Length != SaltBytes)
                throw new ArgumentException($"Expected a {SaltBytes}-byte UOV-Is-pkc salt.", nameof(salt));

            var oilSpace = privateKey.Slice(PrivateSeedBytes, OilSpaceBytes);
            var coefficients = privateKey[^CoefficientBytes..];
            var p1Vecs = MemoryMarshal.Cast<byte, Vector256<byte>>(coefficients[..P1Bytes]);
            var sVecs = MemoryMarshal.Cast<byte, Vector256<byte>>(coefficients[P1Bytes..]);
            Span<byte> target = stackalloc byte[VectorBytes];
            var targetShake = new ShakeDigest(256);
            targetShake.BlockUpdate(message);
            targetShake.BlockUpdate(salt);
            var baseShake = new ShakeDigest(targetShake);
            targetShake.OutputFinal(target);
            var targetVec = Vector256.Create(target);

            Span<byte> vinegar = stackalloc byte[VinegarBytes];
            Span<byte> oil = stackalloc byte[VectorBytes];
            Span<byte> sample = stackalloc byte[Vinegar];
            Span<byte> constant = stackalloc byte[VectorBytes];
            Span<byte> solution = stackalloc byte[Oil];
            Span<byte> matrix = stackalloc byte[Oil * VectorBytes];
            var matrixVecs = MemoryMarshal.Cast<byte, Vector256<byte>>(matrix);
            Span<Vector256<byte>> matPlanes = stackalloc Vector256<byte>[4 * Oil];
            bool solved = false;

            try
            {
                baseShake.BlockUpdate(privateKey[..PrivateSeedBytes]);
                var mp0 = matPlanes.Slice(0, Oil);
                var mp1 = matPlanes.Slice(Oil, Oil);
                var mp2 = matPlanes.Slice(2 * Oil, Oil);
                var mp3 = matPlanes.Slice(3 * Oil, Oil);

                for (int attempt = 0; attempt < MaxVinegarAttempts; attempt++)
                {
                    var attemptShake = new ShakeDigest(baseShake);
                    try
                    {
                        attemptShake.Update((byte)attempt);
                        attemptShake.OutputFinal(vinegar);
                    }
                    finally
                    {
                        attemptShake.Reset();
                    }

                    for (int i = 0; i < Vinegar; i++)
                        sample[i] = GetNibble(vinegar, i);

                    matPlanes.Clear();
                    for (int k = 0; k < Vinegar; k++)
                    {
                        byte vk = sample[k];
                        var m0 = Vector256.Create((byte)-(vk & 1));
                        var m1 = Vector256.Create((byte)-((vk >> 1) & 1));
                        var m2 = Vector256.Create((byte)-((vk >> 2) & 1));
                        var m3 = Vector256.Create((byte)-((vk >> 3) & 1));
                        var sRow = sVecs.Slice(k * Oil, Oil);
                        for (int c = 0; c < Oil; c++)
                        {
                            var v = sRow[c];
                            mp0[c] ^= v & m0;
                            mp1[c] ^= v & m1;
                            mp2[c] ^= v & m2;
                            mp3[c] ^= v & m3;
                        }
                    }
                    for (int c = 0; c < Oil; c++)
                        matrixVecs[c] = HornerSimd(mp0[c], mp1[c], mp2[c], mp3[c]);

                    Vector256<byte> c0 = default, c1 = default, c2 = default, c3 = default;
                    int p1Idx = 0;
                    for (int i = 0; i < Vinegar; i++)
                    {
                        byte vi = sample[i];
                        for (int j = i; j < Vinegar; j++)
                        {
                            byte scalar = GfMul(vi, sample[j]);
                            var v = p1Vecs[p1Idx++];
                            c0 ^= v & Vector256.Create((byte)-(scalar & 1));
                            c1 ^= v & Vector256.Create((byte)-((scalar >> 1) & 1));
                            c2 ^= v & Vector256.Create((byte)-((scalar >> 2) & 1));
                            c3 ^= v & Vector256.Create((byte)-((scalar >> 3) & 1));
                        }
                    }
                    (HornerSimd(c0, c1, c2, c3) ^ targetVec).CopyTo(constant);

                    if (TrySolve(matrix, constant, solution))
                    {
                        oil.Clear();
                        for (int i = 0; i < Oil; i++)
                            SetNibble(oil, i, solution[i]);
                        solved = true;
                        break;
                    }
                }

                if (!solved)
                    throw new CryptographicException($"UOV-Is-pkc found no invertible oil system in {MaxVinegarAttempts} attempts.");

                byte[] signature = new byte[Variables / 2 + SaltBytes];
                vinegar.CopyTo(signature.AsSpan(0, VinegarBytes));
                oil.CopyTo(signature.AsSpan(VinegarBytes, VectorBytes));

                for (int j = 0; j < Oil; j++)
                    Madd(signature.AsSpan(0, VinegarBytes), oilSpace.Slice(j * VinegarBytes, VinegarBytes), solution[j]);

                salt.CopyTo(signature.AsSpan(Variables / 2));
                if (!Verify(message, GetPublicKey(privateKey), signature))
                    throw new CryptographicException("UOV-Is-pkc signature does not match the public key derived from the private seed.");
                return signature;
            }
            finally
            {
                baseShake.Reset();
                CryptographicOperations.ZeroMemory(target);
                CryptographicOperations.ZeroMemory(matrix);
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(matPlanes));
                CryptographicOperations.ZeroMemory(vinegar);
                CryptographicOperations.ZeroMemory(oil);
                CryptographicOperations.ZeroMemory(sample);
                CryptographicOperations.ZeroMemory(constant);
                CryptographicOperations.ZeroMemory(solution);
            }
        }

        private static bool TrySolve(ReadOnlySpan<byte> matrix, ReadOnlySpan<byte> constant, Span<byte> solution)
        {
            Span<byte> rowBytes = stackalloc byte[Oil * VectorBytes];
            Span<byte> b = stackalloc byte[Oil];
            try
            {
                rowBytes.Clear();
                var rows = MemoryMarshal.Cast<byte, Vector256<byte>>(rowBytes);
                for (int c = 0; c < Oil; c++)
                {
                    var colSpan = matrix.Slice(c * VectorBytes, VectorBytes);
                    int cByte = c >> 1;
                    int cShift = (c & 1) << 2;
                    for (int r = 0; r < Oil; r++)
                    {
                        byte nib = GetNibble(colSpan, r);
                        rowBytes[r * VectorBytes + cByte] |= (byte)(nib << cShift);
                    }
                }
                for (int r = 0; r < Oil; r++)
                    b[r] = GetNibble(constant, r);

                byte invertible = 0xff;
                for (int col = 0; col < Oil; col++)
                {
                    int colByte = col >> 1;
                    int colShift = (col & 1) << 2;
                    int pivotByteIdx = col * VectorBytes + colByte;

                    // Use a mask to combine lower rows while the diagonal entry is zero.
                    for (int row = col + 1; row < Oil; row++)
                    {
                        byte diag = (byte)((rowBytes[pivotByteIdx] >> colShift) & 0x0f);
                        byte needPivot = (byte)~NonZeroMask(diag);
                        rows[col] ^= rows[row] & Vector256.Create(needPivot);
                        b[col] ^= (byte)(b[row] & needPivot);
                    }

                    byte pivot = (byte)((rowBytes[pivotByteIdx] >> colShift) & 0x0f);
                    invertible &= NonZeroMask(pivot);
                    byte inv = GfInv(pivot);
                    var p1Row = PackedMulSimd(rows[col], inv);
                    rows[col] = p1Row;
                    byte bCol = GfMul(b[col], inv);
                    b[col] = bCol;

                    var p2Row = DoubleSimd(p1Row);
                    var p4Row = DoubleSimd(p2Row);
                    var p8Row = DoubleSimd(p4Row);

                    for (int row = 0; row < Oil; row++)
                    {
                        if (row == col) continue;
                        byte factor = (byte)((rowBytes[row * VectorBytes + colByte] >> colShift) & 0x0f);
                        rows[row] ^= (p1Row & Vector256.Create((byte)-(factor & 1)))
                                   ^ (p2Row & Vector256.Create((byte)-((factor >> 1) & 1)))
                                   ^ (p4Row & Vector256.Create((byte)-((factor >> 2) & 1)))
                                   ^ (p8Row & Vector256.Create((byte)-((factor >> 3) & 1)));
                        b[row] ^= GfMul(bCol, factor);
                    }
                }

                if (invertible == 0)
                    return false;
                b.CopyTo(solution);
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(rowBytes);
                CryptographicOperations.ZeroMemory(b);
            }
        }

        private static void ExpandCoefficients(ReadOnlySpan<byte> pkSeed, Span<byte> coefficients)
        {
            switch (GetPath())
            {
                case Path.X86:
                    ExpandCoefficientsX86(pkSeed, MemoryMarshal.Cast<byte, Vector256<byte>>(coefficients));
                    break;
                case Path.Arm64:
                    ExpandCoefficientsArm64(pkSeed, MemoryMarshal.Cast<byte, Vector256<byte>>(coefficients));
                    break;
                default:
                    using (var aes = System.Security.Cryptography.Aes.Create())
                    {
                        aes.SetKey(pkSeed);
                        aes.EncryptEcb(s_managedCounters.Value, coefficients, PaddingMode.None);
                    }
                    break;
            }
        }

        private static void ExpandCoefficientsX86(ReadOnlySpan<byte> seed, Span<Vector256<byte>> output)
        {
            Span<Vector128<byte>> keys = stackalloc Vector128<byte>[11];
            ExpandKey(seed, keys);
            Span<Vector128<byte>> low = stackalloc Vector128<byte>[256];
            for (int i = 0; i < low.Length; i++)
                low[i] = FirstTwoRounds(keys, (ulong)i << 56);

            for (int start = 0; start < GeneratedTerms; start += 128)
            {
                var high = low[0] ^ FirstTwoRounds(keys, (ulong)(start / 128) << 48);
                int count = Math.Min(GeneratedTerms - start, 128);
                for (int i = 0; i < count; i += 4)
                {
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
                    var last = keys[10];
                    output[start + i] = LastRound(b0, b1, last);
                    output[start + i + 1] = LastRound(b2, b3, last);
                    output[start + i + 2] = LastRound(b4, b5, last);
                    output[start + i + 3] = LastRound(b6, b7, last);
                }
            }
        }

        [ExcludeFromCodeCoverage]
        private static void ExpandCoefficientsArm64(ReadOnlySpan<byte> seed, Span<Vector256<byte>> output)
        {
            Span<Vector128<byte>> keys = stackalloc Vector128<byte>[11];
            ExpandArmKey(seed, keys);

            static Vector128<byte> Round(Vector128<byte> block, Vector128<byte> key) =>
                ArmAes.MixColumns(ArmAes.Encrypt(block, key));

            static Vector256<byte> Finish(Vector128<byte> left, Vector128<byte> right,
                Vector128<byte> k9, Vector128<byte> k10) =>
                Vector256.Create(ArmAes.Encrypt(left, k9) ^ k10, ArmAes.Encrypt(right, k9) ^ k10);

            static Vector128<byte> FirstTwo(ReadOnlySpan<Vector128<byte>> keys, int block)
            {
                var counter = Vector128.Create(0UL, BinaryPrimitives.ReverseEndianness((ulong)block)).AsByte();
                return Round(Round(counter, keys[0]), keys[1]);
            }

            Span<Vector128<byte>> low = stackalloc Vector128<byte>[256];
            for (int i = 0; i < low.Length; i++)
                low[i] = FirstTwo(keys, i);

            for (int start = 0; start < GeneratedTerms; start += 128)
            {
                var high = FirstTwo(keys, 2 * start) ^ low[0];
                int count = Math.Min(GeneratedTerms - start, 128);
                for (int i = 0; i < count; i += 4)
                {
                    var blocks = low.Slice(2 * i, 8);
                    var b0 = blocks[0] ^ high;
                    var b1 = blocks[1] ^ high;
                    var b2 = blocks[2] ^ high;
                    var b3 = blocks[3] ^ high;
                    var b4 = blocks[4] ^ high;
                    var b5 = blocks[5] ^ high;
                    var b6 = blocks[6] ^ high;
                    var b7 = blocks[7] ^ high;
                    for (int round = 2; round < 9; round++)
                    {
                        var k = keys[round];
                        b0 = Round(b0, k);
                        b1 = Round(b1, k);
                        b2 = Round(b2, k);
                        b3 = Round(b3, k);
                        b4 = Round(b4, k);
                        b5 = Round(b5, k);
                        b6 = Round(b6, k);
                        b7 = Round(b7, k);
                    }
                    var k9 = keys[9];
                    var k10 = keys[10];
                    output[start + i] = Finish(b0, b1, k9, k10);
                    output[start + i + 1] = Finish(b2, b3, k9, k10);
                    output[start + i + 2] = Finish(b4, b5, k9, k10);
                    output[start + i + 3] = Finish(b6, b7, k9, k10);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<byte> DoubleSimd(Vector256<byte> x)
        {
            var w = x.AsUInt16();
            var lo = (w & Vector256.Create((ushort)0x7777)) << 1;
            var hi = (w & Vector256.Create((ushort)0x8888)) >> 3;
            return (lo ^ hi ^ (hi << 1)).AsByte();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<byte> HornerSimd(Vector256<byte> b0, Vector256<byte> b1, Vector256<byte> b2, Vector256<byte> b3)
        {
            var r = DoubleSimd(b3) ^ b2;
            r = DoubleSimd(r) ^ b1;
            return DoubleSimd(r) ^ b0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<byte> PackedMulSimd(Vector256<byte> value, byte scalar)
        {
            var x2 = DoubleSimd(value);
            var x4 = DoubleSimd(x2);
            var x8 = DoubleSimd(x4);
            return (value & Vector256.Create((byte)-(scalar & 1)))
                 ^ (x2 & Vector256.Create((byte)-((scalar >> 1) & 1)))
                 ^ (x4 & Vector256.Create((byte)-((scalar >> 2) & 1)))
                 ^ (x8 & Vector256.Create((byte)-((scalar >> 3) & 1)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<byte> DotProductSimd(ReadOnlySpan<Vector256<byte>> vectors, ReadOnlySpan<byte> scalars)
        {
            Vector256<byte> b0 = default, b1 = default, b2 = default, b3 = default;
            for (int i = 0; i < scalars.Length; i++)
            {
                byte c = scalars[i];
                var v = vectors[i];
                b0 ^= v & Vector256.Create((byte)-(c & 1));
                b1 ^= v & Vector256.Create((byte)-((c >> 1) & 1));
                b2 ^= v & Vector256.Create((byte)-((c >> 2) & 1));
                b3 ^= v & Vector256.Create((byte)-((c >> 3) & 1));
            }
            return HornerSimd(b0, b1, b2, b3);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int TriIndex(int i, int j, int dim) =>
            i * (2 * dim - i + 1) / 2 + (j - i);

        // The verification lookup tables are for public values. Use arithmetic for private operands.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte GfMul(byte a, byte b)
        {
            uint x = (uint)(a & 0x0f);
            uint y = (uint)(b & 0x0f);
            uint r8 = (x & 1) * y;
            r8 ^= (x & 2) * y;
            r8 ^= (x & 4) * y;
            r8 ^= (x & 8) * y;
            uint r4 = r8 ^ (((r8 >> 4) & 5) * 3);
            r4 ^= ((r8 >> 5) & 1) * 6;
            return (byte)(r4 & 0x0f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte GfInv(byte a)
        {
            byte a2 = GfMul(a, a);
            byte a4 = GfMul(a2, a2);
            byte a8 = GfMul(a4, a4);
            return GfMul(a8, GfMul(a4, a2));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte PackedMul(byte value, byte scalar)
        {
            static byte Double(byte x) => (byte)(((x & 0x77) << 1) ^ (((x & 0x88) >> 3) * 3));
            byte x2 = Double(value);
            byte x4 = Double(x2);
            byte x8 = Double(x4);
            byte m0 = (byte)-(scalar & 1);
            byte m1 = (byte)-((scalar >> 1) & 1);
            byte m2 = (byte)-((scalar >> 2) & 1);
            byte m3 = (byte)-((scalar >> 3) & 1);
            return (byte)((value & m0) ^ (x2 & m1) ^ (x4 & m2) ^ (x8 & m3));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte GetNibble(ReadOnlySpan<byte> vector, int index)
        {
            byte b = vector[index >> 1];
            return (index & 1) == 1 ? (byte)(b >> 4) : (byte)(b & 0x0f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void SetNibble(Span<byte> vector, int index, byte value)
        {
            ref byte b = ref vector[index >> 1];
            b = (index & 1) == 1
                ? (byte)((b & 0x0f) | ((value & 0x0f) << 4))
                : (byte)((b & 0xf0) | (value & 0x0f));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte NonZeroMask(byte x)
        {
            int v = x & 0x0f;
            return (byte)-((v | -v) >>> 31);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Madd(Span<byte> accu, ReadOnlySpan<byte> source, byte scalar)
        {
            scalar &= 0x0f;
            if (accu.Length == VinegarBytes)
            {
                (Vector256.Create(accu[..VectorBytes]) ^ PackedMulSimd(Vector256.Create(source[..VectorBytes]), scalar)).CopyTo(accu[..VectorBytes]);
                for (int i = VectorBytes; i < VinegarBytes; i++)
                    accu[i] ^= PackedMul(source[i], scalar);
                return;
            }
            for (int i = 0; i < accu.Length; i++)
                accu[i] ^= PackedMul(source[i], scalar);
        }
    }
}
