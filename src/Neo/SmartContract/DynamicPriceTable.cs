// Copyright (C) 2015-2026 The Neo Project.
//
// DynamicPriceTable.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Neo.SmartContract
{
    /// <summary>
    /// An immutable mapping from opcodes to dynamic price calculators.
    /// </summary>
    /// <remarks>
    /// Calculators can be shared across engines and should depend only on the supplied runtime stats.
    /// </remarks>
    public sealed class DynamicPriceTable
    {
        /// <summary>
        /// Computes the dynamic price of an opcode from the runtime stats collected while executing it.
        /// </summary>
        /// <param name="stats">The opcode parameters for dynamic pricing.</param>
        /// <returns>The price coefficient for the opcode.</returns>
        public delegate long PriceFunc(RunStats stats);

        private readonly PriceFunc?[] _table = new PriceFunc?[byte.MaxValue + 1];

        /// <summary>
        /// Creates an empty price table that uses static pricing for every opcode.
        /// </summary>
        public DynamicPriceTable()
        {
        }

        /// <summary>
        /// Creates a price table by copying the supplied entries over optional defaults.
        /// </summary>
        /// <param name="prices">Calculators indexed by opcode. A null entry selects static pricing.</param>
        /// <param name="defaults">The table to use for opcodes omitted from <paramref name="prices"/>.</param>
        public DynamicPriceTable(IReadOnlyDictionary<OpCode, PriceFunc?> prices, DynamicPriceTable? defaults = null)
        {
            ArgumentNullException.ThrowIfNull(prices);
            defaults?._table.CopyTo(_table, 0);
            foreach (var (opcode, price) in prices)
                _table[(byte)opcode] = price;
        }

        /// <summary>
        /// Gets the calculator for the specified opcode, or null for static pricing.
        /// </summary>
        public PriceFunc? this[OpCode opCode]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _table[(byte)opCode];
        }
    }
}
