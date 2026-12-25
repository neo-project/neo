// Copyright (C) 2015-2026 The Neo Project.
//
// HardforkChecks.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Persistence;
using Neo.SmartContract.Native;
using System.Numerics;
// Change this alias to ulong when hardfork indices reach 32 to support indices up to 63.
using HardforkMask = uint;

namespace Neo.SmartContract
{
    // Track protocol decisions separately from storage access by the script.
    internal struct HardforkChecks
    {
        // Opcode pricing and syscall pricing can consult different sources for the same fork.
        private (HardforkMask Checked, HardforkMask Enabled) _settings;
        private (HardforkMask Checked, HardforkMask Enabled) _policy;
        private bool _overflow;

        public void Record(Hardfork hardfork, bool enabled, bool fromSettings = false)
        {
            if ((int)hardfork >= sizeof(HardforkMask) * 8)
            {
                _overflow = true;
                return;
            }

            var bit = (HardforkMask)1 << (int)hardfork;
            ref var checks = ref (fromSettings ? ref _settings : ref _policy);
            checks.Checked |= bit;
            if (enabled) checks.Enabled |= bit;
        }

        public readonly bool Matches(ProtocolSettings settings, DataCache snapshot, uint index)
        {
            if (_overflow) return false;
            for (var remaining = _settings.Checked | _policy.Checked; remaining != 0; remaining &= remaining - 1)
            {
                var fork = BitOperations.TrailingZeroCount(remaining);
                var bit = (HardforkMask)1 << fork;
                if ((_settings.Checked & bit) != 0 &&
                    settings.IsHardforkEnabled((Hardfork)fork, index) != ((_settings.Enabled & bit) != 0))
                    return false;
                if ((_policy.Checked & bit) != 0 &&
                    PolicyContract.IsHardforkEnabled(settings, snapshot, (Hardfork)fork, index) != ((_policy.Enabled & bit) != 0))
                    return false;
            }
            return true;
        }
    }
}
