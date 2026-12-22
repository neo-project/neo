// Copyright (C) 2015-2026 The Neo Project.
//
// OpCodePriceWeights.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System.Runtime.CompilerServices;

namespace Neo.SmartContract
{
    /// <summary>
    /// The weights of a linear dynamic opcode price formula.
    /// </summary>
    /// <param name="RefsDelta">The weight of <see cref="RunStats.RefsDelta"/>.</param>
    /// <param name="Length">The weight of <see cref="RunStats.Length"/>.</param>
    /// <param name="NClonedItems">The weight of <see cref="RunStats.NClonedItems"/>.</param>
    /// <param name="Base">The constant part of the price.</param>
    internal readonly record struct OpCodePriceWeights(long RefsDelta, long Length, long NClonedItems, long Base)
    {
        /// <summary>
        /// Computes the price coefficient for the runtime stats of an executed opcode.
        /// </summary>
        /// <param name="stats">The opcode parameters for dynamic pricing.</param>
        /// <returns>The price coefficient for the opcode.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public long Evaluate(RunStats stats) => RefsDelta * stats.RefsDelta + Length * stats.Length + NClonedItems * stats.NClonedItems + Base;
    }
}
