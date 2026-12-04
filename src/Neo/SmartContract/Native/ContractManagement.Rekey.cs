// Copyright (C) 2015-2026 The Neo Project.
//
// ContractManagement.Rekey.cs file belongs to the neo project and is free software distributed under the MIT software
// license, see the accompanying file LICENSE in the main directory of the repository or
// http://www.opensource.org/licenses/mit-license.php for more details.
//
// Redistribution and use in source and binary forms, with or without modifications are permitted.

using System;
using System.Buffers.Binary;
using System.Numerics;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract.Manifest;
using Neo.VM.Types;
using Array = Neo.VM.Types.Array;

namespace Neo.SmartContract.Native
{
    /// <summary>
    /// The account rekey registry (docs/account-rekey-registry.zh-CN.md). A record says that, from its effective
    /// height on, the witness of <see cref="RekeyRecord"/> account is decided by a target instead of the script the
    /// address was derived from. A record is pending until that height, cancellable by the current key; from that
    /// height on nothing can change or remove it.
    /// </summary>
    public sealed partial class ContractManagement
    {
        /// <summary>Protocol constant: the number of blocks a registration stays pending.</summary>
        public const uint RekeyDelayBlocks = 5_760;

        private const byte Prefix_Rekey = 21;
        private const int RekeyRecordSize = 1 + sizeof(uint) + UInt160.Length;

        /// <summary>What decides the witness of a rekeyed account.</summary>
        internal enum RekeyKind : byte
        {
            /// <summary>A deployed contract: its <c>verify</c> is run as it is for a contract account.</summary>
            Contract = 0,
            /// <summary>A SmartAccount: the record target is the account id and the account's proxy script decides.</summary>
            SmartAccountProxy = 1,
        }

        /// <summary>Wire layout: kind (1) | effective height (4, little-endian) | target (20).</summary>
        internal readonly record struct RekeyRecord(RekeyKind Kind, uint EffectiveHeight, UInt160 Target)
        {
            /// <summary>Whether transactions of <paramref name="blockIndex"/> and later are governed by the record.</summary>
            internal bool IsEffectiveAtBlock(uint blockIndex) => blockIndex >= EffectiveHeight;

            internal byte[] Serialize()
            {
                byte[] data = new byte[RekeyRecordSize];
                data[0] = (byte)Kind;
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(1, sizeof(uint)), EffectiveHeight);
                Target.GetSpan().CopyTo(data.AsSpan(1 + sizeof(uint)));
                return data;
            }

            internal static RekeyRecord Deserialize(ReadOnlyMemory<byte> value)
            {
                if (value.Length != RekeyRecordSize || value.Span[0] > (byte)RekeyKind.SmartAccountProxy)
                    throw new FormatException("Malformed account rekey record.");
                return new RekeyRecord((RekeyKind)value.Span[0],
                    BinaryPrimitives.ReadUInt32LittleEndian(value.Span.Slice(1, sizeof(uint))),
                    new UInt160(value.Span[(1 + sizeof(uint))..]));
            }
        }

        /// <summary>The record stored for an account, pending or effective, or null when there is none.</summary>
        internal RekeyRecord? GetRekeyRecord(IReadOnlyStore snapshot, UInt160 account)
        {
            if (!snapshot.TryGet(CreateStorageKey(Prefix_Rekey, account), out StorageItem? item) || item is null)
                return null;
            return RekeyRecord.Deserialize(item.Value);
        }

        /// <summary>The record that governs the witnesses of an account in <paramref name="blockIndex"/>, or null. This is the
        /// only read the consensus paths make: they never see a pending record and see none at all before the hardfork.</summary>
        internal static RekeyRecord? GetEffectiveRekey(IReadOnlyStore snapshot, ProtocolSettings settings, UInt160 account, uint blockIndex)
        {
            if (!settings.IsHardforkEnabled(Hardfork.HF_AccountRekey, blockIndex)) return null;
            RekeyRecord? record = NativeContract.ContractManagement.GetRekeyRecord(snapshot, account);
            return record is { } value && value.IsEffectiveAtBlock(blockIndex) ? value : null;
        }

        /// <summary>The height of the block a transaction in <paramref name="snapshot"/> would be included in.</summary>
        internal static uint NextBlockIndex(IReadOnlyStore snapshot) =>
            checked(NativeContract.Ledger.CurrentIndex(snapshot) + 1);

        private static bool IsVerifierContract(IReadOnlyStore snapshot, UInt160 hash)
        {
            if (NativeContract.IsNative(hash)) return false;
            ContractState? contract = NativeContract.ContractManagement.GetContract(snapshot, hash);
            return contract?.Manifest.Abi.GetMethod(ContractBasicMethod.Verify, ContractBasicMethod.VerifyPCount)
                ?.ReturnType == ContractParameterType.Boolean;
        }

