// Copyright (C) 2015-2026 The Neo Project.
//
// Transaction.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.IO;
using Neo.Json;
using Neo.Ledger;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using Neo.Wallets;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using static Neo.SmartContract.Helper;
using Array = Neo.VM.Types.Array;

namespace Neo.Network.P2P.Payloads
{
    /// <summary>
    /// Represents a transaction.
    /// </summary>
    public class Transaction : IEquatable<Transaction>, IInventory, IInteroperable, ISerializable<Transaction>
    {
        /// <summary>
        /// The maximum size of a transaction.
        /// </summary>
        public const int MaxTransactionSize = 102400;

        /// <summary>
        /// The maximum number of attributes that can be contained within a transaction.
        /// </summary>
        public const int MaxTransactionAttributes = 16;

        /// <summary>
        /// The version of the transaction.
        /// </summary>
        public byte Version { get; set { field = value; InvalidateCaches(); } }

        /// <summary>
        /// The nonce of the transaction.
        /// </summary>
        public uint Nonce { get; set { field = value; InvalidateCaches(); } }

        /// <summary>
        /// The system fee of the transaction.
        /// </summary>
        public long SystemFee { get; set { field = value; InvalidateCaches(); } }

        /// <summary>
        /// The network fee of the transaction.
        /// </summary>
        public long NetworkFee { get; set { field = value; InvalidateCaches(); } }

        /// <summary>
        /// Indicates that the transaction is only valid before this block height.
        /// </summary>
        public uint ValidUntilBlock { get; set { field = value; InvalidateCaches(); } }

        /// <summary>
        /// The signers of the transaction.
        /// </summary>
        public required Signer[] Signers { get; set { field = value; InvalidateCaches(); } }

        private Dictionary<Type, TransactionAttribute[]>? _attributesCache;
        /// <summary>
        /// The attributes of the transaction.
        /// </summary>
        public required TransactionAttribute[] Attributes { get; set { field = value; _attributesCache = null; InvalidateCaches(); } }

        private Script? _script;

        /// <summary>
        /// The script of the transaction.
        /// </summary>
        public Script Script
        {
            get => _script ??= Neo.VM.Script.Empty;
            set
            {
                _script = value ?? throw new ArgumentNullException(nameof(value));
                InvalidateCaches();
            }
        }

        public required Witness[] Witnesses { get; set { field = value; InvalidateCaches(); } }

        /// <summary>
        /// The size of a transaction header.
        /// </summary>
        public const int HeaderSize =
            sizeof(byte) +  //Version
            sizeof(uint) +  //Nonce
            sizeof(long) +  //SystemFee
            sizeof(long) +  //NetworkFee
            sizeof(uint);   //ValidUntilBlock

        /// <summary>
        /// The <see cref="NetworkFee"/> for the transaction divided by its <see cref="Size"/>.
        /// </summary>
        public long FeePerByte => NetworkFee / Size;

        private UInt256? _hash = null;
        private PreverifiedWitnessCache? _preverifiedWitnesses;

        /// <summary>
        /// Invalidates cached transaction data after mutating a signer, witness, or other mutable content in place.
        /// Mutating a witness without calling this method can reuse a previously verified signature.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void InvalidateCaches()
        {
            _hash = null;
            _preverifiedWitnesses = null;
            _size = 0;
            _attributesCache = null;
        }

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

        InventoryType IInventory.InventoryType => InventoryType.TX;

        /// <summary>
        /// The sender is the first signer of the transaction, regardless of its <see cref="WitnessScope"/>.
        /// </summary>
        /// <remarks>Note: The sender will pay the fees of the transaction.</remarks>
        public UInt160 Sender => Signers[0].Account;

        private int _size;
        public int Size
        {
            get
            {
                if (_size == 0) RefreshSize();
                return _size;
            }
        }

        /// <summary>
        /// Recomputes the serialized size from the current fields and refreshes the cached <see cref="Size"/>.
        /// The scripts of a witness are public fields that may be filled in place after the size was first
        /// read, so a limit check has to recompute it instead of relying on the cache.
        /// </summary>
        /// <returns>The serialized size of the transaction as it is now.</returns>
        internal int RefreshSize()
        {
            _size = HeaderSize +
                Signers.GetVarSize() +      // Signers
                Attributes.GetVarSize() +   // Attributes
                Script.GetVarSize() +       // Script
                Witnesses.GetVarSize();     // Witnesses
            return _size;
        }

