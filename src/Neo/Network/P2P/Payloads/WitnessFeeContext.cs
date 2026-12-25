// Copyright (C) 2015-2026 The Neo Project.
//
// WitnessFeeContext.cs file belongs to the neo project and is free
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
    // Shared only by witnesses in one VerifyStateDependent call.
    internal ref struct WitnessFeeContext(ProtocolSettings settings, DataCache snapshot, uint height)
    {
        public HardforkChecks Hardforks;
        public long? SignatureFee;
        private BigInteger? _standardFactor;
        private BigInteger? _vmFactor;

        public readonly ProtocolSettings Settings => settings;
        public readonly uint Index => height + 1;

        // Only at Faun activation does the persisted height use different fee units than the VM.
        public BigInteger StandardFactor => _standardFactor ??=
            settings.Hardforks.TryGetValue(Hardfork.HF_Faun, out var activation) && activation == Index
                ? NativeContract.Policy.GetExecFeeFactorWithDecimals(settings, snapshot, height)
                : VmFactor;

        public BigInteger VmFactor => _vmFactor ??= NativeContract.Policy.GetExecFeeFactorWithDecimals(settings, snapshot, Index);

        public bool Matches(HardforkChecks expected) => expected.Matches(settings, snapshot, Index, ref Hardforks);
    }
}
