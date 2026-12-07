// Copyright (C) 2015-2026 The Neo Project.
//
// Header.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.IO;
using Neo.Json;
using Neo.Ledger;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.Wallets;
using System;
using System.Collections.Generic;
using System.IO;

namespace Neo.Network.P2P.Payloads
{
    /// <summary>
    /// Represents the header of a block.
    /// </summary>
    public sealed class Header : IEquatable<Header>, IVerifiable
    {
        /// <summary>
        /// The highest version a header can have.
        /// </summary>
        public const uint MaxVersion = 1;

        /// <summary>
        /// The largest verification script a header can record as its next consensus.
        /// </summary>
        public const int MaxNextConsensusSize = 1024 * 1024;

        /// <summary>
        /// The version of the block.
        /// </summary>
        public uint Version { get; set { field = value; _hash = null; } }

        /// <summary>
        /// The hash of the previous block.
        /// </summary>
        public required UInt256 PrevHash { get; set { field = value; _hash = null; } }

        /// <summary>
        /// The merkle root of the transactions.
        /// </summary>
        public required UInt256 MerkleRoot { get; set { field = value; _hash = null; } }

        /// <summary>
        /// The timestamp of the block.
        /// </summary>
        public ulong Timestamp { get; set { field = value; _hash = null; } }

        /// <summary>
        /// The first eight bytes of random number generated.
        /// </summary>
        public ulong Nonce { get; set { field = value; _hash = null; } }

        /// <summary>
        /// The index of the block.
        /// </summary>
        public uint Index { get; set { field = value; _hash = null; } }

        /// <summary>
        /// The primary index of the consensus node that generated this block.
        /// </summary>
        public byte PrimaryIndex { get; set { field = value; _hash = null; } }

        /// <summary>
        /// The verification script of the consensus nodes that produce the next block.
        /// </summary>
        /// <remarks>
        /// A header of version 0 records the script hash of that script, 20 bytes. A header of version 1
        /// records the script itself, which makes it a part of the block hash, and leaves it out when
        /// the script is the one the header before it recorded: an empty value then stands for that script.
        /// The first header of version 1 can not leave it out, as the header before it records a hash only.
        /// </remarks>
        public required byte[] NextConsensus { get; set { field = value; _hash = null; } }

        /// <summary>
        /// The witness of the block.
        /// </summary>
        public required Witness Witness;

        private UInt256? _hash = null;

        /// <inheritdoc/>
        public UInt256 Hash
        {
            get
            {
                if (_hash == null)
                {
                    _hash = this.CalculateHash();
                }
                return _hash;
            }
        }

        public int Size =>
            sizeof(uint) +      // Version
            UInt256.Length +    // PrevHash
            UInt256.Length +    // MerkleRoot
            sizeof(ulong) +     // Timestamp
            sizeof(ulong) +     // Nonce
            sizeof(uint) +      // Index
            sizeof(byte) +      // PrimaryIndex
            (Version == 0 ? UInt160.Length : NextConsensus.GetVarSize()) +   // NextConsensus
            (Witness is null ? 1 : 1 + Witness.Size); // Witness, cannot be null for valid header

        /// <summary>
        /// The script hash recorded for the header that follows this one, or <see langword="null"/> when
        /// this header leaves the script to the header before it.
        /// </summary>
        private UInt160? RecordedNextConsensusHash => Version == 0
            ? NextConsensus is { Length: UInt160.Length } ? new UInt160(NextConsensus) : null
            : NextConsensus is { Length: > 0 } ? NextConsensus.ToScriptHash() : null;

        /// <summary>
        /// Gets the script hash recorded for the header that follows this one.
        /// </summary>
        /// <returns>The script hash, or <see langword="null"/> when this header leaves the script to the header before it.</returns>
        public UInt160? GetRecordedNextConsensusHash() => RecordedNextConsensusHash;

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

