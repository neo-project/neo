// Copyright (C) 2015-2026 The Neo Project.
//
// SmartAccount.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

#pragma warning disable IDE0051

using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;

namespace Neo.SmartContract.Native
{
    /// <summary>
    /// Native SmartAccount contract implementing the two-script verification model:
    /// a fixed 60-byte proxy verification script bound to <c>accountId = Hash160(initialVerificationScript)</c>,
    /// backed by a replaceable on-chain controller verification script and monotonic <c>accountVersion</c>.
    /// </summary>
    public sealed class SmartAccount : NativeContract
    {
        private const long BaseCpuFee = SmartAccountProtocol.BaseCpuUnits;

        [ContractEvent(Hardfork.HF_Iara, 0, SmartAccountProtocol.EventAccountCreated,
            "accountId", ContractParameterType.Hash160,
            "receivingAddress", ContractParameterType.Hash160)]
        [ContractEvent(Hardfork.HF_Iara, 1, SmartAccountProtocol.EventVerificationScriptUpdated,
            "accountId", ContractParameterType.Hash160,
            "scriptHash", ContractParameterType.Hash160,
            "version", ContractParameterType.Integer)]
        internal SmartAccount() : base()
        {
            if (Hash != SmartAccountProtocol.CoreHash)
                throw new InvalidOperationException(
                    $"SmartAccount hash {Hash} does not match pinned protocol hash {SmartAccountProtocol.CoreHash}.");
        }

        public override ImmutableHashSet<Hardfork?> Activations { get; } = [Hardfork.HF_Iara];

        internal static bool ProxyServiceReady(ProtocolSettings settings, IReadOnlyStore snapshot, uint candidateHeight) =>
            PolicyContract.IsHardforkEnabled(settings, snapshot, Hardfork.HF_Iara, candidateHeight)
            && NativeContract.ContractManagement.IsContract(snapshot, NativeContract.SmartAccount.Hash);

        private StorageKey VersionKey(UInt160 accountId) => CreateStorageKey(SmartAccountProtocol.PrefixAccountVersion, accountId);
        private StorageKey ScriptKey(UInt160 accountId) => CreateStorageKey(SmartAccountProtocol.PrefixVerificationScript, accountId);
        private StorageKey ProxyIndexKey(UInt160 proxyAddress) => CreateStorageKey(SmartAccountProtocol.PrefixProxyIndex, proxyAddress);

        private static byte[] EncodeVersion(ulong version)
        {
            byte[] buf = new byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64BigEndian(buf, version);
            return buf;
        }

        private static bool TryReadVersion(IReadOnlyStore snapshot, StorageKey key, out ulong version)
        {
            version = 0;
            if (!snapshot.TryGet(key, out StorageItem? item) || item.Value.Length != sizeof(ulong))
                return false;
            version = BinaryPrimitives.ReadUInt64BigEndian(item.Value.Span);
            return version >= 1;
        }

        private static void WriteStorageWithFee(ApplicationEngine engine, StorageKey key, byte[] value)
        {
            int chargeableSize = engine.CalculateChargableSize(key, value, null, out StorageItem? item);
            engine.AddFee((BigInteger)chargeableSize * engine.StoragePrice, true);
            if (item is null)
                engine.SnapshotCache.Add(key, new StorageItem(value));
            else
                engine.SnapshotCache.GetAndChange(key)!.Value = value;
        }

        internal bool IsAccountInitialized(IReadOnlyStore snapshot, UInt160 accountId) =>
            snapshot.Contains(VersionKey(accountId))
            || snapshot.Contains(ProxyIndexKey(SmartAccountProtocol.GetAccountAddress(accountId)));

        internal bool IsRegisteredProxyAddress(IReadOnlyStore snapshot, UInt160 address) =>
            address != UInt160.Zero && snapshot.Contains(ProxyIndexKey(address));

        internal bool TryGetStoredAccount(IReadOnlyStore snapshot, UInt160 accountId, out ulong version, out ReadOnlyMemory<byte> script)
        {
            script = default;
            if (!TryReadVersion(snapshot, VersionKey(accountId), out version))
                return false;
            if (!snapshot.TryGet(ScriptKey(accountId), out StorageItem? scriptItem) || scriptItem.Value.IsEmpty)
                return false;
            script = scriptItem.Value;
            return true;
        }

