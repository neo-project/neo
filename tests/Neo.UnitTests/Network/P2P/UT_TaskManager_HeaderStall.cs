// Copyright (C) 2015-2026 The Neo Project.
//
// UT_TaskManager_HeaderStall.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Akka.TestKit;
using Akka.TestKit.MsTest;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Capabilities;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;

namespace Neo.UnitTests.Network.P2P
{
    /// <summary>
    /// Covers <see cref="TaskManager.HeaderStall"/>: a header whose witness is only verified against
    /// the state of its parent block, which is not persisted yet, can not be taken. The session that
    /// reported it is asked for blocks instead until the state is persisted, and only that session: a
    /// report can not be checked, so it must never hold anybody else back. The file started as a port
    /// of UT_TaskManager_HeaderStall of the reference implementation (neo-native-core) and was
    /// extended since.
    /// </summary>
    /// <remarks>
    /// A peer is only used to observe what it is asked for while it holds no request of that kind.
    /// At most three sessions can have a request for headers out at once, and the heights asked for
    /// by height are not asked of a second session, so a peer that still holds one would be sent
    /// nothing either way. Every height a peer is asked for is asked for in one request, so once it
    /// has answered a request for headers there is nothing left to ask it for by height.
    /// </remarks>
    [TestClass]
    public class UT_TaskManager_HeaderStall : TestKit
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan Silence = TimeSpan.FromMilliseconds(300);

        /// <summary>
        /// How far ahead of the height it is registered for a peer says it is.
        /// </summary>
        private const uint Ahead = 10;

        public UT_TaskManager_HeaderStall()
            : base($"remote-node-mailbox {{ mailbox-type: \"{typeof(RemoteNodeMailbox).AssemblyQualifiedName}\" }}")
        {
        }

        private static VersionPayload MakeVersion(uint startHeight)
        {
            return new VersionPayload
            {
                UserAgent = "header-stall-test",
                Nonce = 0xBEEF,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 1,
                Version = 0,
                Capabilities = [new FullNodeCapability(startHeight)]
            };
        }

        private static Block MakeBlock(uint index)
        {
            return new Block
            {
                Header = new Header
                {
                    PrevHash = UInt256.Zero,
                    MerkleRoot = MerkleTree.ComputeRoot([]),
                    Timestamp = 1,
                    Index = index,
                    NextConsensus = UInt160.Zero,
                    Witness = Witness.Empty
                },
                Transactions = []
            };
        }

        /// <summary>
        /// Registers a fresh peer whose last block index is <see cref="Ahead"/> blocks ahead of
        /// <paramref name="height"/>, as coming from the probe, so that its session is keyed by the probe.
        /// </summary>
        private TestProbe RegisterPeer(TestActorRef<TaskManager> taskManager, uint height)
        {
            var peer = CreateTestProbe();
            taskManager.Receive(new TaskManager.Register(MakeVersion(height + Ahead)), peer.Ref);
            return peer;
        }

        /// <summary>
        /// Takes the next request the task manager sends to the peer: for headers, or for blocks by height.
        /// </summary>
        private static Message ConsumeRequest(TestProbe peer)
        {
            return peer.ExpectMsg<Message>(
                m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex,
                Timeout, "a request for headers, or for blocks by height", cancellationToken: CancellationToken.None);
        }

        /// <summary>
        /// Registers a fresh peer that is <see cref="Ahead"/> blocks ahead of <paramref name="height"/> and
        /// returns its first request.
        /// </summary>
        private Message RequestFromNewPeer(TestActorRef<TaskManager> taskManager, uint height)
        {
            TestProbe peer = RegisterPeer(taskManager, height);
            return ConsumeRequest(peer);
        }

        /// <summary>
        /// Registers a fresh peer that is <see cref="Ahead"/> blocks ahead of <paramref name="height"/>, takes
        /// its first request and leaves it connected.
        /// </summary>
        private TestProbe RegisterQuietPeer(TestActorRef<TaskManager> taskManager, uint height)
        {
            TestProbe peer = RegisterPeer(taskManager, height);
            ConsumeRequest(peer);
            return peer;
        }