        public void Deserialize(ref MemoryReader reader)
        {
            ((IVerifiable)this).DeserializeUnsigned(ref reader);
            Witness[] witnesses = reader.ReadSerializableArray<Witness>(1);
            if (witnesses.Length != 1) throw new FormatException($"Expected 1 witness in Header, got {witnesses.Length}.");
            Witness = witnesses[0];
        }

        void IVerifiable.DeserializeUnsigned(ref MemoryReader reader)
        {
            _hash = null;
            Version = reader.ReadUInt32();
            if (Version > MaxVersion) throw new FormatException($"`version`({Version}) in Header must be between 0 and {MaxVersion}");
            PrevHash = reader.ReadSerializable<UInt256>();
            MerkleRoot = reader.ReadSerializable<UInt256>();
            Timestamp = reader.ReadUInt64();
            Nonce = reader.ReadUInt64();
            Index = reader.ReadUInt32();
            PrimaryIndex = reader.ReadByte();
            NextConsensus = Version == 0
                ? reader.ReadSerializable<UInt160>().ToArray()
                : reader.ReadVarMemory(MaxNextConsensusSize).ToArray();
        }

        public bool Equals(Header? other)
        {
            if (other is null) return false;
            if (ReferenceEquals(other, this)) return true;
            return Hash.Equals(other.Hash);
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as Header);
        }

        public override int GetHashCode()
        {
            return Hash.GetHashCode();
        }

        UInt160[] IVerifiable.GetScriptHashesForVerifying(DataCache snapshot)
        {
            if (PrevHash == UInt256.Zero) return [Witness.ScriptHash];
            var prev = NativeContract.Ledger.GetTrimmedBlock(snapshot, PrevHash)
                ?? throw new InvalidOperationException($"Block {PrevHash} was not found");
            return [GetNextConsensusHash(snapshot, prev)];
        }

        public void Serialize(BinaryWriter writer)
        {
            ((IVerifiable)this).SerializeUnsigned(writer);
            writer.Write(new Witness[] { Witness });
        }

        void IVerifiable.SerializeUnsigned(BinaryWriter writer)
        {
            writer.Write(Version);
            writer.Write(PrevHash);
            writer.Write(MerkleRoot);
            writer.Write(Timestamp);
            writer.Write(Nonce);
            writer.Write(Index);
            writer.Write(PrimaryIndex);
            if (Version == 0)
                writer.Write(new UInt160(NextConsensus));
            else
                writer.WriteVarBytes(NextConsensus);
        }

        /// <summary>
        /// Converts the header to a JSON object.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used during the conversion.</param>
        /// <returns>The header represented by a JSON object.</returns>
        public JObject ToJson(ProtocolSettings settings)
        {
            JObject json = new();
            json["hash"] = Hash.ToString();
            json["size"] = Size;
            json["version"] = Version;
            json["previousblockhash"] = PrevHash.ToString();
            json["merkleroot"] = MerkleRoot.ToString();
            json["time"] = Timestamp;
            json["nonce"] = Nonce.ToString("X16");
            json["index"] = Index;
            json["primary"] = PrimaryIndex;
            UInt160? nextConsensus = RecordedNextConsensusHash;
            json["nextconsensus"] = nextConsensus?.ToAddress(settings.AddressVersion);
            if (Version > 0 && NextConsensus.Length > 0)
                json["nextconsensusscript"] = NextConsensus.ToHexString();
            json["witnesses"] = new JArray(Witness.ToJson());
            return json;
        }

        /// <summary>
        /// Verifies the header against the state, which has to hold the block before it.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <returns><see langword="true"/> if the header is valid; otherwise, <see langword="false"/>.</returns>
        internal bool Verify(ProtocolSettings settings, DataCache snapshot)
        {
            if (PrimaryIndex >= settings.ValidatorsCount)
                return false;
            TrimmedBlock? prev = NativeContract.Ledger.GetTrimmedBlock(snapshot, PrevHash);
            if (prev is null) return false;
            if (prev.Index + 1 != Index) return false;
            if (prev.Hash != PrevHash) return false;
            if (prev.Header.Timestamp >= Timestamp) return false;
            if (!IsVersionValid(settings, snapshot, prev.Header)) return false;
            if (!this.VerifyWitnesses(settings, snapshot, 3_00000000L, capGas: false)) return false;
            return true;
        }

