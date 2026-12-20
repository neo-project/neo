// Copyright (C) 2015-2026 The Neo Project.
//
// Blockchain.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Akka.Configuration;
using Neo.IO.Actors;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.Plugins;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Neo.Ledger
{
    public delegate void CommittingHandler(NeoSystem system, Block block, DataCache snapshot, IReadOnlyList<Blockchain.ApplicationExecuted> applicationExecutedList);
    public delegate void CommittedHandler(NeoSystem system, Block block);

    /// <summary>
    /// Actor used to verify and relay <see cref="IInventory"/>.
    /// </summary>
    public sealed partial class Blockchain : UntypedActor
    {
        /// <summary>
        /// Sent by the <see cref="Blockchain"/> when a smart contract is executed.
        /// </summary>
        public partial class ApplicationExecuted { }

        /// <summary>
        /// Sent by the <see cref="Blockchain"/> when a <see cref="Network.P2P.Payloads.Block"/> is persisted.
        /// </summary>
        /// <param name="Block">The <see cref="Network.P2P.Payloads.Block"/> that is persisted.</param>
        public record PersistCompleted(Block Block);

        /// <summary>
        /// Sent to the <see cref="Blockchain"/> when importing blocks.
        /// </summary>
        /// <param name="Blocks">The blocks to be imported.</param>
        /// <param name="Verify">Indicates whether the blocks need to be verified when importing.</param>
        public record Import(IEnumerable<Block> Blocks, bool Verify = true);

        /// <summary>
        /// Sent by the <see cref="Blockchain"/> when the import is complete.
        /// </summary>
        public record ImportCompleted;

        /// <summary>
        /// Sent to the <see cref="Blockchain"/> when the consensus is filling the memory pool.
        /// </summary>
        /// <param name="Transactions">The transactions to be sent.</param>
        public record FillMemoryPool(IEnumerable<Transaction> Transactions);

        /// <summary>
        /// Sent by the <see cref="Blockchain"/> when the memory pool is filled.
        /// </summary>
        public record FillCompleted;

        /// <summary>
        /// Sent to the <see cref="Blockchain"/> when inventories need to be re-verified.
        /// </summary>
        /// <param name="Inventories">The inventories to be re-verified.</param>
        public record Reverify(IReadOnlyList<IInventory> Inventories);

        /// <summary>
        /// Sent by the <see cref="Blockchain"/> when an <see cref="IInventory"/> is relayed.
        /// </summary>
        /// <param name="Inventory">The <see cref="IInventory"/> that is relayed.</param>
        /// <param name="Result">The result.</param>
        public record RelayResult(IInventory Inventory, VerifyResult Result)
        {
            /// <summary>
            /// The sending node when a witness failure applies only to its copy of a block.
            /// </summary>
            public IActorRef? Source { get; init; }
        }

        internal record Initialize;
        private class UnverifiedBlocksList
        {
            public List<(Block Block, IActorRef? Source)> Blocks { get; } = [];
            public HashSet<IActorRef> Nodes { get; } = [];
        }

        public static event CommittingHandler? Committing;
        public static event CommittedHandler? Committed;

        private static readonly Script s_onPersistScript, s_postPersistScript;
        private const int MaxTxToReverifyPerIdle = 10;
        /// <summary>
        /// The maximum number of blocks, and the maximum total serialized size, kept in
        /// <see cref="_blockCacheUnverified"/>. The cache exists to speed up the sync of blocks that
        /// arrived before the headers they follow; keeping it bounded stops a peer from pinning an
        /// unbounded amount of memory with blocks that cannot be applied yet.
        /// </summary>
        private const int MaxUnverifiedBlockCount = InvPayload.MaxHashesCount;
        private const long MaxUnverifiedBlockCacheSize = 64L * 1024 * 1024;
        /// <summary>
        /// The number of copies kept for a block hash while the node waits for the block before it. The
        /// hash of a block leaves its witness out, so nodes can send the same block with different witnesses.
        /// </summary>
        private const int MaxParkedCopiesPerHash = 2;
        private readonly NeoSystem _system;
        private readonly Dictionary<UInt256, (Block Block, IActorRef? Source)> _blockCache = [];
        /// <summary>
        /// A second copy kept for a block hash whose cached copy is over the legacy script limits while this
        /// one is within them. Which copy the chain requires depends on HF_Iara at persist time, so the choice
        /// is made in the persist loop rather than by overwriting the cached copy on arrival.
        /// </summary>
        private readonly Dictionary<UInt256, (Block Block, IActorRef? Source)> _blockCacheFallback = [];
        private readonly Dictionary<uint, UnverifiedBlocksList> _blockCacheUnverified = [];
        private int _unverifiedBlockCount;
        private long _unverifiedBlockCacheSize;
        private ImmutableHashSet<UInt160>? _extensibleWitnessWhiteList;

        static Blockchain()
        {
            using (ScriptBuilder sb = new())
            {
                sb.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
                s_onPersistScript = sb.ToArray();
            }
            using (ScriptBuilder sb = new())
            {
                sb.EmitSysCall(ApplicationEngine.System_Contract_NativePostPersist);
                s_postPersistScript = sb.ToArray();
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="Blockchain"/> class.
        /// </summary>
        /// <param name="system">The <see cref="NeoSystem"/> object that contains the <see cref="Blockchain"/>.</param>
        public Blockchain(NeoSystem system)
        {
            _system = system;
        }

        private void OnImport(IEnumerable<Block> blocks, bool verify)
        {
            var currentHeight = NativeContract.Ledger.CurrentIndex(_system.StoreView);
            var iaraEnabled = false;
            foreach (var block in blocks)
            {
                if (block.Index <= currentHeight) continue;
                if (block.Index != currentHeight + 1)
                    throw new InvalidOperationException();
                if (verify)
                {
                    // Read for every block until the hardfork is active: until then its height can still be
                    // postponed by one of the imported blocks, from then on it is fixed.
                    if (!iaraEnabled)
                        iaraEnabled = PolicyContract.IsHardforkEnabled(_system.Settings, _system.StoreView, Hardfork.HF_Iara, block.Index);
                    if (iaraEnabled ? block.HasTransactionOverScriptLimits() : block.HasTransactionOverLegacyScriptLimits())
                        throw new InvalidOperationException();
                    if (!block.Verify(_system.Settings, _system.StoreView))
                        throw new InvalidOperationException();
                }
                Persist(block);
                ++currentHeight;
            }
            Sender.Tell(new ImportCompleted());
        }

        /// <summary>
        /// Determines whether the scripts and witnesses of a block, its header's included, are within the limits
        /// that apply to it: the legacy limits before <see cref="Hardfork.HF_Iara"/>, the wider script limits from it.
        /// </summary>
        private bool VerifyBlockScriptLimits(Block block, DataCache snapshot)
        {
            bool iaraEnabled = PolicyContract.IsHardforkEnabled(_system.Settings, snapshot, Hardfork.HF_Iara, block.Index);
            if (iaraEnabled ? block.Header.Witness.ExceedsScriptLimits() : block.Header.Witness.ExceedsLegacyScriptLimits())
                return false;
            return iaraEnabled ? !block.HasTransactionOverScriptLimits() : !block.HasTransactionOverLegacyScriptLimits();
        }

        private void AddUnverifiedBlockToCache(Block block, IActorRef? source)
        {
            // Check if any block proposal for height `block.Index` exists
            _blockCacheUnverified.TryGetValue(block.Index, out var list);
            var knownHash = false;
            if (list is not null)
            {
                // Check if any block with the hash being added already exists on possible candidates to be processed
                var copies = 0;
                for (var i = 0; i < list.Blocks.Count; i++)
                {
                    var unverifiedBlock = list.Blocks[i];
                    if (block.Hash != unverifiedBlock.Block.Hash) continue;
                    knownHash = true;
                    // The hash of a block leaves its witness out, so the nodes can send the same block with
                    // different witnesses: a copy of each witness is kept, up to a bound, so that the copy
                    // the chain requires is not dropped for the one that came first.
                    if (unverifiedBlock.Block.Witness.Equals(block.Witness))
                    {
                        // The transaction witnesses are left out of the hash as well. A copy within the legacy
                        // limits can be persisted before HF_Iara; one over them only from it. Which one the
                        // chain requires is not known until the block is taken for persisting, so when the
                        // cached copy is over the legacy limits and the new one is within them, the new copy
                        // is parked alongside it instead of overwriting it: overwriting would bypass the
                        // capacity check and could drop the copy a later hardfork state requires. Any other
                        // pairing adds no new persistable copy.
                        if (!unverifiedBlock.Block.HasTransactionOverLegacyScriptLimits() || block.HasTransactionOverLegacyScriptLimits())
                            return;
                        // Fall through to park the new copy as a second one, through the capacity check below.
                    }
                    if (++copies >= MaxParkedCopiesPerHash) return;
                }

                if (!knownHash && list.Nodes.Contains(Sender))
                {
                    // Same index with different hash
                    Sender.Tell(new Connection.Close { Abort = true });
                    return;
                }
            }

            if (!TryMakeRoomForUnverifiedBlock(block))
            {
                // The block was not cached. The task manager recorded it as received when it came in, so
                // tell it to forget that receipt; otherwise the height would be treated as received and
                // the block would never be requested again. The retry waits for the chain to advance,
                // so a full cache is not turned into a request loop.
                _system.TaskManager.Tell(new TaskManager.BlockNotCached(block.Hash, block.Index, source));
                return;
            }

            if (list is null)
            {
                // There are no blocks, a new UnverifiedBlocksList is created and, consequently, the current block is added to the list
                list = new UnverifiedBlocksList();
                _blockCacheUnverified.Add(block.Index, list);
            }
            else if (!knownHash)
            {
                // Register the sender only after the block is admitted, so a rejected proposal does not
                // leave the sender recorded for a block that was never cached.
                list.Nodes.Add(Sender);
            }

            list.Blocks.Add((block, source));
            _unverifiedBlockCount++;
            _unverifiedBlockCacheSize += block.Size;
        }

        /// <summary>
        /// Makes room for <paramref name="block"/> by evicting the farthest cached heights when the
        /// incoming block is closer, keeping the blocks that are more likely to be needed first.
        /// </summary>
        /// <remarks>
        /// The heights to evict are chosen before anything is removed. Evicting them one by one can
        /// free less than the incoming block needs, and the block would then be rejected after the
        /// cache was already cut down: a block that cannot be admitted must cost no cached block.
        /// </remarks>
        private bool TryMakeRoomForUnverifiedBlock(Block block)
        {
            long blockSize = block.Size;
            if (blockSize > MaxUnverifiedBlockCacheSize) return false;
            if (_unverifiedBlockCount < MaxUnverifiedBlockCount &&
                _unverifiedBlockCacheSize + blockSize <= MaxUnverifiedBlockCacheSize) return true;

            // Only the heights above the incoming one can be evicted, the farthest first. Accounting
            // is kept in sync with the cache, so the totals below never go below zero.
            List<uint> evictions = [];
            var remainingCount = _unverifiedBlockCount;
            long remainingSize = _unverifiedBlockCacheSize;
            foreach (var index in _blockCacheUnverified.Keys.Where(p => p > block.Index).OrderByDescending(p => p))
            {
                if (remainingCount < MaxUnverifiedBlockCount &&
                    remainingSize + blockSize <= MaxUnverifiedBlockCacheSize) break;
                var cached = _blockCacheUnverified[index];
                remainingCount -= cached.Blocks.Count;
                foreach (var (unverifiedBlock, _) in cached.Blocks) remainingSize -= unverifiedBlock.Size;
                evictions.Add(index);
            }

            // Even with every eligible height evicted there is no room: nothing is removed.
            if (remainingCount >= MaxUnverifiedBlockCount ||
                remainingSize + blockSize > MaxUnverifiedBlockCacheSize) return false;

            foreach (var index in evictions)
                RemoveUnverifiedBlocksFromCache(index, notifyTaskManager: true);
            return true;
        }

        private UnverifiedBlocksList? RemoveUnverifiedBlocksFromCache(uint index, bool notifyTaskManager)
        {
            if (!_blockCacheUnverified.Remove(index, out var list)) return null;
            _unverifiedBlockCount -= list.Blocks.Count;
            foreach (var (unverifiedBlock, source) in list.Blocks)
            {
                _unverifiedBlockCacheSize -= unverifiedBlock.Size;
                if (notifyTaskManager)
                    _system.TaskManager.Tell(new TaskManager.BlockNotCached(unverifiedBlock.Hash, index, source));
            }
            return list;
        }

        private void OnFillMemoryPool(IEnumerable<Transaction> transactions)
        {
            // Invalidate all the transactions in the memory pool, to avoid any failures when adding new transactions.
            _system.MemPool.InvalidateAllTransactions();

            var snapshot = _system.StoreView;
            var mtb = _system.GetMaxTraceableBlocks();

            // Add the transactions to the memory pool
            foreach (var tx in transactions)
            {
                if (NativeContract.Ledger.ContainsTransaction(snapshot, tx.Hash))
                    continue;
                if (NativeContract.Ledger.ContainsConflictHash(snapshot, tx.Hash, tx.Signers.Select(s => s.Account), mtb))
                    continue;
                // First remove the tx if it is unverified in the pool.
                _system.MemPool.TryRemoveUnVerified(tx.Hash, out _);
                // Add to the memory pool
                _system.MemPool.TryAdd(tx, snapshot);
            }
            // Transactions originally in the pool will automatically be reverified based on their priority.

            Sender.Tell(new FillCompleted());
        }

        private void OnInitialize()
        {
            if (!NativeContract.Ledger.Initialized(_system.StoreView))
                Persist(_system.GenesisBlock);
            Sender.Tell(new object());
        }

        private void OnInventory(IInventory inventory, bool relay = true)
        {
            var (result, witnessSource) = inventory switch
            {
                Block block => OnNewBlock(block),
                Transaction transaction => (OnNewTransaction(transaction), (IActorRef?)null),
                ExtensiblePayload payload => (OnNewExtensiblePayload(payload), (IActorRef?)null),
                _ => throw new NotSupportedException()
            };
            if (result == VerifyResult.Succeed && relay)
            {
                _system.LocalNode.Tell(new LocalNode.RelayDirectly(inventory));
            }
            SendRelayResult(inventory, result, witnessSource);
        }

        /// <returns>The result, and when the witness of the block is what makes it invalid, the node the block came from.</returns>
        private (VerifyResult Result, IActorRef? WitnessSource) OnNewBlock(Block block)
        {
            if (!block.TryGetHash(out var blockHash)) return (VerifyResult.Invalid, null);

            var snapshot = _system.StoreView;
            var currentHeight = NativeContract.Ledger.CurrentIndex(snapshot);
            var headerHeight = _system.HeaderCache.Last?.Index ?? currentHeight;
            IActorRef? source = Sender == ActorRefs.NoSender ? null : Sender;
            if (block.Index <= currentHeight)
                return (VerifyResult.AlreadyExists, null);
            // A transaction or header witness over the absolute ceilings is invalid in every hardfork state.
            // Reject it before it can take a cache slot away from an honest copy of the same hash.
            if (block.HasTransactionOverScriptLimits() || block.Header.Witness.ExceedsScriptLimits())
                return (VerifyResult.Invalid, source);
            // A script or witness, the header's included, may exceed the legacy limits only from HF_Iara. Because
            // an earlier unpersisted block can still schedule or reschedule HF_Iara earlier (ActivateHardfork), only
            // judge a block against the legacy limits when it is the next one to be persisted; cached successors are
            // checked in the persist loop. Once HF_Iara is active it cannot be postponed, so the check above
            // already covers every later block.
            if (block.Index == currentHeight + 1 && !VerifyBlockScriptLimits(block, snapshot))
                return (VerifyResult.Invalid, source);
            if (block.Index - 1 > headerHeight)
            {
                AddUnverifiedBlockToCache(block, source);
                return (VerifyResult.UnableToVerify, null);
            }
            if (block.Index == headerHeight + 1)
            {
                if (!block.Verify(_system.Settings, snapshot, _system.HeaderCache))
                    // The hash of a block leaves its witness out, so a failure of the witness is the one
                    // of this copy alone: it is reported against the node that sent it.
                    return (VerifyResult.Invalid, block.Header.IsWitnessInvalid(_system.Settings, snapshot, _system.HeaderCache) ? source : null);
            }
            else
            {
                var header = _system.HeaderCache[block.Index];
                if (header == null || !blockHash.Equals(header.Hash))
                    return (VerifyResult.Invalid, null);
                // The hash of a block leaves its witness out. The header was verified with the witness it
                // came with, so the block is taken as it is with that very witness; with another one, the
                // witness of the block is verified here, and a failure is the one of this copy alone.
                if (!header.Witness.Equals(block.Witness) && !block.Header.VerifyWitness(_system.Settings, snapshot, _system.HeaderCache))
                    return (VerifyResult.Invalid, source);
            }
            if (_blockCache.TryGetValue(blockHash, out var cachedBlock))
            {
                // The transaction witnesses are left out of the hash. A cached copy over the legacy limits can
                // only be persisted from HF_Iara; a copy within them can be persisted before it. Which one the
                // chain requires is not known until persist time, so the new copy is kept as a fallback rather
                // than overwriting the cached one: overwriting would let a copy with stripped transaction
                // witnesses replace a valid post-Iara block, and would erase the sender of the cached copy.
                if (cachedBlock.Block.HasTransactionOverLegacyScriptLimits() && !block.HasTransactionOverLegacyScriptLimits())
                    _blockCacheFallback[blockHash] = (block, source);
            }
            else
            {
                _blockCache.Add(blockHash, (block, source));
            }
            if (block.Index == currentHeight + 1)
            {
                var cachedPersist = (Block: block, Source: source);
                var blocksToPersistList = new List<(Block Block, IActorRef? Source)>();
                while (true)
                {
                    blocksToPersistList.Add(cachedPersist);
                    if (cachedPersist.Block.Index + 1 > headerHeight) break;
                    var header = _system.HeaderCache[cachedPersist.Block.Index + 1];
                    if (header == null) break;
                    if (!_blockCache.TryGetValue(header.Hash, out cachedPersist)) break;
                }

                var blocksPersisted = 0;
                var timePerBlock = _system.GetTimePerBlock();
                var extraRelayingBlocks = timePerBlock.TotalMilliseconds < ProtocolSettings.Default.MillisecondsPerBlock
                    ? (ProtocolSettings.Default.MillisecondsPerBlock - (uint)timePerBlock.TotalMilliseconds) / 1000
                    : 0;
                uint nextIndex = block.Index + 1;
                foreach (var (blockToPersist, blockSource) in blocksToPersistList)
                {
                    var persistBlock = blockToPersist;
                    // The first block was checked when it was received. The cached ones that follow it are checked
                    // here against the latest store state, now that preceding blocks have been persisted.
                    if (blockToPersist != block && !VerifyBlockScriptLimits(blockToPersist, _system.StoreView))
                    {
                        // The cached copy fails the applicable limits. A fallback copy within the legacy limits
                        // may have been kept for the same hash: it is the one the chain requires before HF_Iara.
                        if (_blockCacheFallback.TryGetValue(blockToPersist.Hash, out var fallback) && VerifyBlockScriptLimits(fallback.Block, _system.StoreView))
                        {
                            // The copy that failed is still reported against its own sender, as when there is
                            // no fallback: persisting the other copy does not make this one valid.
                            Context.System.EventStream.Publish(new RelayResult(blockToPersist, VerifyResult.Invalid) { Source = blockSource });
                            persistBlock = fallback.Block;
                            _blockCache[blockToPersist.Hash] = fallback;
                            _blockCacheFallback.Remove(blockToPersist.Hash);
                        }
                        else
                        {
                            // The copy kept for the hash is the one that failed: drop it and report its sender
                            // without blaming the valid block that triggered persistence.
                            _blockCache.Remove(blockToPersist.Hash);
                            _blockCacheFallback.Remove(blockToPersist.Hash);
                            Context.System.EventStream.Publish(new RelayResult(blockToPersist, VerifyResult.Invalid) { Source = blockSource });
                            break;
                        }
                    }
                    RemoveUnverifiedBlocksFromCache(persistBlock.Index, notifyTaskManager: false);
                    Persist(persistBlock);
                    _blockCacheFallback.Remove(persistBlock.Hash);
                    nextIndex = persistBlock.Index + 1;

                    if (blocksPersisted++ < blocksToPersistList.Count - (2 + extraRelayingBlocks)) continue;
                    // Empirically calibrated for relaying the most recent 2 blocks persisted with 15s network
                    // Increase in the rate of 1 block per second in configurations with faster blocks

                    if (persistBlock.Index + 99 >= headerHeight)
                        _system.LocalNode.Tell(new LocalNode.RelayDirectly(persistBlock));
                }
                if (RemoveUnverifiedBlocksFromCache(nextIndex, notifyTaskManager: false) is { } unverifiedBlocks)
                {
                    // The block is replayed as the node that sent it, so that a failure of its witness
                    // alone is still reported against it.
                    foreach (var (unverifiedBlock, blockSource) in unverifiedBlocks.Blocks)
                        Self.Tell(unverifiedBlock, blockSource ?? ActorRefs.NoSender);
                }
            }
            else
            {
                if (block.Index + 99 >= headerHeight)
                    _system.LocalNode.Tell(new LocalNode.RelayDirectly(block));
                if (block.Index == headerHeight + 1)
                    _system.HeaderCache.Add(block.Header);
            }
            return (VerifyResult.Succeed, null);
        }

        private void OnNewHeaders(Header[] headers)
        {
            if (!_system.HeaderCache.Full)
            {
                var snapshot = _system.StoreView;
                var headerHeight = _system.HeaderCache.Last?.Index ?? NativeContract.Ledger.CurrentIndex(snapshot);
                foreach (var header in headers)
                {
                    if (!header.TryGetHash(out _)) continue;
                    if (header.Index > headerHeight + 1) break;
                    if (header.Index < headerHeight + 1) continue;
                    if (!header.Verify(_system.Settings, snapshot, _system.HeaderCache)) break;
                    if (!_system.HeaderCache.Add(header)) break;
                    ++headerHeight;
                }
            }
            _system.TaskManager.Tell(headers, Sender);
        }

        private VerifyResult OnNewExtensiblePayload(ExtensiblePayload payload)
        {
            if (!payload.TryGetHash(out _)) return VerifyResult.Invalid;

            var snapshot = _system.StoreView;
            _extensibleWitnessWhiteList ??= UpdateExtensibleWitnessWhiteList(_system.Settings, snapshot);
            if (!payload.Verify(_system.Settings, snapshot, _extensibleWitnessWhiteList)) return VerifyResult.Invalid;
            _system.RelayCache.Add(payload);
            return VerifyResult.Succeed;
        }

        private VerifyResult OnNewTransaction(Transaction transaction)
        {
            if (!transaction.TryGetHash(out var hash)) return VerifyResult.Invalid;

            switch (_system.ContainsTransaction(hash))
            {
                case ContainsTransactionType.ExistsInPool: return VerifyResult.AlreadyInPool;
                case ContainsTransactionType.ExistsInLedger: return VerifyResult.AlreadyExists;
            }

            if (_system.ContainsConflictHash(hash, transaction.Signers.Select(s => s.Account))) return VerifyResult.HasConflicts;
            return _system.MemPool.TryAdd(transaction, _system.StoreView);
        }

        private void OnPreverifyCompleted(TransactionRouter.PreverifyCompleted task)
        {
            if (task.Result == VerifyResult.Succeed)
                OnInventory(task.Transaction, task.Relay);
            else
                SendRelayResult(task.Transaction, task.Result);
        }

        protected override void OnReceive(object message)
        {
            switch (message)
            {
                case Initialize:
                    OnInitialize();
                    break;
                case Import import:
                    OnImport(import.Blocks, import.Verify);
                    break;
                case FillMemoryPool fill:
                    OnFillMemoryPool(fill.Transactions);
                    break;
                case Header[] headers:
                    OnNewHeaders(headers);
                    break;
                case Block block:
                    OnInventory(block, false);
                    break;
                case Transaction tx:
                    OnTransaction(tx);
                    break;
                case IInventory inventory:
                    OnInventory(inventory);
                    break;
                case TransactionRouter.PreverifyCompleted task:
                    OnPreverifyCompleted(task);
                    break;
                case Reverify reverify:
                    foreach (var inventory in reverify.Inventories)
                        OnInventory(inventory, false);
                    break;
                case Idle _:
                    if (_system.MemPool.ReVerifyTopUnverifiedTransactionsIfNeeded(MaxTxToReverifyPerIdle, _system.StoreView))
                        Self.Tell(Idle.Instance, ActorRefs.NoSender);
                    break;
            }
        }

        private void OnTransaction(Transaction tx)
        {
            if (!tx.TryGetHash(out var hash))
            {
                SendRelayResult(tx, VerifyResult.Invalid);
                return;
            }

            switch (_system.ContainsTransaction(hash))
            {
                case ContainsTransactionType.ExistsInPool:
                    SendRelayResult(tx, VerifyResult.AlreadyInPool);
                    break;
                case ContainsTransactionType.ExistsInLedger:
                    SendRelayResult(tx, VerifyResult.AlreadyExists);
                    break;
                default:
                    {
                        if (_system.ContainsConflictHash(hash, tx.Signers.Select(s => s.Account)))
                            SendRelayResult(tx, VerifyResult.HasConflicts);
                        else _system.TxRouter.Forward(new TransactionRouter.Preverify(tx, true));
                        break;
                    }
            }
        }

        private void Persist(Block block)
        {
            using (var snapshot = _system.GetSnapshotCache())
            {
                var allApplicationExecuted = new List<ApplicationExecuted>();
                TransactionState[] transactionStates;
                using (var engine = ApplicationEngine.Create(TriggerType.OnPersist, null, snapshot, block, _system.Settings, 0))
                {
                    engine.LoadScript(s_onPersistScript);
                    if (engine.Execute() != VMState.HALT)
                    {
                        if (engine.FaultException != null)
                            throw engine.FaultException;
                        throw new InvalidOperationException();
                    }

                    var applicationExecuted = new ApplicationExecuted(engine);
                    Context.System.EventStream.Publish(applicationExecuted);

                    allApplicationExecuted.Add(applicationExecuted);
                    transactionStates = engine.GetState<TransactionState[]>()!;
                }

                var clonedSnapshot = snapshot.CloneCache();
                var persistTransactionVMState = _system.Settings.IsHardforkEnabled(Hardfork.HF_Huyao, block.Index);
                // Apply transaction execution changes through clonedSnapshot so they can be
                // discarded on FAULT. Persist the final VM state directly in snapshot.
                foreach (var transactionState in transactionStates)
                {
                    var tx = transactionState.Transaction!;
                    using var engine = ApplicationEngine.Create(TriggerType.Application, tx, clonedSnapshot, block, _system.Settings, tx.SystemFee);
                    engine.LoadScript(tx.Script);
                    transactionState.State = engine.Execute();
                    if (persistTransactionVMState)
                        NativeContract.Ledger.UpdateTransactionVMState(snapshot, tx.Hash, transactionState.State);
                    if (transactionState.State == VMState.HALT)
                    {
                        clonedSnapshot.Commit();
                    }
                    else
                    {
                        // A committee-signed unknown hardfork must halt the node, not just FAULT the tx.
                        if (UnknownHardforkException.IsInstance(engine.FaultException))
                            throw engine.FaultException!;
                        clonedSnapshot = snapshot.CloneCache();
                    }

                    var applicationExecuted = new ApplicationExecuted(engine);
                    Context.System.EventStream.Publish(applicationExecuted);
                    allApplicationExecuted.Add(applicationExecuted);
                }

                using (var engine = ApplicationEngine.Create(TriggerType.PostPersist, null, snapshot, block, _system.Settings, 0))
                {
                    engine.LoadScript(s_postPersistScript);
                    if (engine.Execute() != VMState.HALT)
                    {
                        if (engine.FaultException != null)
                            throw engine.FaultException;
                        throw new InvalidOperationException();
                    }

                    var applicationExecuted = new ApplicationExecuted(engine);
                    Context.System.EventStream.Publish(applicationExecuted);
                    allApplicationExecuted.Add(applicationExecuted);
                }

                InvokeCommitting(_system, block, snapshot, allApplicationExecuted);
                snapshot.Commit();
            }

            InvokeCommitted(_system, block);
            _system.MemPool.UpdatePoolForBlockPersisted(block, _system.StoreView);
            _extensibleWitnessWhiteList = null;
            _blockCache.Remove(block.PrevHash);
            _blockCacheFallback.Remove(block.PrevHash);
            Context.System.EventStream.Publish(new PersistCompleted(block));
            if (_system.HeaderCache.TryRemoveFirst(out var header))
                Debug.Assert(header.Index == block.Index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void InvokeCommitting(NeoSystem system, Block block, DataCache snapshot, IReadOnlyList<ApplicationExecuted> applicationExecutedList)
        {
            InvokeHandlers(Committing?.GetInvocationList(), h => ((CommittingHandler)h)(system, block, snapshot, applicationExecutedList));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void InvokeCommitted(NeoSystem system, Block block)
        {
            InvokeHandlers(Committed?.GetInvocationList(), h => ((CommittedHandler)h)(system, block));
        }

        private static void InvokeHandlers(Delegate[]? handlers, Action<Delegate> handlerAction)
        {
            if (handlers == null) return;

            foreach (var handler in handlers)
            {
                try
                {
                    // skip stopped plugin.
                    if (handler.Target is Plugin { IsStopped: true })
                    {
                        continue;
                    }

                    handlerAction(handler);
                }
                catch (Exception ex) when (handler.Target is Plugin plugin)
                {
                    var cause = ex.InnerException ?? ex;
                    Logs.RuntimeLogger.Error(cause, "{Plugin} exception: {Message}{StackTrace}", plugin.Name, cause.Message, cause.StackTrace);
                    switch (plugin.ExceptionPolicy)
                    {
                        case UnhandledExceptionPolicy.StopNode:
                            throw;
                        case UnhandledExceptionPolicy.StopPlugin:
                            //Stop plugin on exception
                            plugin.IsStopped = true;
                            break;
                        case UnhandledExceptionPolicy.Ignore:
                            // Log the exception and continue with the next handler
                            break;
                        default:
                            throw new InvalidCastException($"The exception policy {plugin.ExceptionPolicy} is not valid.");
                    }
                }
            }
        }

        /// <summary>
        /// Gets a <see cref="Akka.Actor.Props"/> object used for creating the <see cref="Blockchain"/> actor.
        /// </summary>
        /// <param name="system">The <see cref="NeoSystem"/> object that contains the <see cref="Blockchain"/>.</param>
        /// <returns>The <see cref="Akka.Actor.Props"/> object used for creating the <see cref="Blockchain"/> actor.</returns>
        public static Props Props(NeoSystem system)
        {
            return Akka.Actor.Props.Create(() => new Blockchain(system)).WithMailbox("blockchain-mailbox");
        }

        private void SendRelayResult(IInventory inventory, VerifyResult result, IActorRef? source = null)
        {
            RelayResult rr = new(inventory, result) { Source = source };
            Sender.Tell(rr);

            if (rr.Inventory is ExtensiblePayload && result != VerifyResult.Succeed)
            {
                // If the extensible payload is invalid, we don't want to publish it.
                return;
            }

            Context.System.EventStream.Publish(rr);
        }

        private static ImmutableHashSet<UInt160> UpdateExtensibleWitnessWhiteList(ProtocolSettings settings, DataCache snapshot)
        {
            var currentHeight = NativeContract.Ledger.CurrentIndex(snapshot);
            var builder = ImmutableHashSet.CreateBuilder<UInt160>();
            builder.Add(NativeContract.NEO.GetCommitteeAddress(snapshot));
            var validators = NativeContract.NEO.GetNextBlockValidators(snapshot, settings.ValidatorsCount);
            builder.Add(Contract.GetBFTAddress(validators));
            builder.UnionWith(validators.Select(u => Contract.CreateSignatureRedeemScript(u).ToScriptHash()));
            var stateValidators = NativeContract.RoleManagement.GetDesignatedByRole(snapshot, Role.StateValidator, currentHeight);
            if (stateValidators.Length > 0)
            {
                builder.Add(Contract.GetBFTAddress(stateValidators));
                builder.UnionWith(stateValidators.Select(u => Contract.CreateSignatureRedeemScript(u).ToScriptHash()));
            }
            return builder.ToImmutable();
        }
    }

    internal class BlockchainMailbox : PriorityMailbox
    {
        public BlockchainMailbox(Settings settings, Config config)
            : base(settings, config)
        {
        }

        internal protected override bool IsHighPriority(object message)
        {
            return message switch
            {
                Header[] or Block or ExtensiblePayload or Terminated => true,
                _ => false,
            };
        }
    }
}
