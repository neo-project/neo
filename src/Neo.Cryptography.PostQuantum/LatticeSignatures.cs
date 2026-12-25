// Copyright (C) 2015-2026 The Neo Project.
//
// LatticeSignatures.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Org.BouncyCastle.Pqc.Crypto.Falcon;
using System;
using System.Runtime.InteropServices;

namespace Neo.Cryptography.PostQuantum
{
    /// <summary>Fixed-encoding Falcon-padded-1024 signature verification.</summary>
    public static class LatticeSignatures
    {
        /// <summary>
        /// Verifies a Falcon-padded-1024 signature over a message of any length.
        /// </summary>
        public static bool VerifyFalconPadded1024(byte[] message, byte[] pubkey, byte[] signature)
            => message is not null && VerifyFalconPadded1024(message, pubkey.AsSpan(), signature);

        /// <summary>
        /// Verifies a Falcon-padded-1024 signature over a message of any length.
        /// </summary>
        public static bool VerifyFalconPadded1024(ReadOnlyMemory<byte> message, ReadOnlySpan<byte> pubkey, ReadOnlySpan<byte> signature)
        {
            if (pubkey.Length != 1793 || signature.Length != 1280 || pubkey[0] != 0x0a || signature[0] != 0x3a)
                return false;

            // Each of the 1024 coefficients ends in a one bit and uses at least nine bits.
            // Strip only whole zero bytes after the compressed signature, past the 40-byte nonce.
            var compressed = signature.TrimEnd((byte)0);
            if (compressed.Length < 1 + 40 + 1024 * 9 / 8)
                return false;

            var verifier = new FalconSigner();
            verifier.Init(false, new FalconPublicKeyParameters(FalconParameters.falcon_1024, pubkey[1..].ToArray()));
            // Bouncy Castle takes whole arrays. A VM slice may share its backing array with other data.
            var input = MemoryMarshal.TryGetArray(message, out var segment) && segment.Count == segment.Array!.Length
                ? segment.Array
                : message.ToArray();
            return verifier.VerifySignature(input, compressed.ToArray());
        }
    }
}
