// Copyright (C) 2015-2026 The Neo Project.
//
// PreverifiedMultiSignature.cs file belongs to the neo project and is free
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
    internal sealed class PreverifiedMultiSignature : PreverifiedWitness
    {
        private readonly int _m;
        private readonly int _n;
        private readonly OpCode _mOpcode;
        private readonly OpCode _nOpcode;

        public PreverifiedMultiSignature(UInt160 account, Witness witness, int m, int n)
            : base(account, witness)
        {
            var script = witness.VerificationScript.Span;
            _m = m;
            _n = n;
            _mOpcode = (OpCode)script[0];
            var mLength = _mOpcode == OpCode.PUSHINT8 ? 2 : _mOpcode == OpCode.PUSHINT16 ? 3 : 1;
            _nOpcode = (OpCode)script[mLength + n * 35];
        }

        protected override (long OpcodeFee, int SignatureCount) GetOpcodeFee(long[] prices) =>
            (prices[(byte)OpCode.PUSHDATA1] * (_m + _n) + prices[(byte)_mOpcode]
                + prices[(byte)_nOpcode] + prices[(byte)OpCode.SYSCALL], _n);
    }
}
