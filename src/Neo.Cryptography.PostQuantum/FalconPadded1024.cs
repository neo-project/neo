// Copyright (C) 2015-2026 The Neo Project.
//
// FalconPadded1024.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.BC;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Pqc.Crypto.Falcon;
using Org.BouncyCastle.Pqc.Crypto.Utilities;
using Org.BouncyCastle.Security;
using System;
using System.IO;
using System.Security.Cryptography;

namespace Neo.Cryptography.PostQuantum
{
    /// <summary>Off-chain signing for the Falcon-padded-1024 encoding used by <see cref="LatticeSignatures"/>.</summary>
    public static class FalconPadded1024
    {
        /// <summary>The size of a padded signature in bytes.</summary>
        public const int SignatureSize = 1280;

        /// <summary>Checks the public key prefix, size and coefficient encoding.</summary>
        public static bool IsValidPublicKey(ReadOnlySpan<byte> publicKey) => LatticeSignatures.IsValidPublicKey(publicKey);

        /// <summary>
        /// Generates a Falcon-1024 key pair. The public key includes the 0x0a prefix.
        /// The private key is Bouncy Castle's unencrypted PKCS#8 encoding, including the public key.
        /// </summary>
        public static (byte[] PublicKey, byte[] PrivateKey) GenerateKeyPair()
        {
            var generator = new FalconKeyPairGenerator();
            generator.Init(new FalconKeyGenerationParameters(new SecureRandom(), FalconParameters.falcon_1024));
            var pair = generator.GenerateKeyPair();
            byte[] publicKey = [0x0a, .. ((FalconPublicKeyParameters)pair.Public).GetEncoded()];
            return (publicKey, PqcPrivateKeyInfoFactory.CreatePrivateKeyInfo(pair.Private).GetDerEncoded());
        }

        /// <summary>Reads the prefixed public key from a Falcon-1024 PKCS#8 private key.</summary>
        public static byte[] GetPublicKey(ReadOnlySpan<byte> privateKey)
        {
            ReadFalconPrivateKey(privateKey, out var publicKey);
            return publicKey;
        }

        /// <summary>Signs the supplied message bytes and returns a detached 1,280-byte Falcon-padded-1024 signature.</summary>
        public static byte[] Sign(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message)
        {
            var key = ReadFalconPrivateKey(privateKey, out var publicKey);
            var signer = new FalconSigner();
            signer.Init(true, PqcPrivateKeyFactory.CreateKey(key));
            byte[] input = message.ToArray();
            // A compressed signature that does not fit must be resampled with fresh randomness.
            for (int attempt = 0; attempt < 16; attempt++)
            {
                byte[] signature;
                try
                {
                    signature = signer.GenerateSignature(input);
                }
                catch (InvalidOperationException ex)
                {
                    throw new CryptographicException("Falcon-1024 signing failed.", ex);
                }

                if (signature.Length > SignatureSize) continue;
                Array.Resize(ref signature, SignatureSize);
                if (!Verify(input, publicKey, signature))
                    throw new CryptographicException("The Falcon-1024 signature does not match the embedded public key.");
                return signature;
            }
            throw new CryptographicException("Failed to produce a padded Falcon-1024 signature in 16 attempts.");
        }

        /// <summary>Verifies a detached Falcon-padded-1024 signature over the supplied bytes.</summary>
        public static bool Verify(ReadOnlySpan<byte> message, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature)
            => LatticeSignatures.VerifyCore(message, publicKey, signature);

        /// <summary>Verifies a detached signature without copying a complete message array.</summary>
        public static bool Verify(byte[] message, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature)
            => message is not null && LatticeSignatures.VerifyFalconPadded1024(message, publicKey, signature);

        private static PrivateKeyInfo ReadFalconPrivateKey(ReadOnlySpan<byte> privateKey, out byte[] publicKey)
        {
            byte[] encoded = privateKey.ToArray();
            try
            {
                var info = PrivateKeyInfo.GetInstance(encoded);
                // Bouncy Castle encodes version 1 followed by the three Falcon-1024 components f, g and F.
                if (info?.PrivateKeyAlgorithm.Algorithm.Equals(BCObjectIdentifiers.falcon_1024) == true &&
                    info.PublicKey is { PadBits: 0 } pk && pk.GetBytesLength() == 1792 &&
                    info.ParsePrivateKey() is Asn1Sequence { Count: 4 } fields &&
                    fields[0] is DerInteger version && version.HasValue(1) &&
                    fields[1] is Asn1OctetString f && f.GetOctetsLength() == 640 &&
                    fields[2] is Asn1OctetString g && g.GetOctetsLength() == 640 &&
                    fields[3] is Asn1OctetString bigF && bigF.GetOctetsLength() == 1024)
                {
                    publicKey = [0x0a, .. pk.GetOctets()];
                    if (IsValidPublicKey(publicKey)) return info;
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidCastException)
            {
                throw new ArgumentException("Invalid Falcon-1024 PKCS#8 private key.", nameof(privateKey), ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encoded);
            }
            throw new ArgumentException("Invalid Falcon-1024 PKCS#8 private key.", nameof(privateKey));
        }
    }
}
