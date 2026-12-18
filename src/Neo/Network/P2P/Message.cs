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
using Neo.Extensions;
using Neo.IO;
using Neo.IO.Caching;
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

        /// <summary>
        /// Indicates whether the command may include a payload.
        /// </summary>
        protected virtual bool CanCarryPayload => Command switch
        {
            MessageCommand.Verack or MessageCommand.GetAddr or MessageCommand.Mempool or MessageCommand.Reject or MessageCommand.FilterClear or MessageCommand.Alert => false,
            _ => true
        };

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

        /// <summary>
        /// Creates a new instance of the <see cref="Message"/> class.
        /// </summary>
        /// <param name="command">The command of the message.</param>
        /// <param name="payload">The payload of the message. For the messages that don't require a payload, it should be <see langword="null"/>.</param>
        /// <returns><see cref="Message"/></returns>
        public static Message Create(MessageCommand command, ISerializable? payload = null)
        {
            var tryCompression = ShallICompress(command);

            Message message = new()
            {
                Flags = MessageFlags.None,
                Command = command,
                Payload = payload
            };

            message._payloadRaw = payload?.ToArray() ?? Array.Empty<byte>();
            if (!message.CanCarryPayload && message._payloadRaw.Length != 0)
                throw new FormatException($"The {command} message must not contain a payload.");
            message._payloadCompressed = message._payloadRaw;

            // Try compression
            if (tryCompression && message._payloadCompressed.Length > CompressionMinSize)
            {
                var compressed = message._payloadCompressed.Span.CompressLz4();
                if (compressed.Length < message._payloadCompressed.Length - CompressionThreshold)
                {
                    message._payloadCompressed = compressed;
                    message.Flags |= MessageFlags.Compressed;
                }
            }

            return message;
        }

        private void DecompressPayload()
        {
            if (!CanCarryPayload)
            {
                if (_payloadCompressed.Length != 0)
                    throw new FormatException($"The {Command} message must not contain a payload.");
                return;
            }
            if (_payloadCompressed.Length == 0)
            {
                Payload = ReflectionCache<MessageCommand>.CreateSerializable(Command, ReadOnlyMemory<byte>.Empty, checkTrailingBytes: true);
                return;
            }
            var maxLength = PayloadMaxSize;
            if (Command == MessageCommand.Transaction)
                maxLength = Transaction.MaxTransactionSize;
            ReadOnlyMemory<byte> decompressed;
            if (Flags.HasFlag(MessageFlags.Compressed))
            {
                decompressed = _payloadCompressed.Span.DecompressLz4(maxLength);
            }
            else
            {
                if (_payloadCompressed.Length > maxLength)
                    throw new FormatException($"The {Command} payload size exceeds the maximum of {maxLength} bytes.");
                decompressed = _payloadCompressed;
            }
            Payload = ReflectionCache<MessageCommand>.CreateSerializable(Command, decompressed, checkTrailingBytes: true);
        }

        void ISerializable.Deserialize(ref MemoryReader reader)
        {
            Flags = (MessageFlags)reader.ReadByte();
            Command = (MessageCommand)reader.ReadByte();
            _payloadCompressed = reader.ReadVarMemory(PayloadMaxSize);
            DecompressPayload();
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
                writer.WriteVarBytes(_payloadRaw.Span);

                writer.Flush();
                return ms.ToArray();
            }
        }

        internal static int TryDeserialize(ByteString data, out Message? msg)
        {
            msg = null;
            if (data.Count < 3) return 0;

            var flags = (MessageFlags)data[0];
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

            if (length > PayloadMaxSize) throw new FormatException($"Invalid payload length: {length}. The payload size exceeds the maximum allowed size of {PayloadMaxSize} bytes.");

            if (data.Count < (int)length + payloadIndex) return 0;

            msg = new Message()
            {
                Flags = flags,
                Command = (MessageCommand)data[1],
                _payloadCompressed = length <= 0 ? ReadOnlyMemory<byte>.Empty : data.Slice(payloadIndex, (int)length).ToArray()
            };
            msg.DecompressPayload();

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
