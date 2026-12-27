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
        internal const int SignatureSize = 1280;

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
            => [0x0a, .. ReadFalconPrivateKey(privateKey).GetPublicKey()];

        /// <summary>Signs the supplied message bytes and returns a detached 1,280-byte Falcon-padded-1024 signature.</summary>
        public static byte[] Sign(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message)
        {
            var key = ReadFalconPrivateKey(privateKey);
            var signer = new FalconSigner();
            signer.Init(true, key);
            byte[] input = message.ToArray();
            // A compressed signature that does not fit must be resampled with fresh randomness.
            for (int attempt = 0; attempt < 16; attempt++)
            {
                byte[] signature = signer.GenerateSignature(input);
                if (signature.Length > SignatureSize) continue;
                Array.Resize(ref signature, SignatureSize);
                return signature;
            }
            throw new CryptographicException("Failed to produce a padded Falcon-1024 signature in 16 attempts.");
        }

        /// <summary>Verifies a detached Falcon-padded-1024 signature over the supplied bytes.</summary>
        public static bool Verify(ReadOnlySpan<byte> message, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature)
            => LatticeSignatures.VerifyFalconPadded1024(message.ToArray(), publicKey, signature);

        private static FalconPrivateKeyParameters ReadFalconPrivateKey(ReadOnlySpan<byte> privateKey)
        {
            byte[] encoded = privateKey.ToArray();
            try
            {
                if (PqcPrivateKeyFactory.CreateKey(encoded) is FalconPrivateKeyParameters key &&
                    key.Parameters == FalconParameters.falcon_1024 && key.GetPublicKey() is { Length: 1792 })
                    return key;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidCastException)
            {
                throw new ArgumentException("Invalid Falcon-1024 PKCS#8 private key.", nameof(privateKey), ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encoded);
            }
            throw new ArgumentException("Expected a Falcon-1024 PKCS#8 private key with a public key.", nameof(privateKey));
        }
    }
}
