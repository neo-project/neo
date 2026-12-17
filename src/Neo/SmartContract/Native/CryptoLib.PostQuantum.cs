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
        /// The largest message the post-quantum verifiers accept. This is a consensus rule, so every
        /// Neo client has to reject longer messages alike.
        /// </summary>
        internal const int MaxPostQuantumMessageBytes = 4096;

        /// <summary>
        /// Verifies a Falcon-padded-1024 signature over a message of at most 4096 bytes.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 15)]
        public static bool VerifyWithFalconPadded1024(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> pubkey, ReadOnlyMemory<byte> signature)
            => message.Length <= MaxPostQuantumMessageBytes &&
                LatticeSignatures.VerifyFalconPadded1024(message, pubkey.Span, signature.Span);

        /// <summary>
        /// Verifies an SQIsign-I (p324_3) signature over a message of at most 4096 bytes.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 21)]
        public static bool VerifyWithSQIsignI(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> pubkey, ReadOnlyMemory<byte> signature)
            => message.Length <= MaxPostQuantumMessageBytes &&
                SqiSignI.Verify(message.Span, pubkey.Span, signature.Span);

        /// <summary>
        /// Verifies a UOV-Is-pkc signature over a message of at most 4096 bytes using the compressed public key.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = 1 << 15)]
        public static bool VerifyWithUovIsPkc(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> pubkey, ReadOnlyMemory<byte> signature)
            => message.Length <= MaxPostQuantumMessageBytes &&
                UovIsPkc.Verify(message.Span, pubkey.Span, signature.Span);
    }
}
