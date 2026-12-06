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
        /// Sent to <see cref="TaskManager"/> when <see cref="Ledger.Blockchain"/> could not verify the
        /// header at <see cref="Index"/> because its witness is checked against the state of its
        /// parent block, which is not persisted yet. Asking that session for headers again can not
        /// help before the block is persisted, so it is asked for blocks instead until then. The
        /// report is trusted only as far as that: a peer can send a header it made up, so it holds
        /// its own session back and nobody else.
        /// </summary>
        /// <param name="Index">The index of the header that has to wait for the state of its parent.</param>
        internal record HeaderStall(uint Index);

        /// <summary>
        /// Sent by <see cref="Ledger.Blockchain"/> when the blocks it kept for <see cref="Index"/> are
        /// all invalid now that the state of their parent is there, and that height is the one the
        /// chain needs next. Every session has it down as received, so it has to be forgotten before
        /// anybody is asked for it again; otherwise the node waits for a block that never comes. The
        /// connections have its hash down as known too, so they would drop the answer: each is told
        /// to take one copy of that block again.
        /// </summary>
        /// <param name="Index">The index of the block to ask for again.</param>
        internal record RetryHeight(uint Index);

        internal record Timer;

        private static readonly TimeSpan TimerInterval = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan TaskTimeout = TimeSpan.FromMinutes(1);
        private static readonly UInt256 HeaderTaskHash = UInt256.Zero;

        private const int MaxConcurrentTasks = 3;
        // Retain at most one full inventory announcement beyond the active task budget per peer.
        private const int MaxDeferredTasks = InvPayload.MaxHashesCount;

        private readonly NeoSystem system;
        /// <summary>
        /// A set of known hashes, of inventories or payloads, already received.
        /// </summary>
        private readonly HashSetCache<UInt256> _knownHashes;
        private readonly Dictionary<UInt256, int> globalInvTasks = new();
        private readonly Dictionary<uint, int> globalIndexTasks = new();
        private readonly Dictionary<IActorRef, TaskSession> sessions = new();
        private readonly ICancelable timer = Context.System.Scheduler.ScheduleTellRepeatedlyCancelable(
            TimerInterval, TimerInterval, Context.Self, new Timer(), ActorRefs.NoSender);
        private uint lastSeenPersistedIndex = 0;
        /// <summary>
        /// The sessions that have reported a header waiting for the state of its parent, and the
        /// lowest such index each of them reported.
        /// </summary>
        private readonly Dictionary<IActorRef, uint> _headerStalls = new();

        private bool HasHeaderTask => globalInvTasks.ContainsKey(HeaderTaskHash);

        /// <summary>
        /// Whether header sync is on hold for the given session: it has reported a header waiting
        /// for the state of its parent, which its own answers can not get past. The hold is kept per
        /// session on purpose. A report can not be checked, a header that waits for a state that is
        /// missing being indistinguishable from one a peer made up, and holding every session back
        /// over the reports of a few would let a handful of connections switch header sync off for
        /// the node. The blocks are fetched by height all the same.
        /// </summary>
        private bool HeaderSyncStalledFor(IActorRef remoteNode) => _headerStalls.ContainsKey(remoteNode);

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
            // The verdicts of the ledger come from it directly: the ones on a block it kept for want of a
            // state are not broadcast, as they are about one copy and not about the peers that sent the same hash.
        }

        private void OnHeaderStall(HeaderStall stall)
        {
            if (!sessions.ContainsKey(Sender)) return;

            // A header whose parent is persisted can be verified right away: there is nothing to wait for.
            if (HeaderStallIsResolved(stall.Index, CurrentHeight())) return;

            // Keep the lowest index this session is waiting for: no header can be accepted before it.
            // One that is settled already, but only released on the next tick, gives way to it.
            if (_headerStalls.TryGetValue(Sender, out var existing) && !HeaderStallIsResolved(existing, CurrentHeight()))
                _headerStalls[Sender] = Math.Min(existing, stall.Index);
            else
                _headerStalls[Sender] = stall.Index;
        }

        private void OnHeaders(Header[] _)
        {
            if (!sessions.TryGetValue(Sender, out var session)) return;
            if (session.InvTasks.Remove(HeaderTaskHash))
                DecrementGlobalTask(HeaderTaskHash);
            RequestTasks(Sender, session);
        }

        private void OnInvalidBlock(Block invalidBlock)
        {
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
                if (_knownHashes.Contains(hash) || session.InvTasks.ContainsKey(hash) || session.AvailableTasks.Contains(hash))
                    continue;
                if (session.DeferredTasks.Count < MaxDeferredTasks)
                    session.DeferredTasks.TryAdd(hash, payload.Type);
            }
            RequestTasks(Sender, session);
        }

        private void OnPersistCompleted(Block block)
        {
            lastSeenPersistedIndex = block.Index;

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
                        OnInvalidBlock(invalidBlock);
                    break;
                case HeaderStall stall:
                    OnHeaderStall(stall);
                    break;
                case RetryHeight retry:
                    OnRetryHeight(retry);
                    break;
                case Timer _:
                    OnTimer();
                    break;
                case Terminated terminated:
                    OnTerminated(terminated.ActorRef);
                    break;
            }
        }

        /// <summary>
        /// Determines whether the block that a stalled header depends on is persisted: the header at
        /// <paramref name="stalled"/> can be verified once its parent, the block before it, is.
        /// </summary>
        /// <param name="stalled">The index of the stalled header.</param>
        /// <param name="persistedIndex">The index of the last persisted block.</param>
        /// <returns><see langword="true"/> if the parent of the stalled header is persisted; otherwise, <see langword="false"/>.</returns>
        private static bool HeaderStallIsResolved(uint stalled, uint persistedIndex) => persistedIndex + 1 >= stalled;

        /// <summary>
        /// Gets the index of the last persisted block, as far as this actor knows: the store can
        /// still lag a little behind the blocks it was told about.
        /// </summary>
        private uint CurrentHeight()
        {
            return Math.Max(NativeContract.Ledger.CurrentIndex(system.StoreView), lastSeenPersistedIndex);
        }

        /// <summary>
        /// Ends the stalls whose parent block is persisted. It is done here, on the periodic tick, and
        /// not on every persisted block: a peer can report a header that waits for the state of its
        /// parent right behind the block tip, again after each block. Headers asked for on every
        /// block would then be pulled over and over for nothing, while the blocks themselves do not
        /// need them. The hold itself costs header sync less than one interval, the usual limits on
        /// requests apart; the blocks are fetched by height all the same.
        /// </summary>
        private void ReleaseResolvedHeaderStalls()
        {
            if (_headerStalls.Count == 0) return;
            var persistedIndex = CurrentHeight();
            foreach (var actor in _headerStalls.Keys.ToArray())
            {
                if (_headerStalls.TryGetValue(actor, out var stalled) && HeaderStallIsResolved(stalled, persistedIndex))
                    _headerStalls.Remove(actor);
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

        private void OnTaskCompleted(IInventory inventory)
        {
            _knownHashes.TryAdd(inventory.Hash);
            globalInvTasks.Remove(inventory.Hash);

            if (inventory is Block block)
            {
                globalIndexTasks.Remove(block.Index);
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
                TrackReceivedBlockHash(session, requestedBlock);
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
            _headerStalls.Remove(actor);
        }

        private void OnRetryHeight(RetryHeight retry)
        {
            foreach (var session in sessions.Values)
            {
                session.IndexTasks.RemoveWhere(p => p.Key == retry.Index, p => DecrementGlobalTask(p.Key));
                session.ReceivedBlockHashes.Remove(retry.Index);
            }

            foreach (var (actor, session) in sessions)
            {
                // The connection has the hash of the block down as known and would drop the answer: it is
                // told to take one copy again, before the request reaches it.
                actor.Tell(new RemoteNode.AllowRepeat(retry.Index));
                RequestTasks(actor, session);
            }
        }

        private void OnTimer()
        {
            ReleaseResolvedHeaderStalls();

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
                if (_knownHashes.Contains(hash) || session.InvTasks.ContainsKey(hash) || session.AvailableTasks.Contains(hash))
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
            // A header that waits for the state of its parent can not be verified yet, so the session
            // that reported it is not asked for headers and the blocks are fetched instead. They are
            // fetched in the ordinary window, past the waiting header too: they are kept until their
            // parent is persisted. Only that session is held back: the others keep being asked for
            // headers, since their answers may well get further.
            if (!HeaderSyncStalledFor(remoteNode) &&
                session.TaskCount < TaskSession.MaxTasks &&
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
                while (startHeight < uint.MaxValue && (globalIndexTasks.ContainsKey(startHeight) || session.ReceivedBlockHashes.ContainsKey(startHeight))) { startHeight++; }
                // Avoid uint overflow: compare via subtraction (startHeight >= currentHeight here) instead of currentHeight + MaxHashesCount
                // which can wrap when currentHeight is near uint.MaxValue.
                // The loop above may leave startHeight == uint.MaxValue still tracked (it stopped there instead of wrapping) so re-check it explicitly rather than assuming it is free.
                if (startHeight > session.LastBlockIndex ||
                    startHeight - currentHeight >= InvPayload.MaxHashesCount ||
                    globalIndexTasks.ContainsKey(startHeight) ||
                    session.ReceivedBlockHashes.ContainsKey(startHeight)) return;

                uint endHeight = startHeight;
                while (endHeight < uint.MaxValue)
                {
                    var next = endHeight + 1;
                    if (globalIndexTasks.ContainsKey(next) || session.ReceivedBlockHashes.ContainsKey(next) || next > session.LastBlockIndex || next - currentHeight > InvPayload.MaxHashesCount)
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
