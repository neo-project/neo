// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from the SQIsign reference implementation (Apache-2.0). See THIRD-PARTY-NOTICES.txt.

using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Neo.Cryptography.PostQuantum
{
    /// <summary>
    /// Signing and verification for SQIsign-I (p324_3) restricted to direct basis hints. Hints 0 and 1, which the
    /// official specification reconstructs through a fallback, are rejected. This restricted profile is
    /// a Neo consensus rule, so every Neo client has to reject them alike.
    /// </summary>
    public static partial class SqiSignI
    {
        private const int ResponseBits = 196;
        private const int FieldBytes = 41;
        private const int CurveBytes = 2 * FieldBytes;
        private const int ScalarBytes = 25;
        private const int ChallengeBytes = 16;

        /// <summary>Verifies a detached 200-byte signature over a message of any length.</summary>
        public static bool Verify(ReadOnlySpan<byte> message, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature)
        {
            if (publicKey.Length != PublicKeyBytes || signature.Length != SignatureBytes)
                return false;

            // A direct hint supplies a nonzero index in its upper seven bits.
            if (publicKey[^1] < 2 || signature[^2] < 2 || signature[^1] < 2 ||
                !TryReadCurve(publicKey, out var publicA) || !IsPublicCurve(publicA) ||
                !TryReadCurve(signature, out var auxA) || auxA == 2 || auxA == -2 ||
                !IsNormalized(signature.Slice(CurveBytes, 4 * ScalarBytes)) ||
                !TryPublicBasis(publicA, publicKey[^1], out var publicA24, out var publicBasis))
                return false;

            return VerifyCore(message, publicKey, publicA, publicA24, in publicBasis, auxA, signature);
        }

        private static bool VerifyWithPublicBasis(ReadOnlySpan<byte> message, ReadOnlySpan<byte> publicKey,
            Fp2 publicA, Fp2 publicA24, in Basis publicBasis, ReadOnlySpan<byte> signature)
        {
            return signature[^2] >= 2 && signature[^1] >= 2 &&
                TryReadCurve(signature, out var auxA) && auxA != 2 && auxA != -2 &&
                IsNormalized(signature.Slice(CurveBytes, 4 * ScalarBytes)) &&
                VerifyCore(message, publicKey, publicA, publicA24, in publicBasis, auxA, signature);
        }

        private static bool VerifyCore(ReadOnlySpan<byte> message, ReadOnlySpan<byte> publicKey,
            Fp2 publicA, Fp2 publicA24, in Basis publicBasis, Fp2 auxA, ReadOnlySpan<byte> signature)
        {
            var matrix = signature.Slice(CurveBytes, 4 * ScalarBytes);
            var challenge = signature.Slice(CurveBytes + matrix.Length, ChallengeBytes);
            if (!TryComputeBases(publicA, publicA24, in publicBasis, auxA, signature[^2], signature[^1],
                    BinaryPrimitives.ReadUInt128LittleEndian(challenge),
                    ReadScalar(matrix, 0), ReadScalar(matrix, 1), ReadScalar(matrix, 2), ReadScalar(matrix, 3),
                    out var challengeA, out var challengeBasis, out var auxBasis) ||
                !TryCommitment(challengeA, challengeBasis, auxA, auxBasis, out var commitmentA))
                return false;

            // The transcript includes the little-endian Montgomery A coefficient.
            Span<byte> encoded = stackalloc byte[CurveBytes];
            commitmentA.Real.Write(encoded[..FieldBytes]);
            commitmentA.Imaginary.Write(encoded[FieldBytes..]);
            var hash = ShakePool.RentShake256();
            hash.BlockUpdate("SQI"u8);
            hash.BlockUpdate(publicKey);
            hash.BlockUpdate(encoded);
            hash.BlockUpdate(message);
            Span<byte> expected = stackalloc byte[ChallengeBytes];
            hash.OutputFinal(expected);
            return CryptographicOperations.FixedTimeEquals(challenge, expected);
        }

        private static BigInteger ReadInteger(ReadOnlySpan<byte> input) => new(input, isUnsigned: true);

        private static Scalar ReadScalar(ReadOnlySpan<byte> matrix, int index) =>
            Scalar.Read(matrix.Slice(index * ScalarBytes, ScalarBytes));

        private static bool TryReadCurve(ReadOnlySpan<byte> input, out Fp2 curve)
        {
            curve = default;
            if (!Fp.TryRead(input[..FieldBytes], out var re) ||
                !Fp.TryRead(input.Slice(FieldBytes, FieldBytes), out var im))
                return false;
            curve = new(re, im);
            return true;
        }

        // NormalizeMatrix selects one of M and -M modulo 2^(ResponseBits + 2).
        // Skip entries equal to their own negation until the sign is determined.
        private static bool IsNormalized(ReadOnlySpan<byte> matrix)
        {
            Scalar mid = new(0, 0, 0, 1UL << (ResponseBits + 1 - 192));
            Scalar bound = mid.ShiftLeft1();
            var normalized = false;
            for (var i = 0; i < 4; i++)
            {
                var scalar = ReadScalar(matrix, i);
                if (scalar >= bound || (!normalized && scalar > mid))
                    return false;
                normalized |= !scalar.IsZero && scalar < mid;
            }
            return normalized;
        }

        // Unsigned 256-bit integer for 25-byte (200-bit) response matrix scalars.
        private readonly record struct Scalar(ulong L0, ulong L1, ulong L2, ulong L3) : IComparable<Scalar>
        {
            public bool IsZero => (L0 | L1 | L2 | L3) == 0;
            public bool IsOne => L0 == 1 && (L1 | L2 | L3) == 0;
            public bool IsEven => (L0 & 1) == 0;

            public static Scalar Read(ReadOnlySpan<byte> input) => new(
                BinaryPrimitives.ReadUInt64LittleEndian(input),
                BinaryPrimitives.ReadUInt64LittleEndian(input[8..]),
                BinaryPrimitives.ReadUInt64LittleEndian(input[16..]),
                input[24]);

            public int CompareTo(Scalar other)
            {
                if (L3 != other.L3) return L3.CompareTo(other.L3);
                if (L2 != other.L2) return L2.CompareTo(other.L2);
                if (L1 != other.L1) return L1.CompareTo(other.L1);
                return L0.CompareTo(other.L0);
            }

            public static bool operator <(Scalar a, Scalar b) => a.CompareTo(b) < 0;
            public static bool operator >(Scalar a, Scalar b) => a.CompareTo(b) > 0;
            public static bool operator <=(Scalar a, Scalar b) => a.CompareTo(b) <= 0;
            public static bool operator >=(Scalar a, Scalar b) => a.CompareTo(b) >= 0;

            public Scalar ShiftLeft1() => new(
                L0 << 1,
                (L1 << 1) | (L0 >> 63),
                (L2 << 1) | (L1 >> 63),
                (L3 << 1) | (L2 >> 63));

            public Scalar ShiftLeft2() => new(
                L0 << 2,
                (L1 << 2) | (L0 >> 62),
                (L2 << 2) | (L1 >> 62),
                (L3 << 2) | (L2 >> 62));

            public Scalar ShiftRight1() => new(
                (L0 >> 1) | (L1 << 63),
                (L1 >> 1) | (L2 << 63),
                (L2 >> 1) | (L3 << 63),
                L3 >> 1);

            public static Scalar operator -(Scalar a, Scalar b)
            {
                ulong d0 = a.L0 - b.L0;
                ulong borrow = a.L0 < b.L0 ? 1UL : 0UL;
                ulong t1 = a.L1 - b.L1;
                ulong d1 = t1 - borrow;
                borrow = (a.L1 < b.L1 || t1 < borrow) ? 1UL : 0UL;
                ulong t2 = a.L2 - b.L2;
                ulong d2 = t2 - borrow;
                borrow = (a.L2 < b.L2 || t2 < borrow) ? 1UL : 0UL;
                return new(d0, d1, d2, a.L3 - b.L3 - borrow);
            }

            public int BitLength
            {
                get
                {
                    if (L3 != 0) return 256 - BitOperations.LeadingZeroCount(L3);
                    if (L2 != 0) return 192 - BitOperations.LeadingZeroCount(L2);
                    if (L1 != 0) return 128 - BitOperations.LeadingZeroCount(L1);
                    return 64 - BitOperations.LeadingZeroCount(L0);
                }
            }

            public bool IsBitEven(int bit)
            {
                ulong limb = (bit >> 6) switch
                {
                    0 => L0,
                    1 => L1,
                    2 => L2,
                    _ => L3
                };
                return ((limb >> (bit & 63)) & 1) == 0;
            }
        }
    }
}
