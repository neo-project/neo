// Copyright (C) 2015-2026 The Neo Project.
//
// ByteExtensions.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.IO.Hashing;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Neo.Extensions
{
    public static class ByteExtensions
    {
        private static readonly long s_xxHash3Seed = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(sizeof(long)));
        private const string s_hexChars = "0123456789abcdef";

        /// <summary>
        /// Computes a 32-bit hash code using XXH3 with the per-process seed.
        /// </summary>
        /// <param name="value">The input to compute the hash code for.</param>
        /// <returns>The computed hash code.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int XxHash3_32(this ReadOnlySpan<byte> value) => value.XxHash3_32(s_xxHash3Seed);

        /// <summary>
        /// Computes a 32-bit hash code using XXH3 with the specified seed.
        /// </summary>
        /// <param name="value">The input to compute the hash code for.</param>
        /// <param name="seed">The seed used by XXH3.</param>
        /// <returns>The computed hash code.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int XxHash3_32(this ReadOnlySpan<byte> value, long seed)
        {
            return HashCode.Combine(XxHash3.HashToUInt64(value, seed));
        }

        /// <summary>
        /// Computes a 32-bit hash code using XXH3 with the per-process seed.
        /// </summary>
        /// <param name="value">The input to compute the hash code for.</param>
        /// <returns>The computed hash code.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int XxHash3_32(this byte[] value) => XxHash3_32(value.AsSpan());

        /// <summary>
        /// Computes a 32-bit hash code using XXH3 with the specified seed.
        /// </summary>
        /// <param name="value">The input to compute the hash code for.</param>
        /// <param name="seed">The seed used by XXH3.</param>
        /// <returns>The computed hash code.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int XxHash3_32(this byte[] value, long seed)
        {
            return XxHash3_32(value.AsSpan(), seed);
        }

        /// <summary>
        /// Converts a byte array to hex <see cref="string"/>.
        /// </summary>
        /// <param name="value">The byte array to convert.</param>
        /// <returns>The converted hex <see cref="string"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="value"/> is null.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string ToHexString(this byte[]? value)
        {
            ArgumentNullException.ThrowIfNull(value);

            return Convert.ToHexStringLower(value);
        }

        /// <summary>
        /// Converts a byte array to hex <see cref="string"/>.
        /// </summary>
        /// <param name="value">The byte array to convert.</param>
        /// <returns>The converted hex <see cref="string"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="value"/> is null.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string ToHexString(this ReadOnlyMemory<byte> value)
        {
            return Convert.ToHexStringLower(value.Span);
        }

        /// <summary>
        /// Converts a byte array to hex <see cref="string"/>.
        /// </summary>
        /// <param name="value">The byte array to convert.</param>
        /// <returns>The converted hex <see cref="string"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="value"/> is null.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string ToHexString(this Memory<byte> value)
        {
            return Convert.ToHexStringLower(value.Span);
        }

        /// <summary>
        /// Converts a byte array to hex <see cref="string"/>.
        /// </summary>
        /// <param name="value">The byte array to convert.</param>
        /// <param name="reverse">Indicates whether it should be converted in the reversed byte order.</param>
        /// <returns>The converted hex <see cref="string"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="value"/> is null.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string ToHexString(this byte[]? value, bool reverse = false)
        {
            ArgumentNullException.ThrowIfNull(value);

            return ToHexString(value.AsSpan(), reverse);
        }

        /// <summary>
        /// Converts a byte span to hex <see cref="string"/>.
        /// </summary>
        /// <param name="value">The byte array to convert.</param>
        /// <param name="reverse">Indicates whether it should be converted in the reversed byte order.</param>
        /// <returns>The converted hex <see cref="string"/>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string ToHexString(this ReadOnlySpan<byte> value, bool reverse = false)
        {
            if (!reverse) return ToHexString(value);

            return string.Create(value.Length * 2, value, (span, bytes) =>
            {
                for (var i = 0; i < bytes.Length; i++)
                {
                    var b = bytes[bytes.Length - i - 1];
                    span[i * 2] = s_hexChars[b >> 4];
                    span[i * 2 + 1] = s_hexChars[b & 0xF];
                }
            });
        }

        /// <summary>
        /// Converts a byte array to hex <see cref="string"/>.
        /// </summary>
        /// <param name="value">The byte array to convert.</param>
        /// <returns>The converted hex <see cref="string"/>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string ToHexString(this ReadOnlySpan<byte> value)
        {
            return Convert.ToHexStringLower(value);
        }

        /// <summary>
        /// Converts a byte array to a read-only span.
        /// </summary>
        /// <param name="value">The byte array to convert.</param>
        /// <returns>The converted read-only span.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ReadOnlySpan<byte> AsReadOnlySpan(this byte[] value) => value;

        /// <summary>
        /// All bytes are zero or not in a byte array
        /// </summary>
        /// <param name="x">The byte array</param>
        /// <returns>false if all bytes are zero, true otherwise</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool NotZero(this ReadOnlySpan<byte> x)
        {
            return x.IndexOfAnyExcept((byte)0) >= 0;
        }
    }
}