        /// <summary>
        /// Verifies the header against a cache of headers that holds the header of the block before it,
        /// which is not persisted yet. Nothing else is needed from that block: the script that verifies
        /// the witness of this header is recorded by the headers of the chain themselves.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="headerCache">The cache holding the header of the block before this one.</param>
        /// <returns><see langword="true"/> if the header is valid; otherwise, <see langword="false"/>.</returns>
        internal bool Verify(ProtocolSettings settings, DataCache snapshot, HeaderCache headerCache)
        {
            Header? prev = headerCache.Last;
            if (prev is null) return Verify(settings, snapshot);
            if (PrimaryIndex >= settings.ValidatorsCount)
                return false;
            if (prev.Hash != PrevHash) return false;
            if (prev.Index + 1 != Index) return false;
            if (prev.Timestamp >= Timestamp) return false;
            if (!IsVersionValid(settings, snapshot, prev)) return false;
            return VerifyWitness(settings, snapshot, headerCache);
        }

        /// <summary>
        /// Verifies the witness of this header with the next consensus the cache records for the headers
        /// in it: the script, when the headers record one, or the state otherwise. The header is in the
        /// cache or follows its last header, so the value is the one the headers before it leave to it.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="headerCache">The cache holding this header or the header before it.</param>
        /// <returns><see langword="true"/> if the witness is verified; otherwise, <see langword="false"/>.</returns>
        internal bool VerifyWitness(ProtocolSettings settings, DataCache snapshot, HeaderCache headerCache)
        {
            (UInt160? hash, byte[]? script) = headerCache.GetNextConsensus();
            // The headers of the cache leave the script to one that is persisted already: the state tells.
            if (hash is null) return this.VerifyWitnesses(settings, snapshot, 3_00000000L, capGas: false);
            return this.VerifyWitness(settings, snapshot, hash, script, Witness, 3_00000000L, out _);
        }

        /// <summary>
        /// Determines whether the version of this header is the one the protocol requires at its height.
        /// </summary>
        /// <remarks>
        /// From the height <see cref="Hardfork.HF_Iara"/> is activated on, a header is of version 1, and
        /// before that of version 0. The height is recorded in the state, which decides as soon as it
        /// holds the block before this header: a block can only activate the hardfork for a height above
        /// its own. Until then, the headers received so far are all there is: a header of version 1 is
        /// never followed by one of version 0. Whatever the state knows, the first header of version 1
        /// has to record its script, as the header before it records a script hash only. A header a peer
        /// sends at the activation height in the other version is told apart by the signatures of the
        /// validators, who sign one version of it only.
        /// </remarks>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="prev">The header of the block before this one.</param>
        /// <returns><see langword="true"/> if the version of this header is valid; otherwise, <see langword="false"/>.</returns>
        private bool IsVersionValid(ProtocolSettings settings, DataCache snapshot, Header prev)
        {
            if (Version < prev.Version) return false;
            if (Version > 0 && prev.Version == 0 && NextConsensus.Length == 0) return false;
            if (Index > 0 && NativeContract.Ledger.CurrentIndex(snapshot) >= Index - 1)
                return Version == (PolicyContract.IsHardforkEnabled(settings, snapshot, Hardfork.HF_Iara, Index) ? 1u : 0u);
            return true;
        }

        /// <summary>
        /// Gets the verification script that verifies the witness of this header, when the headers
        /// before it record it. A header of version 0 records a script hash only, so the header that
        /// follows one has no script to be verified with here: its witness has to carry the script.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data, which has to hold the block before this header.</param>
        /// <returns>The verification script, or <see langword="null"/> when the headers before it record a script hash only.</returns>
        internal byte[]? GetVerificationScript(DataCache snapshot)
        {
            if (PrevHash == UInt256.Zero) return null;
            var prev = NativeContract.Ledger.GetTrimmedBlock(snapshot, PrevHash);
            return prev is null ? null : GetNextConsensusScript(snapshot, prev);
        }