        private static bool TryReadProxyProof(Transaction tx, int slot, out ReadOnlyMemory<byte> proof)
        {
            proof = default;
            return tx.Witnesses is not null && slot >= 0 && slot < tx.Witnesses.Length
                && SmartAccountProtocol.TryReadSingleDataPush(tx.Witnesses[slot].InvocationScript,
                    Witness.MaxInvocationScript, out proof)
                && !proof.IsEmpty;
        }

        private static bool TryFindProxyProof(Transaction tx, UInt160 proxyAddress, UInt160 expectedAccountId, out int slot, out ReadOnlyMemory<byte> proof)
        {
            slot = -1;
            proof = default;
            if (tx.Signers is null || tx.Witnesses is null || tx.Signers.Length != tx.Witnesses.Length)
                return false;
            for (int i = 0; i < tx.Signers.Length; i++)
            {
                if (tx.Signers[i].Account != proxyAddress) continue;
                if (!SmartAccountProtocol.IsProxyVerificationScript(tx.Witnesses[i].VerificationScript.Span, out UInt160 witnessId)
                    || witnessId != expectedAccountId)
                    return false;
                if (!TryReadProxyProof(tx, i, out proof))
                    return false;
                slot = i;
                return true;
            }
            return false;
        }

        private static void RequireApplicationTransaction(ApplicationEngine engine)
        {
            if (engine.Trigger != TriggerType.Application)
                throw new InvalidOperationException(SmartAccountProtocol.ErrorUnauthorized);
        }

        private static void RequireNonZeroAccountId(UInt160? accountId)
        {
            if (accountId is null || accountId == UInt160.Zero)
                throw new ArgumentException(SmartAccountProtocol.ErrorAccountIdInvalid, nameof(accountId));
        }

        /// <summary>
        /// Initializes a new SmartAccount from <paramref name="verificationScript"/>.
        /// Must be called from the transaction entry frame; re-verifies opening authorization under
        /// <paramref name="verificationScript"/> before persisting state and emitting <c>AccountCreated</c>.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.All)]
        private void CreateAccount(ApplicationEngine engine, byte[] verificationScript)
        {
            RequireApplicationTransaction(engine);
            if (engine.ScriptContainer is not Transaction tx || tx.GetAttribute<OracleResponse>() is not null)
                throw new InvalidOperationException(SmartAccountProtocol.ErrorUnauthorized);
            if (engine.CallingScriptHash != engine.EntryScriptHash)
                throw new InvalidOperationException(SmartAccountProtocol.ErrorUnauthorized);
            if (verificationScript is null || !SmartAccountProtocol.IsValidControllerScript(verificationScript))
                throw new ArgumentException(SmartAccountProtocol.ErrorScriptInvalid, nameof(verificationScript));
            if (!SmartAccountProtocol.TryReadCreateAccountPrefix(tx.Script, out ReadOnlyMemory<byte> prefixScript)
                || !prefixScript.Span.SequenceEqual(verificationScript))
                throw new InvalidOperationException(SmartAccountProtocol.ErrorUnauthorized);

            UInt160 accountId = SmartAccountProtocol.GetAccountIdFromValidatedScript(verificationScript);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);

            if (IsAccountInitialized(engine.SnapshotCache, accountId))
                throw new InvalidOperationException(SmartAccountProtocol.ErrorAccountAlreadyExists);
            if (NativeContract.ContractManagement.GetContract(engine.SnapshotCache, proxyAddress) is not null)
                throw new InvalidOperationException(SmartAccountProtocol.ErrorAccountAlreadyExists);

            if (!TryFindProxyProof(tx, proxyAddress, accountId, out int slot, out ReadOnlyMemory<byte> proof))
                throw new InvalidOperationException(SmartAccountProtocol.ErrorUnauthorized);

            if (!engine.VerifyControllerScript(accountId, 0UL, verificationScript, proof, freeLive: false))
                throw new InvalidOperationException(SmartAccountProtocol.ErrorUnauthorized);

            _ = engine.TryConsumeFreeLiveWitnessCheck(slot, accountId);
            engine.SetProxyWitnessCache(slot, accountId, 0UL, true);

            WriteStorageWithFee(engine, VersionKey(accountId), EncodeVersion(1UL));
            WriteStorageWithFee(engine, ScriptKey(accountId), verificationScript);
            WriteStorageWithFee(engine, ProxyIndexKey(proxyAddress), accountId.ToArray());
            engine.SendNotification(Hash, SmartAccountProtocol.EventAccountCreated,
                [accountId.ToArray(), proxyAddress.ToArray()]);
        }

