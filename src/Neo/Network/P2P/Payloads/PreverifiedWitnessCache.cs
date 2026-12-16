// Copyright (C) 2015-2026 The Neo Project.
//
// PreverifiedWitnessCache.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;

namespace Neo.Network.P2P.Payloads
{
    internal sealed class PreverifiedWitnessCache(uint network, IPreverifiedWitness?[] entries)
    {
        private readonly uint _network = network;
        public IPreverifiedWitness?[] Entries { get; } = entries;

        public bool IsCompatible(uint network, int count) => _network == network && Entries.Length == count;
    }

    internal interface IPreverifiedWitness
    {
        bool Matches(UInt160 account, Witness? witness);
        long GetFee(ProtocolSettings settings, DataCache snapshot, uint height);
    }

    internal abstract class PreverifiedWitness(UInt160 account, Witness witness) : IPreverifiedWitness
    {
        private readonly UInt160 _account = account;
        private readonly Witness _witness = witness;

        public bool Matches(UInt160 account, Witness? witness) =>
            account == _account && ReferenceEquals(_witness, witness);

        protected abstract (long OpcodeFee, int SignatureCount) GetOpcodeFee(long[] prices);

        public long GetFee(ProtocolSettings settings, DataCache snapshot, uint height)
        {
            var verificationHeight = height + 1;
            var (prices, multiplier) = settings.IsHardforkEnabled(Hardfork.HF_Huyao, verificationHeight)
                ? (ApplicationEngine.StaticCoefficients, 1L)
                : (ApplicationEngine.OpCodePriceTable, ApplicationEngine.OpcodePriceMultiplier);
            var (opcodeFee, signatureCount) = GetOpcodeFee(prices);
            var checkSigFee = ApplicationEngine.System_Crypto_CheckSig.GetPrice(
                hardfork => settings.IsHardforkEnabled(hardfork, verificationHeight));
            var fee = opcodeFee * multiplier + checkSigFee * signatureCount;
            var execFeeFactor = NativeContract.Policy.GetExecFeeFactorWithDecimals(settings, snapshot, verificationHeight);
            return (long)(execFeeFactor * fee).DivideCeiling(ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier);
        }
    }

    internal sealed class PreverifiedSignature(UInt160 account, Witness witness)
        : PreverifiedWitness(account, witness)
    {
        protected override (long OpcodeFee, int SignatureCount) GetOpcodeFee(long[] prices) =>
            (prices[(byte)OpCode.PUSHDATA1] * 2 + prices[(byte)OpCode.SYSCALL], 1);
    }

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
