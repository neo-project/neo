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
using System.Threading;

namespace Neo.Network.P2P.Payloads
{
    /// <summary>
    /// Represents the header of a block.
    /// </summary>
    public sealed class Header : IEquatable<Header>, IVerifiable
    {
        internal const long MaxVerificationGas = 3_00000000L;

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

        internal const int NextConsensusOffset =
            sizeof(uint) +      // Version
            UInt256.Length +    // PrevHash
            UInt256.Length +    // MerkleRoot
            sizeof(ulong) +     // Timestamp
            sizeof(ulong) +     // Nonce
            sizeof(uint) +      // Index
            sizeof(byte);       // PrimaryIndex

        public int Size =>
            NextConsensusOffset + UInt160.Length +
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
            if (Version > 1) throw new FormatException($"`version`({Version}) in Header must be 0 or 1");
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
            var nextConsensus = NativeContract.Ledger.GetHeaderNextConsensus(snapshot, PrevHash)
                ?? throw new InvalidOperationException($"Block {PrevHash} was not found");
            return [nextConsensus];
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
            Header? prev = NativeContract.Ledger.GetHeader(snapshot, PrevHash);
            if (prev is null) return false;
            if (!VerifyUnsigned(settings, prev)) return false;
            return VerifyWitness(settings, snapshot, prev, null);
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
            if (!VerifyUnsigned(settings, prev)) return false;
            return VerifyWitness(settings, snapshot, prev, headerCache);
        }

        /// <summary>
        /// Verifies the witness of this header against the header of the block before it, which is held
        /// by the cache of headers or persisted.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="headerCache">The cache holding the header of the block before this one, when it is not persisted.</param>
        /// <param name="datoshi">The GAS budget for verifying this witness, in datoshi.</param>
        /// <returns><see langword="true"/> if the witness is verified; otherwise, <see langword="false"/>.</returns>
        internal bool VerifyWitness(ProtocolSettings settings, DataCache snapshot, HeaderCache? headerCache, long datoshi = MaxVerificationGas)
        {
            Header? prev = headerCache?[Index - 1];
            if (prev is null) prev = NativeContract.Ledger.GetHeader(snapshot, PrevHash);
            if (prev is null || prev.Hash != PrevHash) return false;
            return VerifyWitness(settings, snapshot, prev, headerCache, datoshi);
        }

        /// <summary>
        /// Whether the unsigned part of this header is valid against the header of the block before it.
        /// </summary>
        private bool VerifyUnsigned(ProtocolSettings settings, Header prev)
        {
            if (PrimaryIndex >= settings.ValidatorsCount) return false;
            // Headers can precede the state that schedules Iara. The version transition is one-way.
            if (Version < prev.Version) return false;
            if (prev.Hash != PrevHash) return false;
            if (prev.Index + 1 != Index) return false;
            if (prev.Timestamp >= Timestamp) return false;
            return true;
        }

        /// <summary>
        /// Whether this header is invalid by its witness alone: its unsigned part is valid against the
        /// header of the block before it, but the witness does not verify. The hash of a block leaves the
        /// witness out, so such a failure is the one of the copy that carries this witness alone.
        /// </summary>
        internal bool IsWitnessInvalid(ProtocolSettings settings, DataCache snapshot, HeaderCache headerCache)
        {
            Header? prev = headerCache.Last;
            if (prev is null) prev = NativeContract.Ledger.GetHeader(snapshot, PrevHash);
            if (prev is null) return false;
            if (!VerifyUnsigned(settings, prev)) return false;
            return !VerifyWitness(settings, snapshot, prev, headerCache);
        }

        /// <summary>
        /// Verifies the witness of this header against the header of the block before it.
        /// </summary>
        /// <remarks>
        /// A version 0 header carries the verification script of its witness, as it always did. A version 1
        /// header leaves it out when the consensus nodes of this block are the ones of the block before it:
        /// the script is then the one the last header before it that carries one carries, which the next
        /// consensus of the header before this one stands for. It carries the script when they are not, and
        /// the first version 1 block carries it too, so that the chain never has to look for a script that
        /// is not there. The form is decided by the headers alone, the same way whether the block before
        /// this one is persisted or only held by the cache of headers.
        /// </remarks>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="prev">The header of the block before this one.</param>
        /// <param name="headerCache">The cache holding the headers before this one, when they are not persisted.</param>
        /// <param name="datoshi">The GAS budget for verifying this witness, in datoshi.</param>
        /// <returns><see langword="true"/> if the witness is verified; otherwise, <see langword="false"/>.</returns>
        private bool VerifyWitness(ProtocolSettings settings, DataCache snapshot, Header prev, HeaderCache? headerCache, long datoshi = MaxVerificationGas)
        {
            if (Witness is null) return false;
            // The absolute ceilings hold in every hardfork state, even for a header built in memory whose parent
            // is not persisted yet: the deserializer reads up to them, so a witness over them is never acceptable.
            if (Witness.ExceedsScriptLimits()) return false;
            // Before HF_Iara the witness has to stay within the limits an unupgraded node deserializes, or
            // accepting one would split the chain. The hardfork state can only be judged when the parent is
            // already persisted, which is exactly when it is not held by the header cache: while it is, an
            // unpersisted block can still schedule or reschedule HF_Iara, so the legacy gate is deferred to the
            // persist loop, which checks the header witness against the state at the persist height.
            if (headerCache?[Index - 1] is null
                && !PolicyContract.IsHardforkEnabled(settings, snapshot, Hardfork.HF_Iara, Index)
                && Witness.ExceedsLegacyScriptLimits())
                return false;
            if (Version == 0)
                return this.VerifyWitness(settings, snapshot, prev.NextConsensus, Witness, datoshi, out _);

            Header? prevPrev = headerCache?[Index - 2];
            UInt160? previousConsensus = prevPrev is not null && prevPrev.Hash == prev.PrevHash
                ? prevPrev.NextConsensus
                : NativeContract.Ledger.GetHeaderNextConsensus(snapshot, prev.PrevHash);

            // The first version 1 block carries the script, and so does the first block signed by a new
            // validator set: the consensus nodes of the block before it are not the ones of the block before that.
            bool carriesTheScript = prev.Version == 0
                || (previousConsensus is not null && previousConsensus != prev.NextConsensus);
            if (carriesTheScript)
            {
                if (Witness.VerificationScript.IsEmpty) return false;
                return this.VerifyWitness(settings, snapshot, prev.NextConsensus, Witness, datoshi, out _);
            }

            // Every other version 1 block leaves the script out: it is verified with the script the chain
            // carries for it, the one of the last header before it that carries one.
            if (!Witness.VerificationScript.IsEmpty) return false;
            var script = FindVerificationScript(snapshot, headerCache, prev);
            if (script is null) return false;
            Witness witness = new()
            {
                InvocationScript = Witness.InvocationScript,
                VerificationScript = script.Value
            };
            return this.VerifyWitness(settings, snapshot, prev.NextConsensus, witness, datoshi, out _);
        }

