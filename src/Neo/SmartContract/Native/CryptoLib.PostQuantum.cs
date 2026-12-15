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

namespace Neo.SmartContract.Native
{
    partial class CryptoLib
    {
        /// <summary>
        /// Verifies an ML-DSA-65 signature over a 32-byte digest with an empty context.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 20)]
        public static bool VerifyWithMLDsa65(byte[] digest, byte[] pubkey, byte[] signature)
            => LatticeSignatures.VerifyMLDsa65(digest, pubkey, signature);

        /// <summary>
        /// Verifies a Falcon-padded-1024 signature over a 32-byte digest.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 18)]
        public static bool VerifyWithFalconPadded1024(byte[] digest, byte[] pubkey, byte[] signature)
            => LatticeSignatures.VerifyFalconPadded1024(digest, pubkey, signature);

        /// <summary>
        /// Verifies an SQIsign-I (p324_3) signature over a 32-byte digest.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 23)]
        public static bool VerifyWithSQIsignI(byte[] digest, byte[] pubkey, byte[] signature)
            => SqiSignI.Verify(digest, pubkey, signature);
    }
}
