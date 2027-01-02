// Copyright (C) 2015-2027 The Neo Project.
//
// ISerializable.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.IO;
using System.Runtime.CompilerServices;

namespace Neo.IO
{
    /// <summary>
    /// Represents NEO objects that can be serialized.
    /// </summary>
    public interface ISerializable
    {
        /// <summary>
        /// The size of the object in bytes after serialization.
        /// </summary>
        int Size { get; }

        /// <summary>
        /// Serializes the object using the specified <see cref="BinaryWriter"/>.
        /// </summary>
        /// <param name="writer">The <see cref="BinaryWriter"/> for writing data.</param>
        void Serialize(BinaryWriter writer);

        /// <summary>
        /// Deserializes the object using the specified <see cref="MemoryReader"/>.
        /// </summary>
        /// <param name="reader">The <see cref="MemoryReader"/> for reading data.</param>
        void Deserialize(ref MemoryReader reader);
    }

    /// <summary>
    /// Provides a factory for generic deserialization of <typeparamref name="TSelf"/>.
    /// </summary>
    public interface ISerializable<TSelf> : ISerializable where TSelf : ISerializable<TSelf>
    {
        /// <summary>
        /// Reads an instance from the reader. Implementations may reuse an existing instance.
        /// </summary>
        static virtual TSelf DeserializeFrom(ref MemoryReader reader)
        {
            // Preserve constructor-free deserialization for types with required members.
            var value = (TSelf)RuntimeHelpers.GetUninitializedObject(typeof(TSelf));
            value.Deserialize(ref reader);
            return value;
        }
    }
}
