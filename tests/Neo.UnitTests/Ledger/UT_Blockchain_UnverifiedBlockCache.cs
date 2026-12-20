// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Blockchain_UnverifiedBlockCache.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Akka.TestKit.MsTest;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.IO.Caching;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Capabilities;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Neo.UnitTests.Ledger
{
    [TestClass]
    public class UT_Blockchain_UnverifiedBlockCache : TestKit
    {
        private static readonly MethodInfo s_onNewBlock = typeof(Blockchain)
            .GetMethod("OnNewBlock", BindingFlags.Instance | BindingFlags.NonPublic)!;

        private static Block MakeBlock(uint index, uint nonce, int transactionCount = 0, byte[] invocationScript = null, int scriptLength = 65_535)
        {
            var transactions = new Transaction[transactionCount];
            for (uint i = 0; i < transactionCount; i++)
            {
                transactions[i] = new Transaction
                {
                    Version = 0,
                    Nonce = nonce + i,
                    SystemFee = 0,
                    NetworkFee = 0,
                    ValidUntilBlock = uint.MaxValue,
                    Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.Global }],
                    Attributes = [],
                    Script = new byte[scriptLength],
                    Witnesses = [Witness.Empty]
                };
            }

            return new Block
            {
                Header = new Header
                {
                    Version = 0,
                    Index = index,
                    Timestamp = 1,
                    Nonce = nonce,
                    PrevHash = UInt256.Zero,
                    MerkleRoot = MerkleTree.ComputeRoot([.. transactions.Select(p => p.Hash)]),
                    NextConsensus = UInt160.Zero,
                    Witness = invocationScript is null
                        ? Witness.Empty
                        : new Witness { InvocationScript = invocationScript, VerificationScript = ReadOnlyMemory<byte>.Empty }
                },
                Transactions = transactions
            };
        }

        private static VerifyResult OnNewBlock(Blockchain blockchain, Block block)
        {
            var result = s_onNewBlock.Invoke(blockchain, [block])!;
            return (VerifyResult)result.GetType().GetField("Item1")!.GetValue(result)!;
        }

        private static IDictionary GetCache(Blockchain blockchain)
        {
            return (IDictionary)GetField(blockchain, "_blockCacheUnverified")!;
        }

        private static object GetField(Blockchain blockchain, string name)
        {
            return typeof(Blockchain).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(blockchain)!;
        }

        private static T GetConstant<T>(string name)
        {
            return (T)typeof(Blockchain).GetField(name, BindingFlags.Static | BindingFlags.NonPublic)!
                .GetRawConstantValue()!;
        }

        private static IList GetBlocks(object list)
        {
            return (IList)list.GetType().GetProperty("Blocks")!.GetValue(list)!;
        }

        private static Block GetBlock(object entry)
        {
            return (Block)entry.GetType().GetField("Item1")!.GetValue(entry)!;
        }

        private static void AssertAccounting(Blockchain blockchain)
        {
            var expectedCount = 0;
            long expectedSize = 0;
            foreach (DictionaryEntry entry in GetCache(blockchain))
            {
                var blocks = GetBlocks(entry.Value!);
                foreach (var item in blocks)
                {
                    expectedCount++;
                    expectedSize += GetBlock(item).Size;
                }
            }

            Assert.AreEqual(expectedCount, (int)GetField(blockchain, "_unverifiedBlockCount"));
            Assert.AreEqual(expectedSize, (long)GetField(blockchain, "_unverifiedBlockCacheSize"));
            Assert.IsTrue(expectedCount <= GetConstant<int>("MaxUnverifiedBlockCount"));
            Assert.IsTrue(expectedSize <= GetConstant<long>("MaxUnverifiedBlockCacheSize"));
        }

        [TestMethod]
        public void CountLimitRejectsFartherBlocksAndEvictsFarthestForCloserBlocks()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var firstIndex = currentHeight + 3;
            var maxCount = GetConstant<int>("MaxUnverifiedBlockCount");
            var cache = GetCache(blockchain);

            for (var i = 0; i < maxCount; i++)
                Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, MakeBlock(firstIndex + (uint)i, (uint)i)));

            Assert.AreEqual(maxCount, cache.Count);
            Assert.AreEqual(maxCount, (int)GetField(blockchain, "_unverifiedBlockCount"));
            AssertAccounting(blockchain);

            // A further copy of a cached block is not kept and changes no accounting.
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, MakeBlock(firstIndex, 0)));
            Assert.AreEqual(maxCount, cache.Count);
            AssertAccounting(blockchain);

            // A block farther than every cached height is rejected once the cache is full.
            var farther = MakeBlock(firstIndex + (uint)maxCount, 10_000);
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, farther));
            Assert.IsFalse(cache.Contains(farther.Index));
            Assert.AreEqual(maxCount, cache.Count);
            AssertAccounting(blockchain);

            // A closer block evicts the farthest cached height instead.
            var farthestIndex = firstIndex + (uint)maxCount - 1;
            var closer = MakeBlock(currentHeight + 2, 20_000);
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, closer));
            Assert.IsTrue(cache.Contains(closer.Index));
            Assert.IsFalse(cache.Contains(farthestIndex));
            Assert.AreEqual(maxCount, cache.Count);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void ByteLimitRejectsFartherBlocksAndEvictsFarthestForCloserBlocks()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var firstIndex = currentHeight + 3;
            var cache = GetCache(blockchain);
            const int transactionsPerBlock = 64;
            var accepted = 0;

            while (true)
            {
                var candidate = MakeBlock(firstIndex + (uint)accepted,
                    (uint)(accepted * transactionsPerBlock), transactionsPerBlock);
                Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, candidate));
                AssertAccounting(blockchain);
                if (!cache.Contains(candidate.Index)) break;

                accepted++;
                Assert.IsLessThan(100, accepted, "the byte limit was not reached");
            }

            Assert.IsGreaterThan(0, accepted);
            Assert.IsTrue((long)GetField(blockchain, "_unverifiedBlockCacheSize") > 0);

            var farthestIndex = firstIndex + (uint)accepted - 1;
            var closer = MakeBlock(currentHeight + 2, 1_000_000, transactionsPerBlock);
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, closer));
            Assert.IsTrue(cache.Contains(closer.Index));
            Assert.IsFalse(cache.Contains(farthestIndex));
            Assert.AreEqual(accepted, cache.Count);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void CapacityRejectionDoesNotRecordTheSender()
        {
            var system = TestBlockchain.GetSystem();
            var blockchainActor = ActorOfAsTestActorRef(() => new Blockchain(system));
            var blockchain = blockchainActor.UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var firstIndex = currentHeight + 3;
            var maxCount = GetConstant<int>("MaxUnverifiedBlockCount");
            var cache = GetCache(blockchain);

            for (var i = 0; i < maxCount; i++)
                OnNewBlock(blockchain, MakeBlock(firstIndex + (uint)i, (uint)i));

            // A different hash at the farthest cached height is rejected: the cache is full and the
            // proposal is not closer than any cached height.
            var peer = CreateTestProbe();
            var rejectedIndex = firstIndex + (uint)maxCount - 1;
            var rejected = MakeBlock(rejectedIndex, 30_000);

            blockchainActor.Tell(rejected, peer.Ref);
            _ = AwaitRelayResult(peer);

            // The rejected proposal must not record the sender in the height's nodes, otherwise the
            // retry would be treated as a conflicting proposal and the peer disconnected.
            var list = cache[rejectedIndex]!;
            var nodes = (HashSet<IActorRef>)list.GetType().GetProperty("Nodes")!.GetValue(list)!;
            Assert.IsFalse(nodes.Contains(peer.Ref));

            blockchainActor.Tell(rejected, peer.Ref);
            _ = AwaitRelayResult(peer);
            Assert.AreEqual(maxCount, cache.Count);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void DifferentHashesAtSameHeightTrackEachSenderAndRejectConflicts()
        {
            var system = TestBlockchain.GetSystem();
            var blockchainActor = ActorOfAsTestActorRef(() => new Blockchain(system));
            var blockchain = blockchainActor.UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var index = currentHeight + 3;
            var cache = GetCache(blockchain);
            var firstPeer = CreateTestProbe();
            var secondPeer = CreateTestProbe();

            var first = MakeBlock(index, 100);
            var second = MakeBlock(index, 200);

            blockchainActor.Tell(first, firstPeer.Ref);
            _ = AwaitRelayResult(firstPeer);
            blockchainActor.Tell(second, secondPeer.Ref);
            _ = AwaitRelayResult(secondPeer);

            var list = cache[index]!;
            Assert.AreEqual(2, GetBlocks(list).Count);
            var nodes = (HashSet<IActorRef>)list.GetType().GetProperty("Nodes")!.GetValue(list)!;
            Assert.IsTrue(nodes.Contains(secondPeer.Ref));

            // A second distinct hash at the same height from a peer that already proposed a block is
            // a conflicting proposal and disconnects it.
            var conflicting = MakeBlock(index, 300);
            blockchainActor.Tell(conflicting, secondPeer.Ref);
            AwaitClose(secondPeer);
            Assert.AreEqual(2, GetBlocks(cache[index]!).Count);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void CloserBlockEvictsSeveralFarthestHeights()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var firstIndex = currentHeight + 3;
            var cache = GetCache(blockchain);
            const int transactionsPerBlock = 64;
            var accepted = FillCacheToTheByteLimit(blockchain, cache, firstIndex, transactionsPerBlock);

            var cached = new List<uint>();
            foreach (DictionaryEntry entry in cache) cached.Add((uint)entry.Key!);
            Assert.IsGreaterThan(1, cached.Count);

            // A closer block that needs more room than the farthest cached height alone can free.
            var closer = MakeBlock(currentHeight + 2, 5_000_000, 3 * transactionsPerBlock);
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, closer));
            Assert.IsTrue(cache.Contains(closer.Index));

            var evicted = cached.Where(index => !cache.Contains(index)).ToList();
            var retained = cached.Where(index => cache.Contains(index)).ToList();
            Assert.IsGreaterThan(1, evicted.Count, "one eviction is not enough for this block");
            Assert.IsGreaterThan(0, retained.Count);
            Assert.IsTrue(retained.Max() < evicted.Min(), "the farthest heights must be evicted first");
            AssertAccounting(blockchain);
            Assert.AreEqual(accepted - evicted.Count + 1, cache.Count);
        }

        [TestMethod]
        public void BlockThatCannotBeAdmittedEvictsNothing()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var firstIndex = currentHeight + 3;
            var cache = GetCache(blockchain);
            const int transactionsPerBlock = 64;
            // The heights are spread out, so a height between two cached ones is still free.
            const uint stride = 2;
            var accepted = 0;

            while (true)
            {
                var candidate = MakeBlock(firstIndex + (uint)accepted * stride,
                    (uint)(accepted * transactionsPerBlock), transactionsPerBlock);
                Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, candidate));
                AssertAccounting(blockchain);
                if (!cache.Contains(candidate.Index)) break;

                accepted++;
                Assert.IsLessThan(100, accepted, "the byte limit was not reached");
            }

            Assert.IsGreaterThan(1, accepted);
            var sizeBefore = (long)GetField(blockchain, "_unverifiedBlockCacheSize");
            var countBefore = (int)GetField(blockchain, "_unverifiedBlockCount");
            var cachedBefore = cache.Count;

            // Only the farthest cached height is above this one, and evicting it does not free enough
            // room for a block this large: the block is rejected and the cache must be left as it was.
            var index = firstIndex + (uint)(accepted - 1) * stride - 1;
            var tooBig = MakeBlock(index, 9_000_000, 12 * transactionsPerBlock);
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, tooBig));

            Assert.IsFalse(cache.Contains(tooBig.Index));
            Assert.AreEqual(cachedBefore, cache.Count);
            Assert.AreEqual(sizeBefore, (long)GetField(blockchain, "_unverifiedBlockCacheSize"));
            Assert.AreEqual(countBefore, (int)GetField(blockchain, "_unverifiedBlockCount"));
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void AbsoluteCeilingIsRejectedBeforeTheBlockIsCached()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var index = currentHeight + 3;

            // A witness over the absolute ceiling is invalid in every hardfork state, even for a block that
            // cannot be judged against the legacy limits yet.
            var overWitness = MakeBlock(index, 1, 1);
            overWitness.Transactions[0].Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxInvocationScript + 1] }];
            Assert.AreEqual(VerifyResult.Invalid, OnNewBlock(blockchain, overWitness));

            // A transaction over the total size limit is rejected the same way.
            var overSize = MakeBlock(index, 2, 1);
            overSize.Transactions[0].Script = new byte[Transaction.MaxTransactionSize];
            Assert.AreEqual(VerifyResult.Invalid, OnNewBlock(blockchain, overSize));

            Assert.AreEqual(0, GetCache(blockchain).Count);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void CleanCopyIsParkedAlongsideACachedCopyOverTheLegacyLimits()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var index = currentHeight + 3;

            // Before Iara a future block whose transaction witness exceeds the legacy limits can only be
            // persisted from Iara. The hash leaves the transaction witnesses out, so another copy of the same
            // block has the same hash and the same header witness. Which copy the chain requires is not known
            // until persist time, so both are kept instead of one overwriting the other.
            var bad = MakeBlock(index, 1, 1);
            bad.Transactions[0].Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }];
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, bad));
            var blocks = GetBlocks(GetCache(blockchain)[index]!);
            Assert.HasCount(1, blocks);
            Assert.AreSame(bad, GetBlock(blocks[0]!));

            var clean = MakeBlock(index, 1, 1);
            Assert.AreEqual(bad.Hash, clean.Hash);
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, clean));
            // The clean copy is parked as a second copy through the capacity check, not overwriting the first:
            // overwriting would bypass that check and could drop the copy a later hardfork state requires.
            Assert.HasCount(2, blocks);
            Assert.AreSame(bad, GetBlock(blocks[0]!));
            Assert.AreSame(clean, GetBlock(blocks[1]!));
            AssertAccounting(blockchain);

            // A later copy over the legacy limits adds no new persistable copy and is not kept.
            var badAgain = MakeBlock(index, 1, 1);
            badAgain.Transactions[0].Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }];
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, badAgain));
            Assert.HasCount(2, blocks);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void CleanCopyLargerThanTheCachedOverLimitCopyRespectsTheByteLimit()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var firstIndex = currentHeight + 3;
            var cache = GetCache(blockchain);
            const int transactionsPerBlock = 64;
            var accepted = FillCacheToTheByteLimit(blockchain, cache, firstIndex, transactionsPerBlock);

            // A cached copy over the legacy limits whose other transaction witnesses are empty, so a clean copy
            // of the same block with every witness filled within the legacy limits is larger than it. The two
            // share the hash and the header witness: the transaction witnesses are left out of both.
            var closeIndex = currentHeight + 2;
            var over = MakeBlock(closeIndex, 1, transactionsPerBlock);
            over.Transactions[0].Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }];
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, over));
            Assert.IsTrue(cache.Contains(closeIndex));

            // Top up the remaining room with blocks smaller than the size difference between the two copies,
            // so the free space cannot absorb that difference: replacing the cached copy in place would push
            // the cache over the byte limit, while parking through the capacity check evicts to stay within it.
            var topUp = 0;
            while (true)
            {
                var filler = MakeBlock(firstIndex + (uint)accepted + (uint)topUp, (uint)(1_000_000 + topUp), 1, scriptLength: 32_768);
                Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, filler));
                if (!cache.Contains(filler.Index)) break;
                topUp++;
                Assert.IsLessThan(500, topUp, "the byte limit was not reached");
            }

            var clean = MakeBlock(closeIndex, 1, transactionsPerBlock);
            foreach (var tx in clean.Transactions)
                tx.Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript] }];
            Assert.AreEqual(over.Hash, clean.Hash);
            Assert.IsGreaterThan(over.Size, clean.Size);

            // The clean copy is parked through the capacity check, not by adding its size difference in place:
            // even though it is larger than the copy it sits beside, the cache stays within the byte limit.
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, clean));
            Assert.HasCount(2, GetBlocks(cache[closeIndex]!));
            AssertAccounting(blockchain);
        }

        private static int FillCacheToTheByteLimit(Blockchain blockchain, IDictionary cache, uint firstIndex, int transactionsPerBlock)
        {
            var accepted = 0;
            while (true)
            {
                var candidate = MakeBlock(firstIndex + (uint)accepted,
                    (uint)(accepted * transactionsPerBlock), transactionsPerBlock);
                Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, candidate));
                AssertAccounting(blockchain);
                if (!cache.Contains(candidate.Index)) break;

                accepted++;
                Assert.IsLessThan(100, accepted, "the byte limit was not reached");
            }

            Assert.IsGreaterThan(0, accepted);
            Assert.IsTrue((long)GetField(blockchain, "_unverifiedBlockCacheSize") > 0);
            return accepted;
        }

        private static void SendTimer(Akka.TestKit.TestActorRef<TaskManager> taskManager)
        {
            var timerType = typeof(TaskManager).GetNestedType("Timer", BindingFlags.NonPublic)!;
            taskManager.Receive(Activator.CreateInstance(timerType, true)!, ActorRefs.NoSender);
        }

        private static GetBlockByIndexPayload ExpectBlockRequest(Akka.TestKit.TestProbe peer)
        {
            var message = peer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            return (GetBlockByIndexPayload)message.Payload!;
        }

        private static bool Covers(GetBlockByIndexPayload payload, uint index)
            => payload.IndexStart <= index && index < payload.IndexStart + (uint)payload.Count;

        private static void AssertNoRequestForHeight(Akka.TestKit.TestProbe peer, uint index)
        {
            while (peer.ReceiveOne(TimeSpan.FromMilliseconds(200), cancellationToken: CancellationToken.None) is { } message)
            {
                if (message is not Message request || request.Command != MessageCommand.GetBlockByIndex) continue;
                Assert.IsFalse(Covers((GetBlockByIndexPayload)request.Payload!, index),
                    "the deferred height must not be requested while the cache is full");
            }
        }

        [TestMethod]
        public void TaskManagerKeepsCapacityRejectedHeightsDeferredAfterEviction()
        {
            var system = TestBlockchain.GetSystem();
            var taskManager = ActorOfAsTestActorRef<TaskManager>(() => new TaskManager(system));
            var peer = CreateTestProbe();
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var actor = taskManager.UnderlyingActor;

            var version = new VersionPayload
            {
                UserAgent = "cache-test",
                Nonce = 3,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 1,
                Version = LocalNode.ProtocolVersion,
                Capabilities = [new FullNodeCapability(currentHeight + 2)]
            };
            taskManager.Receive(new TaskManager.Register(version), peer.Ref);
            // Registration requests headers from the peer; drain that message.
            _ = peer.ReceiveOne(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);

            var sessions = (Dictionary<IActorRef, TaskSession>)typeof(TaskManager)
                .GetField("sessions", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(actor)!;
            var knownHashes = (HashSetCache<UInt256>)typeof(TaskManager)
                .GetField("_knownHashes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(actor)!;
            var session = sessions[peer.Ref];

            var block = MakeBlock(currentHeight + 2, 70_000);
            session.ReceivedBlockHashes[block.Index] = block.Hash;
            knownHashes.TryAdd(block.Hash);

            taskManager.Receive(new TaskManager.BlockNotCached(block.Hash, block.Index, peer.Ref), ActorRefs.NoSender);
            var repeat = peer.ExpectMsg<RemoteNode.ExpectRepeat>(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);
            Assert.AreEqual(block.Hash, repeat.Hash);
            Assert.IsFalse(session.ReceivedBlockHashes.ContainsKey(block.Index));

            // An inventory announcement for the same hash must not request it either.
            taskManager.Receive(new TaskManager.NewTasks(InvPayload.Create(InventoryType.Block, [block.Hash])), peer.Ref);
            Assert.IsFalse(session.DeferredTasks.ContainsKey(block.Hash));
            Assert.IsFalse(session.AvailableTasks.Contains(block.Hash));
            AssertNoRequestForHeight(peer, block.Index);

            // The task timer must not ask for the height again while the cache is still full.
            for (var i = 0; i < 3; i++)
            {
                SendTimer(taskManager);
                AssertNoRequestForHeight(peer, block.Index);
            }

            // Evicting a farthest block to admit a closer one may leave the cache full.
            // The evicted height and the previously rejected height must both wait.
            var evicted = MakeBlock(currentHeight + 5, 80_000);
            taskManager.Receive(new TaskManager.BlockNotCached(evicted.Hash, evicted.Index, peer.Ref), ActorRefs.NoSender);
            _ = peer.ExpectMsg<RemoteNode.ExpectRepeat>(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);

            // Neither hash becomes requestable just because a closer block displaced another one.
            taskManager.Receive(new TaskManager.NewTasks(InvPayload.Create(InventoryType.Block, [block.Hash, evicted.Hash])), peer.Ref);
            Assert.IsFalse(session.DeferredTasks.ContainsKey(block.Hash));
            Assert.IsFalse(session.DeferredTasks.ContainsKey(evicted.Hash));
            Assert.IsFalse(session.AvailableTasks.Contains(block.Hash));
            Assert.IsFalse(session.AvailableTasks.Contains(evicted.Hash));
            SendTimer(taskManager);
            AssertNoRequestForHeight(peer, block.Index);
        }

        [TestMethod]
        public void TaskManagerBoundsDeferredHashesByHeight()
        {
            var system = TestBlockchain.GetSystem();
            var taskManager = ActorOfAsTestActorRef<TaskManager>(() => new TaskManager(system));
            var peer = CreateTestProbe();
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            RegisterPeer(taskManager, peer, currentHeight, 5);

            var actor = taskManager.UnderlyingActor;
            var deferred = (Dictionary<UInt256, uint>)typeof(TaskManager)
                .GetField("_deferredUnverifiedBlocks", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(actor)!;
            var indices = (HashSet<uint>)typeof(TaskManager)
                .GetField("_deferredUnverifiedIndices", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(actor)!;

            // Many different proposals at one rejected height must not consume the whole limit.
            var rejectedIndex = currentHeight + 3;
            for (uint i = 0; i < InvPayload.MaxHashesCount; i++)
            {
                var block = MakeBlock(rejectedIndex, 100_000 + i);
                taskManager.Receive(new TaskManager.BlockNotCached(block.Hash, block.Index, null), ActorRefs.NoSender);
            }
            Assert.AreEqual(1, deferred.Count);
            Assert.AreEqual(1, indices.Count);

            // Another rejected height must still be deferred and not requested by the timer.
            var next = MakeBlock(currentHeight + 2, 200_000);
            taskManager.Receive(new TaskManager.BlockNotCached(next.Hash, next.Index, peer.Ref), ActorRefs.NoSender);
            _ = peer.ExpectMsg<RemoteNode.ExpectRepeat>(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);
            Assert.AreEqual(2, deferred.Count);
            Assert.IsTrue(indices.Contains(next.Index));
            SendTimer(taskManager);
            AssertNoRequestForHeight(peer, next.Index);
        }

        [TestMethod]
        public void TaskManagerReleasesCapacityRejectedHeightWhenTheChainAdvances()
        {
            var system = TestBlockchain.GetSystem();
            var taskManager = ActorOfAsTestActorRef<TaskManager>(() => new TaskManager(system));
            var peer = CreateTestProbe();
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var actor = taskManager.UnderlyingActor;

            var version = new VersionPayload
            {
                UserAgent = "cache-test",
                Nonce = 4,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 1,
                Version = LocalNode.ProtocolVersion,
                Capabilities = [new FullNodeCapability(currentHeight + 2)]
            };
            taskManager.Receive(new TaskManager.Register(version), peer.Ref);
            _ = peer.ReceiveOne(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);

            var sessions = (Dictionary<IActorRef, TaskSession>)typeof(TaskManager)
                .GetField("sessions", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(actor)!;
            var session = sessions[peer.Ref];

            var block = MakeBlock(currentHeight + 2, 71_000);
            session.ReceivedBlockHashes[block.Index] = block.Hash;
            taskManager.Receive(new TaskManager.BlockNotCached(block.Hash, block.Index, peer.Ref), ActorRefs.NoSender);
            _ = peer.ExpectMsg<RemoteNode.ExpectRepeat>(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);
            SendTimer(taskManager);
            AssertNoRequestForHeight(peer, block.Index);

            // Persisting a block takes its height out of the unverified-block cache.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight, 72_000)), ActorRefs.NoSender);

            SendTimer(taskManager);
            Assert.IsTrue(Covers(ExpectBlockRequest(peer), block.Index),
                "the deferred height must be requested again once the chain advances");
        }

        private static void AwaitClose(Akka.TestKit.TestProbe peer)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                var message = peer.ReceiveOne(TimeSpan.FromMilliseconds(200), cancellationToken: CancellationToken.None);
                if (message is Connection.Close close)
                {
                    Assert.IsTrue(close.Abort);
                    return;
                }
            }
            Assert.Fail("the conflicting peer was not disconnected");
        }

        private static Blockchain.RelayResult AwaitRelayResult(Akka.TestKit.TestProbe peer)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                var message = peer.ReceiveOne(TimeSpan.FromMilliseconds(200), cancellationToken: CancellationToken.None);
                if (message is Connection.Close)
                    Assert.Fail("the peer was disconnected for a rejected proposal");
                if (message is Blockchain.RelayResult result)
                    return result;
            }
            Assert.Fail("no RelayResult was received");
            return null!;
        }

        [TestMethod]
        public void TaskManagerForgetsReceiptOfNotCachedBlock()
        {
            var system = TestBlockchain.GetSystem();
            var taskManager = ActorOfAsTestActorRef<TaskManager>(() => new TaskManager(system));
            var peer = CreateTestProbe();
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var version = new VersionPayload
            {
                UserAgent = "cache-test",
                Nonce = 1,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 1,
                Version = LocalNode.ProtocolVersion,
                Capabilities = [new FullNodeCapability(currentHeight + 100)]
            };

            taskManager.Receive(new TaskManager.Register(version), peer.Ref);
            // Registration requests headers from the peer; drain that message.
            _ = peer.ReceiveOne(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);

            var block = MakeBlock(currentHeight + 2, 50_000);
            var sessions = (Dictionary<IActorRef, TaskSession>)typeof(TaskManager)
                .GetField("sessions", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(taskManager.UnderlyingActor)!;
            var session = sessions[peer.Ref];
            session.ReceivedBlockHashes[block.Index] = block.Hash;
            var knownHashes = (HashSetCache<UInt256>)typeof(TaskManager)
                .GetField("_knownHashes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(taskManager.UnderlyingActor)!;
            knownHashes.TryAdd(block.Hash);

            taskManager.Receive(new TaskManager.BlockNotCached(block.Hash, block.Index, peer.Ref), ActorRefs.NoSender);

            Assert.IsFalse(session.ReceivedBlockHashes.ContainsKey(block.Index));
            Assert.IsFalse(knownHashes.Contains(block.Hash));
            var repeat = peer.ExpectMsg<RemoteNode.ExpectRepeat>(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);
            Assert.AreEqual(block.Hash, repeat.Hash);
            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(200), cancellationToken: CancellationToken.None);
        }

        private static void RegisterPeer(Akka.TestKit.TestActorRef<TaskManager> taskManager, Akka.TestKit.TestProbe peer, uint currentHeight, uint nonce)
        {
            var version = new VersionPayload
            {
                UserAgent = "cache-test",
                Nonce = nonce,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 1,
                Version = LocalNode.ProtocolVersion,
                Capabilities = [new FullNodeCapability(currentHeight + 100)]
            };

            taskManager.Receive(new TaskManager.Register(version), peer.Ref);
            // Registration requests headers from the peer; drain that message.
            _ = peer.ReceiveOne(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void TaskManagerNotifiesSourceAndSkipsUnrelatedSessions()
        {
            var system = TestBlockchain.GetSystem();
            var taskManager = ActorOfAsTestActorRef<TaskManager>(() => new TaskManager(system));
            var registered = CreateTestProbe();
            var unrelated = CreateTestProbe();
            var unregistered = CreateTestProbe();
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var actor = taskManager.UnderlyingActor;

            RegisterPeer(taskManager, registered, currentHeight, 1);
            RegisterPeer(taskManager, unrelated, currentHeight, 2);

            var block = MakeBlock(currentHeight + 2, 60_000);
            var sessions = (Dictionary<IActorRef, TaskSession>)typeof(TaskManager)
                .GetField("sessions", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(actor)!;
            var knownHashes = (HashSetCache<UInt256>)typeof(TaskManager)
                .GetField("_knownHashes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(actor)!;
            var session = sessions[registered.Ref];

            // Only one registered peer recorded this block; the other session is unrelated and the
            // source is a peer that is not registered at all.
            session.ReceivedBlockHashes[block.Index] = block.Hash;
            knownHashes.TryAdd(block.Hash);

            taskManager.Receive(new TaskManager.BlockNotCached(block.Hash, block.Index, unregistered.Ref), ActorRefs.NoSender);

            Assert.IsFalse(session.ReceivedBlockHashes.ContainsKey(block.Index));
            Assert.IsFalse(knownHashes.Contains(block.Hash));
            var registeredRepeat = registered.ExpectMsg<RemoteNode.ExpectRepeat>(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);
            Assert.AreEqual(block.Hash, registeredRepeat.Hash);
            var sourceRepeat = unregistered.ExpectMsg<RemoteNode.ExpectRepeat>(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);
            Assert.AreEqual(block.Hash, sourceRepeat.Hash);
            unrelated.ExpectNoMsg(TimeSpan.FromMilliseconds(200), cancellationToken: CancellationToken.None);

            // A missing source still clears the receipt and does not throw.
            session.ReceivedBlockHashes[block.Index] = block.Hash;
            taskManager.Receive(new TaskManager.BlockNotCached(block.Hash, block.Index, ActorRefs.NoSender), ActorRefs.NoSender);
            Assert.IsFalse(session.ReceivedBlockHashes.ContainsKey(block.Index));
            _ = registered.ExpectMsg<RemoteNode.ExpectRepeat>(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);
        }

        /// <summary>A block after the current one with a transaction witness over the legacy script limits.</summary>
        private static Block BlockWithTransactionWitnessOverTheLegacyLimits(uint index)
        {
            var block = MakeBlock(index, 1, transactionCount: 1);
            block.Transactions[0].Witnesses =
            [
                new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }
            ];
            return block;
        }

        /// <summary>Records the activation height of Iara in the state of the system, as its governance does.</summary>
        private static void ScheduleIara(TestBlockchain.TestNeoSystem system, uint height)
        {
            using var snapshot = system.GetSnapshotCache();
            snapshot.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(height));
            snapshot.Commit();
        }

        [TestMethod]
        public void TransactionWitnessOverTheLegacyLimitsIsRejectedBeforeIara()
        {
            var system = TestBlockchain.GetSystem();
            ScheduleIara(system, uint.MaxValue);
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var block = BlockWithTransactionWitnessOverTheLegacyLimits(currentHeight + 1);

            // When the block is the next one to be persisted, the state decides HF_Iara for it:
            // reject it before caching or verifying headers.
            Assert.AreEqual(VerifyResult.Invalid, OnNewBlock(blockchain, block));
            Assert.AreEqual(0, GetCache(blockchain).Count);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void TransactionWitnessOverTheLegacyLimitsIsAcceptedFromIara()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var block = BlockWithTransactionWitnessOverTheLegacyLimits(currentHeight + 3);
            ScheduleIara(system, block.Index);

            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, block));
            Assert.AreEqual(1, GetCache(blockchain).Count);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void TransactionWitnessOverTheLegacyLimitsIsNotJudgedWhileIaraIsNotScheduled()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var block = BlockWithTransactionWitnessOverTheLegacyLimits(currentHeight + 3);

            // The node has not persisted the block that schedules Iara yet, so it cannot know whether the
            // hardfork is active for a block this far ahead: the block waits, as any other does.
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, block));
            Assert.AreEqual(1, GetCache(blockchain).Count);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void TransactionWitnessOverTheLegacyLimitsIsNotJudgedWhileIaraCanBeRescheduledEarlier()
        {
            var system = TestBlockchain.GetSystem();
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system)).UnderlyingActor;
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var block = BlockWithTransactionWitnessOverTheLegacyLimits(currentHeight + 3);
            ScheduleIara(system, currentHeight + 10);

            // An earlier unpersisted block can reschedule Iara via ActivateHardfork to activate at or before
            // block.Index, so the block waits until it is taken for persisting.
            Assert.AreEqual(VerifyResult.UnableToVerify, OnNewBlock(blockchain, block));
            Assert.AreEqual(1, GetCache(blockchain).Count);
            AssertAccounting(blockchain);
        }

        [TestMethod]
        public void TransactionWitnessOverTheLegacyLimitsIsReportedAgainstTheNodeThatSentTheBlock()
        {
            var system = TestBlockchain.GetSystem();
            ScheduleIara(system, uint.MaxValue);
            var blockchain = ActorOfAsTestActorRef(() => new Blockchain(system));
            var node = CreateTestProbe();
            var currentHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);
            var block = BlockWithTransactionWitnessOverTheLegacyLimits(currentHeight + 1);

            // The hash of a block leaves the witnesses of its transactions out, so a copy with such a witness
            // can be made from an honest block. Only the node that sent this copy is at fault.
            blockchain.Tell(block, node.Ref);
            var result = node.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);
            Assert.AreEqual(VerifyResult.Invalid, result.Result);
            Assert.AreEqual(node.Ref, result.Source);
        }
    }
}
