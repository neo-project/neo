// Copyright (C) 2015-2026 The Neo Project.
//
// IIterator.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM;
using Neo.VM.Types;
using System;

namespace Neo.SmartContract.Iterators
{
    /// <summary>
    /// Represents iterators in smart contract.
    /// </summary>
    public interface IIterator : IDisposable
    {
        /// <summary>
        /// Advances the iterator to the next element of the collection.
        /// </summary>
        /// <returns><see langword="true"/> if the iterator was successfully advanced to the next element; <see langword="false"/> if the iterator has passed the end of the collection.</returns>
        bool Next();

        /// <summary>
        /// Gets the element in the collection at the current position of the iterator.
        /// </summary>
        /// <param name="bytesDeserialized">The byte count charged by Iterator.Value.
        /// From Iara, field selection counts all encoded bytes through the selected field.
        /// Full deserialization counts only <see cref="ByteString"/> and <see cref="VM.Types.Buffer"/>
        /// payloads. The count is zero when no deserialization is performed.</param>
        /// <returns>The element in the collection at the current position of the iterator.</returns>
        StackItem Value(out int bytesDeserialized);
    }
}