        void ISerializable.Deserialize(ref MemoryReader reader)
        {
            int startPosition = reader.Position;
            DeserializeUnsigned(ref reader);
            Witnesses = reader.ReadSerializableArray<Witness>(Signers.Length);
            if (Witnesses.Length != Signers.Length)
                throw new FormatException($"Witnesses.Length({Witnesses.Length}) != Signers.Length({Signers.Length})");
            _size = reader.Position - startPosition;
            if (_size > MaxTransactionSize)
                throw new FormatException($"Transaction size exceeds the maximum of {MaxTransactionSize} bytes.");
        }

        private static TransactionAttribute[] DeserializeAttributes(ref MemoryReader reader, int maxCount)
        {
            int count = (int)reader.ReadVarInt((ulong)maxCount);
            if (count == 0) return [];
            if (count == 1) return [TransactionAttribute.DeserializeFrom(ref reader)];
            TransactionAttribute[] attributes = new TransactionAttribute[count];
            HashSet<TransactionAttributeType> hashset = new();
            for (int i = 0; i < count; i++)
            {
                TransactionAttribute attribute = TransactionAttribute.DeserializeFrom(ref reader);
                if (!attribute.AllowMultiple && !hashset.Add(attribute.Type))
                    throw new FormatException($"`{attribute.Type}` in Transaction is duplicate");
                attributes[i] = attribute;
            }
            return attributes;
        }

        private static Signer[] DeserializeSigners(ref MemoryReader reader, int maxCount)
        {
            int count = (int)reader.ReadVarInt((ulong)maxCount);
            if (count == 0) throw new FormatException("Signers in Transaction is empty");
            if (count == 1) return [reader.ReadSerializable<Signer>()];
            Signer[] signers = new Signer[count];
            HashSet<UInt160> hashset = new();
            for (int i = 0; i < count; i++)
            {
                Signer signer = reader.ReadSerializable<Signer>();
                if (!hashset.Add(signer.Account)) throw new FormatException($"`{signer.Account}` in Transaction is duplicate");
                signers[i] = signer;
            }
            return signers;
        }

        public void DeserializeUnsigned(ref MemoryReader reader)
        {
            Version = reader.ReadByte();
            if (Version > 0) throw new FormatException($"Invalid version: {Version}.");

            Nonce = reader.ReadUInt32();
            SystemFee = reader.ReadInt64();
            if (SystemFee < 0) throw new FormatException($"Invalid system fee: {SystemFee}.");

            NetworkFee = reader.ReadInt64();
            if (NetworkFee < 0) throw new FormatException($"Invalid network fee: {NetworkFee}.");

            if (SystemFee + NetworkFee < SystemFee)
                throw new FormatException($"Invalid fee: {SystemFee} + {NetworkFee} < {SystemFee}.");

            ValidUntilBlock = reader.ReadUInt32();
            Signers = DeserializeSigners(ref reader, MaxTransactionAttributes);
            Attributes = DeserializeAttributes(ref reader, MaxTransactionAttributes - Signers.Length);
            Script = new Script(reader.ReadVarMemory(MaxTransactionSize));
            if (Script.Length == 0) throw new FormatException("Script in Transaction is empty");
        }

        public bool Equals(Transaction? other)
        {
            if (other is null) return false;
            if (ReferenceEquals(this, other)) return true;
            return Hash.Equals(other.Hash);
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as Transaction);
        }

        void IInteroperable.FromStackItem(StackItem stackItem)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Gets the attribute of the specified type.
        /// </summary>
        /// <typeparam name="T">The type of the attribute.</typeparam>
        /// <returns>The first attribute of this type. Or <see langword="null"/> if there is no attribute of this type.</returns>
        public T? GetAttribute<T>() where T : TransactionAttribute
        {
            return GetAttributes<T>().FirstOrDefault();
        }

        /// <summary>
        /// Gets all attributes of the specified type.
        /// </summary>
        /// <typeparam name="T">The type of the attributes.</typeparam>
        /// <returns>All the attributes of this type.</returns>
        public IEnumerable<T> GetAttributes<T>() where T : TransactionAttribute
        {
            if (Attributes.Length == 0) return Enumerable.Empty<T>();
            _attributesCache ??= Attributes.GroupBy(p => p.GetType()).ToDictionary(p => p.Key, p => p.ToArray());
            if (_attributesCache.TryGetValue(typeof(T), out var result))
                return result.OfType<T>();
            return Enumerable.Empty<T>();
        }

