// Copyright (C) 2015-2026 The Neo Project.
//
// PreverifiedWitness.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.Numerics;

namespace Neo.Network.P2P.Payloads
{
    internal abstract class PreverifiedWitness(UInt160 account, Witness witness)
    {
        private readonly UInt160 _account = account;
        private readonly Witness _witness = witness;

        // Call Transaction.InvalidateCaches() after modifying a transaction's witness in place.
        public virtual bool Matches(UInt160 account, Witness? witness) =>
            account == _account && _witness.Equals(witness);

        // A null fee requires running the witness again under the current VM rules.
        public abstract long? GetFee(ref WitnessFeeContext context);

        internal sealed class Stateless(UInt160 account, Witness witness, ApplicationEngine engine, long fee)
            : PreverifiedWitness(account, witness)
        {
            private readonly BigInteger _factor = engine.ExecFeePicoFactor;
            private readonly HardforkChecks _hardforkChecks = engine.HardforkChecks;

            public override bool Matches(UInt160 account, Witness? witness) =>
                ApplicationEngine.Provider is null && base.Matches(account, witness);

            public override long? GetFee(ref WitnessFeeContext context) =>
                context.Matches(_hardforkChecks) && context.VmFactor == _factor ? fee : null;
        }

        internal abstract class Standard(UInt160 account, Witness witness) : PreverifiedWitness(account, witness)
        {
            protected abstract (long OpcodeFee, int SignatureCount) GetOpcodeFee(long[] prices);

            public override long? GetFee(ref WitnessFeeContext context)
            {
                var (prices, multiplier) = GetPrices(context.Settings, context.Index);
                var (opcodeFee, signatureCount) = GetOpcodeFee(prices);
                return CalculateFee(context.Settings, context.Index, context.StandardFactor, opcodeFee * multiplier, signatureCount);
            }

            protected static (long[] Prices, long Multiplier) GetPrices(ProtocolSettings settings, uint verificationHeight) =>
                settings.IsHardforkEnabled(Hardfork.HF_Huyao, verificationHeight)
                    ? (ApplicationEngine.StaticCoefficients, 1L)
                    : (ApplicationEngine.OpCodePriceTable, ApplicationEngine.OpcodePriceMultiplier);

            protected static long CalculateFee(ProtocolSettings settings, uint verificationHeight, BigInteger execFeeFactor,
                long opcodeFee, int signatureCount)
            {
                var checkSigFee = ApplicationEngine.System_Crypto_CheckSig.GetPrice(
                    hardfork => settings.IsHardforkEnabled(hardfork, verificationHeight));
                var fee = opcodeFee + checkSigFee * signatureCount;
                return (long)(execFeeFactor * fee).DivideCeiling(ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier);
            }
        }

        internal sealed class Signature(UInt160 account, Witness witness) : Standard(account, witness)
        {
            public override long? GetFee(ref WitnessFeeContext context) =>
                context.SignatureFee ??= base.GetFee(ref context);

            protected override (long OpcodeFee, int SignatureCount) GetOpcodeFee(long[] prices) =>
                (prices[(byte)OpCode.PUSHDATA1] * 2 + prices[(byte)OpCode.SYSCALL], 1);
        }

        internal sealed class MultiSignature : Standard
        {
            private readonly int _m;
            private readonly int _n;
            private readonly OpCode _mOpcode;
            private readonly OpCode _nOpcode;

            public MultiSignature(UInt160 account, Witness witness, int m, int n)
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
                (GetOpcodeFee(prices, _m, _n, _mOpcode, _nOpcode), _n);

            private static long GetOpcodeFee(long[] prices, int m, int n, OpCode mOpcode, OpCode nOpcode) =>
                prices[(byte)OpCode.PUSHDATA1] * (m + n) + prices[(byte)mOpcode]
                    + prices[(byte)nOpcode] + prices[(byte)OpCode.SYSCALL];

            internal static long EstimateFee(ProtocolSettings settings, uint verificationHeight, BigInteger execFeeFactor,
                int m, int n, OpCode mOpcode, OpCode nOpcode)
            {
                var (prices, multiplier) = GetPrices(settings, verificationHeight);
                var opcodeFee = GetOpcodeFee(prices, m, n, mOpcode, nOpcode);
                return CalculateFee(settings, verificationHeight, execFeeFactor, opcodeFee * multiplier, n);
            }
        }
    }
}
