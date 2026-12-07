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
using System.IO;

namespace Neo.Network.P2P.Payloads
{
    /// <summary>
    /// Represents the header of a block.
    /// </summary>
    public sealed class Header : IEquatable<Header>, IVerifiable
    {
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
        /// The multi-signature address of the consensus nodes that generates the next block.
        /// </summary>
        public required UInt160 NextConsensus { get; set { field = value; _hash = null; } }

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
            UInt160.Length +    // NextConsensus
            (Witness is null ? 1 : 1 + Witness.Size); // Witness, cannot be null for valid header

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
            if (Version > 0) throw new FormatException($"`version`({Version}) in Header must be 0");
            PrevHash = reader.ReadSerializable<UInt256>();
            MerkleRoot = reader.ReadSerializable<UInt256>();
            Timestamp = reader.ReadUInt64();
            Nonce = reader.ReadUInt64();
            Index = reader.ReadUInt32();
            PrimaryIndex = reader.ReadByte();
            NextConsensus = reader.ReadSerializable<UInt160>();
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
            return [prev.Header.NextConsensus];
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
            writer.Write(NextConsensus);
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
            json["nextconsensus"] = NextConsensus.ToAddress(settings.AddressVersion);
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
            return VerifyWitness(settings, snapshot, prev.Header, null);
        }