        /// <summary>
        /// Registers that, after <see cref="RekeyDelayBlocks"/> blocks, the witness of an account is decided by a target.
        /// Must be signed by the account's current key(s). A pending registration is replaced; an effective one is final.
        /// </summary>
        [ContractMethod(Hardfork.HF_AccountRekey, CpuFee = 1 << 15, RequiredCallFlags = CallFlags.States | CallFlags.AllowNotify)]
        private void RegisterRekey(ApplicationEngine engine, UInt160 account, UInt160 target)
        {
            if (engine.Trigger != TriggerType.Application)
                throw new InvalidOperationException("registerRekey requires the Application trigger.");
            if (engine.PersistingBlock is null)
                throw new InvalidOperationException("registerRekey requires a persisting block.");
            uint index = engine.PersistingBlock.Index;
            if (account == UInt160.Zero || account == target)
                throw new ArgumentException("The account and the rekey target must be two distinct non-zero addresses.");
            if (NativeContract.IsNative(account) || NativeContract.IsNative(target))
                throw new ArgumentException("A native contract cannot be rekeyed and cannot verify for an account.");
            if (NativeContract.SmartAccount.TryGetProxyAccount(engine.SnapshotCache, account, out _))
                throw new ArgumentException("A SmartAccount proxy address is decided by its own account and cannot be rekeyed.");

            // Read before the witness check: an effective record has already decided this transaction's witness.
            RekeyRecord? current = GetRekeyRecord(engine.SnapshotCache, account);
            if (current is { } effective && effective.IsEffectiveAtBlock(index))
                throw new InvalidOperationException("The rekey of this account is effective: it cannot be changed or undone.");
            if (!engine.CheckWitnessInternal(account))
                throw new InvalidOperationException("The current key(s) of the account must sign its rekey.");

            RekeyKind kind;
            if (IsVerifierContract(engine.SnapshotCache, target))
            {
                kind = RekeyKind.Contract;
            }
            else if (NativeContract.SmartAccount.TryGetProxyAccount(engine.SnapshotCache, target, out UInt160 accountId))
            {
                kind = RekeyKind.SmartAccountProxy;
                target = accountId;
            }
            else
            {
                throw new ArgumentException(
                    "The rekey target must be a deployed contract with a parameterless Boolean verify, or a SmartAccount address.");
            }

            RekeyRecord record = new(kind, checked(index + RekeyDelayBlocks), target);
            StorageKey key = CreateStorageKey(Prefix_Rekey, account);
            StorageItem? item = engine.SnapshotCache.GetAndChange(key);
            if (item is null) engine.SnapshotCache.Add(key, new StorageItem(record.Serialize()));
            else item.Value = record.Serialize();
            engine.SendNotification(Hash, "RekeyRegistered", new Array(
            [
                account.ToArray(), (BigInteger)(int)kind, target.ToArray(), record.EffectiveHeight
            ]));
        }

        /// <summary>Removes the pending registration of an account. Must be signed by the account's current key(s).</summary>
        [ContractMethod(Hardfork.HF_AccountRekey, CpuFee = 1 << 15, RequiredCallFlags = CallFlags.States | CallFlags.AllowNotify)]
        private void CancelRekey(ApplicationEngine engine, UInt160 account)
        {
            if (engine.Trigger != TriggerType.Application)
                throw new InvalidOperationException("cancelRekey requires the Application trigger.");
            if (engine.PersistingBlock is null)
                throw new InvalidOperationException("cancelRekey requires a persisting block.");
            RekeyRecord? record = GetRekeyRecord(engine.SnapshotCache, account);
            if (record is not { } pending || pending.IsEffectiveAtBlock(engine.PersistingBlock.Index))
                throw new InvalidOperationException("The account has no pending rekey to cancel.");
            if (!engine.CheckWitnessInternal(account))
                throw new InvalidOperationException("The current key(s) of the account must sign the cancellation.");
            engine.SnapshotCache.Delete(CreateStorageKey(Prefix_Rekey, account));
            engine.SendNotification(Hash, "RekeyCancelled", new Array([account.ToArray()]));
        }

        /// <summary>The registration of an account: null, or [kind, effective height, target].</summary>
        [ContractMethod(Hardfork.HF_AccountRekey, CpuFee = 1 << 14, RequiredCallFlags = CallFlags.ReadStates)]
        private Array? GetRekey(IReadOnlyStore snapshot, UInt160 account)
        {
            RekeyRecord? record = GetRekeyRecord(snapshot, account);
            if (record is not { } value) return null;
            return new Array([(BigInteger)(int)value.Kind, value.EffectiveHeight, value.Target.ToArray()]);
        }

        /// <summary>The protocol constant for the pending period, in blocks.</summary>
        [ContractMethod(Hardfork.HF_AccountRekey, CpuFee = 1 << 10, RequiredCallFlags = CallFlags.ReadStates)]
        private uint GetRekeyDelayBlocks() => RekeyDelayBlocks;
    }
}
