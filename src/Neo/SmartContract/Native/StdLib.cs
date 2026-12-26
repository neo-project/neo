// Copyright (C) 2015-2026 The Neo Project.
//
// StdLib.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

#pragma warning disable IDE0051

using Microsoft.IdentityModel.Tokens;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.Json;
using Neo.VM.Types;
using System;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Neo.SmartContract.Native
{
    /// <summary>
    /// A native contract library that provides useful functions.
    /// </summary>
    public sealed class StdLib : NativeContract
    {
        private const int MaxInputLength = 1024;

        internal StdLib() : base() { }

        [ContractMethod(CpuFee = 1 << 12)]
        private static byte[] Serialize(ApplicationEngine engine, StackItem item)
        {
            return BinarySerializer.Serialize(item, engine.Limits);
        }

        [ContractMethod(CpuFee = 1 << 14)]
        private static StackItem Deserialize(ApplicationEngine engine, byte[] data)
        {
            return BinarySerializer.Deserialize(data, engine.Limits);
        }

        [ContractMethod(CpuFee = 1 << 12)]
        private static byte[] JsonSerialize(ApplicationEngine engine, StackItem item)
        {
            // Always reject cycles: the previous serializer also faulted on them, but only after
            // filling the output buffer up to MaxItemSize and consuming excessive memory.
            return JsonSerializer.SerializeToByteArray(item, engine.Limits.MaxItemSize, true);
        }

        [ContractMethod(CpuFee = 1 << 14)]
        private static StackItem JsonDeserialize(ApplicationEngine engine, ReadOnlyMemory<byte> json)
        {
            var checks = engine.IsHardforkEnabled(Hardfork.HF_Iara)
                ? JsonNumberChecks.RejectUnderflow
                : JsonNumberChecks.None;
            JToken? token = JToken.Parse(json.Span, 10, checks);
            if (token is null) return StackItem.Null;
            return JsonSerializer.Deserialize(engine, token, engine.Limits);
        }

        /// <summary>
        /// Converts an integer to a <see cref="string"/>.
        /// </summary>
        /// <param name="value">The integer to convert.</param>
        /// <returns>The converted <see cref="string"/>.</returns>
        [ContractMethod(CpuFee = 1 << 12)]
        public static string Itoa(BigInteger value)
        {
            return Itoa(value, 10);
        }

        /// <summary>
        /// Converts an integer to a <see cref="string"/>.
        /// </summary>
        /// <param name="value">The integer to convert.</param>
        /// <param name="base">The base of the integer. Only support 10 and 16.</param>
        /// <returns>The converted <see cref="string"/>.</returns>
        [ContractMethod(CpuFee = 1 << 12)]
        public static string Itoa(BigInteger value, int @base)
        {
            return @base switch
            {
                10 => value.ToString(CultureInfo.InvariantCulture),
                16 => value.ToString("x", CultureInfo.InvariantCulture),
                _ => throw new ArgumentOutOfRangeException(nameof(@base), $"Invalid base: {@base}")
            };
        }

        /// <summary>
        /// Converts a <see cref="string"/> to an integer.
        /// </summary>
        /// <param name="value">The <see cref="string"/> to convert.</param>
        /// <returns>The converted integer.</returns>
        [ContractMethod(CpuFee = 1 << 6)]
        public static BigInteger Atoi([MaxLength(MaxInputLength)] string value)
        {
            return Atoi(value, 10);
        }

        /// <summary>
        /// Converts a <see cref="string"/> to an integer.
        /// </summary>
        /// <param name="value">The <see cref="string"/> to convert.</param>
        /// <param name="base">The base of the integer. Only support 10 and 16.</param>
        /// <returns>The converted integer.</returns>
        [ContractMethod(CpuFee = 1 << 6)]
        public static BigInteger Atoi([MaxLength(MaxInputLength)] string value, int @base)
        {
            return @base switch
            {
                10 => BigInteger.Parse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
                16 => BigInteger.Parse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
                _ => throw new ArgumentOutOfRangeException(nameof(@base), $"Invalid base: {@base}")
            };
        }

        /// <summary>
        /// Encodes a byte array into a base64 <see cref="string"/>.
        /// </summary>
        /// <param name="data">The byte array to be encoded.</param>
        /// <returns>The encoded <see cref="string"/>.</returns>
        [ContractMethod(CpuFee = 1 << 5)]
        public static string Base64Encode([MaxLength(MaxInputLength)] ReadOnlyMemory<byte> data)
        {
            return Convert.ToBase64String(data.Span);
        }

        /// <summary>
        /// Decodes a byte array from a base64 <see cref="string"/>.
        /// </summary>
        /// <param name="s">The base64 <see cref="string"/>.</param>
        /// <returns>The decoded byte array.</returns>
        [ContractMethod(CpuFee = 1 << 5)]
        public static byte[] Base64Decode([MaxLength(MaxInputLength)] string s)
        {
            return Convert.FromBase64String(s);
        }

        /// <summary>
        /// Encodes a byte array into a base64Url string.
        /// </summary>
        /// <param name="data">The base64Url to be encoded.</param>
        /// <returns>The encoded base64Url string.</returns>
        [ContractMethod(Hardfork.HF_Echidna, CpuFee = 1 << 5)]
        public static string Base64UrlEncode([MaxLength(MaxInputLength)] string data)
        {
            return Base64UrlEncoder.Encode(data);
        }

        /// <summary>
        /// Decodes a byte array from a base64Url string.
        /// </summary>
        /// <param name="s">The base64Url string.</param>
        /// <returns>The decoded base64Url string.</returns>
        [ContractMethod(Hardfork.HF_Echidna, CpuFee = 1 << 5)]
        public static string Base64UrlDecode([MaxLength(MaxInputLength)] string s)
        {
            return Base64UrlEncoder.Decode(s);
        }

        /// <summary>
        /// Encodes a byte array into a base58 <see cref="string"/>.
        /// </summary>
        /// <param name="data">The byte array to be encoded.</param>
        /// <returns>The encoded <see cref="string"/>.</returns>
        [ContractMethod(CpuFee = 1 << 13)]
        public static string Base58Encode([MaxLength(MaxInputLength)] ReadOnlyMemory<byte> data)
        {
            return Base58.Encode(data.Span);
        }

        /// <summary>
        /// Decodes a byte array from a base58 <see cref="string"/>.
        /// </summary>
        /// <param name="s">The base58 <see cref="string"/>.</param>
        /// <returns>The decoded byte array.</returns>
        [ContractMethod(CpuFee = 1 << 10)]
        public static byte[] Base58Decode([MaxLength(MaxInputLength)] string s)
        {
            return Base58.Decode(s);
        }

        /// <summary>
        /// Converts a byte array to its equivalent <see cref="string"/> representation that is encoded with base-58 digits. The encoded <see cref="string"/> contains the checksum of the binary data.
        /// </summary>
        /// <param name="data">The byte array to be encoded.</param>
        /// <returns>The encoded <see cref="string"/>.</returns>
        [ContractMethod(CpuFee = 1 << 16)]
        public static string Base58CheckEncode([MaxLength(MaxInputLength)] ReadOnlyMemory<byte> data)
        {
            return Base58.Base58CheckEncode(data.Span);
        }

        /// <summary>
        /// Converts the specified <see cref="string"/>, which encodes binary data as base-58 digits, to an equivalent byte array. The encoded <see cref="string"/> contains the checksum of the binary data.
        /// </summary>
        /// <param name="s">The base58 <see cref="string"/>.</param>
        /// <returns>The decoded byte array.</returns>
        [ContractMethod(CpuFee = 1 << 16)]
        public static byte[] Base58CheckDecode([MaxLength(MaxInputLength)] string s)
        {
            return Base58.Base58CheckDecode(s);
        }

        [ContractMethod(Hardfork.HF_Faun, CpuFee = 1 << 5)]
        private static string HexEncode([MaxLength(MaxInputLength)] ReadOnlyMemory<byte> bytes)
        {
            return bytes.ToHexString();
        }

        [ContractMethod(Hardfork.HF_Faun, CpuFee = 1 << 5)]
        private static byte[] HexDecode([MaxLength(MaxInputLength)] string str)
        {
            return str.HexToBytes();
        }

        [ContractMethod(CpuFee = 1 << 5)]
        private static int MemoryCompare([MaxLength(MaxInputLength)] ReadOnlyMemory<byte> str1, [MaxLength(MaxInputLength)] ReadOnlyMemory<byte> str2)
        {
            return Math.Sign(str1.Span.SequenceCompareTo(str2.Span));
        }

        [ContractMethod(CpuFee = 1 << 6)]
        private static int MemorySearch([MaxLength(MaxInputLength)] ReadOnlyMemory<byte> mem, ReadOnlyMemory<byte> value)
        {
            return MemorySearch(mem, value, 0, false);
        }

        [ContractMethod(CpuFee = 1 << 6)]
        private static int MemorySearch([MaxLength(MaxInputLength)] ReadOnlyMemory<byte> mem, ReadOnlyMemory<byte> value, int start)
        {
            return MemorySearch(mem, value, start, false);
        }

        [ContractMethod(CpuFee = 1 << 6)]
        private static int MemorySearch([MaxLength(MaxInputLength)] ReadOnlyMemory<byte> mem, ReadOnlyMemory<byte> value, int start, bool backward)
        {
            if (backward)
            {
                return mem.Span[..start].LastIndexOf(value.Span);
            }
            else
            {
                int index = mem.Span[start..].IndexOf(value.Span);
                if (index < 0) return -1;
                return index + start;
            }
        }

        [ContractMethod(CpuFee = 1 << 8)]
        private static string[] StringSplit(ApplicationEngine engine, [MaxLength(MaxInputLength)] string str, string separator)
        {
            return StringSplit(engine, str, separator, false);
        }

        [ContractMethod(CpuFee = 1 << 8)]
        private static string[] StringSplit(ApplicationEngine engine, [MaxLength(MaxInputLength)] string str, string separator, bool removeEmptyEntries)
        {
            // Huyao: empty separator splits by Unicode scalar values (Go strings.Split).
            if (engine.IsHardforkEnabled(Hardfork.HF_Huyao) && string.IsNullOrEmpty(separator))
            {
                if (string.IsNullOrEmpty(str))
                    return [];

                return [.. str.EnumerateRunes().Select(static r => r.ToString())];
            }

            return str.Split(separator, removeEmptyEntries ? StringSplitOptions.RemoveEmptyEntries : StringSplitOptions.None);
        }

        [ContractMethod(CpuFee = 1 << 8)]
        private static int StrLen(ApplicationEngine engine, [MaxLength(MaxInputLength)] string str)
        {
            // Grapheme breaks follow the runtime's Unicode version, so two nodes can disagree.
            // From Huyao, count code points. Those counts do not depend on that version.
            if (engine.IsHardforkEnabled(Hardfork.HF_Huyao))
                return str.EnumerateRunes().Count();

            return new StringInfo(str).LengthInTextElements;
        }
    }
}