        /// <summary>
        /// Replaces the stored controller verification script for <paramref name="accountId"/> and increments its version.
        /// Requires live authorization under the current controller verification script.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.All)]
        private void UpdateVerificationScript(ApplicationEngine engine, UInt160 accountId, byte[] newVerificationScript)
        {
            RequireApplicationTransaction(engine);
            RequireNonZeroAccountId(accountId);
            if (newVerificationScript is null || !SmartAccountProtocol.IsValidControllerScript(newVerificationScript))
                throw new ArgumentException(SmartAccountProtocol.ErrorScriptInvalid, nameof(newVerificationScript));
            if (!TryGetStoredAccount(engine.SnapshotCache, accountId, out ulong currentVersion, out ReadOnlyMemory<byte> currentScript))
                throw new InvalidOperationException(SmartAccountProtocol.ErrorAccountNotFound);
            if (currentScript.Span.SequenceEqual(newVerificationScript))
                throw new ArgumentException(SmartAccountProtocol.ErrorScriptUnchanged, nameof(newVerificationScript));

            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            if (!engine.CheckWitnessInternal(proxyAddress))
                throw new InvalidOperationException(SmartAccountProtocol.ErrorUnauthorized);

            ulong nextVersion = checked(currentVersion + 1UL);
            WriteStorageWithFee(engine, VersionKey(accountId), EncodeVersion(nextVersion));
            WriteStorageWithFee(engine, ScriptKey(accountId), newVerificationScript);
            UInt160 newScriptHash = newVerificationScript.AsSpan().ToScriptHash();
            engine.SendNotification(Hash, SmartAccountProtocol.EventVerificationScriptUpdated,
                [accountId.ToArray(), newScriptHash.ToArray(), (BigInteger)nextVersion]);
        }

        /// <summary>
        /// Returns the stored controller verification script bytes for <paramref name="accountId"/>, or <see langword="null"/> if absent.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadStates)]
        private byte[]? GetVerificationScript(IReadOnlyStore snapshot, UInt160 accountId)
        {
            RequireNonZeroAccountId(accountId);
            return TryGetStoredAccount(snapshot, accountId, out _, out ReadOnlyMemory<byte> script)
                ? script.ToArray()
                : null;
        }

        /// <summary>
        /// Returns the monotonic account version (<c>&gt;= 1</c>) for an initialized account, or <c>0</c> if absent.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadStates)]
        private BigInteger GetAccountVersion(IReadOnlyStore snapshot, UInt160 accountId)
        {
            RequireNonZeroAccountId(accountId);
            return TryReadVersion(snapshot, VersionKey(accountId), out ulong version) ? version : BigInteger.Zero;
        }

        /// <summary>
        /// Returns the permanent receiving script hash for <paramref name="accountId"/>.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.None)]
        private static UInt160 GetAccountAddress(UInt160 accountId)
        {
            RequireNonZeroAccountId(accountId);
            return SmartAccountProtocol.GetAccountAddress(accountId);
        }

        /// <summary>
        /// Returns the canonical 32-byte version-bound transaction digest for the active controller verification execution:
        /// <c>SHA256("NeoSA/Tx" || 0x01 || LE32(network) || core20 || accountId20 || BE64(version) || txHash32)</c>.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadStates)]
        private byte[] GetSigningDigest(ApplicationEngine engine)
        {
            if (engine.VerifyingAccountId is not { } accountId || engine.ScriptContainer is not Transaction tx)
                throw new InvalidOperationException(SmartAccountProtocol.ErrorSigningContextInvalid);
            return SmartAccountProtocol.ComputeSigningDigest(
                engine.ProtocolSettings.Network, Hash, accountId, engine.VerifyingAccountVersion, tx.Hash.GetSpan());
        }