        /// <summary>
        /// The verification script a header of the chain carried, by the script hash it stands for.
        /// </summary>
        private static readonly Lock s_scriptLock = new();
        private static (UInt160 Hash, ReadOnlyMemory<byte> Script)? s_script;

        /// <summary>
        /// Gets the verification script the headers of the chain carry for the header after the given
        /// one: the script of the last header before it that carries one. A header leaves the script out
        /// only when the consensus nodes are the ones of the block before it, so the script is the one
        /// the next consensus of the given header stands for, or the chain is not consistent.
        /// </summary>
        /// <remarks>
        /// Check cached headers first. Walk the persisted chain if the ledger has no record or its
        /// latest script belongs to a later block than the one being verified.
        /// </remarks>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="headerCache">The cache holding the headers before the given one, when they are not persisted.</param>
        /// <param name="header">The header of the block before the one to verify.</param>
        /// <returns>The verification script, or <see langword="null"/> when the headers before it carry none for it.</returns>
        private static ReadOnlyMemory<byte>? FindVerificationScript(DataCache snapshot, HeaderCache? headerCache, Header header)
        {
            lock (s_scriptLock)
            {
                if (s_script is { } cached && cached.Hash == header.NextConsensus) return cached.Script;
            }
            Header? current = header;
            while (current is not null)
            {
                if (!current.Witness.VerificationScript.IsEmpty)
                    return ScriptFor(current, header.NextConsensus);
                if (current.PrevHash == UInt256.Zero) return null;
                Header? parent = headerCache?[current.Index - 1];
                if (parent is not null && parent.Hash == current.PrevHash)
                {
                    current = parent;
                    continue;
                }

                // The headers before this one are persisted.
                Header? recorded = NativeContract.Ledger.GetLastHeaderWithScript(snapshot);
                return recorded is not null && recorded.Index < current.Index
                    ? ScriptFor(recorded, header.NextConsensus)
                    : FindPersistedVerificationScript(snapshot, current.PrevHash, header.NextConsensus);
            }
            return null;
        }

        /// <summary>
        /// Walks back through the persisted headers, from the given one, for the verification script
        /// the script hash stands for.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="hash">The hash of the first header to look at.</param>
        /// <param name="scriptHash">The script hash the verification script stands for.</param>
        /// <returns>The verification script, or <see langword="null"/> when no header carries one for it.</returns>
        private static ReadOnlyMemory<byte>? FindPersistedVerificationScript(DataCache snapshot, UInt256 hash, UInt160 scriptHash)
        {
            for (Header? current = NativeContract.Ledger.GetHeader(snapshot, hash); current is not null; current = NativeContract.Ledger.GetHeader(snapshot, current.PrevHash))
            {
                if (!current.Witness.VerificationScript.IsEmpty)
                    return ScriptFor(current, scriptHash);
                if (current.PrevHash == UInt256.Zero) return null;
            }
            return null;
        }

        /// <summary>
        /// Gets the verification script the header carries when it stands for the script hash, and
        /// remembers it for the headers that follow.
        /// </summary>
        /// <param name="header">The header carrying the verification script.</param>
        /// <param name="scriptHash">The script hash the verification script has to stand for.</param>
        /// <returns>The verification script, or <see langword="null"/> when the script stands for another hash.</returns>
        private static ReadOnlyMemory<byte>? ScriptFor(Header header, UInt160 scriptHash)
        {
            if (header.Witness.VerificationScript.Span.ToScriptHash() != scriptHash) return null;
            byte[] script = header.Witness.VerificationScript.ToArray();
            lock (s_scriptLock)
            {
                s_script = (scriptHash, script);
            }
            return script;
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
