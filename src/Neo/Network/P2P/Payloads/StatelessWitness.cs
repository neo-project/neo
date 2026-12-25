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

using Neo.SmartContract;
using System.Numerics;

namespace Neo.Network.P2P.Payloads
{
    internal sealed class StatelessWitness(UInt160 account, Witness witness, ApplicationEngine engine, long fee) : IPreverifiedWitness
    {
        private readonly BigInteger _factor = engine.ExecFeePicoFactor;
        private readonly HardforkChecks _hardforkChecks = engine.HardforkChecks;

        // Call Transaction.InvalidateCaches() after modifying a witness in place.
        public bool Matches(UInt160 hash, Witness? candidate) =>
            ApplicationEngine.Provider is null && account == hash && witness.Equals(candidate);

        public long? GetFee(ref WitnessFeeContext context) =>
            context.Matches(_hardforkChecks) && context.VmFactor == _factor ? fee : null;
    }
}
