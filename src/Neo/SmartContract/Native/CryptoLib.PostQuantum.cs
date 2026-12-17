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

using Neo.Cryptography.PostQuantum;
using System;

namespace Neo.SmartContract.Native
{
    partial class CryptoLib
    {
        /// <summary>
        /// Verifies a Falcon-padded-1024 signature over a 32-byte digest.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 16)]
        public static bool VerifyWithFalconPadded1024(byte[] digest, ReadOnlyMemory<byte> pubkey, byte[] signature)
            => LatticeSignatures.VerifyFalconPadded1024(digest, pubkey.ToArray(), signature);

        /// <summary>
        /// Verifies an SQIsign-I (p324_3) signature over a 32-byte digest.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 22)]
        public static bool VerifyWithSQIsignI(byte[] digest, ReadOnlyMemory<byte> pubkey, byte[] signature)
            => SqiSignI.Verify(digest, pubkey.Span, signature);

        /// <summary>
        /// Verifies a UOV-Is-pkc signature over a 32-byte digest using the compressed public key.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 19)]
        public static bool VerifyWithUovIsPkc(byte[] digest, ReadOnlyMemory<byte> pubkey, byte[] signature)
            => UovIsPkc.Verify(digest, pubkey.Span, signature);
    }
}
