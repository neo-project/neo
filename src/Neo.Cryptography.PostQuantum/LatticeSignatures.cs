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
            // Bouncy Castle takes whole arrays. A VM slice may share its backing array with other data.
            var wholeMessage = MemoryMarshal.TryGetArray(message, out var segment) && segment.Count == segment.Array!.Length
                ? segment.Array
                : null;
            return VerifyCore(message.Span, pubkey, signature, wholeMessage);
        }

        internal static bool VerifyCore(ReadOnlySpan<byte> message, ReadOnlySpan<byte> pubkey,
            ReadOnlySpan<byte> signature, byte[]? wholeMessage = null)
        {
            if (signature.Length != FalconPadded1024.SignatureSize || signature[0] != 0x3a || !IsValidPublicKey(pubkey))
                return false;

            // Each of the 1024 coefficients ends in a one bit and uses at least nine bits.
            // Strip only whole zero bytes after the compressed signature, past the 40-byte nonce.
            var compressed = signature.TrimEnd((byte)0);
            if (compressed.Length < 1 + 40 + 1024 * 9 / 8)
                return false;

            var verifier = new FalconSigner();
            verifier.Init(false, new FalconPublicKeyParameters(FalconParameters.falcon_1024, pubkey[1..].ToArray()));
            return verifier.VerifySignature(wholeMessage ?? message.ToArray(), compressed.ToArray());
        }

        // Reject out-of-range coefficients before allocating FalconSigner / NTT buffers.
        // 1,024 unsigned 14-bit coefficients fill 1,792 bytes (256 x 7-byte groups), MSB first.
        // For c in [0, 16383], c >= 12289 iff ((c + 4095) & 0x4000) != 0.
        internal static bool IsValidPublicKey(ReadOnlySpan<byte> pubkey)
        {
            if (pubkey.Length != 1793 || pubkey[0] != 0x0a)
                return false;

            var body = pubkey[1..];
            for (int i = 0; i < body.Length; i += 7)
            {
                int b0 = body[i], b1 = body[i + 1], b2 = body[i + 2], b3 = body[i + 3],
                    b4 = body[i + 4], b5 = body[i + 5], b6 = body[i + 6];
                int c0 = (b0 << 6) | (b1 >> 2);
                int c1 = ((b1 & 0x03) << 12) | (b2 << 4) | (b3 >> 4);
                int c2 = ((b3 & 0x0f) << 10) | (b4 << 2) | (b5 >> 6);
                int c3 = ((b5 & 0x3f) << 8) | b6;
                if ((((c0 + 4095) | (c1 + 4095) | (c2 + 4095) | (c3 + 4095)) & 0x4000) != 0)
                    return false;
            }
            return true;
        }
    }
}
