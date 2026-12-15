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

using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Pqc.Crypto.Falcon;
using System;

namespace Neo.Cryptography.PostQuantum
{
    /// <summary>Fixed-encoding ML-DSA-65 and Falcon-padded-1024 signature verification.</summary>
    public static class LatticeSignatures
    {
        /// <summary>
        /// Verifies an ML-DSA-65 signature over a 32-byte digest with an empty context.
        /// </summary>
        public static bool VerifyMLDsa65(byte[] digest, byte[] pubkey, byte[] signature)
        {
            if (digest is not { Length: 32 } || pubkey is not { Length: 1952 } ||
                signature is not { Length: 3309 })
                return false;

            var parameters = MLDsaParameters.ml_dsa_65;
            var verifier = new MLDsaSigner(parameters, true);
            verifier.Init(false, MLDsaPublicKeyParameters.FromEncoding(parameters, pubkey));
            verifier.BlockUpdate(digest);
            return verifier.VerifySignature(signature);
        }

        /// <summary>
        /// Verifies a Falcon-padded-1024 signature over a 32-byte digest.
        /// </summary>
        public static bool VerifyFalconPadded1024(byte[] digest, byte[] pubkey, byte[] signature)
        {
            if (digest is not { Length: 32 } || pubkey is not { Length: 1793 } ||
                signature is not { Length: 1280 } || pubkey[0] != 0x0a || signature[0] != 0x3a)
                return false;

            // Each of the 1024 coefficients ends in a one bit and uses at least nine bits.
            // Strip only whole zero bytes after the compressed signature, past the 40-byte nonce.
            var compressed = signature.AsSpan().TrimEnd((byte)0);
            if (compressed.Length < 1 + 40 + 1024 * 9 / 8)
                return false;

            var verifier = new FalconSigner();
            verifier.Init(false, new FalconPublicKeyParameters(FalconParameters.falcon_1024, pubkey[1..]));
            return verifier.VerifySignature(digest, compressed.ToArray());
        }
    }
}
