// Copyright (C) 2015-2026 The Neo Project.
//
// ExtensiblePayload.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.IO;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using System;
using System.Collections.Generic;
using System.IO;

namespace Neo.Network.P2P.Payloads
{
    /// <summary>
    /// Represents an extensible message that can be relayed.
    /// </summary>
    public class ExtensiblePayload : IInventory
    {
        /// <summary>
        /// Indicates the maximum size of the <see cref="Category"/> field in UTF-8 bytes.
        /// </summary>
        public const int MaxCategorySize = 32;

        /// <summary>
        /// Indicates the maximum size of the <see cref="Data"/> field (16 MiB).
        /// </summary>
        public const int MaxDataSize = 0x1000000;

        /// <summary>
        /// The category of the extension.
        /// </summary>
        public required string Category;

        /// <summary>
        /// Indicates that the payload is only valid when the block height is greater than or equal to this value.
        /// </summary>
        public uint ValidBlockStart;

        /// <summary>
        /// Indicates that the payload is only valid when the block height is less than this value.
        /// </summary>
        public uint ValidBlockEnd;

        /// <summary>
        /// The sender of the payload.
        /// </summary>
        public required UInt160 Sender;

        /// <summary>
        /// The data of the payload.
        /// </summary>
        public ReadOnlyMemory<byte> Data;

        /// <summary>
        /// The witness of the payload. It must match the <see cref="Sender"/>.
        /// </summary>
        public required Witness Witness;

        private UInt256? _hash = null;

        /// <inheritdoc/>
        public UInt256 Hash => _hash ??= this.CalculateHash();

        InventoryType IInventory.InventoryType => InventoryType.Extensible;

        public int Size =>
            Category.GetVarSize() + // Category
            sizeof(uint) +          // ValidBlockStart
            sizeof(uint) +          // ValidBlockEnd
            UInt160.Length +        // Sender
            Data.GetVarSize() +     // Data
            (Witness is null ? 1 : 1 + Witness.Size); // Witness, cannot be null for valid payload

        Witness[] IVerifiable.Witnesses
        {
            get
            {
                return new[] { Witness };
            }
            set
            {
                ArgumentNullException.ThrowIfNull(value, nameof(IVerifiable.Witnesses));
                if (value.Length != 1)
                    throw new ArgumentException($"Expected 1 witness, got {value.Length}.", nameof(IVerifiable.Witnesses));
                Witness = value[0];
            }
        }

        void ISerializable.Deserialize(ref MemoryReader reader)
        {
            ((IVerifiable)this).DeserializeUnsigned(ref reader);
            var count = reader.ReadByte();
            if (count != 1)
                throw new FormatException($"Expected 1 witness, got {count}.");
            Witness = reader.ReadSerializable<Witness>();
            if (Witness.ScriptHash != Sender)
                throw new FormatException($"Witness script hash {Witness.ScriptHash} does not match sender {Sender}.");
        }

        void IVerifiable.DeserializeUnsigned(ref MemoryReader reader)
        {
            Category = reader.ReadVarString(MaxCategorySize);
            ValidBlockStart = reader.ReadUInt32();
            ValidBlockEnd = reader.ReadUInt32();
            if (ValidBlockStart >= ValidBlockEnd)
                throw new FormatException($"Invalid valid block range: {ValidBlockStart} >= {ValidBlockEnd}.");
            Sender = reader.ReadSerializable<UInt160>();
            Data = reader.ReadVarMemoryDetached(MaxDataSize);
        }

        UInt160[] IVerifiable.GetScriptHashesForVerifying(DataCache snapshot)
        {
            return new[] { Sender }; // This address should be checked by consumer
        }

        void ISerializable.Serialize(BinaryWriter writer)
        {
            ((IVerifiable)this).SerializeUnsigned(writer);
            writer.Write((byte)1);
            writer.Write(Witness);
        }

        void IVerifiable.SerializeUnsigned(BinaryWriter writer)
        {
            writer.WriteVarString(Category);
            writer.Write(ValidBlockStart);
            writer.Write(ValidBlockEnd);
            writer.Write(Sender);
            writer.WriteVarBytes(Data.Span);
        }

        internal bool Verify(ProtocolSettings settings, DataCache snapshot, ISet<UInt160> extensibleWitnessWhiteList)
        {
            uint height = NativeContract.Ledger.CurrentIndex(snapshot);
            if (height < ValidBlockStart || height >= ValidBlockEnd) return false;
            return VerifySignature(settings, snapshot, extensibleWitnessWhiteList);
        }

        /// <summary>
        /// Verifies the sender whitelist membership and the witness signature, without checking the
        /// valid-block window. Network admission uses this so that payloads becoming valid at the next
        /// height are not rejected against a stale snapshot; the window is verified by the blockchain
        /// actor in order, after any pending block persist.
        /// </summary>
        internal bool VerifySignature(ProtocolSettings settings, DataCache snapshot, ISet<UInt160> extensibleWitnessWhiteList)
        {
            if (!extensibleWitnessWhiteList.Contains(Sender)) return false;
            return this.VerifyWitnesses(settings, snapshot, 0_06000000L);
        }
    }
}
