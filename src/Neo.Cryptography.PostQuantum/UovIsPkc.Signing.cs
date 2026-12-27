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
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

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

        /// <summary>The size of a detached signature in bytes.</summary>
        public const int SignatureSize = Variables / 2 + SaltBytes;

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
            byte[] oil = new byte[Vinegar * Oil];
            Span<byte> column = stackalloc byte[Oil * VectorBytes];
            var shake = new ShakeDigest(256);
            try
            {
                shake.BlockUpdate(seed);
                shake.OutputFinal(material);

                var pkSeed = material[..SeedBytes];
                var oilSpace = material[SeedBytes..];
                for (int k = 0; k < Vinegar; k++)
                {
                    for (int i = 0; i < Oil; i++)
                        oil[k * Oil + i] = GetNibble(oilSpace.Slice(i * VinegarBytes, VinegarBytes), k);
                }

                using (var aes = Aes.Create())
                {
                    aes.SetKey(pkSeed);
                    aes.EncryptEcb(s_managedCounters.Value, coefficients, PaddingMode.None);
                }

                var p1 = coefficients[..P1Bytes];
                var s = coefficients[P1Bytes..];

                // S = P2 + P1 * Oil.
                for (int i = 0; i < Vinegar; i++)
                {
                    Span<byte> rowS = s.Slice(i * Oil * VectorBytes, Oil * VectorBytes);
                    int triStart = TriIndex(i, i, Vinegar);
                    for (int col = 0; col < Vinegar - i; col++)
                    {
                        ReadOnlySpan<byte> src = p1.Slice((triStart + col) * VectorBytes, VectorBytes);
                        ReadOnlySpan<byte> oilRow = oil.AsSpan((i + col) * Oil, Oil);
                        for (int t = 0; t < Oil; t++)
                            Madd(rowS.Slice(t * VectorBytes, VectorBytes), src, oilRow[t]);
                    }
                }

                pkSeed.CopyTo(publicKey);
                Span<byte> p3 = publicKey.AsSpan(SeedBytes);
                // Fold the off-diagonal terms of the public map into its upper triangle.
                for (int j = 0; j < Oil; j++)
                {
                    column.Clear();
                    for (int k = 0; k < Vinegar; k++)
                    {
                        ReadOnlySpan<byte> sBlock = s.Slice((k * Oil + j) * VectorBytes, VectorBytes);
                        ReadOnlySpan<byte> oilRow = oil.AsSpan(k * Oil, Oil);
                        for (int t = 0; t < Oil; t++)
                            Madd(column.Slice(t * VectorBytes, VectorBytes), sBlock, oilRow[t]);
                    }
                    for (int i = 0; i < Oil; i++)
                    {
                        int a = i <= j ? i : j;
                        int b = i <= j ? j : i;
                        XorInPlace(p3.Slice(TriIndex(a, b, Oil) * VectorBytes, VectorBytes), column.Slice(i * VectorBytes, VectorBytes));
                    }
                }
                if (publicKeyOnly) return publicKey;

                seed.CopyTo(privateKey);
                oilSpace.CopyTo(privateKey[PrivateSeedBytes..]);
                // The private map also includes P1 transposed times Oil.
                for (int i = 0; i < Vinegar; i++)
                {
                    Span<byte> rowS = s.Slice(i * Oil * VectorBytes, Oil * VectorBytes);
                    for (int k = 0; k <= i; k++)
                    {
                        ReadOnlySpan<byte> src = p1.Slice(TriIndex(k, i, Vinegar) * VectorBytes, VectorBytes);
                        ReadOnlySpan<byte> oilRow = oil.AsSpan(k * Oil, Oil);
                        for (int t = 0; t < Oil; t++)
                            Madd(rowS.Slice(t * VectorBytes, VectorBytes), src, oilRow[t]);
                    }
                }
                return publicKey;
            }
            finally
            {
                shake.Reset();
                CryptographicOperations.ZeroMemory(material);
                CryptographicOperations.ZeroMemory(column);
                CryptographicOperations.ZeroMemory(oil);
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
            var p1 = coefficients[..P1Bytes];
            var s = coefficients[P1Bytes..];
            Span<byte> target = stackalloc byte[VectorBytes];
            var targetShake = new ShakeDigest(256);
            targetShake.BlockUpdate(message);
            targetShake.BlockUpdate(salt);
            var baseShake = new ShakeDigest(targetShake);
            targetShake.OutputFinal(target);

            Span<byte> vinegar = stackalloc byte[VinegarBytes];
            Span<byte> oil = stackalloc byte[VectorBytes];
            Span<byte> sample = stackalloc byte[Vinegar];
            Span<byte> constant = stackalloc byte[VectorBytes];
            Span<byte> solution = stackalloc byte[Oil];
            Span<byte> matrix = stackalloc byte[Oil * VectorBytes];
            bool solved = false;

            try
            {
                baseShake.BlockUpdate(privateKey[..PrivateSeedBytes]);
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

                    matrix.Clear();
                    for (int k = 0; k < Vinegar; k++)
                        Madd(matrix, s.Slice(k * Oil * VectorBytes, Oil * VectorBytes), sample[k]);

                    constant.Clear();
                    for (int i = 0; i < Vinegar; i++)
                    {
                        int start = TriIndex(i, i, Vinegar);
                        byte vi = sample[i];
                        for (int j = i; j < Vinegar; j++)
                        {
                            byte scalar = GfMul(vi, sample[j]);
                            Madd(constant, p1.Slice((start + (j - i)) * VectorBytes, VectorBytes), scalar);
                        }
                    }
                    XorInPlace(constant, target);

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

                byte[] signature = new byte[SignatureSize];
                vinegar.CopyTo(signature.AsSpan(0, VinegarBytes));
                oil.CopyTo(signature.AsSpan(VinegarBytes, VectorBytes));

                for (int j = 0; j < Oil; j++)
                    Madd(signature.AsSpan(0, VinegarBytes), oilSpace.Slice(j * VinegarBytes, VinegarBytes), GetNibble(oil, j));

                salt.CopyTo(signature.AsSpan(Variables / 2));
                return signature;
            }
            finally
            {
                baseShake.Reset();
                CryptographicOperations.ZeroMemory(target);
                CryptographicOperations.ZeroMemory(matrix);
                CryptographicOperations.ZeroMemory(vinegar);
                CryptographicOperations.ZeroMemory(oil);
                CryptographicOperations.ZeroMemory(sample);
                CryptographicOperations.ZeroMemory(constant);
                CryptographicOperations.ZeroMemory(solution);
            }
        }

        private static bool TrySolve(ReadOnlySpan<byte> matrix, ReadOnlySpan<byte> constant, Span<byte> solution)
        {
            Span<byte> a = stackalloc byte[Oil * Oil];
            Span<byte> b = stackalloc byte[Oil];
            try
            {
                for (int c = 0; c < Oil; c++)
                {
                    ReadOnlySpan<byte> col = matrix.Slice(c * VectorBytes, VectorBytes);
                    for (int r = 0; r < Oil; r++)
                        a[r * Oil + c] = GetNibble(col, r);
                }
                for (int r = 0; r < Oil; r++)
                    b[r] = GetNibble(constant, r);

                byte invertible = 0xff;
                for (int col = 0; col < Oil; col++)
                {
                    // Use a mask to combine lower rows while the diagonal entry is zero.
                    for (int row = col + 1; row < Oil; row++)
                    {
                        byte needPivot = (byte)~NonZeroMask(a[col * Oil + col]);
                        for (int c = col; c < Oil; c++)
                            a[col * Oil + c] ^= (byte)(a[row * Oil + c] & needPivot);
                        b[col] ^= (byte)(b[row] & needPivot);
                    }

                    invertible &= NonZeroMask(a[col * Oil + col]);
                    byte inv = GfInv(a[col * Oil + col]);
                    for (int c = col; c < Oil; c++)
                        a[col * Oil + c] = GfMul(a[col * Oil + c], inv);
                    b[col] = GfMul(b[col], inv);

                    for (int row = 0; row < Oil; row++)
                    {
                        if (row == col) continue;
                        byte factor = a[row * Oil + col];
                        for (int c = col; c < Oil; c++)
                            a[row * Oil + c] ^= GfMul(a[col * Oil + c], factor);
                        b[row] ^= GfMul(b[col], factor);
                    }
                }

                if (invertible == 0)
                    return false;
                b.CopyTo(solution);
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(a);
                CryptographicOperations.ZeroMemory(b);
            }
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
            for (int i = 0; i < accu.Length; i++)
                accu[i] ^= PackedMul(source[i], scalar);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void XorInPlace(Span<byte> accu, ReadOnlySpan<byte> source)
        {
            for (int i = 0; i < accu.Length; i++)
                accu[i] ^= source[i];
        }
    }
}