        /// <summary>
        /// Verifies the header against a cache of headers that holds the header of the block before it,
        /// which is not persisted yet.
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
            return VerifyWitness(settings, snapshot, prev, headerCache);
        }

        /// <summary>
        /// Verifies the witness of this header against the header of the block before it, which is held
        /// by the cache of headers or persisted.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="headerCache">The cache holding the header of the block before this one, when it is not persisted.</param>
        /// <returns><see langword="true"/> if the witness is verified; otherwise, <see langword="false"/>.</returns>
        internal bool VerifyWitness(ProtocolSettings settings, DataCache snapshot, HeaderCache headerCache)
        {
            Header? prev = headerCache[Index - 1];
            if (prev is null || prev.Hash != PrevHash)
                prev = NativeContract.Ledger.GetTrimmedBlock(snapshot, PrevHash)?.Header;
            if (prev is null) return false;
            return VerifyWitness(settings, snapshot, prev, headerCache);
        }

        /// <summary>
        /// Verifies the witness of this header against the header of the block before it.
        /// </summary>
        /// <remarks>
        /// Before <see cref="Hardfork.HF_Iara"/> is activated, a header carries the verification script of
        /// its witness, as it always did. From then on, a header leaves it out when the consensus nodes of
        /// this block are the ones of the block before it: the script is then the one the last header
        /// before it that carries one carries, which the next consensus of the header before this one
        /// stands for. It carries the script when they are not, so that the chain never has to look for
        /// a script that is not there. The activation height is in the state, which holds the block
        /// before this one by the time a block is relayed. A header ahead of the state is taken with the
        /// witness it comes with, in either form: the signatures bind the witness to the block.
        /// </remarks>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="prev">The header of the block before this one.</param>
        /// <param name="headerCache">The cache holding the headers before this one, when they are not persisted.</param>
        /// <returns><see langword="true"/> if the witness is verified; otherwise, <see langword="false"/>.</returns>
        private bool VerifyWitness(ProtocolSettings settings, DataCache snapshot, Header prev, HeaderCache? headerCache)
        {
            bool? iara = null;
            if (Index > 0 && NativeContract.Ledger.CurrentIndex(snapshot) >= Index - 1)
                iara = PolicyContract.IsHardforkEnabled(settings, snapshot, Hardfork.HF_Iara, Index);
            if (iara == false)
                return this.VerifyWitnesses(settings, snapshot, 3_00000000L, capGas: false);

            Header? prevPrev = headerCache?[Index - 2];
            if (prevPrev is null || prevPrev.Hash != prev.PrevHash)
                prevPrev = NativeContract.Ledger.GetTrimmedBlock(snapshot, prev.PrevHash)?.Header;

            if (prevPrev is not null && prevPrev.NextConsensus == prev.NextConsensus)
            {
                // The consensus nodes of this block are the ones of the block before it: the witness leaves the script out.
                if (!Witness.VerificationScript.IsEmpty)
                    return iara != true && this.VerifyWitness(settings, snapshot, prev.NextConsensus, Witness, 3_00000000L, out _);
                byte[]? script = FindVerificationScript(snapshot, headerCache, prev);
                if (script is null) return false;
                // The witness is verified with the script the chain carries for it.
                Witness witness = new()
                {
                    InvocationScript = Witness.InvocationScript,
                    VerificationScript = script
                };
                return this.VerifyWitness(settings, snapshot, prev.NextConsensus, witness, 3_00000000L, out _);
            }

            // They are not, or there is nothing to compare them with: the witness carries the script.
            if (Witness.VerificationScript.IsEmpty) return false;
            return this.VerifyWitness(settings, snapshot, prev.NextConsensus, Witness, 3_00000000L, out _);
        }

        /// <summary>
        /// Whether the witness of this header is in the form the chain requires for it, with the block
        /// before it persisted: the signatures of the witness are not verified here. A header ahead of
        /// the state is verified with the witness it comes with, in either form, and the block is
        /// persisted only when its witness is in the form the chain requires by then.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data, which holds the block before this one.</param>
        /// <returns><see langword="true"/> if the witness is in the form the chain requires; otherwise, <see langword="false"/>.</returns>
        internal bool IsWitnessFormValid(ProtocolSettings settings, DataCache snapshot)
        {
            Header? prev = NativeContract.Ledger.GetTrimmedBlock(snapshot, PrevHash)?.Header;
            if (prev is null) return false;
            Header? prevPrev = NativeContract.Ledger.GetTrimmedBlock(snapshot, prev.PrevHash)?.Header;
            bool leavesTheScriptOut = PolicyContract.IsHardforkEnabled(settings, snapshot, Hardfork.HF_Iara, Index)
                && prevPrev is not null && prevPrev.NextConsensus == prev.NextConsensus;
            if (leavesTheScriptOut != Witness.VerificationScript.IsEmpty) return false;
            return !leavesTheScriptOut || FindVerificationScript(snapshot, null, prev) is not null;
        }

        /// <summary>
        /// The verification script a header of the chain carried, by the script hash it stands for.
        /// </summary>
        private static readonly object s_scriptLock = new();
        private static (UInt160 Hash, byte[] Script)? s_script;

        /// <summary>
        /// Gets the verification script the headers of the chain carry for the header after the given
        /// one: the script of the last header before it that carries one. A header leaves the script out
        /// only when the consensus nodes are the ones of the block before it, so the script is the one
        /// the next consensus of the given header stands for, or the chain is not consistent.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="headerCache">The cache holding the headers before the given one, when they are not persisted.</param>
        /// <param name="header">The header of the block before the one to verify.</param>
        /// <returns>The verification script, or <see langword="null"/> when the headers before it carry none for it.</returns>
        private static byte[]? FindVerificationScript(DataCache snapshot, HeaderCache? headerCache, Header header)
        {
            lock (s_scriptLock)
            {
                if (s_script is { } cached && cached.Hash == header.NextConsensus) return cached.Script;
            }
            Header? current = header;
            while (current is not null)
            {
                if (!current.Witness.VerificationScript.IsEmpty)
                {
                    byte[] script = current.Witness.VerificationScript.ToArray();
                    if (script.ToScriptHash() != header.NextConsensus) return null;
                    lock (s_scriptLock)
                    {
                        s_script = (header.NextConsensus, script);
                    }
                    return script;
                }
                if (current.PrevHash == UInt256.Zero) return null;
                Header? parent = headerCache?[current.Index - 1];
                current = parent is not null && parent.Hash == current.PrevHash
                    ? parent
                    : NativeContract.Ledger.GetTrimmedBlock(snapshot, current.PrevHash)?.Header;
            }
            return null;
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
