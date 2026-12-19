// Copyright (C) 2015-2026 The Neo Project.
//
// Message.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.IO;
using K4os.Compression.LZ4;
using Neo.Extensions;
using Neo.IO;
using Neo.IO.Caching;
using Neo.Network.P2P.Capabilities;
using Neo.Network.P2P.Payloads;
using System;
using System.IO;

namespace Neo.Network.P2P
{
    /// <summary>
    /// Represents a message on the NEO network.
    /// </summary>
    public class Message : ISerializable
    {
        /// <summary>
        /// Indicates the maximum size of <see cref="Payload"/> (32 MB).
        /// </summary>
        public const int PayloadMaxSize = 0x02000000;

        private const int CompressionMinSize = 128;
        private const int CompressionThreshold = 64;

        // Structural upper bounds for per-command payloads (accounting for up to 9-byte VarInt prefixes).
        private const int MaxVarIntSize = sizeof(byte) + sizeof(ulong);
        private const int MaxWitnessSize =
            (MaxVarIntSize + Witness.MaxInvocationScript) +
            (MaxVarIntSize + Witness.MaxVerificationScript);
        private const int MaxHeaderSize =
            sizeof(uint) + UInt256.Length + UInt256.Length + sizeof(ulong) +
            sizeof(ulong) + sizeof(uint) + sizeof(byte) + UInt160.Length +
            MaxVarIntSize + MaxWitnessSize;
        private const int MaxCapabilitySize =
            sizeof(NodeCapabilityType) + MaxVarIntSize + UnknownCapability.MaxDataSize;
        private const int MaxCapabilitiesArraySize =
            MaxVarIntSize + VersionPayload.MaxCapabilities * MaxCapabilitySize;
        private const int MaxVersionPayloadSize =
            4 * sizeof(uint) + (MaxVarIntSize + 1024) + MaxCapabilitiesArraySize;
        private const int MaxAddrPayloadSize =
            MaxVarIntSize + AddrPayload.MaxCountToSend * (sizeof(uint) + 16 + MaxCapabilitiesArraySize);
        private const int MaxPingPayloadSize = 3 * sizeof(uint);
        private const int MaxGetBlockByIndexPayloadSize = sizeof(uint) + sizeof(short);
        private const int MaxHeadersPayloadSize =
            MaxVarIntSize + HeadersPayload.MaxHeadersCount * MaxHeaderSize;
        private const int MaxGetBlocksPayloadSize = UInt256.Length + sizeof(short);
        private const int MaxInvPayloadSize =
            sizeof(InventoryType) + MaxVarIntSize + InvPayload.MaxHashesCount * UInt256.Length;
        private const int MaxExtensiblePayloadSize =
            (MaxVarIntSize + ExtensiblePayload.MaxCategorySize) + 2 * sizeof(uint) + UInt160.Length +
            (MaxVarIntSize + ExtensiblePayload.MaxDataSize) + sizeof(byte) + MaxWitnessSize;
        private const int MaxFilterLoadPayloadSize =
            (MaxVarIntSize + 36000) + sizeof(byte) + sizeof(uint);
        private const int MaxFilterAddPayloadSize = MaxVarIntSize + 520;
        private const int MaxMerkleBlockPayloadSize =
            MaxHeaderSize + MaxVarIntSize +
            (MaxVarIntSize + 65536 * UInt256.Length) +
            (MaxVarIntSize + (ushort.MaxValue + 7) / 8);

        /// <summary>
        /// The flags of the message.
        /// </summary>
        public MessageFlags Flags;

        /// <summary>
        /// The command of the message.
        /// </summary>
        public MessageCommand Command;

        /// <summary>
        /// The payload of the message.
        /// </summary>
        public ISerializable? Payload;

        private ReadOnlyMemory<byte> _payloadRaw;

        private ReadOnlyMemory<byte> _payloadCompressed;

        /// <summary>
        /// True if the message is compressed
        /// </summary>
        public bool IsCompressed => Flags.HasFlag(MessageFlags.Compressed);

        public int Size => sizeof(MessageFlags) + sizeof(MessageCommand) + _payloadCompressed.GetVarSize();

        // Budget both serialized buffers and the serialized size of the object graph.
        // This is an accounting bound, not an estimate of exact CLR heap usage.
        internal long QueueSize => (long)(Payload?.Size ?? 0) + _payloadRaw.Length +
            (_payloadRaw.Equals(_payloadCompressed) ? 0 : _payloadCompressed.Length) + 3;

