// Copyright (C) 2015-2026 The Neo Project.
//
// Witness.cs file belongs to the neo project and is free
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
using Neo.SmartContract;
using System;
using System.IO;

namespace Neo.Network.P2P.Payloads
{
    /// <summary>
    /// Represents a witness of an <see cref="IVerifiable"/> object.
    /// </summary>
    public class Witness : ISerializable, IEquatable<Witness>
    {
        // This is designed to allow a MultiSig 21/11 (committee)
        // Invocation = 11 * (64 + 2) = 726
        public const int MaxInvocationScript = 1024;

        // Verification = m + (PUSH_PubKey * 21) + length + null + syscall = 1 + ((2 + 33) * 21) + 2 + 1 + 5 = 744
        public const int MaxVerificationScript = 1024;

        /// <summary>
        /// The maximum length of the invocation script of a <see cref="Transaction"/> witness.
        /// </summary>
        /// <remarks>
        /// A transaction witness has to be able to carry one post-quantum public key or signature as a single
        /// data push: UOV-Is-pkc needs a 66,576-byte public key and Falcon-padded-1024 a 1,280-byte signature,
        /// both far beyond <see cref="MaxInvocationScript"/>. Only transactions use this limit; the witness of
        /// a block header or of an extensible payload keeps <see cref="MaxInvocationScript"/>. A transaction is
        /// still bounded by <see cref="Transaction.MaxTransactionSize"/>, so the largest transaction on the wire
        /// does not grow; a single witness may just take up more of it. The limit is the smallest multiple of
        /// 512 bytes that holds the 66,581-byte push of a UOV-Is-pkc public key.
        /// </remarks>
        public const int MaxTransactionInvocationScript = 67072;

        /// <summary>
        /// The maximum length of the verification script of a <see cref="Transaction"/> witness.
        /// </summary>
        /// <remarks>
        /// A post-quantum account that keeps its public key in the verification script needs more than
        /// <see cref="MaxVerificationScript"/>: pushing a Falcon-padded-1024 public key takes 1,796 bytes and
        /// pushing a UOV-Is-pkc public key 66,581 bytes, both beyond 1,024. Only transactions use this limit;
        /// the witness of a block header or of an extensible payload keeps <see cref="MaxVerificationScript"/>.
        /// The limit is the smallest multiple of 512 bytes that holds the 66,581-byte push of a UOV-Is-pkc public
        /// key.
        /// </remarks>
        public const int MaxTransactionVerificationScript = 67072;

        /// <summary>
        /// The invocation script of the witness. Used to pass arguments for <see cref="VerificationScript"/>.
        /// </summary>
        public ReadOnlyMemory<byte> InvocationScript;

        /// <summary>
        /// The verification script of the witness. It can be empty if the contract is deployed.
        /// </summary>
        public ReadOnlyMemory<byte> VerificationScript;

        /// <summary>
        /// The hash of the <see cref="VerificationScript"/>.
        /// </summary>
        public UInt160 ScriptHash
        {
            get => field ??= VerificationScript.Span.ToScriptHash();
            private set;
        }

        public int Size => InvocationScript.GetVarSize() + VerificationScript.GetVarSize();

        /// <summary>
        /// Creates a new <see cref="Witness"/> with empty invocation and verification scripts.
        /// </summary>
        public static Witness Empty => new()
        {
            InvocationScript = ReadOnlyMemory<byte>.Empty,
            VerificationScript = ReadOnlyMemory<byte>.Empty,
        };

        void ISerializable.Deserialize(ref MemoryReader reader) => Deserialize(ref reader, MaxInvocationScript, MaxVerificationScript);

        /// <summary>
        /// Reads the witness from a <see cref="MemoryReader"/> with explicit script limits.
        /// </summary>
        /// <param name="reader">The reader to read from.</param>
        /// <param name="maxInvocationScript">The maximum length of the invocation script.</param>
        /// <param name="maxVerificationScript">The maximum length of the verification script.</param>
        internal void Deserialize(ref MemoryReader reader, int maxInvocationScript, int maxVerificationScript)
        {
            InvocationScript = reader.ReadVarMemory(maxInvocationScript);
            VerificationScript = reader.ReadVarMemory(maxVerificationScript);
        }

        /// <summary>
        /// Determines whether this witness exceeds the default script limits.
        /// </summary>
        /// <returns>
        /// <see langword="true"/> if the invocation script is longer than <see cref="MaxInvocationScript"/> or
        /// the verification script is longer than <see cref="MaxVerificationScript"/>; otherwise, <see langword="false"/>.
        /// </returns>
        internal bool ExceedsDefaultScriptLimits()
        {
            return InvocationScript.Length > MaxInvocationScript || VerificationScript.Length > MaxVerificationScript;
        }

        /// <summary>
        /// Determines whether this witness exceeds the transaction script limits, which apply to a
        /// <see cref="Transaction"/> witness from <see cref="Hardfork.HF_Iara"/>.
        /// </summary>
        /// <returns>
        /// <see langword="true"/> if the invocation script is longer than <see cref="MaxTransactionInvocationScript"/>
        /// or the verification script is longer than <see cref="MaxTransactionVerificationScript"/>; otherwise, <see langword="false"/>.
        /// </returns>
        internal bool ExceedsTransactionScriptLimits()
        {
            return InvocationScript.Length > MaxTransactionInvocationScript || VerificationScript.Length > MaxTransactionVerificationScript;
        }

        void ISerializable.Serialize(BinaryWriter writer)
        {
            writer.WriteVarBytes(InvocationScript.Span);
            writer.WriteVarBytes(VerificationScript.Span);
        }

        /// <summary>
        /// Converts the witness to a JSON object.
        /// </summary>
        /// <returns>The witness represented by a JSON object.</returns>
        public JObject ToJson()
        {
            JObject json = new();
            json["invocation"] = Convert.ToBase64String(InvocationScript.Span);
            json["verification"] = Convert.ToBase64String(VerificationScript.Span);
            return json;
        }

        /// <summary>
        /// Determines whether this witness has the same scripts as <paramref name="other"/>.
        /// </summary>
        /// <param name="other">The witness to compare with this witness.</param>
        /// <returns><see langword="true"/> if both witnesses have the same invocation and verification scripts; otherwise, <see langword="false"/>.</returns>
        public bool Equals(Witness? other)
        {
            if (ReferenceEquals(this, other))
                return true;

            if (other is null) return false;
            return InvocationScript.Span.SequenceEqual(other.InvocationScript.Span)
                && VerificationScript.Span.SequenceEqual(other.VerificationScript.Span);
        }

        public override bool Equals(object? obj)
        {
            return obj is Witness other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(InvocationScript.Span.XxHash3_32(), VerificationScript.Span.XxHash3_32());
        }

        public Witness Clone()
        {
            return new Witness()
            {
                ScriptHash = ScriptHash,
                InvocationScript = InvocationScript.ToArray(),
                VerificationScript = VerificationScript.ToArray()
            };
        }
    }
}
