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
        private HardforkMask _checked;
        private HardforkMask _enabled;
        private bool _overflow;
        public bool HuyaoEnabled { get; set; }

        public void Record(Hardfork hardfork, bool enabled)
        {
            if ((int)hardfork >= sizeof(HardforkMask) * 8)
            {
                _overflow = true;
                return;
            }

            var bit = (HardforkMask)1 << (int)hardfork;
            _checked |= bit;
            if (enabled) _enabled |= bit;
        }

        public readonly bool Matches(ProtocolSettings settings, DataCache snapshot, uint index)
        {
            // The VM selects its jump table and opcode prices directly from settings.
            if (_overflow || settings.IsHardforkEnabled(Hardfork.HF_Huyao, index) != HuyaoEnabled)
                return false;
            for (var remaining = _checked; remaining != 0; remaining &= remaining - 1)
            {
                var fork = BitOperations.TrailingZeroCount(remaining);
                var enabled = (_enabled & ((HardforkMask)1 << fork)) != 0;
                if (PolicyContract.IsHardforkEnabled(settings, snapshot, (Hardfork)fork, index) != enabled)
                    return false;
            }
            return true;
        }
    }
}
