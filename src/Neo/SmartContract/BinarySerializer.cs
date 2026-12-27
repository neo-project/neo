// Copyright (C) 2015-2026 The Neo Project.
//
// BinarySerializer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.IO;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Array = Neo.VM.Types.Array;
using Boolean = Neo.VM.Types.Boolean;
using Buffer = Neo.VM.Types.Buffer;

namespace Neo.SmartContract
{
    /// <summary>
    /// A binary serializer for <see cref="StackItem"/>.
    /// </summary>
    public static class BinarySerializer
    {
        private class ContainerPlaceholder : StackItem
        {
            public override StackItemType Type { get; }
            public int ElementCount { get; }

            public ContainerPlaceholder(StackItemType type, int count)
            {
                Type = type;
                ElementCount = count;
            }

            public override bool Equals(StackItem? other) => throw new NotSupportedException();

            public override int GetHashCode() => throw new NotSupportedException();

            public override bool GetBoolean() => throw new NotSupportedException();
        }

        /// <summary>
        /// Deserializes a <see cref="StackItem"/> from byte array.
        /// </summary>
        /// <param name="data">The byte array to parse.</param>
        /// <param name="limits">The limits for the deserialization.</param>
        /// <returns>The deserialized <see cref="StackItem"/>.</returns>
        public static StackItem Deserialize(ReadOnlyMemory<byte> data, ExecutionEngineLimits limits)
        {
            return Deserialize(data, limits, out _);
        }

        /// <summary>
        /// Deserializes a <see cref="StackItem"/> from byte array.
        /// </summary>
        /// <param name="data">The byte array to parse.</param>
        /// <param name="limits">The limits for the deserialization.</param>
        /// <param name="bytesRead">The total length of <see cref="ByteString"/> and <see cref="Buffer"/> items read.</param>
        /// <returns>The deserialized <see cref="StackItem"/>.</returns>
        internal static StackItem Deserialize(ReadOnlyMemory<byte> data, ExecutionEngineLimits limits, out int bytesRead)
        {
            MemoryReader reader = new(data);
            return Deserialize(ref reader, (uint)Math.Min(data.Length, limits.MaxItemSize), limits.MaxStackSize, out bytesRead);
        }

        /// <summary>
        /// Deserializes one field of an array or struct without reading subsequent fields.
        /// Counts every encoded byte from the container header through the selected field.
        /// </summary>
        internal static StackItem DeserializeField(ReadOnlyMemory<byte> data, ExecutionEngineLimits limits, int index, out int bytesRead)
        {
            var reader = new MemoryReader(data);
            if ((StackItemType)reader.ReadByte() is not (StackItemType.Array or StackItemType.Struct))
                throw new InvalidCastException("Expected an array or struct.");

            var count = reader.ReadVarInt(limits.MaxStackSize);
            if ((uint)index >= count)
                throw new ArgumentOutOfRangeException(nameof(index));

            var maxSize = (uint)Math.Min(data.Length, limits.MaxItemSize);
            var remaining = limits.MaxStackSize - 1u; // Count the outer container.
            for (var i = 0; i < index; i++)
                SkipItem(ref reader, maxSize, ref remaining);
            var field = Deserialize(ref reader, maxSize, remaining);
            bytesRead = reader.Position;
            return field;
        }

        private static void SkipItem(ref MemoryReader reader, uint maxSize, ref uint remaining)
        {
            // Map keys must be valid even when we skip the field instead of building VM objects.
            Stack<(int Pending, bool IsMap)>? parents = null;
            var pending = 1;
            var isMap = false;
            while (pending > 0)
            {
                if (remaining == 0)
                    throw new FormatException("Stack item limit exceeded.");
                remaining--;
                var isKey = isMap && (pending & 1) == 0;
                pending--;
                var type = (StackItemType)reader.ReadByte();
                if (isKey && type is not (StackItemType.Boolean or StackItemType.Integer or StackItemType.ByteString))
                    throw new InvalidCastException("Expected a primitive map key.");
                switch (type)
                {
                    case StackItemType.Any:
                        break;
                    case StackItemType.Boolean:
                        reader.ReadBoolean();
                        break;
                    case StackItemType.Integer:
                        reader.ReadVarMemory(Integer.MaxSize);
                        break;
                    case StackItemType.ByteString:
                    case StackItemType.Buffer:
                        var memory = reader.ReadVarMemory((int)maxSize);
                        if (isKey && memory.Length > Map.MaxKeySize)
                            throw new ArgumentException($"Map key exceeds {Map.MaxKeySize} bytes.");
                        break;
                    case StackItemType.Array:
                    case StackItemType.Struct:
                    case StackItemType.Map:
                        var childIsMap = type == StackItemType.Map;
                        var count = childIsMap ? (int)reader.ReadVarInt(remaining / 2) * 2 : (int)reader.ReadVarInt(remaining);
                        if (count == 0) break;

                        // Arrays and structs can be flattened unless a map boundary needs to be preserved.
                        if (pending > 0 && (isMap || childIsMap))
                        {
                            (parents ??= new()).Push((pending, isMap));
                            pending = 0;
                        }
                        isMap = childIsMap;
                        pending += count;
                        break;
                    default:
                        throw new FormatException($"Invalid StackItemType({type})");
                }
                if (pending == 0 && parents?.Count > 0)
                    (pending, isMap) = parents.Pop();
            }
        }