        public override int GetHashCode()
        {
            return Hash.GetHashCode();
        }

        public UInt160[] GetScriptHashesForVerifying(DataCache snapshot)
        {
            return System.Array.ConvertAll(Signers, static signer => signer.Account);
        }

        void ISerializable.Serialize(BinaryWriter writer)
        {
            ((IVerifiable)this).SerializeUnsigned(writer);
            writer.Write(Witnesses);
        }

        void IVerifiable.SerializeUnsigned(BinaryWriter writer)
        {
            writer.Write(Version);
            writer.Write(Nonce);
            writer.Write(SystemFee);
            writer.Write(NetworkFee);
            writer.Write(ValidUntilBlock);
            writer.Write(Signers);
            writer.Write(Attributes);
            writer.WriteVarBytes(Script);
        }

        /// <summary>
        /// Converts the transaction to a JSON object.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used during the conversion.</param>
        /// <returns>The transaction represented by a JSON object.</returns>
        public JObject ToJson(ProtocolSettings settings)
        {
            JObject json = new();
            json["hash"] = Hash.ToString();
            json["size"] = Size;
            json["version"] = Version;
            json["nonce"] = Nonce;
            json["sender"] = Sender.ToAddress(settings.AddressVersion);
            json["sysfee"] = SystemFee.ToString(CultureInfo.InvariantCulture);
            json["netfee"] = NetworkFee.ToString(CultureInfo.InvariantCulture);
            json["validuntilblock"] = ValidUntilBlock;

            var signers = new JArray();
            foreach (var signer in Signers)
                signers.Add(signer.ToJson());
            json["signers"] = signers;

            var attributes = new JArray();
            foreach (var attribute in Attributes)
                attributes.Add(attribute.ToJson());
            json["attributes"] = attributes;
            json["script"] = Script.ToBase64String();

            var witnesses = new JArray();
            foreach (var witness in Witnesses)
                witnesses.Add(witness.ToJson());
            json["witnesses"] = witnesses;
            return json;
        }

        /// <summary>
        /// Verifies the transaction.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used to verify the transaction.</param>
        /// <param name="snapshot">The snapshot used to verify the transaction.</param>
        /// <param name="context">The <see cref="TransactionVerificationContext"/> used to verify the transaction.</param>
        /// <param name="conflictsList">The list of conflicting <see cref="Transaction"/> those fee should be excluded from sender's overall fee during <see cref="TransactionVerificationContext"/>-based verification in case of sender's match.</param>
        /// <returns>The result of the verification.</returns>
        public VerifyResult Verify(ProtocolSettings settings, DataCache snapshot, TransactionVerificationContext context, IEnumerable<Transaction> conflictsList)
        {
            VerifyResult result = VerifyStateIndependent(settings);
            if (result != VerifyResult.Succeed) return result;
            return VerifyStateDependent(settings, snapshot, context, conflictsList);
        }