        /// <summary>
        /// Proxy witness entry point called by the 60-byte verification script during <see cref="TriggerType.Verification"/>.
        /// </summary>
        [ContractMethod(Hardfork.HF_Iara, CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadOnly)]
        private bool Verify(ApplicationEngine engine, UInt160 accountId, byte[] proof)
        {
            if (engine.Trigger != TriggerType.Verification
                || engine.ScriptContainer is not Transaction tx
                || accountId is null || accountId == UInt160.Zero
                || proof is null || proof.Length == 0
                || engine.ControllerVerifyDepth >= SmartAccountProtocol.MaxControllerVerifyDepth)
                return false;

            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            if (engine.CallingScriptHash != proxyAddress || engine.EntryScriptHash != proxyAddress)
                return false;

            if (TryGetStoredAccount(engine.SnapshotCache, accountId, out ulong version, out ReadOnlyMemory<byte> storedScript))
                return engine.VerifyControllerScript(accountId, version, storedScript, proof, freeLive: false);

            // Uninitialized account: allow canonical createAccount(initialVerificationScript) opening prefix.
            if (IsAccountInitialized(engine.SnapshotCache, accountId))
                return false;
            if (NativeContract.ContractManagement.GetContract(engine.SnapshotCache, proxyAddress) is not null)
                return false;
            if (!SmartAccountProtocol.TryReadCreateAccountPrefix(tx.Script, out ReadOnlyMemory<byte> initialScript)
                || initialScript.Span.ToScriptHash() != accountId)
                return false;

            return engine.VerifyControllerScript(accountId, 0UL, initialScript, proof, freeLive: false);
        }

        /// <summary>
        /// Enforces live snapshot authorization for SmartAccount proxy witnesses during <see cref="TriggerType.Application"/>
        /// (both direct transactions and <see cref="OracleResponse"/> callbacks), caching by <c>(slot, accountId, version)</c>.
        /// </summary>
        internal bool IsProxyWitnessLiveInSnapshot(ApplicationEngine engine, Transaction authTx, bool isOracleResponse, int slot, UInt160 accountId)
        {
            if (accountId == UInt160.Zero
                || authTx.Signers is null
                || slot < 0
                || slot >= authTx.Signers.Length
                || !TryReadProxyProof(authTx, slot, out ReadOnlyMemory<byte> proof))
                return false;

            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            if (authTx.Signers[slot].Account != proxyAddress
                || !SmartAccountProtocol.IsProxyVerificationScript(authTx.Witnesses![slot].VerificationScript.Span, out UInt160 witnessAccountId)
                || witnessAccountId != accountId)
                return false;
            if (TryGetStoredAccount(engine.SnapshotCache, accountId, out ulong version, out ReadOnlyMemory<byte> storedScript))
            {
                // If this transaction opened the account (createAccount prefix) and has not rotated it yet (version == 1
                // with identical script), its witness was signed for opening version 0.
                ulong verifyVersion = version;
                if (version == 1UL
                    && SmartAccountProtocol.TryReadCreateAccountPrefix(authTx.Script, out ReadOnlyMemory<byte> openingScript)
                    && openingScript.Span.SequenceEqual(storedScript.Span))
                {
                    verifyVersion = 0UL;
                }

                if (engine.TryGetProxyWitnessCache(slot, accountId, verifyVersion, out bool cached))
                    return cached;

                bool freeLive = engine.Trigger == TriggerType.Application
                    && !isOracleResponse
                    && engine.TryConsumeFreeLiveWitnessCheck(slot, accountId);
                bool valid = engine.VerifyControllerScript(accountId, verifyVersion, storedScript, proof, freeLive, authTx);
                engine.SetProxyWitnessCache(slot, accountId, verifyVersion, valid);
                return valid;
            }

            // Uninitialized account: only valid for a direct (non-Oracle) transaction with matching createAccount prefix.
            if (isOracleResponse || IsAccountInitialized(engine.SnapshotCache, accountId))
                return false;
            if (NativeContract.ContractManagement.GetContract(engine.SnapshotCache, proxyAddress) is not null)
                return false;
            if (!SmartAccountProtocol.TryReadCreateAccountPrefix(authTx.Script, out ReadOnlyMemory<byte> initialScript)
                || initialScript.Span.ToScriptHash() != accountId)
                return false;

            if (engine.TryGetProxyWitnessCache(slot, accountId, 0UL, out bool cachedOpening))
                return cachedOpening;

            bool freeOpening = engine.Trigger == TriggerType.Application
                && engine.TryConsumeFreeLiveWitnessCheck(slot, accountId);
            bool openingValid = engine.VerifyControllerScript(accountId, 0UL, initialScript, proof, freeOpening, authTx);
            engine.SetProxyWitnessCache(slot, accountId, 0UL, openingValid);
            return openingValid;
        }
    }
}
