// Copyright (C) 2015-2026 The Neo Project.
//
// JsonSerializer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Json;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Array = Neo.VM.Types.Array;
using Boolean = Neo.VM.Types.Boolean;
using Buffer = Neo.VM.Types.Buffer;

namespace Neo.SmartContract
{
    /// <summary>
    /// A JSON serializer for <see cref="StackItem"/>.
    /// </summary>
    public static class JsonSerializer
    {
        /// <summary>
        /// Serializes a <see cref="StackItem"/> to a <see cref="JToken"/>.
        /// </summary>
        /// <param name="item">The <see cref="StackItem"/> to serialize.</param>
        /// <returns>The serialized object.</returns>
        [Obsolete("This method will be removed in the future, do not use.")]
        public static JToken? Serialize(StackItem item)
        {
            switch (item)
            {
                case Array array:
                    {
                        return array.Select(p => Serialize(p)).ToArray();
                    }
                case ByteString _:
                case Buffer _:
                    {
                        return item.GetString();
                    }
                case Integer num:
                    {
                        var integer = num.GetInteger();
                        if (integer > JNumber.MAX_SAFE_INTEGER || integer < JNumber.MIN_SAFE_INTEGER)
                            throw new InvalidOperationException();
                        return (double)integer;
                    }
                case Boolean boolean:
                    {
                        return boolean.GetBoolean();
                    }
                case Map map:
                    {
                        var ret = new JObject();

                        foreach (var entry in map)
                        {
                            if (!(entry.Key is ByteString)) throw new FormatException("Key is not a ByteString");

                            var key = entry.Key.GetString()!;
                            var value = Serialize(entry.Value);

                            ret[key] = value;
                        }

                        return ret;
                    }
                case Null _:
                    {
                        return JToken.Null;
                    }
                default: throw new FormatException($"Invalid StackItemType({item.Type})");
            }
        }

        /// <summary>
        /// Serializes a <see cref="StackItem"/> to JSON, optionally rejecting cyclic compound references.
        /// </summary>
        /// <param name="item">The item to convert.</param>
        /// <param name="maxSize">The maximum size of the JSON output.</param>
        /// <param name="rejectCycles">Whether to reject cycles in arrays, structs and maps. Shared references are allowed.</param>
        /// <returns>A byte array containing the JSON output.</returns>
        public static byte[] SerializeToByteArray(StackItem item, uint maxSize, bool rejectCycles = true)
        {
            using MemoryStream ms = new();
            using Utf8JsonWriter writer = new(ms, new JsonWriterOptions
            {
                Indented = false,
                SkipValidation = false
            });
            Stack stack = new();
            HashSet<CompoundType>? activePath = rejectCycles
                ? new(ReferenceEqualityComparer.Instance) : null;
            stack.Push(item);
            while (stack.Count > 0)
            {
                switch (stack.Pop())
                {
                    case Array array:
                        if (activePath is not null && !activePath.Add(array))
                            throw new NotSupportedException("Cyclic compound references cannot be serialized to JSON.");
                        writer.WriteStartArray();
                        if (activePath is not null) stack.Push(array);
                        stack.Push(JsonTokenType.EndArray);
                        for (int i = array.Count - 1; i >= 0; i--)
                            stack.Push(array[i]);
                        break;
                    case JsonTokenType.EndArray:
                        writer.WriteEndArray();
                        if (activePath is not null) activePath.Remove((CompoundType)stack.Pop()!);
                        break;
                    case StackItem buffer when buffer is ByteString || buffer is Buffer:
                        writer.WriteStringValue(buffer.GetString());
                        break;
                    case Integer num:
                        {
                            var integer = num.GetInteger();
                            if (integer > JNumber.MAX_SAFE_INTEGER || integer < JNumber.MIN_SAFE_INTEGER)
                                throw new InvalidOperationException();
                            writer.WriteNumberValue((double)integer);
                            break;
                        }
                    case Boolean boolean:
                        writer.WriteBooleanValue(boolean.GetBoolean());
                        break;
                    case Map map:
                        if (activePath is not null && !activePath.Add(map))
                            throw new NotSupportedException("Cyclic compound references cannot be serialized to JSON.");
                        writer.WriteStartObject();
                        if (activePath is not null) stack.Push(map);
                        stack.Push(JsonTokenType.EndObject);
                        foreach (var pair in map.Reverse())
                        {
                            if (!(pair.Key is ByteString)) throw new FormatException("Key is not a ByteString");
                            stack.Push(pair.Value);
                            stack.Push(pair.Key);
                            stack.Push(JsonTokenType.PropertyName);
                        }
                        break;
                    case JsonTokenType.EndObject:
                        writer.WriteEndObject();
                        if (activePath is not null) activePath.Remove((CompoundType)stack.Pop()!);
                        break;
                    case JsonTokenType.PropertyName:
                        writer.WritePropertyName(((StackItem)stack.Pop()!).GetString()!);
                        break;
                    case Null _:
                        writer.WriteNullValue();
                        break;
                    default:
                        throw new InvalidOperationException("Invalid StackItemType");
                }
                if (ms.Position + writer.BytesPending > maxSize) throw new InvalidOperationException();
            }
            writer.Flush();
            if (ms.Position > maxSize) throw new InvalidOperationException();
            return ms.ToArray();
        }

