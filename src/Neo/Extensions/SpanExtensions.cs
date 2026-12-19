// Copyright (C) 2015-2026 The Neo Project.
//
// SpanExtensions.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using K4os.Compression.LZ4;
using System;
using System.Buffers;
using System.Buffers.Binary;

namespace Neo.Extensions
{
    public static class SpanExtensions
    {
        /// <summary>
        /// Compresses the specified data using the LZ4 algorithm.
        /// </summary>
        /// <param name="data">The data to be compressed.</param>
        /// <returns>The compressed data.</returns>
        public static ReadOnlyMemory<byte> CompressLz4(this ReadOnlySpan<byte> data)
        {
            return TryCompressLz4(data, sizeof(int) + LZ4Codec.MaximumOutputSize(data.Length), out var compressed)
                ? compressed
                : throw new InvalidOperationException("LZ4 compression failed.");
        }

        /// <summary>
        /// Compresses the specified data using the LZ4 algorithm.
        /// </summary>
        /// <param name="data">The data to be compressed.</param>
        /// <returns>The compressed data.</returns>
        public static ReadOnlyMemory<byte> CompressLz4(this Span<byte> data)
        {
            return ((ReadOnlySpan<byte>)data).CompressLz4();
        }

        // Only retain the bytes actually encoded; the temporary buffer is returned even if
        // the data cannot be compressed within the caller's output budget.
        internal static bool TryCompressLz4(this ReadOnlySpan<byte> data, int maxLength, out ReadOnlyMemory<byte> compressed)
        {
            compressed = ReadOnlyMemory<byte>.Empty;
            if (maxLength < sizeof(int)) return false;

            var buffer = ArrayPool<byte>.Shared.Rent(maxLength);
            try
            {
                var length = LZ4Codec.Encode(data, buffer.AsSpan(sizeof(int), maxLength - sizeof(int)));
                if (length < 0 || (length == 0 && !data.IsEmpty)) return false;
                BinaryPrimitives.WriteInt32LittleEndian(buffer, data.Length);
                compressed = buffer.AsSpan(0, sizeof(int) + length).ToArray();
                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        // Maximum theoretical LZ4 raw-block expansion is 255 output bytes per compressed byte
        // (each extra match-length byte adds at most 255 bytes; token + offset bytes expand far less).
        private const long MaxLz4ExpansionFactor = 255;

        /// <summary>
        /// Decompresses the specified data using the LZ4 algorithm.
        /// </summary>
        /// <param name="data">The compressed data.</param>
        /// <param name="maxOutput">The maximum data size after decompression.</param>
        /// <returns>The original data.</returns>
        public static byte[] DecompressLz4(this ReadOnlySpan<byte> data, int maxOutput)
        {
            if (data.Length < sizeof(int))
                throw new FormatException($"`data` length({data.Length}) is smaller than header size({sizeof(int)})");
            var length = BinaryPrimitives.ReadInt32LittleEndian(data);
            if (length < 0 || length > maxOutput)
                throw new FormatException($"`length`({length}) is out of range [0, {maxOutput}]");
            var compressedLength = data.Length - sizeof(int);
            if (length > compressedLength * MaxLz4ExpansionFactor)
                throw new FormatException($"`length`({length}) exceeds maximum possible LZ4 output for {compressedLength} compressed bytes");
            var result = GC.AllocateUninitializedArray<byte>(length);

            var decoded = LZ4Codec.Decode(data[sizeof(int)..], result);
            if (decoded != length)
                throw new FormatException($"`length`({length}) does not match the decompressed data length({decoded})");
            return result;
        }

        /// <summary>
        /// Decompresses the specified data using the LZ4 algorithm.
        /// </summary>
        /// <param name="data">The compressed data.</param>
        /// <param name="maxOutput">The maximum data size after decompression.</param>
        /// <returns>The original data.</returns>
        public static byte[] DecompressLz4(this Span<byte> data, int maxOutput)
        {
            return ((ReadOnlySpan<byte>)data).DecompressLz4(maxOutput);
        }
    }
}
