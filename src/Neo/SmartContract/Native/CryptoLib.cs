// Copyright (C) 2015-2026 The Neo Project.
//
// CryptoLib.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Org.BouncyCastle.Crypto.Parameters;
using System;
using System.Collections.Generic;
using Ed25519Algorithm = Org.BouncyCastle.Math.EC.Rfc8032.Ed25519.Algorithm;

namespace Neo.SmartContract.Native
{
    /// <summary>
    /// A native contract library that provides cryptographic algorithms.
    /// </summary>
    public sealed partial class CryptoLib : NativeContract
    {
        private static readonly Dictionary<NamedCurveHash, (ECCurve Curve, HashAlgorithm HashAlgorithm)> s_curves = new()
        {
            [NamedCurveHash.secp256k1SHA256] = (ECCurve.Secp256k1, HashAlgorithm.SHA256),
            [NamedCurveHash.secp256r1SHA256] = (ECCurve.Secp256r1, HashAlgorithm.SHA256),
            [NamedCurveHash.secp256k1Keccak256] = (ECCurve.Secp256k1, HashAlgorithm.Keccak256),
            [NamedCurveHash.secp256r1Keccak256] = (ECCurve.Secp256r1, HashAlgorithm.Keccak256),
        };

        internal CryptoLib() : base() { }

        // Reflection can box ReadOnlyMemory<byte>, but not ReadOnlySpan<byte>.
        // Only the memory overloads are exposed to the VM.
        [ContractMethod(Hardfork.HF_Huyao, CpuFee = 1 << 15, Name = "recoverSecp256K1")]
        private static byte[]? RecoverSecp256K1V1(ReadOnlyMemory<byte> messageHash, ReadOnlyMemory<byte> signature)
            => RecoverSecp256K1V1(messageHash.Span, signature.Span);

        /// <summary>
        /// Recovers the public key from a secp256k1 signature in a single byte array format.
        /// </summary>
        /// <param name="messageHash">The hash of the message that was signed.</param>
        /// <param name="signature">The 65-byte signature in format: r[32] + s[32] + v[1]. 64-bytes for eip-2098, where v must be 27 or 28.</param>
        /// <returns>The recovered public key in compressed format, or null if recovery fails.</returns>
        public static byte[]? RecoverSecp256K1V1(ReadOnlySpan<byte> messageHash, ReadOnlySpan<byte> signature)
        {
            try
            {
                var point = Crypto.ECRecoverInternal(signature, messageHash, checkRS: true);
                return point.EncodePoint(true);
            }
            catch
            {
                return null;
            }
        }

        [ContractMethod(Hardfork.HF_Echidna, Hardfork.HF_Huyao, CpuFee = 1 << 15, Name = "recoverSecp256K1")]
        private static byte[]? RecoverSecp256K1V0(ReadOnlyMemory<byte> messageHash, ReadOnlyMemory<byte> signature)
            => RecoverSecp256K1V0(messageHash.Span, signature.Span);

        // Compatibility only, doesn't check for R and S validity.
        public static byte[]? RecoverSecp256K1V0(ReadOnlySpan<byte> messageHash, ReadOnlySpan<byte> signature)
        {
            try
            {
                var point = Crypto.ECRecoverInternal(signature, messageHash, checkRS: false);
                return point.EncodePoint(true);
            }
            catch
            {
                return null;
            }
        }

        [ContractMethod(CpuFee = 1 << 15, Name = "ripemd160")]
        private static byte[] RIPEMD160(ReadOnlyMemory<byte> data)
            => RIPEMD160(data.Span);

        /// <summary>
        /// Computes the hash value for the specified byte array using the ripemd160 algorithm.
        /// </summary>
        /// <param name="data">The input to compute the hash code for.</param>
        /// <returns>The computed hash code.</returns>
        public static byte[] RIPEMD160(ReadOnlySpan<byte> data)
        {
            return data.RIPEMD160();
        }

        [ContractMethod(CpuFee = 1 << 15)]
        private static byte[] Sha256(ReadOnlyMemory<byte> data)
            => Sha256(data.Span);

        /// <summary>
        /// Computes the hash value for the specified byte array using the sha256 algorithm.
        /// </summary>
        /// <param name="data">The input to compute the hash code for.</param>
        /// <returns>The computed hash code.</returns>
        public static byte[] Sha256(ReadOnlySpan<byte> data)
        {
            return data.Sha256();
        }

        [ContractMethod(CpuFee = 1 << 13)]
        private static byte[] Murmur32(ReadOnlyMemory<byte> data, uint seed)
            => Murmur32(data.Span, seed);

        /// <summary>
        /// Computes the hash value for the specified byte array using the murmur32 algorithm.
        /// </summary>
        /// <param name="data">The input to compute the hash code for.</param>
        /// <param name="seed">The seed of the murmur32 hash function</param>
        /// <returns>The computed hash code.</returns>
        public static byte[] Murmur32(ReadOnlySpan<byte> data, uint seed)
        {
            Murmur32 murmur = new(seed);
            return murmur.ComputeHash(data);
        }

        [ContractMethod(Hardfork.HF_Cockatrice, CpuFee = 1 << 15)]
        private static byte[] Keccak256(ReadOnlyMemory<byte> data)
            => Keccak256(data.Span);

        /// <summary>
        /// Computes the hash value for the specified byte array using the keccak256 algorithm.
        /// </summary>
        /// <param name="data">The input to compute the hash code for.</param>
        /// <returns>Computed hash</returns>
        public static byte[] Keccak256(ReadOnlySpan<byte> data)
        {
            return data.Keccak256();
        }

