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
        public record RelayResult(IInventory Inventory, VerifyResult Result);

        internal record Initialize;
        /// <summary>
        /// A block that was parked for want of the state of its parent, taken up again.
        /// <paramref name="Source"/> is the peer that sent this copy, kept for the verdict on it.
        /// <paramref name="Last"/> tells that it is the last one of the list it was parked in.
        /// </summary>
        private record RejudgeParkedBlock(Block Block, IActorRef Source, bool Last);
        private class UnverifiedBlocksList
        {
            /// <summary>
            /// The blocks kept for the height, each with the peer that sent it. The hash of a block does not
            /// cover its witness, so copies of one block with different witnesses share a hash and are told
            /// apart only by who sent which.
            /// </summary>
            public List<(Block Block, IActorRef Source)> Blocks { get; } = [];
            /// <summary>
            /// The hash each peer has sent for this height. A peer that sends a second, different block
            /// for one height is not relaying a chain; a peer that sends the same block twice is.
            /// </summary>
            public Dictionary<IActorRef, UInt256> Nodes { get; } = [];
        }

        public static event CommittingHandler? Committing;
        public static event CommittedHandler? Committed;

        private static readonly Script s_onPersistScript, s_postPersistScript;
        private const int MaxTxToReverifyPerIdle = 10;
        // Distinct blocks at one height can not all be honest; only a few are kept while waiting for the
        // state that decides between them, so a peer can not pile up arbitrary many of them.
        private const int MaxBlocksAwaitingState = 4;
        private readonly NeoSystem _system;
        private readonly Dictionary<UInt256, Block> _blockCache = [];
        private readonly Dictionary<uint, UnverifiedBlocksList> _blockCacheUnverified = [];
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
            foreach (var block in blocks)
            {
                if (block.Index <= currentHeight) continue;
                if (block.Index != currentHeight + 1)
                    throw new InvalidOperationException();
                if (verify && !block.Verify(_system.Settings, _system.StoreView))
                    throw new InvalidOperationException();
                Persist(block);
                ++currentHeight;
            }
            Sender.Tell(new ImportCompleted());
        }

        /// <summary>
        /// Keeps <paramref name="block"/> for the height it claims while the state that decides between
        /// the blocks of that height is still missing, and cuts off a peer that has already sent
        /// another block for it. Distinct blocks at one height can not all be honest, and nothing says
        /// which one is right before the state of the parent is there, so a peer that sends two of them
        /// is not relaying a chain. What a peer sent is recorded whether its block is kept or not: only
        /// a few blocks are kept for a height, and running out of room for them is no licence to send more.
        /// </summary>
        /// <param name="block">The block to keep for the height it claims.</param>
        private void AddUnverifiedBlockToCache(Block block)
        {
            // Check if any block proposal for height `block.Index` exists
            if (!_blockCacheUnverified.TryGetValue(block.Index, out var list))
            {
                // There are no blocks, a new UnverifiedBlocksList is created and, consequently, the current block is added to the list
                list = new UnverifiedBlocksList();
                _blockCacheUnverified.Add(block.Index, list);
            }

            // Same index with different hash, from a peer that already sent one for this height. Sending
            // the same block again, or a copy of one that is kept, is not a second block for the height.
            if (list.Nodes.TryGetValue(Sender, out var sent) && sent != block.Hash)
            {
                Sender.Tell(new Connection.Close { Abort = true });
                return;
            }
            list.Nodes[Sender] = block.Hash;

            // Check if any block with the hash being added already exists on possible candidates to be processed
            foreach (var (kept, _) in list.Blocks)
            {
                if (block.Hash == kept.Hash)
                    return;
            }

            // Honest peers all relay the same block, so only a handful of copies is worth keeping.
            if (list.Blocks.Count < MaxBlocksAwaitingState) list.Blocks.Add((block, Sender));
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

        private void OnInventory(IInventory inventory, bool relay = true) => OnInventory(inventory, relay, false);

        /// <summary>
        /// Takes an inventory up. <paramref name="lastOfParked"/> tells that it is the last one of a list of
        /// blocks that were parked for want of the state of their parent, and <paramref name="source"/>
        /// is the connection that sent this copy, whether it was parked or taken up directly.
        /// </summary>
        private void OnInventory(IInventory inventory, bool relay, bool lastOfParked, IActorRef? source = null)
        {
            var result = inventory switch
            {
                Block block => OnNewBlock(block),
                Transaction transaction => OnNewTransaction(transaction),
                ExtensiblePayload payload => OnNewExtensiblePayload(payload),
                _ => throw new NotSupportedException()
            };
            if (result == VerifyResult.Succeed && relay)
            {
                _system.LocalNode.Tell(new LocalNode.RelayDirectly(inventory));
            }
            // The verdict on a block is about the copy this connection sent, not about the hash: the hash leaves
            // the witness out, so every honest peer sent the same one with a good witness. So it is not handed round
            // to the sessions, which would cut the honest ones off along with the peer that sent this copy; that one
            // is cut off here. It is published all the same. A block with no connection behind it (one the node was
            // handed locally) is still handed to the sessions, which know who relayed that hash.
            SendRelayResult(inventory, result, tellTaskManager: source is null);
            if (source is not null && result == VerifyResult.Invalid)
                source.Tell(new Connection.Close { Abort = true });

            // Every block kept for one height has been taken up again and none of them is good, and
            // that height is the one the chain needs next. The task manager has it down as received
            // from every session, so nobody would ever ask for it again and the node would wait for a
            // block that does not come: the height is asked for again. It is asked for after the
            // verdict on every copy, so that the peers that sent the bad ones are cut off first and
            // are not asked, and only with the last of them, so that a run of bad blocks costs one
            // round of requests and not one per block.
            if (lastOfParked && result == VerifyResult.Invalid && inventory is Block rejected
                && rejected.Index == NativeContract.Ledger.CurrentIndex(_system.StoreView) + 1)
            {
                _system.TaskManager.Tell(new TaskManager.RetryHeight(rejected.Index));
            }
        }

        private VerifyResult OnNewBlock(Block block)
        {
            if (!block.TryGetHash(out var blockHash)) return VerifyResult.Invalid;

            var snapshot = _system.StoreView;
            var currentHeight = NativeContract.Ledger.CurrentIndex(snapshot);
            var headerHeight = _system.HeaderCache.Last?.Index ?? currentHeight;
            if (block.Index <= currentHeight)
                return VerifyResult.AlreadyExists;
            if (block.Index - 1 > headerHeight)
            {
                // Only the heights the node is going to ask for are kept: it fetches blocks by height
                // in windows of InvPayload.MaxHashesCount, and a block that is further ahead than that
                // is not needed before the chain gets there. Dropping it keeps a peer from piling up
                // blocks for arbitrary heights while the headers are behind.
                if (block.Index - currentHeight > InvPayload.MaxHashesCount)
                    return VerifyResult.UnableToVerify;
                AddUnverifiedBlockToCache(block);
                return VerifyResult.UnableToVerify;
            }
            if (block.Index == headerHeight + 1)
            {
                // A block that breaks a rule which holds whatever the state of its parent is can never
                // become valid. Keeping it for want of a state that could not mend it would take one of
                // the few places kept for the height away from a block that can, and would put off the
                // verdict on the peer that sent it until the state of the parent catches up.
                var prevHeader = _system.HeaderCache.Last;
                if (prevHeader is not null && block.Header.IsInvalidRegardlessOfParentState(_system.Settings, prevHeader))
                    return VerifyResult.Invalid;

                if (!block.Verify(_system.Settings, snapshot, _system.HeaderCache))
                {
                    if (block.Header.RequiresParentState(snapshot) && block.Index - 1 > currentHeight)
                    {
                        // The header omits its verification script, so its witness is verified against the state of the
                        // parent block. The parent is only a cached header here, so that state is not available yet and
                        // this failure proves nothing. Keep the block and take it up again once the parent is persisted;
                        // reporting it as invalid would disconnect the honest peers that relayed it.
                        AddUnverifiedBlockToCache(block);
                        return VerifyResult.UnableToVerify;
                    }

                    // The verdict stands: the state of the parent is there, or the witness does not depend on it.
                    return VerifyResult.Invalid;
                }
            }
            else
            {
                var header = _system.HeaderCache[block.Index];
                if (header == null || !blockHash.Equals(header.Hash))
                    return VerifyResult.Invalid;
            }
            _blockCache.TryAdd(blockHash, block);
            if (block.Index == currentHeight + 1)
            {
                var blockPersist = block;
                var blocksToPersistList = new List<Block>();
                while (true)
                {
                    blocksToPersistList.Add(blockPersist);
                    if (blockPersist.Index + 1 > headerHeight) break;
                    var header = _system.HeaderCache[blockPersist.Index + 1];
                    if (header == null) break;
                    if (!_blockCache.TryGetValue(header.Hash, out blockPersist)) break;
                }

                var blocksPersisted = 0;
                var timePerBlock = _system.GetTimePerBlock();
                var extraRelayingBlocks = timePerBlock.TotalMilliseconds < ProtocolSettings.Default.MillisecondsPerBlock
                    ? (ProtocolSettings.Default.MillisecondsPerBlock - (uint)timePerBlock.TotalMilliseconds) / 1000
                    : 0;
                foreach (var blockToPersist in blocksToPersistList)
                {
                    _blockCacheUnverified.Remove(blockToPersist.Index);
                    Persist(blockToPersist);

                    if (blocksPersisted++ < blocksToPersistList.Count - (2 + extraRelayingBlocks)) continue;
                    // Empirically calibrated for relaying the most recent 2 blocks persisted with 15s network
                    // Increase in the rate of 1 block per second in configurations with faster blocks

                    if (blockToPersist.Index + 99 >= headerHeight)
                        _system.LocalNode.Tell(new LocalNode.RelayDirectly(blockToPersist));
                }
                var nextIndex = blocksToPersistList[^1].Index + 1;
                if (_blockCacheUnverified.Remove(nextIndex, out var unverifiedBlocks))
                {
                    for (int i = 0; i < unverifiedBlocks.Blocks.Count; i++)
                        Self.Tell(new RejudgeParkedBlock(unverifiedBlocks.Blocks[i].Block, unverifiedBlocks.Blocks[i].Source,
                            i == unverifiedBlocks.Blocks.Count - 1), ActorRefs.NoSender);
                }
            }
            else
            {
                if (block.Index + 99 >= headerHeight)
                    _system.LocalNode.Tell(new LocalNode.RelayDirectly(block));
                if (block.Index == headerHeight + 1)
                    _system.HeaderCache.Add(block.Header);
            }
            return VerifyResult.Succeed;
        }

        private void OnNewHeaders(Header[] headers)
        {
            if (!_system.HeaderCache.Full)
            {
                var snapshot = _system.StoreView;
                var currentHeight = NativeContract.Ledger.CurrentIndex(snapshot);
                var headerHeight = _system.HeaderCache.Last?.Index ?? currentHeight;
                foreach (var header in headers)
                {
                    if (!header.TryGetHash(out _)) continue;
                    if (header.Index > headerHeight + 1) break;
                    if (header.Index < headerHeight + 1) continue;

                    // A header that breaks a rule which holds whatever the state of its parent is can
                    // never become valid, so there is nothing to wait for: it is not reported as one
                    // that waits for a state. It would only hold the session that sent it back, for
                    // nothing, until the blocks catch up.
                    var prevHeader = _system.HeaderCache.Last;
                    if (prevHeader is not null && header.IsInvalidRegardlessOfParentState(_system.Settings, prevHeader))
                        break;

                    if (!header.Verify(_system.Settings, snapshot, _system.HeaderCache))
                    {
                        // The header omits its verification script and its parent is only a cached header, so the
                        // validator set it must be checked against is not in the state yet. This is a lack of
                        // information, not a verdict. The task manager is told which session sent it, and that
                        // session is asked for blocks instead until they catch up. Only that one: a header made
                        // up by a peer can not be told from an honest one as long as the state is missing.
                        if (header.RequiresParentState(snapshot) && header.Index - 1 > currentHeight)
                            _system.TaskManager.Tell(new TaskManager.HeaderStall(header.Index), Sender);
                        break;
                    }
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
                case RejudgeParkedBlock rejudge:
                    OnInventory(rejudge.Block, false, rejudge.Last, rejudge.Source);
                    break;
                case Block block:
                    // The connection that sent this block is carried through, so a witness that fails is held
                    // against it alone and not against every peer that sent the same hash with a good witness.
                    OnInventory(block, false, false, Sender.IsNobody() ? null : Sender);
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

        private void SendRelayResult(IInventory inventory, VerifyResult result, bool tellTaskManager = true)
        {
            RelayResult rr = new(inventory, result);
            Sender.Tell(rr);

            if (rr.Inventory is ExtensiblePayload && result != VerifyResult.Succeed)
            {
                // If the extensible payload is invalid, we don't want to publish it.
                return;
            }

            Context.System.EventStream.Publish(rr);
            // The task manager cuts off the sessions that sent a block this reports as invalid.
            if (tellTaskManager) _system.TaskManager.Tell(rr);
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
