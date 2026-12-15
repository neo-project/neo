// Copyright (C) 2015-2026 The Neo Project.
//
// CryptoLib.PostQuantum.cs file belongs to the neo project and is free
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
using System.Runtime.InteropServices;

namespace Neo.SmartContract.Native
{
    partial class CryptoLib
    {
        private const int PostQuantumDigestSize = 32;
        private const string SQIsignLibrary = "neo_sqisign_i";

        /// <summary>
        /// Verifies an ML-DSA-65 signature over a 32-byte digest with an empty context.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 20)]
        public static bool VerifyWithMLDsa65(byte[] digest, byte[] pubkey, byte[] signature)
        {
            if (digest is not { Length: PostQuantumDigestSize } || pubkey is not { Length: 1952 } ||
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
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 18)]
        public static bool VerifyWithFalconPadded1024(byte[] digest, byte[] pubkey, byte[] signature)
        {
            if (digest is not { Length: PostQuantumDigestSize } || pubkey is not { Length: 1793 } ||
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

        /// <summary>
        /// Verifies an SQIsign-I (p324_3) signature over a 32-byte digest.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 23)]
        public static bool VerifyWithSQIsignI(byte[] digest, byte[] pubkey, byte[] signature)
        {
            if (digest is not { Length: PostQuantumDigestSize } || pubkey is not { Length: 83 } ||
                signature is not { Length: 200 })
                return false;

            // Direct basis hints exclude the reference implementation's search mode.
            if (pubkey[^1] < 2 || signature[^2] < 2 || signature[^1] < 2 ||
                !IsCanonicalSQIsignCurve(pubkey) || !IsCanonicalSQIsignCurve(signature))
                return false;

            int valid = ValidateSQIsignKey(in pubkey[0]);
            if (valid == 0) return false;
            if (valid != 1) throw new InvalidOperationException($"SQIsign-I key validation returned {valid}.");

            int result = VerifySQIsign(in signature[0], (ulong)signature.Length, in digest[0],
                (ulong)digest.Length, in pubkey[0]);
            return CheckVerificationResult(result, "SQIsign-I");
        }

        // Both native verifiers distinguish an invalid signature from a provider error.
        internal static bool CheckVerificationResult(int result, string algorithm)
        {
            if (result == 0) return true;
            if (result == -1) return false;
            throw new InvalidOperationException($"{algorithm} verification returned {result}.");
        }

        private static bool IsCanonicalSQIsignCurve(ReadOnlySpan<byte> encoding)
        {
            const int FieldSize = 41;
            // Both little-endian components must be strictly below 3 * 2^324 - 1.
            static bool IsCanonicalField(ReadOnlySpan<byte> field) =>
                field[^1] < 0x2f || (field[^1] == 0x2f && field[..^1].ContainsAnyExcept((byte)0xff));

            return IsCanonicalField(encoding[..FieldSize]) && IsCanonicalField(encoding.Slice(FieldSize, FieldSize));
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        [DllImport(SQIsignLibrary, EntryPoint = "neo_sqisign_validate", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int ValidateSQIsignKey(in byte pubkey);

        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        [DllImport(SQIsignLibrary, EntryPoint = "sqisign_p324_3_ref_sqisign_verify", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int VerifySQIsign(in byte signature, ulong signatureLength, in byte digest,
            ulong digestLength, in byte pubkey);
    }
}
