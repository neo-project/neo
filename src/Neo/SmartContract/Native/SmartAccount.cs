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
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;
using Boolean = Neo.VM.Types.Boolean;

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

        private readonly record struct ControllerVerifyFrame(UInt160 AccountId, ulong AccountVersion);
        private sealed class ControllerVerifyStack : Stack<ControllerVerifyFrame>;

        [ContractEvent(0, SmartAccountProtocol.EventAccountCreated,
            "accountId", ContractParameterType.Hash160,
            "receivingAddress", ContractParameterType.Hash160)]
        [ContractEvent(1, SmartAccountProtocol.EventVerificationScriptUpdated,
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

        private static bool TryFindProxyProof(Transaction tx, UInt160 proxyAddress, UInt160 expectedAccountId, out ReadOnlyMemory<byte> proof)
        {
            proof = default;
            if (tx.Signers is null || tx.Witnesses is null || tx.Signers.Length != tx.Witnesses.Length)
                return false;
            for (int i = 0; i < tx.Signers.Length; i++)
            {
                if (tx.Signers[i].Account != proxyAddress) continue;
                if (!SmartAccountProtocol.IsProxyVerificationScript(tx.Witnesses[i].VerificationScript.Span, out UInt160 witnessId)
                    || witnessId != expectedAccountId)
                    return false;
                return TryReadProxyProof(tx, i, out proof);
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
        /// Must be called from the transaction entry frame and authorized by the account's proxy witness
        /// before persisting state and emitting <c>AccountCreated</c>.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.All)]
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

            if (!engine.CheckWitnessInternal(proxyAddress))
                throw new InvalidOperationException(SmartAccountProtocol.ErrorUnauthorized);

            WriteStorageWithFee(engine, VersionKey(accountId), EncodeVersion(1UL));
            WriteStorageWithFee(engine, ScriptKey(accountId), verificationScript);
            WriteStorageWithFee(engine, ProxyIndexKey(proxyAddress), accountId.ToArray());
            engine.SendNotification(Hash, SmartAccountProtocol.EventAccountCreated,
                [accountId.ToArray(), proxyAddress.ToArray()]);
        }

        /// <summary>
        /// Replaces the stored controller verification script for <paramref name="accountId"/> and increments its version.
        /// Requires witness authorization from the account's proxy address.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.All)]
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
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadStates)]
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
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadStates)]
        private BigInteger GetAccountVersion(IReadOnlyStore snapshot, UInt160 accountId)
        {
            RequireNonZeroAccountId(accountId);
            return TryReadVersion(snapshot, VersionKey(accountId), out ulong version) ? version : BigInteger.Zero;
        }

        /// <summary>
        /// Returns the permanent receiving script hash for <paramref name="accountId"/>.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.None)]
        private static UInt160 GetAccountAddress(UInt160 accountId)
        {
            RequireNonZeroAccountId(accountId);
            return SmartAccountProtocol.GetAccountAddress(accountId);
        }

        /// <summary>
        /// Returns the canonical 32-byte version-bound transaction digest for the active controller verification execution:
        /// <c>SHA256("NeoSA/Tx" || 0x01 || LE32(network) || core20 || accountId20 || BE64(version) || txHash32)</c>.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadStates)]
        private byte[] GetSigningDigest(ApplicationEngine engine)
        {
            if (engine.GetState<ControllerVerifyStack>() is not { Count: > 0 } stack || engine.ScriptContainer is not Transaction tx)
                throw new InvalidOperationException(SmartAccountProtocol.ErrorSigningContextInvalid);
            ControllerVerifyFrame context = stack.Peek();
            return SmartAccountProtocol.ComputeSigningDigest(
                engine.ProtocolSettings.Network, Hash, context.AccountId, context.AccountVersion, tx.Hash.GetSpan());
        }

        /// <summary>
        /// Executes a SmartAccount controller verification script on the current verification engine
        /// with <see cref="CallFlags.ReadOnly"/>, enforcing nesting depth bounds, single Boolean
        /// <see langword="true"/> return, and script-load femtoGAS metering.
        /// </summary>
        internal async ContractTask<bool> VerifyControllerScriptAsync(
            ApplicationEngine engine,
            UInt160 accountId,
            ulong accountVersion,
            ReadOnlyMemory<byte> scriptBytes,
            ReadOnlyMemory<byte> proof)
        {
            ControllerVerifyStack stack = engine.GetState(() => new ControllerVerifyStack());
            if (stack.Count >= SmartAccountProtocol.MaxControllerVerifyDepth)
                return false;
            if (scriptBytes.IsEmpty || scriptBytes.Length > SmartAccountProtocol.ControllerScriptMaxBytes)
                return false;
            if (engine.ScriptContainer is null)
                return false;

            ContractTask<StackItem> task;
            try
            {
                task = engine.LoadScriptFromNativeContractAsync<StackItem>(Hash, scriptBytes, CallFlags.ReadOnly, proof);
            }
            catch (BadScriptException)
            {
                return false;
            }

            stack.Push(new ControllerVerifyFrame(accountId, accountVersion));
            try
            {
                StackItem? result = await task;
                return result is Boolean b && b.GetBoolean();
            }
            finally
            {
                stack.Pop();
            }
        }

        /// <summary>
        /// Proxy witness entry point called by the 60-byte verification script during <see cref="TriggerType.Verification"/>.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadOnly)]
        private async ContractTask<bool> Verify(ApplicationEngine engine, UInt160 accountId, ReadOnlyMemory<byte> proof)
        {
            int depth = engine.GetState<ControllerVerifyStack>()?.Count ?? 0;
            if (engine.Trigger != TriggerType.Verification
                || engine.ScriptContainer is not Transaction tx
                || accountId is null || accountId == UInt160.Zero
                || proof.IsEmpty
                || depth >= SmartAccountProtocol.MaxControllerVerifyDepth)
                return false;

            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            if (engine.CallingScriptHash != proxyAddress || engine.EntryScriptHash != proxyAddress)
                return false;

            if (!TryFindProxyProof(tx, proxyAddress, accountId, out ReadOnlyMemory<byte> witnessProof)
                || !witnessProof.Span.SequenceEqual(proof.Span))
                return false;

            if (TryGetStoredAccount(engine.SnapshotCache, accountId, out ulong version, out ReadOnlyMemory<byte> storedScript))
                return await VerifyControllerScriptAsync(engine, accountId, version, storedScript, proof);

            // Uninitialized account: allow canonical createAccount(initialVerificationScript) opening prefix.
            if (IsAccountInitialized(engine.SnapshotCache, accountId))
                return false;
            if (NativeContract.ContractManagement.GetContract(engine.SnapshotCache, proxyAddress) is not null)
                return false;
            if (!SmartAccountProtocol.TryReadCreateAccountPrefix(tx.Script, out ReadOnlyMemory<byte> initialScript)
                || initialScript.Span.ToScriptHash() != accountId)
                return false;

            return await VerifyControllerScriptAsync(engine, accountId, 0UL, initialScript, proof);
        }
    }
}