        /// <summary>
        /// The next consensus of a header as read from the chain: the header it was read for, the script
        /// hash, and the script when the chain records it.
        /// </summary>
        private sealed record NextConsensusRecord(UInt256 Header, UInt160 Hash, byte[]? Script);

        private static readonly object s_nextConsensusLock = new();
        private static NextConsensusRecord? s_nextConsensus;

        /// <summary>
        /// Gets the script hash that verifies the witness of the header that follows the given block,
        /// as the headers of the chain record it. A block producer finds the consensus address of its
        /// block this way, whatever the version of the headers before it.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data, which has to hold the blocks before the given one as far as needed.</param>
        /// <param name="block">The block whose header records the script hash for the next header, or leaves it to the header before it.</param>
        /// <returns>The script hash.</returns>
        public static UInt160 GetNextConsensusHash(DataCache snapshot, TrimmedBlock block) => ResolveNextConsensus(snapshot, block).Hash;

        /// <summary>
        /// Gets the next consensus the headers of the chain record for the header that follows the given
        /// block: the script hash, and the script when the chain records it.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data, which has to hold the blocks before the given one as far as needed.</param>
        /// <param name="block">The block whose header records the script hash for the next header, or leaves it to the header before it.</param>
        /// <returns>The script hash, and the script or <see langword="null"/> when the chain records a script hash only.</returns>
        internal static (UInt160 Hash, byte[]? Script) GetNextConsensus(DataCache snapshot, TrimmedBlock block) => ResolveNextConsensus(snapshot, block);

        /// <summary>
        /// Gets the verification script that verifies the witness of the header that follows the given
        /// block, when the headers of the chain record it. A block producer can leave the script out of
        /// the witness of its block only when there is one.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data, which has to hold the blocks before the given one as far as needed.</param>
        /// <param name="block">The block whose header records the script for the next header, or leaves it to the header before it.</param>
        /// <returns>The verification script, or <see langword="null"/> when the chain records a script hash only.</returns>
        public static byte[]? GetNextConsensusScript(DataCache snapshot, TrimmedBlock block) => ResolveNextConsensus(snapshot, block).Script;

        /// <summary>
        /// Reads the next consensus of a header, following the headers before it for as long as they
        /// leave the script to the header before them.
        /// </summary>
        private static (UInt160 Hash, byte[]? Script) ResolveNextConsensus(DataCache snapshot, TrimmedBlock block)
        {
            NextConsensusRecord? result;
            TrimmedBlock current = block;
            while (true)
            {
                var header = current.Header;
                UInt160? recorded = header.RecordedNextConsensusHash;
                if (recorded is not null)
                {
                    result = new NextConsensusRecord(header.Hash, recorded, header.Version > 0 && header.NextConsensus.Length > 0 ? header.NextConsensus : null);
                    break;
                }

                // The header leaves the script to the header before it.
                lock (s_nextConsensusLock)
                {
                    if (s_nextConsensus?.Header == header.Hash)
                    {
                        result = s_nextConsensus;
                        break;
                    }
                }
                current = NativeContract.Ledger.GetTrimmedBlock(snapshot, header.PrevHash)
                    ?? throw new InvalidOperationException($"Block {header.PrevHash} was not found");
            }

            // Only the result for the header asked for is kept: the header that follows it asks for that one first.
            lock (s_nextConsensusLock)
            {
                s_nextConsensus = new NextConsensusRecord(block.Header.Hash, result.Hash, result.Script);
            }
            return (result.Hash, result.Script);
        }

        public Header Clone()
        {
            return new Header()
            {
                Version = Version,
                PrevHash = PrevHash,
                MerkleRoot = MerkleRoot,
                Timestamp = Timestamp,
                Nonce = Nonce,
                Index = Index,
                PrimaryIndex = PrimaryIndex,
                NextConsensus = NextConsensus,
                Witness = Witness.Clone(),
                _hash = _hash
            };
        }
    }
}
