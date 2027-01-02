// Copyright (C) 2015-2027 The Neo Project.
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
// Change this alias to ulong when hardfork indices reach 16 to support indices up to 31.
using HardforkMask = uint;

namespace Neo.SmartContract
{
    // Track protocol decisions separately from storage access by the script.
    internal struct HardforkChecks
    {
        // Two bits per fork: 00 unchecked, 01 disabled, 10 enabled, 11 conflicting.
        // A conflict means the same execution observed a fork as both enabled and disabled.
        private HardforkMask _checks;

        public readonly bool IsValid => _checks != HardforkMask.MaxValue;

        /// <summary>
        /// Reuses a recorded hardfork decision or queries Policy and records the result.
        /// </summary>
        /// <param name="engine">The engine whose execution owns these checks.</param>
        /// <param name="hardfork">The hardfork to check.</param>
        /// <returns><see langword="true"/> if the hardfork is active at the engine's persisting
        /// height, otherwise <see langword="false"/>, including when activation is unscheduled.</returns>
        public bool GetOrAdd(ApplicationEngine engine, Hardfork hardfork)
        {
            var shift = (int)hardfork * 2;
            if (shift < sizeof(HardforkMask) * 8)
            {
                var value = (_checks >> shift) & 3;
                if (value is 1 or 2) return value == 2;
            }

            // Policy schedules activation for a future block, so both results are stable during execution.
            var enabled = PolicyContract.IsHardforkEnabled(engine.ProtocolSettings, engine.SnapshotCache, hardfork, engine.GetPersistingIndex());
            Record(hardfork, enabled);
            return enabled;
        }

        public void Record(Hardfork hardfork, bool enabled)
        {
            var shift = (int)hardfork * 2;
            if (shift >= sizeof(HardforkMask) * 8)
            {
                _checks = HardforkMask.MaxValue;
                return;
            }

            _checks |= (HardforkMask)(enabled ? 2 : 1) << shift;
            if (((_checks >> shift) & 3) == 3)
                _checks = HardforkMask.MaxValue;
        }

        public readonly bool Matches(ProtocolSettings settings, DataCache snapshot, uint index, ref HardforkChecks current)
        {
            if (!IsValid || !current.IsValid) return false;
            // Skip decisions already confirmed for another witness in this transaction.
            for (var remaining = _checks & ~current._checks; remaining != 0; remaining &= remaining - 1)
            {
                var bit = BitOperations.TrailingZeroCount(remaining);
                var fork = (Hardfork)(bit / 2);
                var enabled = (bit & 1) != 0;
                // If the other bit of this pair is set, the current decision is the opposite.
                if ((current._checks & ((HardforkMask)1 << (bit ^ 1))) != 0) return false;
                var active = PolicyContract.IsHardforkEnabled(settings, snapshot, fork, index);
                // The VM can still select opcode prices from settings after Policy takes over.
                if (fork <= ProtocolSettings.LastConfigManagedHardfork && settings.IsHardforkEnabled(fork, index) != active)
                    return false;
                current.Record(fork, active);
                if (active != enabled) return false;
            }
            return true;
        }
    }
}
