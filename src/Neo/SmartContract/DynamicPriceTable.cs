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
using System.Runtime.CompilerServices;

namespace Neo.SmartContract
{
    /// <summary>
    /// A table of per-opcode dynamic price calculators, indexed by <see cref="OpCode"/>.
    /// </summary>
    /// <remarks>
    /// Concurrent reads and <see cref="Clone()"/> calls on an unmodified shared instance
    /// (such as <c>ApplicationEngine.DefaultDynamicPriceTable</c>) are thread-safe.
    /// Mutations on an individual table instance are not synchronized for concurrent access.
    /// </remarks>
    public class DynamicPriceTable
    {
        /// <summary>
        /// Computes the dynamic price of an opcode from the runtime stats collected while executing it.
        /// </summary>
        /// <param name="stats">The opcode parameters for dynamic pricing.</param>
        /// <returns>The price coefficient for the opcode.</returns>
        public delegate long PriceFunc(RunStats stats);

        private PriceFunc?[] _table;
        private volatile bool _shared;

        /// <summary>
        /// Whether this table rejects changes to its price calculators.
        /// </summary>
        public bool IsReadOnly { get; private set; }

        /// <summary>
        /// Permanently prevents changes to this table. Writable clones remain independent.
        /// </summary>
        public void MakeReadOnly()
        {
            _shared = true;
            IsReadOnly = true;
        }

        /// <summary>
        /// Gets or sets the price calculator for the specified opcode.
        /// </summary>
        /// <param name="opCode">The opcode.</param>
        /// <exception cref="InvalidOperationException">The setter was called on a read-only table.</exception>
        public PriceFunc? this[OpCode opCode]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _table[(byte)opCode];
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                if (IsReadOnly)
                    throw new InvalidOperationException("The dynamic price table is read-only.");
                if (_shared)
                {
                    var copy = (PriceFunc?[])_table.Clone();
                    copy[(byte)opCode] = value;
                    _table = copy;
                    _shared = false;
                }
                else
                {
                    _table[(byte)opCode] = value;
                }
            }
        }

        /// <summary>
        /// Creates a writable copy of this table.
        /// </summary>
        public DynamicPriceTable Clone() => Clone(readOnly: false);

        /// <summary>
        /// Creates an independent copy with the requested access mode.
        /// </summary>
        /// <param name="readOnly">Whether to prevent changes to the copy.</param>
        /// <remarks>
        /// The clone shares the backing array until either table is modified. Concurrent
        /// <see cref="Clone(bool)"/> and read operations on an unmodified shared instance are thread-safe,
        /// while mutations on an individual table instance are not synchronized for concurrent access.
        /// </remarks>
        public DynamicPriceTable Clone(bool readOnly)
        {
            if (!_shared)
                _shared = true;
            return new DynamicPriceTable(_table) { IsReadOnly = readOnly };
        }

        /// <summary>
        /// Creates an empty price table.
        /// </summary>
        public DynamicPriceTable()
        {
            _table = new PriceFunc?[byte.MaxValue + 1];
        }

        private DynamicPriceTable(PriceFunc?[] table)
        {
            _table = table;
            _shared = true;
        }
    }
}