        /// <summary>
        /// Verifies the state-dependent part of the transaction.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used to verify the transaction.</param>
        /// <param name="snapshot">The snapshot used to verify the transaction.</param>
        /// <param name="context">The <see cref="TransactionVerificationContext"/> used to verify the transaction.</param>
        /// <param name="conflictsList">The list of conflicting <see cref="Transaction"/> those fee should be excluded from sender's overall fee during <see cref="TransactionVerificationContext"/>-based verification in case of sender's match.</param>
        /// <returns>The result of the verification.</returns>
        public virtual VerifyResult VerifyStateDependent(ProtocolSettings settings, DataCache snapshot, TransactionVerificationContext context, IEnumerable<Transaction> conflictsList)
        {
            uint height = NativeContract.Ledger.CurrentIndex(snapshot);
            bool isIaraEnabled = PolicyContract.IsHardforkEnabled(settings, snapshot, Hardfork.HF_Iara, height + 1);
            if (isIaraEnabled && SystemFee > ApplicationEngine.MaxGas)
                return VerifyResult.Invalid;
            if (ValidUntilBlock <= height)
                return VerifyResult.Expired;
            if (ValidUntilBlock > height + snapshot.GetMaxValidUntilBlockIncrement(settings))
                return VerifyResult.NotYetValid;
            // The total size limit applies regardless of the hardfork, and callers may invoke this method
            // without VerifyStateIndependent, so it is enforced here as well. The size is recomputed because
            // the witness scripts may have been filled in place after it was cached.
            if (RefreshSize() > MaxTransactionSize)
                return VerifyResult.OverSize;
            // The script and witness limits depend on HF_Iara for the block the transaction goes into: the
            // next one. Before it they have to stay within the limits an unupgraded node deserializes, so a
            // node that has not activated the hardfork never accepts a transaction that an unupgraded node
            // could not even have deserialized. From it the wider limits apply, but they are still a ceiling:
            // a transaction built in memory never went through deserialization, so the limits have to be
            // enforced here as well.
            if (!isIaraEnabled && Script.Length > ushort.MaxValue)
                return VerifyResult.OverSize;
            foreach (Witness witness in Witnesses)
            {
                if (isIaraEnabled ? witness.ExceedsScriptLimits() : witness.ExceedsLegacyScriptLimits())
                    return VerifyResult.OverSize;
            }
            UInt160[] hashes = GetScriptHashesForVerifying(snapshot);
            foreach (UInt160 hash in hashes)
                if (NativeContract.Policy.IsBlocked(snapshot, hash))
                    return VerifyResult.PolicyFail;
            if (isIaraEnabled && NativeContract.Policy.IsBlocked(snapshot, Script.ToScriptHash()))
                return VerifyResult.PolicyFail;
            if (!(context?.CheckTransaction(this, conflictsList, snapshot) ?? true)) return VerifyResult.InsufficientFunds;
            long attributesFee = 0;
            foreach (TransactionAttribute attribute in Attributes)
            {
                if (!attribute.Verify(snapshot, this))
                    return VerifyResult.InvalidAttribute;
                attributesFee += attribute.CalculateNetworkFee(snapshot, this);
            }
            var netFeeDatoshi = NetworkFee - (Size * NativeContract.Policy.GetFeePerByte(snapshot)) - attributesFee;
            if (netFeeDatoshi < 0) return VerifyResult.InsufficientFunds;

            if (Witnesses.Length != Signers.Length) return VerifyResult.Invalid;
            if (netFeeDatoshi > MaxVerificationGas) netFeeDatoshi = MaxVerificationGas;
            var fees = new WitnessFeeContext(settings, snapshot, height);
            fees.Hardforks.Record(Hardfork.HF_Iara, isIaraEnabled);
            var cached = _preverifiedWitnesses;
            if (cached is not null && !cached.IsCompatible(settings.Network, hashes.Length)) cached = null;
            for (var i = 0; i < hashes.Length; i++)
            {
                long fee;
                if (cached?.Entries[i] is { } verified && verified.Matches(hashes[i], Witnesses[i]) &&
                    verified.GetFee(ref fees) is long cachedFee)
                {
                    // An out-of-gas VM execution would fault and fail witness verification.
                    if (cachedFee > netFeeDatoshi && verified is PreverifiedWitness.Stateless)
                        return VerifyResult.Invalid;
                    fee = cachedFee;
                }
                else
                {
                    if (!this.VerifyWitness(settings, snapshot, hashes[i], Witnesses[i], netFeeDatoshi, out fee, out var entry))
                        return VerifyResult.Invalid;
                    if (entry is not null)
                    {
                        cached ??= new PreverifiedWitnessCache(settings.Network, new PreverifiedWitness?[hashes.Length]);
                        cached.Entries[i] = entry;
                        _preverifiedWitnesses = cached;
                    }
                }
                netFeeDatoshi -= fee;
                if (netFeeDatoshi < 0) return VerifyResult.InsufficientFunds;
            }
            return VerifyResult.Succeed;
        }

