// Copyright (C) 2015-2026 The Neo Project.
//
// TaskManager.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Akka.Configuration;
using Neo.Extensions;
using Neo.IO.Actors;
using Neo.IO.Caching;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Neo.Network.P2P
{
    /// <summary>
    /// Actor used to manage the tasks of inventories.
    /// </summary>
    public class TaskManager : UntypedActor
    {
        internal record Register(VersionPayload Version);
        internal record Update(uint LastBlockIndex);
        internal record NewTasks(InvPayload Payload);

        /// <summary>
        /// Sent to <see cref="TaskManager"/> to restart tasks for inventories.
        /// </summary>
        /// <param name="Payload">The inventories that need to restart.</param>
        public record RestartTasks(InvPayload Payload);

        /// <summary>
        /// Sent when a block that was accepted as a task completion could not be kept, so the receipt
        /// must be forgotten and the block requested again once there is room for it.
        /// </summary>
        /// <param name="Hash">The hash of the block that was not kept.</param>
        /// <param name="Index">The height of the block that was not kept.</param>
        /// <param name="Source">The node that sent the block, when there is one.</param>
        /// <param name="CapacityRejected">The block was refused because the unverified-block cache had
        /// no room for it, as opposed to being evicted to make room for a closer block.</param>
        internal record BlockNotCached(UInt256 Hash, uint Index, IActorRef? Source, bool CapacityRejected = false);

        private record Timer;

        private sealed record WitnessInvalidBlock(UInt256 Hash, HashSet<IActorRef> Sources, HashSet<IActorRef> AwaitingRepeat);

        private sealed class WitnessInvalidCache(int maxCapacity) : FIFOCache<UInt256, WitnessInvalidBlock>(maxCapacity)
        {
            protected override UInt256 GetKeyForItem(WitnessInvalidBlock item) => item.Hash;
        }

        private static readonly TimeSpan TimerInterval = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan TaskTimeout = TimeSpan.FromMinutes(1);
        private static readonly UInt256 HeaderTaskHash = UInt256.Zero;

        private const int MaxConcurrentTasks = 3;
        // Retain at most one full inventory announcement beyond the active task budget per peer.
        private const int MaxDeferredTasks = InvPayload.MaxHashesCount;
        // The number of blocks whose retry can be deferred while the unverified-block cache is full.
        private const int MaxCapacityRejectedBlocks = InvPayload.MaxHashesCount;

        private readonly NeoSystem system;
        /// <summary>
        /// A set of known hashes, of inventories or payloads, already received.
        /// </summary>
        private readonly HashSetCache<UInt256> _knownHashes;
        private readonly Dictionary<UInt256, int> globalInvTasks = new();
        private readonly Dictionary<uint, int> globalIndexTasks = new();
        private readonly Dictionary<IActorRef, TaskSession> sessions = new();
        /// <summary>
        /// The blocks a copy of which failed by its witness alone, mapped to the nodes that supplied those
        /// copies. The hash of a block leaves its witness out, so a node whose receipt of the same block gets
        /// here after the verdict is asked for the block again, instead of having the height recorded as
        /// received. The receipts of the offending nodes must not consume this: they are being closed, and a
        /// healthy node's later receipt still has to trigger the repeat request. More than one copy of the
        /// same hash can fail, so every offending node is kept. Each healthy node can request its own repeat.
        /// </summary>
        private readonly WitnessInvalidCache _witnessInvalidBlocks = new(InvPayload.MaxHashesCount);
        /// <summary>
        /// The blocks Blockchain had no room for in its unverified-block cache, by hash and by the
        /// height they were for, and the heights that follow from them. Asking for such a block again
        /// while the cache is still full only makes a peer send a block that is rejected once more, so
        /// nothing is requested for these until the cache has room: an eviction, or a persisted block,
        /// releases them.
        /// </summary>
        private readonly Dictionary<UInt256, uint> _capacityRejectedBlocks = [];
        private readonly HashSet<uint> _capacityRejectedIndices = [];
        private readonly ICancelable timer = Context.System.Scheduler.ScheduleTellRepeatedlyCancelable(
            TimerInterval, TimerInterval, Context.Self, new Timer(), ActorRefs.NoSender);
        private uint lastSeenPersistedIndex = 0;

        private bool HasHeaderTask => globalInvTasks.ContainsKey(HeaderTaskHash);

        /// <summary>
        /// Initializes a new instance of the <see cref="TaskManager"/> class.
        /// </summary>
        /// <param name="system">The <see cref="NeoSystem"/> object that contains the <see cref="TaskManager"/>.</param>
        public TaskManager(NeoSystem system)
        {
            this.system = system;
            // Exactly the same as mempool
            _knownHashes = new HashSetCache<UInt256>(Math.Max(100, system.MemPool.Capacity));
            Context.System.EventStream.Subscribe(Self, typeof(Blockchain.PersistCompleted));
            Context.System.EventStream.Subscribe(Self, typeof(Blockchain.RelayResult));
        }

        private void OnHeaders(Header[] _)
        {
            if (!sessions.TryGetValue(Sender, out var session)) return;
            if (session.InvTasks.Remove(HeaderTaskHash))
                DecrementGlobalTask(HeaderTaskHash);
            RequestTasks(Sender, session);
        }

        /// <summary>
        /// Disconnects the nodes that sent an invalid block. The hash of a block leaves its witness out, so
        /// a block that is invalid by its witness only is told from the others with the same hash by the
        /// node that sent it: that node alone is disconnected then. The other nodes that sent a block with
        /// the same hash are not at fault, but the copy kept for the hash may be the one that failed, so
        /// they are asked for the block again.
        /// </summary>
        private void OnInvalidBlock(Block invalidBlock, IActorRef? source)
        {
            if (source is not null)
            {
                // A receipt of the same block from another node may get here after this verdict: it is
                // answered with a request for the block again, not with the height recorded as received.
                // Every offending node is kept, so that none of their own queued receipts can consume that
                // retry: another copy of the same hash can fail as well, by a node of its own.
                if (!_witnessInvalidBlocks.TryGet(invalidBlock.Hash, out var invalid))
                {
                    invalid = new WitnessInvalidBlock(invalidBlock.Hash, [], []);
                    _witnessInvalidBlocks.Add(invalid);
                }
                if (sessions.ContainsKey(source))
                    invalid.Sources.Add(source);
                foreach (var (actor, session) in sessions)
                {
                    if (actor.Equals(source))
                    {
                        // Disconnected whether the block is recorded for the session or not: the result of the
                        // verification can get here before the block itself does.
                        session.ReceivedBlockHashes.Remove(invalidBlock.Index);
                        actor.Tell(new Connection.Close { Abort = true });
                        continue;
                    }
                    if (session.ReceivedBlockHashes.TryGetValue(invalidBlock.Index, out var blockHash) && blockHash == invalidBlock.Hash)
                    {
                        session.ReceivedBlockHashes.Remove(invalidBlock.Index);
                        invalid.AwaitingRepeat.Add(actor);
                        // The copy kept for the hash is the one that failed, so this node is asked for
                        // the block again: it is told to accept one more copy of the same hash.
                        actor.Tell(new RemoteNode.ExpectRepeat(invalidBlock.Hash));
                        RequestTasks(actor, session);
                    }
                }
                return;
            }
            foreach (var (actor, session) in sessions)
            {
                if (session.ReceivedBlockHashes.TryGetValue(invalidBlock.Index, out var blockHash))
                {
                    if (blockHash == invalidBlock.Hash)
                        actor.Tell(new Connection.Close { Abort = true });
                }
            }
        }

        private void OnNewTasks(InvPayload payload)
        {
            if (!sessions.TryGetValue(Sender, out var session)) return;

            // Do not accept payload of type InventoryType.TX if not synced on HeaderHeight
            uint currentHeight = Math.Max(NativeContract.Ledger.CurrentIndex(system.StoreView), lastSeenPersistedIndex);
            uint headerHeight = system.HeaderCache.Last?.Index ?? currentHeight;
            if (currentHeight < headerHeight && (payload.Type == InventoryType.TX || (payload.Type == InventoryType.Block && currentHeight < session.LastBlockIndex - InvPayload.MaxHashesCount)))
            {
                RequestTasks(Sender, session);
                return;
            }

            foreach (UInt256 hash in payload.Hashes)
            {
                if (_knownHashes.Contains(hash) || _capacityRejectedBlocks.ContainsKey(hash) || session.InvTasks.ContainsKey(hash) || session.AvailableTasks.Contains(hash))
                    continue;
                if (session.DeferredTasks.Count < MaxDeferredTasks)
                    session.DeferredTasks.TryAdd(hash, payload.Type);
            }
            RequestTasks(Sender, session);
        }

        private void OnPersistCompleted(Block block)
        {
            lastSeenPersistedIndex = block.Index;
            // A copy of the hash is persisted: the receipts of it that follow are not asked for again.
            _witnessInvalidBlocks.Remove(block.Hash);
            // The chain advanced, which takes the persisted heights out of the unverified-block cache:
            // the blocks it had no room for can be requested again.
            ReleaseCapacityRejectedBlocks();

            foreach (var (actor, session) in sessions)
            {
                // Release persisted heights first so RequestTasks sees the freed capacity.
                // This is not a timeout, so BlockTaskTimeouts is intentionally untouched.
                session.IndexTasks.RemoveWhere(p => p.Key <= block.Index, p => DecrementGlobalTask(p.Key));

                if (session.ReceivedBlockHashes.Remove(block.Index, out var receivedBlockHash))
                {
                    if (block.Hash == receivedBlockHash)
                        RequestTasks(actor, session);
                    else
                        actor.Tell(new Connection.Close { Abort = true });
                }

                // Safety net: drop any remaining entries for heights at or below the one
                // just persisted, so they cannot linger until the peer disconnects.
                session.ReceivedBlockHashes.RemoveWhere(p => p.Key <= block.Index);
            }
        }

        protected override void OnReceive(object message)
        {
            switch (message)
            {
                case Register register:
                    OnRegister(register.Version);
                    break;
                case Update update:
                    OnUpdate(update);
                    break;
                case NewTasks tasks:
                    OnNewTasks(tasks.Payload);
                    break;
                case RestartTasks restart:
                    OnRestartTasks(restart.Payload);
                    break;
                case BlockNotCached notCached:
                    OnBlockNotCached(notCached.Hash, notCached.Index, notCached.Source, notCached.CapacityRejected);
                    break;
                case Header[] headers:
                    OnHeaders(headers);
                    break;
                case IInventory inventory:
                    OnTaskCompleted(inventory);
                    break;
                case Blockchain.PersistCompleted pc:
                    OnPersistCompleted(pc.Block);
                    break;
                case Blockchain.RelayResult rr:
                    if (rr.Inventory is Block invalidBlock && rr.Result == VerifyResult.Invalid)
                        OnInvalidBlock(invalidBlock, rr.Source);
                    break;
                case Timer _:
                    OnTimer();
                    break;
                case Terminated terminated:
                    OnTerminated(terminated.ActorRef);
                    break;
            }
        }

        private void OnRegister(VersionPayload version)
        {
            Context.Watch(Sender);
            TaskSession session = new(version);
            sessions.Add(Sender, session);
            RequestTasks(Sender, session);
        }

        private void OnUpdate(Update update)
        {
            if (!sessions.TryGetValue(Sender, out var session)) return;
            session.LastBlockIndex = update.LastBlockIndex;
        }

        private void OnRestartTasks(InvPayload payload)
        {
            _knownHashes.ExceptWith(payload.Hashes);
            foreach (var hash in payload.Hashes)
            {
                globalInvTasks.Remove(hash);
                foreach (var session in sessions.Values)
                {
                    session.AvailableTasks.Remove(hash);
                    session.InvTasks.Remove(hash);
                    session.DeferredTasks.Remove(hash);
                }
            }

            foreach (var group in InvPayload.CreateGroup(payload.Type, payload.Hashes))
            {
                system.LocalNode.Tell(Message.Create(MessageCommand.GetData, group));
            }
        }

        /// <summary>
        /// Forgets that a block was received when the blockchain could not keep it. The receipt is
        /// cleared so the height can be requested again, and the sender is allowed to send the same
        /// hash again (the block hash leaves the witness out, so a repeated copy is otherwise dropped
        /// as already known).
        /// </summary>
        /// <remarks>
        /// A block the cache had no room for is deferred: the task timer would otherwise ask for it on
        /// every tick, and the peer would keep sending a block that is rejected again. An evicted block
        /// means the cache made room for a closer one, so the deferred blocks are released.
        /// </remarks>
        private void OnBlockNotCached(UInt256 hash, uint index, IActorRef? source, bool capacityRejected)
        {
            _knownHashes.Remove(hash);
            if (capacityRejected)
                DeferCapacityRejectedBlock(hash, index);
            else
                ReleaseCapacityRejectedBlocks();

            var sourceNotified = false;
            foreach (var (actor, session) in sessions)
            {
                if (!session.ReceivedBlockHashes.TryGetValue(index, out var receivedHash) || receivedHash != hash)
                    continue;
                session.ReceivedBlockHashes.Remove(index);
                actor.Tell(new RemoteNode.ExpectRepeat(hash));
                if (actor.Equals(source)) sourceNotified = true;
            }
            if (!sourceNotified && source is not null && source != ActorRefs.NoSender)
                source.Tell(new RemoteNode.ExpectRepeat(hash));
        }

        /// <summary>
        /// Defers the retry of a block the unverified-block cache had no room for. Only the heights
        /// this actor tracks are deferred, and the number of deferred blocks is capped, so a peer
        /// cannot grow the set without bound by sending blocks at many heights.
        /// </summary>
        private void DeferCapacityRejectedBlock(UInt256 hash, uint index)
        {
            if (_capacityRejectedBlocks.ContainsKey(hash) || _capacityRejectedBlocks.Count >= MaxCapacityRejectedBlocks)
                return;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            if (index <= currentHeight || index - currentHeight > InvPayload.MaxHashesCount) return;
            _capacityRejectedBlocks.Add(hash, index);
            _capacityRejectedIndices.Add(index);
        }

        /// <summary>
        /// Releases the deferred blocks: the unverified-block cache has room for them again, so the
        /// regular task requests can ask for them once more.
        /// </summary>
        private void ReleaseCapacityRejectedBlocks()
        {
            _capacityRejectedBlocks.Clear();
            _capacityRejectedIndices.Clear();
        }

        /// <summary>
        /// Stops deferring a block that has been received again.
        /// </summary>
        private void ForgetCapacityRejectedBlock(UInt256 hash)
        {
            if (!_capacityRejectedBlocks.Remove(hash, out var index)) return;
            // Another hash deferred at the same height keeps that height deferred.
            if (!_capacityRejectedBlocks.ContainsValue(index)) _capacityRejectedIndices.Remove(index);
        }

        private void OnTaskCompleted(IInventory inventory)
        {
            _knownHashes.TryAdd(inventory.Hash);
            globalInvTasks.Remove(inventory.Hash);

            if (inventory is Block block)
            {
                globalIndexTasks.Remove(block.Index);
                // The block is here again, so its retry no longer waits for the cache to have room.
                ForgetCapacityRejectedBlock(block.Hash);
            }

            // Clear the entry from every session, not only the sender's: with
            // MaxConcurrentTasks allowing the same hash/index to be assigned to more
            // than one session, leaving it behind on the others would let a later
            // OnTimer/DecrementGlobalTask steal the slot from whichever session was
            // reassigned to it in the meantime.
            foreach (var ms in sessions.Values)
            {
                ms.AvailableTasks.Remove(inventory.Hash);
                ms.InvTasks.Remove(inventory.Hash);

                if (inventory is Block completedBlock)
                    ms.IndexTasks.Remove(completedBlock.Index);
            }

            if (!sessions.TryGetValue(Sender, out var session) || session is null)
                return;

            if (inventory is Block requestedBlock)
            {
                var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
                if (_witnessInvalidBlocks.TryGet(requestedBlock.Hash, out var invalid)
                    && requestedBlock.Index > currentHeight
                    && requestedBlock.Index - currentHeight <= InvPayload.MaxHashesCount)
                {
                    // The copy kept for the hash failed by its witness. Ignore receipts from offending nodes.
                    // Each healthy node's first late receipt triggers its own repeat request. Its next receipt
                    // completes that request; otherwise the same node could be asked for the block forever.
                    if (!invalid.Sources.Contains(Sender))
                    {
                        if (invalid.AwaitingRepeat.Remove(Sender))
                        {
                            TrackReceivedBlockHash(session, requestedBlock);
                        }
                        else
                        {
                            invalid.AwaitingRepeat.Add(Sender);
                            Sender.Tell(new RemoteNode.ExpectRepeat(requestedBlock.Hash));
                            RequestTasks(Sender, session);
                        }
                    }
                }
                else
                {
                    TrackReceivedBlockHash(session, requestedBlock);
                }
            }
            else
            {
                RequestTasks(Sender, session);
            }
        }

        /// <summary>
        /// Records index -> hash for a block received from the sending peer, as long as
        /// its height is within the window RequestTasks and OnPersistCompleted care about.
        /// </summary>
        private void TrackReceivedBlockHash(TaskSession session, Block block)
        {
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);

            if (block.Index <= currentHeight)
                return;

            // Overflow-safe: block.Index > currentHeight is already guaranteed above.
            if (block.Index - currentHeight > InvPayload.MaxHashesCount)
                return;

            if (session.ReceivedBlockHashes.TryGetValue(block.Index, out var previousHash))
            {
                if (block.Hash != previousHash)
                    Sender.Tell(new Connection.Close { Abort = true });
            }
            else
            {
                session.ReceivedBlockHashes.Add(block.Index, block.Hash);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void DecrementGlobalTask(UInt256 hash)
        {
            if (globalInvTasks.TryGetValue(hash, out var value))
            {
                if (value == 1)
                    globalInvTasks.Remove(hash);
                else
                    globalInvTasks[hash] = value - 1;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void DecrementGlobalTask(uint index)
        {
            if (globalIndexTasks.TryGetValue(index, out var value))
            {
                if (value == 1)
                    globalIndexTasks.Remove(index);
                else
                    globalIndexTasks[index] = value - 1;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IncrementGlobalTask(UInt256 hash)
        {
            if (!globalInvTasks.TryGetValue(hash, out var value))
            {
                globalInvTasks[hash] = 1;
                return true;
            }

            if (value >= MaxConcurrentTasks) return false;

            globalInvTasks[hash] = value + 1;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IncrementGlobalTask(uint index)
        {
            if (!globalIndexTasks.TryGetValue(index, out var value))
            {
                globalIndexTasks[index] = 1;
                return true;
            }

            if (value >= MaxConcurrentTasks) return false;

            globalIndexTasks[index] = value + 1;
            return true;
        }

        private void OnTerminated(IActorRef actor)
        {
            foreach (var invalid in _witnessInvalidBlocks)
            {
                invalid.Sources.Remove(actor);
                invalid.AwaitingRepeat.Remove(actor);
            }
            if (!sessions.TryGetValue(actor, out var session)) return;
            foreach (var hash in session.InvTasks.Keys)
            {
                DecrementGlobalTask(hash);
            }
            foreach (var index in session.IndexTasks.Keys)
            {
                DecrementGlobalTask(index);
            }
            sessions.Remove(actor);
        }

        private void OnTimer()
        {
            foreach (var session in sessions.Values)
            {
                var now = TimeProvider.Current.UtcNow;
                session.InvTasks.RemoveWhere(p => now - p.Value > TaskTimeout, p => DecrementGlobalTask(p.Key));
                session.IndexTasks.RemoveWhere(p => now - p.Value > TaskTimeout, p =>
                {
                    DecrementGlobalTask(p.Key);
                    if (session.BlockTaskTimeouts < uint.MaxValue)
                        session.BlockTaskTimeouts++;
                });
            }

            // Prefer peers with fewer timed-out block requests.
            foreach (var (actor, session) in sessions.OrderBy(p => p.Value.BlockTaskTimeouts))
            {
                RequestTasks(actor, session);
            }
        }

        protected override void PostStop()
        {
            timer.CancelIfNotNull();
            base.PostStop();
        }

        /// <summary>
        /// Gets a <see cref="Akka.Actor.Props"/> object used for creating the <see cref="TaskManager"/> actor.
        /// </summary>
        /// <param name="system">The <see cref="NeoSystem"/> object that contains the <see cref="TaskManager"/>.</param>
        /// <returns>The <see cref="Akka.Actor.Props"/> object used for creating the <see cref="TaskManager"/> actor.</returns>
        public static Props Props(NeoSystem system)
        {
            return Akka.Actor.Props.Create(() => new TaskManager(system)).WithMailbox("task-manager-mailbox");
        }

        private bool RequestDeferredTasks(IActorRef remoteNode, TaskSession session)
        {
            if (session.DeferredTasks.Count == 0) return false;

            Dictionary<InventoryType, List<UInt256>> requests = new();
            List<UInt256> processed = new();
            foreach (var (hash, type) in session.DeferredTasks)
            {
                if (session.HasTooManyTasks) break;
                processed.Add(hash);
                if (_knownHashes.Contains(hash) || _capacityRejectedBlocks.ContainsKey(hash) || session.InvTasks.ContainsKey(hash) || session.AvailableTasks.Contains(hash))
                    continue;
                if (globalInvTasks.ContainsKey(hash))
                {
                    if (type == InventoryType.Block)
                        session.AvailableTasks.Add(hash);
                    continue;
                }
                IncrementGlobalTask(hash);
                session.InvTasks[hash] = TimeProvider.Current.UtcNow;
                if (!requests.TryGetValue(type, out var hashes))
                    requests[type] = hashes = new();
                hashes.Add(hash);
            }
            foreach (UInt256 hash in processed)
                session.DeferredTasks.Remove(hash);
            foreach (var (type, hashes) in requests)
                foreach (InvPayload group in InvPayload.CreateGroup(type, hashes))
                    remoteNode.Tell(Message.Create(MessageCommand.GetData, group));
            return requests.Count > 0;
        }

        private void RequestTasks(IActorRef remoteNode, TaskSession session)
        {
            if (session.PendingTaskCount >= TaskSession.MaxTasks) return;
            if (RequestDeferredTasks(remoteNode, session)) return;

            var snapshot = system.StoreView;

            // If there are pending tasks of InventoryType.Block we should process them
            if (session.AvailableTasks.Count > 0)
            {
                session.AvailableTasks.Remove(_knownHashes);
                session.AvailableTasks.Remove(session.InvTasks);
                // A block whose retry is deferred until the unverified-block cache has room is not
                // asked for here either.
                session.AvailableTasks.RemoveWhere(p => _capacityRejectedBlocks.ContainsKey(p));
                // Search any similar hash that is on Singleton's knowledge, which means, on the way or already processed
                session.AvailableTasks.RemoveWhere(p => NativeContract.Ledger.ContainsBlock(snapshot, p));
                HashSet<UInt256> hashes = new();
                foreach (UInt256 hash in session.AvailableTasks)
                {
                    if (hashes.Count >= TaskSession.MaxTasks - session.PendingTaskCount)
                        break;
                    if (IncrementGlobalTask(hash))
                        hashes.Add(hash);
                }
                if (hashes.Count > 0)
                {
                    session.AvailableTasks.Remove(hashes);

                    foreach (UInt256 hash in hashes)
                        session.InvTasks[hash] = DateTime.UtcNow;

                    foreach (InvPayload group in InvPayload.CreateGroup(InventoryType.Block, hashes))
                        remoteNode.Tell(Message.Create(MessageCommand.GetData, group));
                    return;
                }
            }

            uint currentHeight = Math.Max(NativeContract.Ledger.CurrentIndex(snapshot), lastSeenPersistedIndex);
            uint headerHeight = system.HeaderCache.Last?.Index ?? currentHeight;
            // When the number of AvailableTasks is no more than 0,
            // no pending tasks of InventoryType.Block, it should process pending the tasks of headers
            // If not HeaderTask pending to be processed it should ask for more Blocks
            if (session.TaskCount < TaskSession.MaxTasks &&
                !session.InvTasks.ContainsKey(HeaderTaskHash) &&
                (!HasHeaderTask || globalInvTasks[HeaderTaskHash] < MaxConcurrentTasks) &&
                headerHeight < session.LastBlockIndex &&
                !system.HeaderCache.Full)
            {
                session.InvTasks[HeaderTaskHash] = DateTime.UtcNow;
                IncrementGlobalTask(HeaderTaskHash);
                remoteNode.Tell(Message.Create(MessageCommand.GetHeaders, GetBlockByIndexPayload.Create(headerHeight + 1)));
            }
            else if (currentHeight < session.LastBlockIndex)
            {
                uint startHeight = currentHeight + 1;
                // Bound the scan by uint.MaxValue so it cannot wrap to 0 if every height up to
                // uint.MaxValue is already tracked (mirrors the endHeight scan guard below).
                while (startHeight < uint.MaxValue && (globalIndexTasks.ContainsKey(startHeight) || session.ReceivedBlockHashes.ContainsKey(startHeight) || _capacityRejectedIndices.Contains(startHeight))) { startHeight++; }
                // Avoid uint overflow: compare via subtraction (startHeight >= currentHeight here) instead of currentHeight + MaxHashesCount
                // which can wrap when currentHeight is near uint.MaxValue.
                // The loop above may leave startHeight == uint.MaxValue still tracked (it stopped there instead of wrapping) so re-check it explicitly rather than assuming it is free.
                if (startHeight > session.LastBlockIndex ||
                    startHeight - currentHeight >= InvPayload.MaxHashesCount ||
                    globalIndexTasks.ContainsKey(startHeight) ||
                    session.ReceivedBlockHashes.ContainsKey(startHeight) ||
                    _capacityRejectedIndices.Contains(startHeight)) return;

                uint endHeight = startHeight;
                while (endHeight < uint.MaxValue)
                {
                    var next = endHeight + 1;
                    if (globalIndexTasks.ContainsKey(next) || session.ReceivedBlockHashes.ContainsKey(next) || _capacityRejectedIndices.Contains(next) || next > session.LastBlockIndex || next - currentHeight > InvPayload.MaxHashesCount)
                        break;
                    endHeight = next;
                }

                uint count = Math.Min(endHeight - startHeight + 1,
                    (uint)Math.Min(InvPayload.MaxHashesCount, TaskSession.MaxTasks - session.TaskCount));
                // A full session cannot track another index task. Count zero is invalid on the wire,
                // so wait for a task to complete or expire before requesting more blocks.
                if (count == 0) return;
                for (uint i = 0; i < count; i++)
                {
                    session.IndexTasks[startHeight + i] = TimeProvider.Current.UtcNow;
                    IncrementGlobalTask(startHeight + i);
                }
                remoteNode.Tell(Message.Create(MessageCommand.GetBlockByIndex, GetBlockByIndexPayload.Create(startHeight, (short)count)));
            }
            else if (!session.MempoolSent)
            {
                session.MempoolSent = true;
                remoteNode.Tell(Message.Create(MessageCommand.Mempool));
            }
        }
    }

    internal class TaskManagerMailbox : PriorityMailbox
    {
        public TaskManagerMailbox(Settings settings, Config config)
            : base(settings, config)
        {
        }

        internal protected override bool IsHighPriority(object message)
        {
            switch (message)
            {
                case TaskManager.Register _:
                case TaskManager.Update _:
                case TaskManager.RestartTasks _:
                    return true;
                case TaskManager.NewTasks tasks:
                    if (tasks.Payload.Type == InventoryType.Block || tasks.Payload.Type == InventoryType.Extensible)
                        return true;
                    return false;
                default:
                    return false;
            }
        }

        internal protected override bool ShallDrop(object message, IEnumerable queue)
        {
            if (message is not TaskManager.NewTasks tasks) return false;
            // Remove duplicate tasks
            return queue.OfType<TaskManager.NewTasks>()
                .Any(x => x.Payload.Type == tasks.Payload.Type && x.Payload.Hashes.SequenceEqual(tasks.Payload.Hashes));
        }
    }
}