        /// <summary>
        /// True if the message should be compressed
        /// </summary>
        /// <param name="command">Command</param>
        /// <returns>True if allow the compression</returns>
        private static bool ShallICompress(MessageCommand command)
        {
            return
                command == MessageCommand.Block ||
                command == MessageCommand.Extensible ||
                command == MessageCommand.Transaction ||
                command == MessageCommand.Headers ||
                command == MessageCommand.Addr ||
                command == MessageCommand.MerkleBlock ||
                command == MessageCommand.FilterLoad ||
                command == MessageCommand.FilterAdd;
        }

        internal static int GetPayloadMaxSize(MessageCommand command)
        {
            return command switch
            {
                MessageCommand.Version => MaxVersionPayloadSize,
                MessageCommand.Verack or MessageCommand.GetAddr or MessageCommand.Mempool or
                MessageCommand.Reject or MessageCommand.FilterClear or MessageCommand.Alert => 0,
                MessageCommand.Addr => MaxAddrPayloadSize,
                MessageCommand.Ping or MessageCommand.Pong => MaxPingPayloadSize,
                MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex => MaxGetBlockByIndexPayloadSize,
                MessageCommand.Headers => MaxHeadersPayloadSize,
                MessageCommand.GetBlocks => MaxGetBlocksPayloadSize,
                MessageCommand.Inv or MessageCommand.GetData or MessageCommand.NotFound => MaxInvPayloadSize,
                MessageCommand.Transaction => Transaction.MaxTransactionSize,
                MessageCommand.Block => PayloadMaxSize,
                MessageCommand.Extensible => MaxExtensiblePayloadSize,
                MessageCommand.FilterLoad => MaxFilterLoadPayloadSize,
                MessageCommand.FilterAdd => MaxFilterAddPayloadSize,
                MessageCommand.MerkleBlock => MaxMerkleBlockPayloadSize,
                _ => throw new FormatException($"Invalid message command: {command}.")
            };
        }

        private static int ValidateHeader(MessageFlags flags, MessageCommand command)
        {
            if ((flags & ~MessageFlags.Compressed) != 0)
                throw new FormatException($"Invalid message flags: {flags}.");
            int maxPayloadSize = GetPayloadMaxSize(command);
            if (flags.HasFlag(MessageFlags.Compressed) && !ShallICompress(command))
                throw new FormatException($"Compression is not allowed for {command} messages.");
            return maxPayloadSize;
        }

        private static int GetMaxWireLength(MessageFlags flags, int maxPayloadSize) =>
            flags.HasFlag(MessageFlags.Compressed)
                ? Math.Min(PayloadMaxSize, sizeof(int) + LZ4Codec.MaximumOutputSize(maxPayloadSize))
                : maxPayloadSize;

        private static void ValidatePayloadLength(MessageCommand command, MessageFlags flags, ulong length, int maxPayloadSize)
        {
            if (maxPayloadSize == 0 && length != 0)
                throw new FormatException($"The {command} message must not contain a payload.");
            if (maxPayloadSize != 0 && length == 0)
                throw new FormatException($"The {command} message requires a payload.");
            if (length > (ulong)GetMaxWireLength(flags, maxPayloadSize))
                throw new FormatException($"Invalid payload length: {length}. The {command} payload size exceeds the maximum of {maxPayloadSize} bytes.");
            if (flags.HasFlag(MessageFlags.Compressed) && length < sizeof(int))
                throw new FormatException("Compressed payload has an incomplete header.");
        }

        /// <summary>
        /// Creates a new instance of the <see cref="Message"/> class.
        /// </summary>
        /// <param name="command">The command of the message.</param>
        /// <param name="payload">The payload of the message. For the messages that don't require a payload, it should be <see langword="null"/>.</param>
        /// <returns><see cref="Message"/></returns>
        public static Message Create(MessageCommand command, ISerializable? payload = null)
        {
            var maxPayloadSize = GetPayloadMaxSize(command);
            var tryCompression = ShallICompress(command);
            if (payload is ExtensiblePayload extensible && extensible.Data.Length > ExtensiblePayload.MaxDataSize)
                throw new FormatException("Extensible data exceeds the maximum allowed size.");

            Message message = new()
            {
                Flags = MessageFlags.None,
                Command = command,
                Payload = payload,
                _payloadRaw = payload?.ToArray() ?? Array.Empty<byte>()
            };

            // Keep the existing ability to construct an empty message as a local placeholder.
            // Non-empty payloads must obey the same limits as incoming messages.
            if (message._payloadRaw.Length != 0)
                ValidatePayloadLength(command, MessageFlags.None, (ulong)message._payloadRaw.Length, maxPayloadSize);
            message._payloadCompressed = message._payloadRaw;

            // Do not allocate a retained buffer for an ineffective compression attempt.
            if (tryCompression && message._payloadRaw.Length > CompressionMinSize &&
                message._payloadRaw.Span.TryCompressLz4(message._payloadRaw.Length - CompressionThreshold - 1, out var compressed))
            {
                message._payloadCompressed = compressed;
                message.Flags |= MessageFlags.Compressed;
            }

            return message;
        }

