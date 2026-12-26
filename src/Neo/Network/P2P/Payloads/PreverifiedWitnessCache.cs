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

namespace Neo.Network.P2P.Payloads
{
    internal sealed class PreverifiedWitnessCache(uint network, IPreverifiedWitness?[] entries)
    {
        private readonly uint _network = network;
        public IPreverifiedWitness?[] Entries { get; } = entries;

        public bool IsCompatible(uint network, int count) => _network == network && Entries.Length == count;
    }
}