        /// <summary>
        /// Deserializes a <see cref="StackItem"/> from <see cref="MemoryReader"/>.
        /// </summary>
        /// <param name="reader">The <see cref="MemoryReader"/> for reading data.</param>
        /// <param name="limits">The limits for the deserialization.</param>
        /// <returns>The deserialized <see cref="StackItem"/>.</returns>
        public static StackItem Deserialize(ref MemoryReader reader, ExecutionEngineLimits limits)
        {
            return Deserialize(ref reader, limits.MaxItemSize, limits.MaxStackSize);
        }

        /// <summary>
        /// Deserializes a <see cref="StackItem"/> from <see cref="MemoryReader"/>.
        /// </summary>
        /// <param name="reader">The <see cref="MemoryReader"/> for reading data.</param>
        /// <param name="maxSize">The maximum size of the result.</param>
        /// <param name="maxItems">The max of items to serialize</param>
        /// <returns>The deserialized <see cref="StackItem"/>.</returns>
        public static StackItem Deserialize(ref MemoryReader reader, uint maxSize, uint maxItems)
        {
            return Deserialize(ref reader, maxSize, maxItems, out _);
        }

        /// <summary>
        /// Deserializes a <see cref="StackItem"/> from <see cref="MemoryReader"/>.
        /// </summary>
        /// <param name="reader">The <see cref="MemoryReader"/> for reading data.</param>
        /// <param name="maxSize">The maximum size of the result.</param>
        /// <param name="maxItems">The max of items to serialize</param>
        /// <param name="bytesRead">The total length of <see cref="ByteString"/> and <see cref="Buffer"/> items read.</param>
        /// <returns>The deserialized <see cref="StackItem"/>.</returns>
        private static StackItem Deserialize(ref MemoryReader reader, uint maxSize, uint maxItems, out int bytesRead)
        {
            bytesRead = 0;
            Stack<StackItem> deserialized = new();
            var undeserialized = 1;
            while (undeserialized-- > 0)
            {
                var type = (StackItemType)reader.ReadByte();
                switch (type)
                {
                    case StackItemType.Any:
                        deserialized.Push(StackItem.Null);
                        break;
                    case StackItemType.Boolean:
                        deserialized.Push(reader.ReadBoolean());
                        break;
                    case StackItemType.Integer:
                        deserialized.Push(new BigInteger(reader.ReadVarMemory(Integer.MaxSize).Span));
                        break;
                    case StackItemType.ByteString:
                        {
                            var memory = reader.ReadVarMemory((int)maxSize);
                            bytesRead += memory.Length;
                            deserialized.Push(memory);
                        }
                        break;
                    case StackItemType.Buffer:
                        {
                            var memory = reader.ReadVarMemory((int)maxSize);
                            bytesRead += memory.Length;
                            deserialized.Push(new Buffer(memory.Span));
                        }
                        break;
                    case StackItemType.Array:
                    case StackItemType.Struct:
                        {
                            int count = (int)reader.ReadVarInt(maxItems);
                            deserialized.Push(new ContainerPlaceholder(type, count));
                            undeserialized += count;
                        }
                        break;
                    case StackItemType.Map:
                        {
                            int count = (int)reader.ReadVarInt(maxItems);
                            deserialized.Push(new ContainerPlaceholder(type, count));
                            undeserialized += count * 2;
                        }
                        break;
                    default:
                        throw new FormatException($"Invalid StackItemType({type})");
                }
                if (deserialized.Count > maxItems)
                    throw new FormatException($"Deserialized count({deserialized.Count}) is out of range (max:{maxItems})");
            }

            var stackTemp = new Stack<StackItem>();
            while (deserialized.Count > 0)
            {
                StackItem item = deserialized.Pop();
                if (item is ContainerPlaceholder placeholder)
                {
                    switch (placeholder.Type)
                    {
                        case StackItemType.Array:
                            Array array = new();
                            for (int i = 0; i < placeholder.ElementCount; i++)
                                array.Add(stackTemp.Pop());
                            item = array;
                            break;
                        case StackItemType.Struct:
                            Struct @struct = new();
                            for (int i = 0; i < placeholder.ElementCount; i++)
                                @struct.Add(stackTemp.Pop());
                            item = @struct;
                            break;
                        case StackItemType.Map:
                            Map map = new();
                            for (int i = 0; i < placeholder.ElementCount; i++)
                            {
                                var key = stackTemp.Pop();
                                var value = stackTemp.Pop();
                                map[(PrimitiveType)key] = value;
                            }
                            item = map;
                            break;
                    }
                }
                stackTemp.Push(item);
            }
            return stackTemp.Peek();
        }