        /// <summary>
        /// The peer reports that the header at <paramref name="index"/> has to wait for the state of its
        /// parent block.
        /// </summary>
        private static void ReportHeaderStall(TestActorRef<TaskManager> taskManager, TestProbe peer, uint index)
        {
            taskManager.Receive(new TaskManager.HeaderStall(index), peer.Ref);
        }

        /// <summary>
        /// Registers a fresh peer that is <see cref="Ahead"/> blocks ahead of <paramref name="height"/> and has
        /// it report a waiting header, so that it is not asked for headers any more.
        /// </summary>
        private TestProbe RegisterStalledPeer(TestActorRef<TaskManager> taskManager, uint height, uint index)
        {
            TestProbe peer = RegisterQuietPeer(taskManager, height);
            ReportHeaderStall(taskManager, peer, index);
            return peer;
        }

        /// <summary>
        /// The peer answers the request for headers, and the answer holds nothing that can be taken.
        /// </summary>
        private static void AnswerHeaderRequest(TestActorRef<TaskManager> taskManager, TestProbe peer)
        {
            taskManager.Receive(Array.Empty<Header>(), peer.Ref);
        }

        /// <summary>
        /// The peer delivers the block at <paramref name="index"/>, which is persisted right after. A
        /// session is taken up again on a block it delivered itself once that block is persisted, so
        /// this is the occasion on which a hold that ended too early would show.
        /// </summary>
        private static void DeliverAndPersist(TestActorRef<TaskManager> taskManager, TestProbe peer, uint index)
        {
            taskManager.Receive(MakeBlock(index), peer.Ref);
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(index)));
        }

        /// <summary>
        /// The stalls the task manager holds at the moment, by session.
        /// </summary>
        private static IDictionary<IActorRef, uint> GetHeaderStalls(TestActorRef<TaskManager> taskManager)
        {
            var field = typeof(TaskManager).GetField("_headerStalls", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "TaskManager._headerStalls is not there any more; these tests read it to tell a kept stall from a dropped one");
            return (IDictionary<IActorRef, uint>)field!.GetValue(taskManager.UnderlyingActor)!;
        }

        [TestMethod]
        public void HeaderStall_RequestsBlocksInsteadOfHeaders()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            // Without a stall a peer that far ahead is asked for headers.
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);

            // One session reporting a waiting header does not hold header sync back for anybody else:
            // another peer is still asked for headers.
            var peer = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 3);
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);

            // The session that reported it is asked for blocks instead: its own answer could not get
            // past the waiting header. They are asked for by height, in the ordinary window. The request
            // is not cut at the waiting header: the blocks beyond it are kept until their parent is
            // persisted, and they carry the headers that could not be taken now.
            AnswerHeaderRequest(taskManager, peer);
            Message request = ConsumeRequest(peer);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, request.Command);
            var payload = (GetBlockByIndexPayload)request.Payload!;
            Assert.AreEqual(currentHeight + 1, payload.IndexStart);
            Assert.AreEqual((short)Ahead, payload.Count);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_StalledSessions_HoldBackOnlyThemselves()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var honest = RegisterQuietPeer(taskManager, currentHeight);

            // A peer can report a waiting header for one it made up: while the state of the parent is
            // missing, that can not be told from an honest report. So a report is only ever held
            // against the session that made it, whatever it says and however many sessions report.
            var first = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 3);
            AnswerHeaderRequest(taskManager, first);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(first).Command);
            var second = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 7);
            AnswerHeaderRequest(taskManager, second);

            // Nobody else is held back. A peer that connects after both reports is asked for headers...
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);

            // ...and so is a session that was there all along, as soon as it answers its request.
            AnswerHeaderRequest(taskManager, honest);
            Assert.AreEqual(MessageCommand.GetHeaders, ConsumeRequest(honest).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_KeepsTheLowestIndexPerSession()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            // The lowest waiting header of a session decides when its hold ends, whichever was
            // reported first. A lower one reported afterwards is the one waited for...
            var higherThenLower = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var p1 = RegisterQuietPeer(higherThenLower, currentHeight);
            ReportHeaderStall(higherThenLower, p1, currentHeight + 5);
            ReportHeaderStall(higherThenLower, p1, currentHeight + 3);
            AnswerHeaderRequest(higherThenLower, p1);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(p1).Command);
            higherThenLower.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            higherThenLower.Receive(new TaskManager.Timer());
            Message resumed = ConsumeRequest(p1);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);
            Sys.Stop(higherThenLower);

            // ...and a higher one reported afterwards does not move the waiting point up.
            var lowerThenHigher = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var p2 = RegisterQuietPeer(lowerThenHigher, currentHeight);
            ReportHeaderStall(lowerThenHigher, p2, currentHeight + 3);
            ReportHeaderStall(lowerThenHigher, p2, currentHeight + 5);
            AnswerHeaderRequest(lowerThenHigher, p2);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(p2).Command);
            lowerThenHigher.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            lowerThenHigher.Receive(new TaskManager.Timer());
            Message settled = ConsumeRequest(p2);
            Assert.AreEqual(MessageCommand.GetHeaders, settled.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)settled.Payload!).IndexStart);
            Sys.Stop(lowerThenHigher);
        }

        [TestMethod]
        public void HeaderStall_AHigherOneDoesNotShortenTheWait()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterQuietPeer(taskManager, currentHeight);
            ReportHeaderStall(taskManager, peer, currentHeight + 5);
            ReportHeaderStall(taskManager, peer, currentHeight + 3);
            AnswerHeaderRequest(taskManager, peer);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(peer).Command);

            // The next block is not the one the lower header waits for: the tick leaves the hold in
            // place. Nothing is left to ask the peer for by height, so it is asked for nothing.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            taskManager.Receive(new TaskManager.Timer());
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            // It takes the block right before that header, and the tick after it, to end the hold:
            // the peer delivered that block and it is persisted, so its session is taken up again on
            // it, and not for headers.
            DeliverAndPersist(taskManager, peer, currentHeight + 2);
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            taskManager.Receive(new TaskManager.Timer());
            Message resumed = ConsumeRequest(peer);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_EndsOnTheNextTickOnceItsParentBlockIsPersisted()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 3);

            // Stalled, the answer of the peer to its request for headers is followed by one for blocks.
            AnswerHeaderRequest(taskManager, peer);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(peer).Command);

            // The block right before the waiting header is not persisted yet: the tick changes nothing.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            taskManager.Receive(new TaskManager.Timer());
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            // It is persisted now, and the peer delivered it, so the session is taken up again on
            // that block. Headers are not asked for at once: that is left to the tick, so that a
            // stall reported again behind every block can not turn into a stream of requests.
            DeliverAndPersist(taskManager, peer, currentHeight + 2);
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            // The tick ends the hold: the waiting header can be verified now.
            taskManager.Receive(new TaskManager.Timer());
            Message resumed = ConsumeRequest(peer);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_RightBehindTheTip_IsNotAskedOverOnEveryBlock()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            // A peer can report a waiting header right behind the block tip. Its answer to the
            // request for headers ends with that header, so the node asks it for blocks instead.
            var peer = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 2);
            AnswerHeaderRequest(taskManager, peer);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(peer).Command);

            // The blocks arrive one by one, each delivered by the peer, so its session is taken up
            // again on every one of them: once for the block that ends the wait, and once more right
            // behind the new tip. Neither gets it a request for headers. That is left to the tick, so
            // that a stall reported again behind every block can not turn into a request for headers
            // on every block.
            DeliverAndPersist(taskManager, peer, currentHeight + 1);
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);
            DeliverAndPersist(taskManager, peer, currentHeight + 2);
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            // The tick ends the hold: the waiting header can be verified now.
            taskManager.Receive(new TaskManager.Timer());
            Message resumed = ConsumeRequest(peer);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);

            // The peer is not held back any more: its answer is followed by the next request for
            // headers, as for any session that is behind, and not by one for blocks.
            AnswerHeaderRequest(taskManager, peer);
            Assert.AreEqual(MessageCommand.GetHeaders, ConsumeRequest(peer).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_ASettledOneGivesWayToANewOne()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 2);
            AnswerHeaderRequest(taskManager, peer);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(peer).Command);

            // The first one is settled, but not released until the next tick, when a higher one is
            // reported for the same session: the higher one is the one waited for now. Keeping the
            // lower one would end the hold on that tick, for a header that still can not be verified.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            ReportHeaderStall(taskManager, peer, currentHeight + 5);
            taskManager.Receive(new TaskManager.Timer());
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            // The hold ends with the block right before the higher one, not before.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 3)));
            taskManager.Receive(new TaskManager.Timer());
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 4)));
            taskManager.Receive(new TaskManager.Timer());
            Message resumed = ConsumeRequest(peer);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 5, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_AtOrBelowTheBlockTip_IsIgnored()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var p1 = RegisterQuietPeer(taskManager, currentHeight);
            var p2 = RegisterQuietPeer(taskManager, currentHeight);

            // A header whose parent is persisted can be verified right away, so a stall reported for
            // it carries no information: it does not hold back the session that reported it.
            ReportHeaderStall(taskManager, p1, currentHeight + 1);
            ReportHeaderStall(taskManager, p2, currentHeight + 1);
            AnswerHeaderRequest(taskManager, p1);
            Assert.AreEqual(MessageCommand.GetHeaders, ConsumeRequest(p1).Command);

            // The same for one that lies even further behind.
            ReportHeaderStall(taskManager, p1, currentHeight);
            ReportHeaderStall(taskManager, p2, currentHeight);
            AnswerHeaderRequest(taskManager, p2);
            Assert.AreEqual(MessageCommand.GetHeaders, ConsumeRequest(p2).Command);

            // The same by what the task manager has seen persisted, before the store catches up.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            ReportHeaderStall(taskManager, p1, currentHeight + 3);
            AnswerHeaderRequest(taskManager, p1);
            Assert.AreEqual(MessageCommand.GetHeaders, ConsumeRequest(p1).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_NeverDisconnectsThePeerThatReportedIt()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterQuietPeer(taskManager, currentHeight);

            // A stall is a lack of information, not a fault of the peer: nothing is sent to it, and in
            // particular no disconnect.
            ReportHeaderStall(taskManager, peer, currentHeight + 3);
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            // The report was taken all the same, and the peer stays an ordinary one: when it answers the
            // request for headers it is asked for blocks, as a session with a waiting header is.
            AnswerHeaderRequest(taskManager, peer);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(peer).Command);

            // Nothing more is sent to it while its header waits, not even when it delivers a block and
            // that block is persisted, and it is asked for headers again once the header can be verified.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            taskManager.Receive(new TaskManager.Timer());
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);
            DeliverAndPersist(taskManager, peer, currentHeight + 2);
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);
            taskManager.Receive(new TaskManager.Timer());
            Message resumed = ConsumeRequest(peer);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_IsKeptOnlyForConnectedSessions()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var stranger1 = CreateTestProbe();
            var stranger2 = CreateTestProbe();

            // A stall is kept against a session, and a session alone: a report with no session behind
            // it belongs to nobody and is not kept.
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 3), stranger1.Ref);
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 3), stranger2.Ref);
            Assert.AreEqual(0, GetHeaderStalls(taskManager).Count);

            // A session that reports one is held back for as long as it is connected: its stall is
            // dropped with it. TaskManager watches its sessions; this is the message it gets for the
            // peer when it disconnects.
            var peer = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 3);
            Assert.IsTrue(GetHeaderStalls(taskManager).ContainsKey(peer.Ref));
            taskManager.Receive(new Terminated(peer.Ref, existenceConfirmed: true, addressTerminated: false));
            Assert.AreEqual(0, GetHeaderStalls(taskManager).Count);

            Sys.Stop(taskManager);
        }
    }
}
