// Copyright (C) 2015-2026 The Neo Project.
//
// PreverifiedSignature.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;

namespace Neo.Network.P2P.Payloads
{
    internal sealed class PreverifiedSignature(UInt160 account, Witness witness)
        : PreverifiedWitness(account, witness)
    {
        protected override (long OpcodeFee, int SignatureCount) GetOpcodeFee(long[] prices) =>
            (prices[(byte)OpCode.PUSHDATA1] * 2 + prices[(byte)OpCode.SYSCALL], 1);
    }
}
