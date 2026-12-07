// Copyright (C) 2015-2026 The Neo Project.
//
// IStateRootProvider.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying LICENSE file in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography;

namespace Neo.Ledger
{
    /// <summary>
    /// Provides the roots of the state that the node computes for the blocks of the chain. The header of a
    /// block of version 1 records the root of the state that the block before it leaves, which a node can
    /// compare with the root it computes itself.
    /// </summary>
    public interface IStateRootProvider
    {
        /// <summary>
        /// Gets the root of the state that the block of the given index leaves.
        /// </summary>
        /// <param name="blockIndex">The index of the block.</param>
        /// <returns>The root, or <see langword="null"/> when the node does not have it.</returns>
        UInt256? GetStateRoot(uint blockIndex);
    }
}
