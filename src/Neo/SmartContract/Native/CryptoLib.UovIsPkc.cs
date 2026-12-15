// Copyright (C) 2015-2026 The Neo Project.
//
// CryptoLib.UovIsPkc.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Runtime.InteropServices;

namespace Neo.SmartContract.Native
{
    partial class CryptoLib
    {
        /// <summary>
        /// Verifies a UOV-Is-pkc signature over a 32-byte digest using the compressed public key.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 15)]
        public static bool VerifyWithUovIsPkc(byte[] digest, byte[] pubkey, byte[] signature)
        {
            if (digest is not { Length: PostQuantumDigestSize } || pubkey is not { Length: 66576 } ||
                signature is not { Length: 96 })
                return false;

            int result = VerifyUovIsPkc(in digest[0], (nuint)digest.Length, in pubkey[0], (nuint)pubkey.Length,
                in signature[0], (nuint)signature.Length);
            return result switch
            {
                0 => true,
                -1 => false,
                _ => throw new InvalidOperationException($"UOV-Is-pkc verification returned {result}.")
            };
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        [DllImport("uov_is_pkc", EntryPoint = "uov_is_pkc_verify", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int VerifyUovIsPkc(in byte digest, nuint digestLength, in byte pubkey,
            nuint pubkeyLength, in byte signature, nuint signatureLength);
    }
}
