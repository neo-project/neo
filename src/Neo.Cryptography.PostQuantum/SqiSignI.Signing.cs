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
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private const int PublicKeyBytes = CurveBytes + 1;
        private const int PrivateKeyBytes = 270;
        private const int SignatureBytes = 200;

        /// <summary>Generates a p324_3 key pair using the optional SQIsign reference library.</summary>
        /// <exception cref="PlatformNotSupportedException">The reference signer is unavailable.</exception>
        public static (byte[] PublicKey, byte[] PrivateKey) GenerateKeyPair()
        {
            byte[] publicKey = new byte[PublicKeyBytes];
            byte[] privateKey = new byte[PrivateKeyBytes];
            try
            {
                if (KeyPairNative(ref publicKey[0], ref privateKey[0]) != 0 ||
                    !privateKey.AsSpan(0, PublicKeyBytes).SequenceEqual(publicKey) || !HasSigningKeyFormat(privateKey))
                    throw new CryptographicException("SQIsign did not produce a Neo-compatible key pair.");
                return (publicKey, privateKey);
            }
            catch (Exception ex)
            {
                CryptographicOperations.ZeroMemory(privateKey);
                if (IsUnavailable(ex)) throw new PlatformNotSupportedException(MissingSigner, ex);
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

        /// <summary>Signs the supplied message using the optional SQIsign reference library.</summary>
        /// <exception cref="PlatformNotSupportedException">The reference signer is unavailable.</exception>
        public static byte[] Sign(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message)
        {
            var publicKey = GetPublicKey(privateKey);
            byte[] signature = new byte[SignatureBytes];
            // The C API needs a valid pointer even for a zero-length message.
            ReadOnlySpan<byte> input = message.IsEmpty ? "\0"u8 : message;
            try
            {
                int result = SignNative(ref signature[0], out ulong length,
                    in MemoryMarshal.GetReference(input), (ulong)message.Length, in MemoryMarshal.GetReference(privateKey));
                // The reference signer can produce fallback hints outside Neo's direct-hint profile.
                if (result != 0 || length != SignatureBytes || !Verify(message, publicKey, signature))
                    throw new CryptographicException("SQIsign did not produce a Neo-compatible signature.");
                return signature;
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                throw new PlatformNotSupportedException(MissingSigner, ex);
            }
        }

        private static bool HasSigningKeyFormat(ReadOnlySpan<byte> privateKey)
        {
            if (privateKey.Length != PrivateKeyBytes) return false;

            // The p324_3 encoding places the nonzero ideal norm immediately after the public key.
            Span<byte> zero = stackalloc byte[FieldBytes];
            zero.Clear();
            if (CryptographicOperations.FixedTimeEquals(privateKey.Slice(PublicKeyBytes, FieldBytes), zero))
                return false;

            var key = privateKey[..PublicKeyBytes];
            return key[^1] >= 2 && TryReadCurve(key, out var curve) && IsPublicCurve(curve) &&
                TryPublicBasis(curve, key[^1], out _, out _);
        }

        private static bool IsUnavailable(Exception ex)
            => ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

        // Only key generation and signing load the optional reference library.
        private const string MissingSigner = "SQIsign-I signing requires the p324_3 reference library built with ENABLE_SIGN.";
        private const string SignerLibrary = "sqisign_p324_3";
        private const string SignerPrefix = "sqisign_p324_3_ref_sqisign_";

        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        [DllImport(SignerLibrary, EntryPoint = SignerPrefix + "keypair", CallingConvention = CallingConvention.Cdecl)]
        private static extern int KeyPairNative(ref byte publicKey, ref byte privateKey);

        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        [DllImport(SignerLibrary, EntryPoint = SignerPrefix + "sign_signature", CallingConvention = CallingConvention.Cdecl)]
        private static extern int SignNative(ref byte signature, out ulong length, in byte message,
            ulong messageLength, in byte privateKey);
    }
}