        [ContractMethod(Hardfork.HF_Gorgon, CpuFee = 1 << 15, Name = "verifyWithECDsa")]
        private static bool VerifyWithECDsaV2(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> pubkey, ReadOnlyMemory<byte> signature, NamedCurveHash curveHash)
            => VerifyWithECDsaV2(message.Span, pubkey.Span, signature.Span, curveHash);

        public static bool VerifyWithECDsaV2(ReadOnlySpan<byte> message, ReadOnlySpan<byte> pubkey, ReadOnlySpan<byte> signature, NamedCurveHash curveHash)
        {
            if (!s_curves.TryGetValue(curveHash, out var ch))
                throw new NotSupportedException($"Unsupported curve or hash algorithm: {curveHash}");
            return Crypto.VerifySignature(message, signature, pubkey, ch.Curve, ch.HashAlgorithm);
        }

        [ContractMethod(Hardfork.HF_Cockatrice, Hardfork.HF_Gorgon, CpuFee = 1 << 15, Name = "verifyWithECDsa")]
        private static bool VerifyWithECDsaV1(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> pubkey, ReadOnlyMemory<byte> signature, NamedCurveHash curveHash)
            => VerifyWithECDsaV1(message.Span, pubkey.Span, signature.Span, curveHash);

        /// <summary>
        /// Verifies that a digital signature is appropriate for the provided key and message using the ECDSA algorithm.
        /// </summary>
        /// <param name="message">The signed message.</param>
        /// <param name="pubkey">The public key to be used.</param>
        /// <param name="signature">The signature to be verified.</param>
        /// <param name="curveHash">A pair of the curve to be used by the ECDSA algorithm and the hasher function to be used to hash message.</param>
        /// <returns><see langword="true"/> if the signature is valid; otherwise, <see langword="false"/>.</returns>
        public static bool VerifyWithECDsaV1(ReadOnlySpan<byte> message, ReadOnlySpan<byte> pubkey, ReadOnlySpan<byte> signature, NamedCurveHash curveHash)
        {
            try
            {
                var ch = s_curves[curveHash];
                return Crypto.VerifySignatureV0(message, signature, pubkey, ch.Curve, ch.HashAlgorithm);
            }
            catch
            {
                return false;
            }
        }

        [ContractMethod(true, Hardfork.HF_Cockatrice, CpuFee = 1 << 15, Name = "verifyWithECDsa")]
        private static bool VerifyWithECDsaV0(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> pubkey, ReadOnlyMemory<byte> signature, NamedCurveHash curve)
            => VerifyWithECDsaV0(message.Span, pubkey.Span, signature.Span, curve);

        // This is for solving the hardfork issue in https://github.com/neo-project/neo/pull/3209
        public static bool VerifyWithECDsaV0(ReadOnlySpan<byte> message, ReadOnlySpan<byte> pubkey, ReadOnlySpan<byte> signature, NamedCurveHash curve)
        {
            if (curve != NamedCurveHash.secp256k1SHA256 && curve != NamedCurveHash.secp256r1SHA256)
                throw new ArgumentOutOfRangeException(nameof(curve));

            try
            {
                return Crypto.VerifySignatureV0(message, signature, pubkey, s_curves[curve].Curve);
            }
            catch
            {
                return false;
            }
        }

        [ContractMethod(Hardfork.HF_Gorgon, CpuFee = 1 << 15, Name = "verifyWithEd25519")]
        private static bool VerifyWithEd25519V1(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> pubkey, ReadOnlyMemory<byte> signature)
            => VerifyWithEd25519V1(message.Span, pubkey.Span, signature.Span);

        public static bool VerifyWithEd25519V1(ReadOnlySpan<byte> message, ReadOnlySpan<byte> pubkey, ReadOnlySpan<byte> signature)
        {
            if (signature.Length != Ed25519.SignatureSize)
                throw new FormatException($"Signature size should be {Ed25519.SignatureSize}");

            if (pubkey.Length != Ed25519.PublicKeySize)
                throw new FormatException($"Public key size should be {Ed25519.PublicKeySize}");

            var key = new Ed25519PublicKeyParameters(pubkey);
            return key.Verify(Ed25519Algorithm.Ed25519, null, message, signature);
        }

        [ContractMethod(Hardfork.HF_Echidna, Hardfork.HF_Gorgon, CpuFee = 1 << 15, Name = "verifyWithEd25519")]
        private static bool VerifyWithEd25519V0(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> pubkey, ReadOnlyMemory<byte> signature)
            => VerifyWithEd25519V0(message.Span, pubkey.Span, signature.Span);

        /// <summary>
        /// Verifies that a digital signature is appropriate for the provided key and message using the Ed25519 algorithm.
        /// </summary>
        /// <param name="message">The signed message.</param>
        /// <param name="pubkey">The Ed25519 public key to be used.</param>
        /// <param name="signature">The signature to be verified.</param>
        /// <returns><see langword="true"/> if the signature is valid; otherwise, <see langword="false"/>.</returns>
        public static bool VerifyWithEd25519V0(ReadOnlySpan<byte> message, ReadOnlySpan<byte> pubkey, ReadOnlySpan<byte> signature)
        {
            if (signature.Length != Ed25519.SignatureSize || pubkey.Length != Ed25519.PublicKeySize)
                return false;

            try
            {
                var key = new Ed25519PublicKeyParameters(pubkey);
                return key.Verify(Ed25519Algorithm.Ed25519, null, message, signature);
            }
            catch
            {
                return false;
            }
        }
    }
}
