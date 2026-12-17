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

using Org.BouncyCastle.Crypto.Digests;
using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Neo.Cryptography.PostQuantum
{
    /// <summary>
    /// Verification for SQIsign-I (p324_3) restricted to direct basis hints. Hints 0 and 1, which the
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

        /// <summary>Verifies a detached 200-byte signature over a 32-byte digest.</summary>
        public static bool Verify(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature)
            => digest.Length == 32 && VerifyMessage(digest, publicKey, signature);

        // The p324_3 transcript accepts variable-length messages. Neo only exposes digest verification.
        internal static bool VerifyMessage(ReadOnlySpan<byte> message, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature)
        {
            if (publicKey.Length != CurveBytes + 1 || signature.Length != 200)
                return false;

            // A direct hint supplies a nonzero index in its upper seven bits.
            if (publicKey[^1] < 2 || signature[^2] < 2 || signature[^1] < 2 ||
                !TryReadCurve(publicKey, out var publicA) || !TryReadCurve(signature, out var auxA))
                return false;

            var matrix = signature.Slice(CurveBytes, 4 * ScalarBytes);
            var challenge = signature.Slice(CurveBytes + matrix.Length, ChallengeBytes);
            if (!IsNormalized(matrix) ||
                !TryComputeBases(publicA, publicKey[^1], auxA, signature[^2], signature[^1],
                    BinaryPrimitives.ReadUInt128LittleEndian(challenge),
                    ReadScalar(matrix, 0), ReadScalar(matrix, 1), ReadScalar(matrix, 2), ReadScalar(matrix, 3),
                    out var challengeA, out var challengeBasis, out var auxBasis) ||
                !TryCommitment(challengeA, challengeBasis, auxA, auxBasis, out var commitmentA))
                return false;

            // The transcript includes the little-endian Montgomery A coefficient.
            Span<byte> encoded = stackalloc byte[CurveBytes];
            encoded.Clear();
            commitmentA.Re.TryWriteBytes(encoded[..FieldBytes], out _, isUnsigned: true);
            commitmentA.Im.TryWriteBytes(encoded[FieldBytes..], out _, isUnsigned: true);
            var hash = new ShakeDigest(256);
            hash.BlockUpdate("SQI"u8);
            hash.BlockUpdate(publicKey);
            hash.BlockUpdate(encoded);
            hash.BlockUpdate(message);
            Span<byte> expected = stackalloc byte[ChallengeBytes];
            hash.OutputFinal(expected);
            return CryptographicOperations.FixedTimeEquals(challenge, expected);
        }

        private static BigInteger ReadInteger(ReadOnlySpan<byte> input) => new(input, isUnsigned: true);

        private static BigInteger ReadScalar(ReadOnlySpan<byte> matrix, int index) =>
            ReadInteger(matrix.Slice(index * ScalarBytes, ScalarBytes));

        private static bool TryReadCurve(ReadOnlySpan<byte> input, out Fp2 curve)
        {
            var re = ReadInteger(input[..FieldBytes]);
            var im = ReadInteger(input.Slice(FieldBytes, FieldBytes));
            curve = default;
            if (re >= s_prime || im >= s_prime)
                return false;
            curve = new(re, im);
            return true;
        }

        // NormalizeMatrix selects one of M and -M modulo 2^(ResponseBits + 2).
        // Skip entries equal to their own negation until the sign is determined.
        private static bool IsNormalized(ReadOnlySpan<byte> matrix)
        {
            var mid = BigInteger.One << (ResponseBits + 1);
            var bound = mid << 1;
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
    }
}