        /// <summary>
        /// Deserializes a <see cref="StackItem"/> from <see cref="JToken"/>.
        /// </summary>
        /// <param name="engine">The <see cref="ApplicationEngine"/> used.</param>
        /// <param name="json">The <see cref="JToken"/> to deserialize.</param>
        /// <param name="limits">The limits for the deserialization.</param>
        /// <returns>The deserialized <see cref="StackItem"/>.</returns>
        public static StackItem Deserialize(ApplicationEngine engine, JToken json, ExecutionEngineLimits limits)
        {
            uint maxStackSize = limits.MaxStackSize;
            return Deserialize(engine, json, ref maxStackSize);
        }

        private static StackItem Deserialize(ApplicationEngine engine, JToken? json, ref uint maxStackSize)
        {
            if (maxStackSize-- == 0) throw new FormatException("Max stack size reached");
            switch (json)
            {
                case null:
                    {
                        return StackItem.Null;
                    }
                case JArray array:
                    {
                        List<StackItem> list = new(array.Count);
                        foreach (JToken? obj in array)
                            list.Add(Deserialize(engine, obj, ref maxStackSize));
                        return new Array(list);
                    }
                case JString str:
                    {
                        return str.Value;
                    }
                case JNumber num:
                    {
                        // HF_Huyao: only the NEW exact BigInteger storage path (outside safe range).
                        // Double-backed numbers keep the historical Basilisk / cast path unchanged.
                        if (engine.IsHardforkEnabled(Hardfork.HF_Huyao) && num.TryGetExactBigInteger(out var exact))
                            return exact;

                        if ((num.Value % 1) != 0) throw new FormatException("Decimal value is not allowed");
                        // Note (#4815): Paired Mainnet replay through Basilisk (4,120,000)
                        // found identical state (11,578,495 entries) and no differing
                        // applied transaction results. Testnet diverged before Basilisk:
                        // block 2,342,940, tx 0x4c9e33b29bb75ae2a77e180f82879195fe541afa04aabe0e4a1a1ec858629938
                        // HALTed in both variants but produced different applied deltas
                        // (baseline C1F832CEE858520137A3E27A68E703FAF4F777E87A965EE569C49849EFBAC8CD;
                        // modern 07F97FDE0F5DB2762DA155CD0AB7217C4ABCE95697CE9E0151D2675D563293DC).
                        // Keep this check to preserve Testnet's existing history.
                        if (engine.IsHardforkEnabled(Hardfork.HF_Basilisk))
                        {
                            return BigInteger.Parse(num.Value.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
                        }
                        return (BigInteger)num.Value;
                    }
                case JBoolean boolean:
                    {
                        return boolean.Value ? StackItem.True : StackItem.False;
                    }
                case JObject obj:
                    {
                        var item = new Map();

                        foreach (var entry in obj.Properties)
                        {
                            if (maxStackSize-- == 0) throw new FormatException("Max stack size reached");

                            var key = entry.Key;
                            var value = Deserialize(engine, entry.Value, ref maxStackSize);

                            item[key] = value;
                        }

                        return item;
                    }
                default: throw new FormatException($"Invalid JTokenType({json.GetType()})");
            }
        }
    }
}