        /// <summary>
        /// Verifies the state-independent part of the transaction.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used to verify the transaction.</param>
        /// <returns>The result of the verification.</returns>
        public virtual VerifyResult VerifyStateIndependent(ProtocolSettings settings)
        {
            var cached = _preverifiedWitnesses;
            _preverifiedWitnesses = null;
            if (RefreshSize() > MaxTransactionSize) return VerifyResult.OverSize;
            if (!Script.IsStrictMode)
            {
                try
                {
                    // Strict validation does not change the bytes, so preserve the cached hash and size.
                    _script = new Script(Script, true);
                }
                catch (Exception)
                {
                    return VerifyResult.InvalidScript;
                }
            }
            var hashes = GetScriptHashesForVerifying(null!);
            if (cached is not null && !cached.IsCompatible(settings.Network, hashes.Length)) cached = null;
            var verified = new PreverifiedWitness?[hashes.Length];
            for (var i = 0; i < hashes.Length; i++)
            {
                var witness = Witnesses[i];
                var previous = cached?.Entries[i];
                if (previous is PreverifiedWitness.Standard && previous.Matches(hashes[i], witness))
                {
                    verified[i] = previous;
                    continue;
                }
                if (IsSignatureContract(witness.VerificationScript.Span) && IsSingleSignatureInvocationScript(witness.InvocationScript, out var signature))
                {
                    if (hashes[i] != witness.ScriptHash) return VerifyResult.Invalid;
                    var pubkey = witness.VerificationScript.Span[2..35];
                    try
                    {
                        if (!Crypto.VerifySignature(this.GetSignData(settings.Network), signature.Span, pubkey, ECCurve.Secp256r1))
                            return VerifyResult.InvalidSignature;
                        verified[i] = new PreverifiedWitness.Signature(hashes[i], witness);
                    }
                    catch
                    {
                        return VerifyResult.Invalid;
                    }
                }
                else if (IsMultiSigContract(witness.VerificationScript.Span, out var m, out ECPoint[]? points) && IsMultiSignatureInvocationScript(m, witness.InvocationScript, out var signatures))
                {
                    if (hashes[i] != witness.ScriptHash) return VerifyResult.Invalid;
                    var n = points.Length;
                    var message = this.GetSignData(settings.Network);
                    try
                    {
                        for (int x = 0, y = 0; x < m && y < n;)
                        {
                            if (Crypto.VerifySignature(message, signatures[x].Span, points[y]))
                                x++;
                            y++;
                            if (m - x > n - y)
                                return VerifyResult.InvalidSignature;
                        }
                        verified[i] = new PreverifiedWitness.MultiSignature(hashes[i], witness, m, n);
                    }
                    catch
                    {
                        return VerifyResult.Invalid;
                    }
                }
                else if (previous is PreverifiedWitness.Stateless && previous.Matches(hashes[i], witness))
                {
                    // VM results are only reusable after checking their dependencies in VerifyStateDependent.
                    verified[i] = previous;
                }
            }
            _preverifiedWitnesses = new PreverifiedWitnessCache(settings.Network, verified);
            return VerifyResult.Succeed;
        }

        public StackItem ToStackItem()
        {
            if (Signers.Length == 0) throw new ArgumentException("Sender is not specified in the transaction.");
            return new Array(new StackItem[]
            {
                // Computed properties
                Hash.ToArray(),

                // Transaction properties
                (int)Version,
                Nonce,
                Sender.ToArray(),
                SystemFee,
                NetworkFee,
                ValidUntilBlock,
                Script,
            });
        }

        private static bool IsMultiSignatureInvocationScript(int m, ReadOnlyMemory<byte> invocationScript,
            [NotNullWhen(true)] out ReadOnlyMemory<byte>[]? sigs)
        {
            sigs = null;
            ReadOnlySpan<byte> span = invocationScript.Span;
            int i = 0;
            var signatures = new List<ReadOnlyMemory<byte>>();
            while (i < invocationScript.Length)
            {
                if (span[i++] != (byte)OpCode.PUSHDATA1) return false;
                if (i + 65 > invocationScript.Length) return false;
                if (span[i++] != 64) return false;
                signatures.Add(invocationScript[i..(i + 64)]);
                i += 64;
            }
            if (signatures.Count != m) return false;
            sigs = signatures.ToArray();
            return true;
        }

        private static bool IsSingleSignatureInvocationScript(ReadOnlyMemory<byte> invocationScript,
            [NotNullWhen(true)] out ReadOnlyMemory<byte> sig)
        {
            sig = null;
            if (invocationScript.Length != 66) return false;
            ReadOnlySpan<byte> span = invocationScript.Span;
            if ((span[0] != (byte)OpCode.PUSHDATA1) || (span[1] != 64)) return false;
            sig = invocationScript[2..66];
            return true;
        }
    }
}
