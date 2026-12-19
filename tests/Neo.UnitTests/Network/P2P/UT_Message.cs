// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Message.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.IO;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.VM;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace Neo.UnitTests.Network.P2P
{
    [TestClass]
    public class UT_Message
    {
        private sealed class EmptyPayload : ISerializable
        {
            public int Size => 0;
            public void Deserialize(ref MemoryReader reader) { }
            public void Serialize(BinaryWriter writer) { }
        }

        [TestMethod]
        public void Serialize_Deserialize()
        {
            var payload = PingPayload.Create(uint.MaxValue);
            var msg = Message.Create(MessageCommand.Ping, payload);
            var buffer = msg.ToArray();
            var copy = buffer.AsSerializable<Message>();
            var payloadCopy = (PingPayload)copy.Payload;

            Assert.AreEqual(msg.Command, copy.Command);
            Assert.AreEqual(msg.Flags, copy.Flags);
            Assert.AreEqual(payload.Size + 3, msg.Size);

            Assert.AreEqual(payload.LastBlockIndex, payloadCopy.LastBlockIndex);
            Assert.AreEqual(payload.Nonce, payloadCopy.Nonce);
            Assert.AreEqual(payload.Timestamp, payloadCopy.Timestamp);
        }

        [TestMethod]
        public void Serialize_Deserialize_WithoutPayload()
        {
            var msg = Message.Create(MessageCommand.GetAddr);
            var buffer = msg.ToArray();
            var copy = buffer.AsSerializable<Message>();

            Assert.AreEqual(msg.Command, copy.Command);
            Assert.AreEqual(msg.Flags, copy.Flags);
            Assert.IsNull(copy.Payload);
        }

        [TestMethod]
        public void ToArray()
        {
            var payload = PingPayload.Create(uint.MaxValue);
            var msg = Message.Create(MessageCommand.Ping, payload);
            _ = msg.ToArray();

            Assert.AreEqual(payload.Size + 3, msg.Size);
        }

        [TestMethod]
        public void Serialize_Deserialize_ByteString()
        {
            var payload = PingPayload.Create(uint.MaxValue);
            var msg = Message.Create(MessageCommand.Ping, payload);
            var buffer = ByteString.CopyFrom(msg.ToArray());
            var length = Message.TryDeserialize(buffer, out var copy);

            var payloadCopy = (PingPayload)copy.Payload;

            Assert.AreEqual(msg.Command, copy.Command);
            Assert.AreEqual(msg.Flags, copy.Flags);

            Assert.AreEqual(payload.LastBlockIndex, payloadCopy.LastBlockIndex);
            Assert.AreEqual(payload.Nonce, payloadCopy.Nonce);
            Assert.AreEqual(payload.Timestamp, payloadCopy.Timestamp);

            Assert.AreEqual(length, buffer.Count);
        }

        [TestMethod]
        public void ToArray_WithoutPayload()
        {
            var msg = Message.Create(MessageCommand.GetAddr);
            _ = msg.ToArray();
        }

        [TestMethod]
        public void Serialize_Deserialize_WithoutPayload_ByteString()
        {
            var msg = Message.Create(MessageCommand.GetAddr);
            var buffer = ByteString.CopyFrom(msg.ToArray());
            var length = Message.TryDeserialize(buffer, out var copy);

            Assert.AreEqual(msg.Command, copy.Command);
            Assert.AreEqual(msg.Flags, copy.Flags);
            Assert.IsNull(copy.Payload);

            Assert.AreEqual(length, buffer.Count);
        }

        [TestMethod]
        public void MultipleSizes()
        {
            var msg = Message.Create(MessageCommand.GetAddr);
            var buffer = msg.ToArray();

            var length = Message.TryDeserialize(ByteString.Empty, out var copy);
            Assert.AreEqual(0, length);
            Assert.IsNull(copy);

            length = Message.TryDeserialize(ByteString.CopyFrom(buffer), out copy);
            Assert.AreEqual(buffer.Length, length);
            Assert.IsNotNull(copy);

            length = Message.TryDeserialize(ByteString.CopyFrom(buffer.Take(2).Concat(new byte[] { 0xFD }).ToArray()), out copy);
            Assert.AreEqual(0, length);
            Assert.IsNull(copy);

            length = Message.TryDeserialize(ByteString.CopyFrom(buffer.Take(2).Concat(new byte[] { 0xFD, buffer[2], 0x00 }).Concat(buffer.Skip(3)).ToArray()), out copy);
            Assert.AreEqual(buffer.Length + 2, length);
            Assert.IsNotNull(copy);

            // An impossible payload length can be rejected without waiting for the payload.
            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(
                ByteString.CopyFrom(buffer.Take(2).Concat(new byte[] { 0xFD, 0x01, 0x00 }).ToArray()), out _));

            length = Message.TryDeserialize(ByteString.CopyFrom(buffer.Take(2).Concat(new byte[] { 0xFE }).Concat(buffer.Skip(3)).ToArray()), out copy);
            Assert.AreEqual(0, length);
            Assert.IsNull(copy);

            length = Message.TryDeserialize(ByteString.CopyFrom(buffer.Take(2).Concat(new byte[] { 0xFE, buffer[2], 0x00, 0x00, 0x00 }).Concat(buffer.Skip(3)).ToArray()), out copy);
            Assert.AreEqual(buffer.Length + 4, length);
            Assert.IsNotNull(copy);

            length = Message.TryDeserialize(ByteString.CopyFrom(buffer.Take(2).Concat(new byte[] { 0xFF }).Concat(buffer.Skip(3)).ToArray()), out copy);
            Assert.AreEqual(0, length);
            Assert.IsNull(copy);

            length = Message.TryDeserialize(ByteString.CopyFrom(buffer.Take(2).Concat(new byte[] { 0xFF, buffer[2], 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }).Concat(buffer.Skip(3)).ToArray()), out copy);
            Assert.AreEqual(buffer.Length + 8, length);
            Assert.IsNotNull(copy);

            // Big message

            Assert.ThrowsExactly<FormatException>(() => _ = Message.TryDeserialize(ByteString.CopyFrom(buffer.Take(2).Concat(new byte[] { 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01 }).Concat(buffer.Skip(3)).ToArray()), out copy));
        }

        [TestMethod]
        public void Compression()
        {
            var payload = new Transaction()
            {
                Nonce = 1,
                Version = 0,
                Attributes = [],
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Signers = [new() { Account = UInt160.Zero }],
                Witnesses = [Witness.Empty],
            };

            var msg = Message.Create(MessageCommand.Transaction, payload);
            var buffer = msg.ToArray();

            Assert.HasCount(56, buffer);

            byte[] script = new byte[100];
            Array.Fill(script, (byte)OpCode.PUSH2);
            payload.Script = script;
            msg = Message.Create(MessageCommand.Transaction, payload);
            buffer = msg.ToArray();

            Assert.HasCount(30, buffer);
            Assert.IsTrue(msg.Flags.HasFlag(MessageFlags.Compressed));

            _ = Message.TryDeserialize(ByteString.CopyFrom(msg.ToArray()), out var copy);
            Assert.IsNotNull(copy);

            Assert.IsTrue(copy.Flags.HasFlag(MessageFlags.Compressed));
        }

        [TestMethod]
        public void OversizedTransactionPayload_IsRejectedBeforeDeserialization()
        {
            var payload = new byte[Transaction.MaxTransactionSize + 1];
            foreach (bool compressed in new[] { false, true })
            {
                ReadOnlyMemory<byte> encoded = compressed ? payload.AsSpan().CompressLz4() : payload;
                var buffer = new byte[7 + encoded.Length];
                buffer[0] = compressed ? (byte)MessageFlags.Compressed : (byte)MessageFlags.None;
                buffer[1] = (byte)MessageCommand.Transaction;
                buffer[2] = 0xFE;
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(3, 4), encoded.Length);
                encoded.Span.CopyTo(buffer.AsSpan(7));

                var exception = Assert.ThrowsExactly<FormatException>(() =>
                    Message.TryDeserialize(ByteString.CopyFrom(buffer), out _));
                Assert.Contains(compressed ? "out of range" : "payload size exceeds the maximum", exception.Message);
            }
        }

        [TestMethod]
        public void PayloadlessCommandWithData_IsRejected()
        {
            foreach (var command in new[]
            {
                MessageCommand.Verack,
                MessageCommand.GetAddr,
                MessageCommand.Mempool,
                MessageCommand.Reject,
                MessageCommand.FilterClear,
                MessageCommand.Alert
            })
            {
                Assert.ThrowsExactly<FormatException>(() =>
                    Message.Create(command, PingPayload.Create(uint.MaxValue)));

                var buffer = new byte[]
                {
                    (byte)MessageFlags.None,
                    (byte)command,
                    1,
                    0
                };

                var exception = Assert.ThrowsExactly<FormatException>(() =>
                    Message.TryDeserialize(ByteString.CopyFrom(buffer), out _));
                Assert.Contains("must not contain a payload", exception.Message);
            }
        }

        [TestMethod]
        public void PayloadlessCommandWithEmptySerializable_IsAccepted()
        {
            var message = Message.Create(MessageCommand.GetAddr, new EmptyPayload());
            var buffer = message.ToArray();
            var length = Message.TryDeserialize(ByteString.CopyFrom(buffer), out var copy);

            Assert.AreEqual(buffer.Length, length);
            Assert.IsNotNull(copy);
            Assert.IsNull(copy.Payload);
        }

        [TestMethod]
        public void CommandWithMissingPayload_IsRejected()
        {
            var buffer = new byte[]
            {
                (byte)MessageFlags.None,
                (byte)MessageCommand.Ping,
                0
            };

            Assert.ThrowsExactly<FormatException>(() =>
                Message.TryDeserialize(ByteString.CopyFrom(buffer), out _));
        }

        [TestMethod]
        public void CompressedMessageWithoutData_IsRejected()
        {
            foreach (var command in new[] { MessageCommand.GetAddr, MessageCommand.Ping })
            {
                var buffer = new byte[]
                {
                    (byte)MessageFlags.Compressed,
                    (byte)command,
                    0
                };

                Assert.ThrowsExactly<FormatException>(() =>
                    Message.TryDeserialize(ByteString.CopyFrom(buffer), out _));
            }
        }

        [TestMethod]
        public void ToArray_RespectsAllowCompression()
        {
            // Build a payload large enough that Message.Create will compress it.
            var script = new byte[100];
            Array.Fill(script, (byte)OpCode.NOP);
            var payload = new Transaction()
            {
                Nonce = 1,
                Version = 0,
                Attributes = [],
                Script = script,
                Signers = [new() { Account = UInt160.Zero }],
                Witnesses = [Witness.Empty],
            };

            var msg = Message.Create(MessageCommand.Transaction, payload);
            Assert.IsTrue(msg.IsCompressed, "Test setup requires a compressible Transaction message.");

            var compressed = msg.ToArray(enablecompression: true);
            var uncompressed = msg.ToArray(enablecompression: false);

            // enablecompression=true keeps the compressed on-wire form.
            Assert.IsTrue(msg.Flags.HasFlag(MessageFlags.Compressed));

            // enablecompression=false (remote DisableCompression / pre-Version) strips compression.
            Assert.IsGreaterThan(compressed.Length, uncompressed.Length);
            Assert.AreEqual((byte)MessageFlags.None, uncompressed[0]);
            Assert.AreEqual((byte)MessageCommand.Transaction, uncompressed[1]);

            // In-memory message is unchanged; only the serialized form is rewritten.
            Assert.IsTrue(msg.IsCompressed);

            // Peer that disallows compression can still deserialize the stripped form.
            var length = Message.TryDeserialize(ByteString.CopyFrom(uncompressed), out var copy);
            Assert.IsNotNull(copy);
            Assert.AreEqual(uncompressed.Length, length);
            Assert.IsFalse(copy.Flags.HasFlag(MessageFlags.Compressed));
            Assert.AreEqual(MessageCommand.Transaction, copy.Command);
            Assert.IsInstanceOfType<Transaction>(copy.Payload);
            Assert.AreEqual(100, ((Transaction)copy.Payload).Script.Length);
        }

        [TestMethod]
        public void ToArray_WithoutCompression_WhenNotCompressed()
        {
            var payload = PingPayload.Create(uint.MaxValue);
            var msg = Message.Create(MessageCommand.Ping, payload);
            Assert.IsFalse(msg.IsCompressed);

            var withFlag = msg.ToArray(enablecompression: true);
            var withoutFlag = msg.ToArray(enablecompression: false);

            Assert.AreSequenceEqual(withFlag, withoutFlag);
            Assert.AreSequenceEqual(withFlag, msg.ToArray());
        }

        private static byte[] BuildRawFrame(MessageFlags flags, MessageCommand command, ReadOnlySpan<byte> payload)
        {
            byte[] buffer;
            int offset;
            if (payload.Length <= 0xFC)
            {
                buffer = new byte[3 + payload.Length];
                buffer[2] = (byte)payload.Length;
                offset = 3;
            }
            else if (payload.Length <= ushort.MaxValue)
            {
                buffer = new byte[5 + payload.Length];
                buffer[2] = 0xFD;
                BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(3, 2), (ushort)payload.Length);
                offset = 5;
            }
            else
            {
                buffer = new byte[7 + payload.Length];
                buffer[2] = 0xFE;
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(3, 4), (uint)payload.Length);
                offset = 7;
            }
            buffer[0] = (byte)flags;
            buffer[1] = (byte)command;
            payload.CopyTo(buffer.AsSpan(offset));
            return buffer;
        }

        [TestMethod]
        public void CompressedNonCompressibleCommand_IsRejected()
        {
            var raw = new byte[Message.PayloadMaxSize];
            var compressed = raw.AsSpan().CompressLz4();
            var frame = BuildRawFrame(MessageFlags.Compressed, MessageCommand.Ping, compressed.Span);

            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(frame), out _));
            Assert.ThrowsExactly<FormatException>(() => frame.AsSerializable<Message>());
        }

        [TestMethod]
        public void UndefinedCommand_And_InvalidFlags_AreRejected()
        {
            var compressed = new byte[1024].AsSpan().CompressLz4();
            var unknownCompressed = BuildRawFrame(MessageFlags.Compressed, (MessageCommand)0x7F, compressed.Span);
            var unknownEmpty = BuildRawFrame(MessageFlags.None, (MessageCommand)0x7F, ReadOnlySpan<byte>.Empty);
            var invalidFlags = BuildRawFrame((MessageFlags)0x80, MessageCommand.GetAddr, ReadOnlySpan<byte>.Empty);

            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(unknownCompressed), out _));
            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(unknownEmpty), out _));
            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(invalidFlags), out _));
            Assert.ThrowsExactly<FormatException>(() => unknownEmpty.AsSerializable<Message>());
            Assert.ThrowsExactly<FormatException>(() => invalidFlags.AsSerializable<Message>());
            Assert.ThrowsExactly<FormatException>(() => Message.GetPayloadMaxSize((MessageCommand)0x7F));
        }

        [TestMethod]
        public void PayloadPresenceRules_AreEnforced()
        {
            // Payload-less commands must reject non-empty payloads.
            foreach (var cmd in new[]
            {
                MessageCommand.Verack,
                MessageCommand.GetAddr,
                MessageCommand.Mempool,
                MessageCommand.Reject,
                MessageCommand.FilterClear,
                MessageCommand.Alert
            })
            {
                var oneByteFrame = BuildRawFrame(MessageFlags.None, cmd, [0x00]);
                Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(oneByteFrame), out _));
                Assert.ThrowsExactly<FormatException>(() => oneByteFrame.AsSerializable<Message>());
            }

            // Commands with payloads must reject empty payloads.
            var emptyPing = BuildRawFrame(MessageFlags.None, MessageCommand.Ping, ReadOnlySpan<byte>.Empty);
            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(emptyPing), out _));
            Assert.ThrowsExactly<FormatException>(() => emptyPing.AsSerializable<Message>());

            var emptyCompressedTx = BuildRawFrame(MessageFlags.Compressed, MessageCommand.Transaction, ReadOnlySpan<byte>.Empty);
            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(emptyCompressedTx), out _));
        }

        [TestMethod]
        public void ExtensiblePayload_WithTrailingBytes_IsRejected()
        {
            var validExtensible = new ExtensiblePayload
            {
                Category = "a",
                ValidBlockStart = 0,
                ValidBlockEnd = uint.MaxValue,
                Sender = Witness.Empty.ScriptHash,
                Data = new byte[1024],
                Witness = Witness.Empty
            }.ToArray();

            // Padded within ExtensiblePayload max size (e.g., +4096 trailing zero bytes)
            var paddedWithinLimit = new byte[validExtensible.Length + 4096];
            validExtensible.CopyTo(paddedWithinLimit, 0);
            var compressedWithinLimit = paddedWithinLimit.AsSpan().CompressLz4();
            var frameWithinLimit = BuildRawFrame(MessageFlags.Compressed, MessageCommand.Extensible, compressedWithinLimit.Span);
            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(frameWithinLimit), out _));
            Assert.ThrowsExactly<FormatException>(() => frameWithinLimit.AsSerializable<Message>());

            // Padded to 32 MiB (exceeds the structural Extensible cap before allocation)
            var padded32Mb = new byte[Message.PayloadMaxSize];
            validExtensible.CopyTo(padded32Mb, 0);
            var compressed32Mb = padded32Mb.AsSpan().CompressLz4();
            var frame32Mb = BuildRawFrame(MessageFlags.Compressed, MessageCommand.Extensible, compressed32Mb.Span);
            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(frame32Mb), out _));
        }

        [TestMethod]
        public void GetPayloadMaxSize_CoversAllDefinedCommands()
        {
            foreach (var cmd in Enum.GetValues<MessageCommand>())
            {
                var max = Message.GetPayloadMaxSize(cmd);
                Assert.IsGreaterThanOrEqualTo(0, max);
                Assert.IsLessThanOrEqualTo(Message.PayloadMaxSize, max);
            }

            // FilterAdd max payload is well below LOH threshold; oversized compressed FilterAdd is rejected before allocation.
            var oversizedFilterAdd = new byte[Message.GetPayloadMaxSize(MessageCommand.FilterAdd) + 1].AsSpan().CompressLz4();
            var frame = BuildRawFrame(MessageFlags.Compressed, MessageCommand.FilterAdd, oversizedFilterAdd.Span);
            Assert.ThrowsExactly<FormatException>(() => Message.TryDeserialize(ByteString.CopyFrom(frame), out _));
        }
    }
}
