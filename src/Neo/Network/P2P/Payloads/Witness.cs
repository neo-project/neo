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

        private ReadOnlyMemory<byte> _invocationScript;
        private ReadOnlyMemory<byte> _verificationScript;

        /// <summary>
        /// The invocation script of the witness. Used to pass arguments for <see cref="VerificationScript"/>.
        /// </summary>
        public ReadOnlyMemory<byte> InvocationScript { get => _invocationScript; init => _invocationScript = value; }

        /// <summary>
        /// The verification script of the witness. It can be empty if the contract is deployed.
        /// </summary>
        public ReadOnlyMemory<byte> VerificationScript { get => _verificationScript; init => _verificationScript = value; }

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

        void ISerializable.Deserialize(ref MemoryReader reader)
        {
            _invocationScript = reader.ReadVarMemory(MaxInvocationScript);
            _verificationScript = reader.ReadVarMemory(MaxVerificationScript);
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