        /// <summary>
        /// Serializes a <see cref="StackItem"/> to byte array.
        /// </summary>
        /// <param name="item">The <see cref="StackItem"/> to be serialized.</param>
        /// <param name="limits">The <see cref="ExecutionEngineLimits"/> used to ensure the limits.</param>
        /// <returns>The serialized byte array.</returns>
        public static byte[] Serialize(StackItem item, ExecutionEngineLimits limits)
        {
            return Serialize(item, limits.MaxItemSize, limits.MaxStackSize);
        }

        /// <summary>
        /// Serializes a <see cref="StackItem"/> to byte array.
        /// </summary>
        /// <param name="item">The <see cref="StackItem"/> to be serialized.</param>
        /// <param name="maxSize">The maximum size of the result.</param>
        /// <param name="maxItems">The max of items to serialize</param>
        /// <returns>The serialized byte array.</returns>
        public static byte[] Serialize(StackItem item, long maxSize, long maxItems)
        {
            using MemoryStream ms = new();
            using BinaryWriter writer = new(ms, Utility.StrictUTF8, true);
            Serialize(writer, item, maxSize, maxItems);
            writer.Flush();
            return ms.ToArray();
        }

        /// <summary>
        /// Serializes a <see cref="StackItem"/> into <see cref="BinaryWriter"/>.
        /// </summary>
        /// <param name="writer">The <see cref="BinaryWriter"/> for writing data.</param>
        /// <param name="item">The <see cref="StackItem"/> to be serialized.</param>
        /// <param name="maxSize">The maximum size of the result.</param>
        /// <param name="maxItems">The max of items to serialize</param>
        public static void Serialize(BinaryWriter writer, StackItem item, long maxSize, long maxItems)
        {
            ArgumentNullException.ThrowIfNull(writer);
            SerializeCore(writer, item, maxSize, maxItems);
        }

        /// <summary>
        /// Checks the same limits and types as serialization without writing the result.
        /// </summary>
        internal static void Validate(StackItem item, long maxSize, long maxItems)
            => SerializeCore(null, item, maxSize, maxItems);

        private static void SerializeCore(BinaryWriter? writer, StackItem item, long maxSize, long maxItems)
        {
            long size = 0;
            HashSet<CompoundType> serialized = new(ReferenceEqualityComparer.Instance);
            Stack<StackItem> unserialized = new();
            unserialized.Push(item);
            while (unserialized.Count > 0)
            {
                if (--maxItems < 0)
                    throw new FormatException("Too many items to serialize");
                item = unserialized.Pop();
                if (writer is null)
                    size += sizeof(byte); // StackItemType
                else
                    writer.Write((byte)item.Type);
                switch (item)
                {
                    case Null _:
                        break;
                    case Boolean _:
                        if (writer is null)
                            size += sizeof(bool);
                        else
                            writer.Write(item.GetBoolean());
                        break;
                    case Integer _:
                    case ByteString _:
                    case Buffer _:
                        var bytes = item.GetSpan();
                        if (writer is null)
                            size += (long)bytes.Length + bytes.Length.GetVarSize();
                        else
                            writer.WriteVarBytes(bytes);
                        break;
                    case Array array:
                        if (!serialized.Add(array))
                            throw new NotSupportedException();
                        if (writer is null)
                            size += array.Count.GetVarSize();
                        else
                            writer.WriteVarInt(array.Count);
                        for (int i = array.Count - 1; i >= 0; i--)
                            unserialized.Push(array[i]);
                        break;
                    case Map map:
                        if (!serialized.Add(map))
                            throw new NotSupportedException();
                        if (writer is null)
                            size += map.Count.GetVarSize();
                        else
                            writer.WriteVarInt(map.Count);
                        foreach (var pair in map.Reverse())
                        {
                            unserialized.Push(pair.Value);
                            unserialized.Push(pair.Key);
                        }
                        break;
                    default:
                        throw new NotSupportedException();
                }
                if (writer is not null)
                {
                    writer.Flush();
                    size = writer.BaseStream.Position;
                }
                if (size > maxSize)
                    throw new InvalidOperationException();
            }
        }
    }
}
