// Copyright (C) 2015-2026 The Neo Project.
//
// StatelessWitness.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using System.Numerics;

namespace Neo.Network.P2P.Payloads
{
    internal sealed class StatelessWitness(UInt160 account, Witness witness, ApplicationEngine engine, long fee) : IPreverifiedWitness
    {
        private readonly Witness _witness = witness.Clone();
        private readonly BigInteger _factor = engine.ExecFeePicoFactor;
        private readonly uint _checked = engine.CheckedHardforks;
        private readonly uint _enabled = engine.EnabledHardforks;
        // The jump table and opcode prices use settings directly, independently of Policy.
        private readonly bool _huyao = engine.UsesHuyaoPricing;

        public bool Matches(UInt160 hash, Witness? candidate) => account == hash && _witness.Equals(candidate);

        public long? GetFee(ProtocolSettings settings, DataCache snapshot, uint height, long gas = long.MaxValue)
        {
            var index = height + 1;
            if (ApplicationEngine.Provider is not null || gas < fee ||
                settings.IsHardforkEnabled(Hardfork.HF_Huyao, index) != _huyao ||
                NativeContract.Policy.GetExecFeeFactorWithDecimals(settings, snapshot, index) != _factor)
                return null;

            for (var remaining = _checked; remaining != 0; remaining &= remaining - 1)
            {
                var fork = BitOperations.TrailingZeroCount(remaining);
                var enabled = (_enabled & (1u << fork)) != 0;
                if (PolicyContract.IsHardforkEnabled(settings, snapshot, (Hardfork)fork, index) != enabled)
                    return null;
            }
            return fee;
        }
    }
}
