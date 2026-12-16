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
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using System;

namespace Neo.Network.P2P.Payloads
{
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
}
