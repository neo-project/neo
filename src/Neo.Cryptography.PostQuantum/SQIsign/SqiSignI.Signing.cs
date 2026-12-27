// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Signing.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private const int PublicKeyBytes = CurveBytes + 1;
        private const int IdealBytes = 3 * FieldBytes;
        private const int PrivateKeyBytes = PublicKeyBytes + IdealBytes + 4 * ChallengeBytes;
        private const int SignatureBytes = 200;
        private const int EntropyBytes = 48;

        /// <summary>Generates a p324_3 key pair.</summary>
        /// <remarks>Experimental. Constant-time execution and resistance to side-channel attacks have not been established.</remarks>
        [Experimental("NEOEXP001")]
        public static (byte[] PublicKey, byte[] PrivateKey) GenerateKeyPair()
        {
            Span<byte> entropy = stackalloc byte[EntropyBytes];
            try
            {
                RandomNumberGenerator.Fill(entropy);
                return GenerateKeyPair(entropy);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(entropy);
            }
        }

        internal static (byte[] PublicKey, byte[] PrivateKey) GenerateKeyPair(ReadOnlySpan<byte> entropy)
        {
            using var signer = new Signer(entropy);
            byte[] publicKey = new byte[PublicKeyBytes];
            byte[] privateKey = new byte[PrivateKeyBytes];
            try
            {
                if (!signer.Generate(publicKey, privateKey) ||
                    !privateKey.AsSpan(0, PublicKeyBytes).SequenceEqual(publicKey) || !HasSigningKeyFormat(privateKey))
                    throw new CryptographicException("SQIsign did not produce a Neo-compatible key pair.");
                return (publicKey, privateKey);
            }
            catch
            {
                CryptographicOperations.ZeroMemory(privateKey);
                throw;
            }
        }

        /// <summary>Reads the 83-byte public key at the start of a p324_3 private key.</summary>
        public static byte[] GetPublicKey(ReadOnlySpan<byte> privateKey)
        {
            if (!HasSigningKeyFormat(privateKey))
                throw new ArgumentException("Expected a Neo-compatible p324_3 private key.", nameof(privateKey));
            return privateKey[..PublicKeyBytes].ToArray();
        }

        /// <summary>Signs the supplied bytes and returns a detached p324_3 signature.</summary>
        /// <remarks>Experimental. Constant-time execution and resistance to side-channel attacks have not been established.</remarks>
        [Experimental("NEOEXP001")]
        public static byte[] Sign(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message)
        {
            Span<byte> entropy = stackalloc byte[EntropyBytes];
            try
            {
                RandomNumberGenerator.Fill(entropy);
                return Sign(privateKey, message, entropy);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(entropy);
            }
        }

        internal static byte[] Sign(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> entropy)
        {
            if (privateKey.Length != PrivateKeyBytes)
                throw new ArgumentException($"Expected a {PrivateKeyBytes}-byte p324_3 private key.", nameof(privateKey));

            // Validate and decode the same bytes even when the caller owns a mutable buffer.
            Span<byte> encoded = stackalloc byte[PrivateKeyBytes];
            try
            {
                privateKey.CopyTo(encoded);
                if (!HasSigningKeyFormat(encoded))
                    throw new ArgumentException("Expected a Neo-compatible p324_3 private key.", nameof(privateKey));
                using var signer = new Signer(entropy);
                byte[] signature = new byte[SignatureBytes];
                if (!signer.SignMessage(encoded, message, signature) ||
                    !Verify(message, encoded[..PublicKeyBytes], signature))
                    throw new CryptographicException("SQIsign did not produce a Neo-compatible signature.");
                return signature;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encoded);
            }
        }

        // Keep the reference signer isolated from the public-data verifier. Each operation owns
        // its parameter buffers, random streams and scratch state. The private routines in SQIsign/
        // follow the upstream names, limb widths and argument order for comparison with p324_3.
        private sealed partial class Signer
        {
            public bool Generate(Span<byte> publicKey, Span<byte> privateKey)
            {
                Span<PublicKeyData> pk = stackalloc PublicKeyData[1];
                Span<SecretKeyData> sk = stackalloc SecretKeyData[1];
                try
                {
                    pk.Clear();
                    sk.Clear();
                    SecretKeyInit(sk);
                    if (GenerateCore(pk, sk) == 0) return false;
                    SecretKeyToBytes(privateKey, sk, pk);
                    PublicKeyToBytes(publicKey, pk);
                    return true;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(sk));
                }
            }

            public bool SignMessage(Span<byte> encoded, ReadOnlySpan<byte> message, Span<byte> signature)
            {
                Span<PublicKeyData> pk = stackalloc PublicKeyData[1];
                Span<SecretKeyData> sk = stackalloc SecretKeyData[1];
                Span<SignatureData> sig = stackalloc SignatureData[1];
                try
                {
                    pk.Clear();
                    sk.Clear();
                    sig.Clear();
                    SecretKeyInit(sk);
                    SecretKeyFromBytes(sk, pk, encoded);
                    if (SignCore(sig, pk, sk, message) == 0) return false;
                    SignatureToBytes(signature, sig);
                    return true;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(sk));
                }
            }

            private const int ThresholdParam = 29;
            private const int ExtractWParam = 2 * ThresholdParam + 3;

            private static int CountLeadingRedundantSignBits(long value) =>
                BitOperations.LeadingZeroCount((ulong)(value ^ (value >> 63))) - 1;

            private static ref byte Advance(ref Span<byte> span)
            {
                ref byte value = ref span[0];
                span = span[1..];
                return ref value;
            }
        }

        private static bool HasSigningKeyFormat(ReadOnlySpan<byte> privateKey)
        {
            if (privateKey.Length != PrivateKeyBytes) return false;

            var key = privateKey[..PublicKeyBytes];
            byte hint = key[^1];
            if (hint < 2 || !TryReadCurve(key, out var curve) ||
                curve.IsZero || curve == 2 || curve == -2 ||
                curve.IsSquare() != ((hint & 1) != 0) ||
                !TryBasis(curve, hint, ChallengeOrderBits, out var basis))
                return false;

            var a24 = A24(curve);
            return HasChallengeOrder(basis.P, a24) && HasChallengeOrder(basis.Q, a24) &&
                HasChallengeOrder(basis.PmQ, a24) && !basis.PmQ.X.IsZero &&
                IsSigningIdeal(privateKey.Slice(PublicKeyBytes, IdealBytes)) &&
                IsSigningBasis(privateKey[(PublicKeyBytes + IdealBytes)..]);
        }

        private static bool IsSigningIdeal(ReadOnlySpan<byte> ideal)
        {
            var norm = ReadInteger(ideal[..FieldBytes]);
            var x = ReadInteger(ideal.Slice(FieldBytes, FieldBytes));
            var y = ReadInteger(ideal[(2 * FieldBytes)..]);
            if (norm <= 1 || norm.IsEven || x >= norm || y >= norm) return false;

            // The norm of the encoded basis element (2x + (2y + 1)i + j) / 2
            // must be a multiple of the ideal norm before lattice sampling.
            var real = x << 1;
            var imaginary = (y << 1) + 1;
            return ((real * real + imaginary * imaginary + s_prime) % (norm << 2)).IsZero;
        }

        private static bool IsSigningBasis(ReadOnlySpan<byte> matrix)
        {
            // A basis change modulo 2^128 is invertible exactly when the determinant is odd.
            int parity = (matrix[0] & matrix[3 * ChallengeBytes]) ^ (matrix[ChallengeBytes] & matrix[2 * ChallengeBytes]);
            if ((parity & 1) == 0) return false;

            // Match IbzMat2x2Normalize at key generation. Zero and 2^127 are their own negatives.
            var half = UInt128.One << 127;
            for (int offset = 0; offset < matrix.Length; offset += ChallengeBytes)
            {
                var entry = BinaryPrimitives.ReadUInt128LittleEndian(matrix[offset..]);
                if (entry != 0 && entry != half) return entry < half;
            }
            return false;
        }
    }
}