        private void DecompressPayload(int maxPayloadSize)
        {
            if (maxPayloadSize == 0)
            {
                Payload = null;
                _payloadRaw = ReadOnlyMemory<byte>.Empty;
                return;
            }

            ReadOnlyMemory<byte> decompressed = IsCompressed
                ? _payloadCompressed.Span.DecompressLz4(maxPayloadSize)
                : _payloadCompressed;
            Payload = ReflectionCache<MessageCommand>.CreateSerializable(Command, decompressed, checkTrailingBytes: true);
        }

        void ISerializable.Deserialize(ref MemoryReader reader)
        {
            _payloadRaw = ReadOnlyMemory<byte>.Empty;
            Flags = (MessageFlags)reader.ReadByte();
            Command = (MessageCommand)reader.ReadByte();
            var maxPayloadSize = ValidateHeader(Flags, Command);
            _payloadCompressed = reader.ReadVarMemory(GetMaxWireLength(Flags, maxPayloadSize));
            ValidatePayloadLength(Command, Flags, (ulong)_payloadCompressed.Length, maxPayloadSize);
            DecompressPayload(maxPayloadSize);
        }

        void ISerializable.Serialize(BinaryWriter writer)
        {
            writer.Write((byte)Flags);
            writer.Write((byte)Command);
            writer.WriteVarBytes(_payloadCompressed.Span);
        }

        public byte[] ToArray(bool enablecompression)
        {
            if (enablecompression || !IsCompressed)
            {
                return this.ToArray();
            }
            else
            {
                // Avoid compression

                using MemoryStream ms = new();
                using BinaryWriter writer = new(ms, Utility.StrictUTF8, true);

                writer.Write((byte)(Flags & ~MessageFlags.Compressed));
                writer.Write((byte)Command);
                // An incoming message has no retained raw buffer. Decode only if it is
                // explicitly serialized without compression.
                var raw = _payloadRaw.IsEmpty
                    ? _payloadCompressed.Span.DecompressLz4(GetPayloadMaxSize(Command))
                    : _payloadRaw;
                writer.WriteVarBytes(raw.Span);

                writer.Flush();
                return ms.ToArray();
            }
        }

        internal static int TryDeserialize(ByteString data, out Message? msg)
        {
            msg = null;
            if (data.Count < 3) return 0;

            var flags = (MessageFlags)data[0];
            var command = (MessageCommand)data[1];
            var maxPayloadSize = ValidateHeader(flags, command);

            ulong length = data[2];
            var payloadIndex = 3;

            if (length == 0xFD)
            {
                if (data.Count < 5) return 0;
                length = ReadLittleEndian(data, payloadIndex, 2);
                payloadIndex += 2;
            }
            else if (length == 0xFE)
            {
                if (data.Count < 7) return 0;
                length = ReadLittleEndian(data, payloadIndex, 4);
                payloadIndex += 4;
            }
            else if (length == 0xFF)
            {
                if (data.Count < 11) return 0;
                length = ReadLittleEndian(data, payloadIndex, 8);
                payloadIndex += 8;
            }

            ValidatePayloadLength(command, flags, length, maxPayloadSize);

            if (data.Count < (int)length + payloadIndex) return 0;

            msg = new Message()
            {
                Flags = flags,
                Command = command,
                _payloadCompressed = length <= 0 ? ReadOnlyMemory<byte>.Empty : data.Slice(payloadIndex, (int)length).ToArray()
            };
            msg.DecompressPayload(maxPayloadSize);

            return payloadIndex + (int)length;
        }

        private static ulong ReadLittleEndian(ByteString data, int index, int size)
        {
            ulong value = 0;
            for (int i = 0; i < size; i++)
                value |= (ulong)data[index + i] << (8 * i);
            return value;
        }
    }
}
