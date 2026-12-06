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
using System.Threading;

namespace Neo.UnitTests.Network.P2P
{
    /// <summary>
    /// Covers <see cref="TaskManager.HeaderStall"/>: a header whose witness is only verified against
    /// the state of its parent block, which is not persisted yet, can not be taken. The session that
    /// reported it is asked for blocks instead, and once more than one session has reported one, so is
    /// every other session: a single peer can not hold the headers of every other peer back. Port of
    /// UT_TaskManager_HeaderStall of the reference implementation (neo-native-core), adapted to the
    /// per-session rule.
    /// </summary>
    [TestClass]
    public class UT_TaskManager_HeaderStall : TestKit
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan Silence = TimeSpan.FromMilliseconds(300);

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
        /// Registers a fresh peer whose last block index is ten blocks ahead of <paramref name="height"/>,
        /// as coming from the probe, so that its session is keyed by the probe.
        /// </summary>
        private TestProbe RegisterPeer(TestActorRef<TaskManager> taskManager, uint height)
        {
            var peer = CreateTestProbe();
            taskManager.Receive(new TaskManager.Register(MakeVersion(height + 10)), peer.Ref);
            return peer;
        }

        /// <summary>
        /// Takes the next request the task manager sends to the peer: for headers, or for blocks by height.
        /// </summary>
        private static Message ConsumeRequest(TestProbe peer)
        {
            return peer.ExpectMsg<Message>(
                m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex,
                Timeout, cancellationToken: CancellationToken.None);
        }

        /// <summary>
        /// Registers a fresh peer that is ten blocks ahead of <paramref name="height"/> and returns its
        /// first request.
        /// </summary>
        private Message RequestFromNewPeer(TestActorRef<TaskManager> taskManager, uint height)
        {
            TestProbe peer = RegisterPeer(taskManager, height);
            return ConsumeRequest(peer);
        }

        /// <summary>
        /// Registers a fresh peer that is ten blocks ahead of <paramref name="height"/>, takes its first
        /// request and leaves it connected.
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
        /// Registers a fresh peer that is ten blocks ahead of <paramref name="height"/> and has it report
        /// a waiting header, so that it is not asked for headers any more.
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
            Assert.AreEqual((short)10, payload.Count);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_SecondSessionPausesHeaderSyncForEveryPeer()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            // Two sessions report a waiting header. The answer of any peer to a request for headers would
            // be that same header from now on, so no headers are asked for any more.
            RegisterStalledPeer(taskManager, currentHeight, currentHeight + 3);
            var second = RegisterPeer(taskManager, currentHeight);
            Assert.AreEqual(MessageCommand.GetHeaders, ConsumeRequest(second).Command);
            ReportHeaderStall(taskManager, second, currentHeight + 3);

            // A peer that connects after that is asked for blocks right away, in the ordinary window.
            Message request = RequestFromNewPeer(taskManager, currentHeight);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, request.Command);
            var payload = (GetBlockByIndexPayload)request.Payload!;
            Assert.AreEqual(currentHeight + 1, payload.IndexStart);
            Assert.AreEqual((short)10, payload.Count);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_KeepsTheLowestIndexPerSession()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            // The lowest waiting header of a session decides when its stall ends, and with it the pause
            // that a second session keeps up only as long as both are waiting.
            var laterThenEarlier = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var p1 = RegisterQuietPeer(laterThenEarlier, currentHeight);
            ReportHeaderStall(laterThenEarlier, p1, currentHeight + 5);
            ReportHeaderStall(laterThenEarlier, p1, currentHeight + 3);
            var p2 = RegisterStalledPeer(laterThenEarlier, currentHeight, currentHeight + 4);
            laterThenEarlier.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            laterThenEarlier.Receive(new TaskManager.Timer());
            Message resumed = RequestFromNewPeer(laterThenEarlier, currentHeight + 2);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);
            Sys.Stop(laterThenEarlier);

            // The same the other way round: the earlier one is still the one that is waited for.
            var earlierThenLater = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var p3 = RegisterQuietPeer(earlierThenLater, currentHeight);
            ReportHeaderStall(earlierThenLater, p3, currentHeight + 4);
            ReportHeaderStall(earlierThenLater, p3, currentHeight + 2);
            var p4 = RegisterStalledPeer(earlierThenLater, currentHeight, currentHeight + 3);
            earlierThenLater.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            earlierThenLater.Receive(new TaskManager.Timer());
            Message released = RequestFromNewPeer(earlierThenLater, currentHeight + 1);
            Assert.AreEqual(MessageCommand.GetHeaders, released.Command);
            Assert.AreEqual(currentHeight + 2, ((GetBlockByIndexPayload)released.Payload!).IndexStart);
            Sys.Stop(earlierThenLater);

            // A higher one reported afterwards does not move the waiting point up.
            var lowerThenHigher = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var p5 = RegisterQuietPeer(lowerThenHigher, currentHeight);
            ReportHeaderStall(lowerThenHigher, p5, currentHeight + 3);
            ReportHeaderStall(lowerThenHigher, p5, currentHeight + 5);
            var p6 = RegisterStalledPeer(lowerThenHigher, currentHeight, currentHeight + 4);
            lowerThenHigher.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            lowerThenHigher.Receive(new TaskManager.Timer());
            Message settled = RequestFromNewPeer(lowerThenHigher, currentHeight + 2);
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
            var p1 = RegisterQuietPeer(taskManager, currentHeight);
            ReportHeaderStall(taskManager, p1, currentHeight + 5);
            ReportHeaderStall(taskManager, p1, currentHeight + 3);
            RegisterStalledPeer(taskManager, currentHeight, currentHeight + 4);

            // The next block settles neither of the two lowest ones: still no headers. A peer that
            // connects now is asked for blocks right away; one that is further ahead is used for it,
            // since the ordinary window is out to the first session already.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            taskManager.Receive(new TaskManager.Timer());
            var late = RegisterPeer(taskManager, currentHeight + 10);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(late).Command);

            // It takes the block right before the lower one, and the tick after it, to end the wait.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            taskManager.Receive(new TaskManager.Timer());
            Message resumed = ConsumeRequest(late);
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
            RegisterStalledPeer(taskManager, currentHeight, currentHeight + 3);
            var peer = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 3);

            // Stalled, the answer of the peer to its request for headers is followed by a request for blocks.
            AnswerHeaderRequest(taskManager, peer);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(peer).Command);

            // The block right before the waiting header is not persisted yet: the tick changes nothing.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            taskManager.Receive(new TaskManager.Timer());
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            // It is persisted now. Headers are not asked for at once: that is left to the tick, so
            // that a stall reported again behind every block can not turn into a stream of requests.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            // The tick releases the stall: the waiting header can be verified now.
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

            // A peer can report a waiting header right behind the block tip, and do so again after
            // every block. Its answer to the request for headers ends with that header, so the node asks
            // it for blocks instead.
            var peer = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 2);
            AnswerHeaderRequest(taskManager, peer);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(peer).Command);

            // Persisting a block sends nothing to the peer: no headers are asked for.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);

            // The tick releases the stall: the waiting header can be verified now.
            taskManager.Receive(new TaskManager.Timer());
            Message resumed = ConsumeRequest(peer);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 2, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);

            // The stall is spent: it does not come back.
            AnswerHeaderRequest(taskManager, peer);
            taskManager.Receive(new TaskManager.Timer());
            Assert.AreEqual(MessageCommand.GetHeaders, ConsumeRequest(peer).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_ASettledOneGivesWayToANewOne()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var p1 = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 2);
            RegisterStalledPeer(taskManager, currentHeight, currentHeight + 5);

            // The first one is settled, but not released until the next tick, when a higher one is
            // reported for the same session: the higher one is the one waited for now. Keeping the
            // lower one would release the session on the next tick, and with it header sync for every
            // peer, for a header that still can not be verified.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            ReportHeaderStall(taskManager, p1, currentHeight + 5);
            taskManager.Receive(new TaskManager.Timer());

            // Both sessions still wait: header sync is paused for everybody. The peer is one that is
            // further ahead, the ordinary window being out to the first session already.
            Assert.AreEqual(MessageCommand.GetBlockByIndex, RequestFromNewPeer(taskManager, currentHeight + 10).Command);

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
            // it carries no information: it holds back neither the session that reported it nor anybody else.
            ReportHeaderStall(taskManager, p1, currentHeight + 1);
            ReportHeaderStall(taskManager, p2, currentHeight + 1);
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);
            AnswerHeaderRequest(taskManager, p1);
            Assert.AreEqual(MessageCommand.GetHeaders, ConsumeRequest(p1).Command);

            // The same for one that lies even further behind.
            ReportHeaderStall(taskManager, p1, currentHeight);
            ReportHeaderStall(taskManager, p2, currentHeight);
            AnswerHeaderRequest(taskManager, p2);
            Assert.AreEqual(MessageCommand.GetHeaders, ConsumeRequest(p2).Command);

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
            // request for headers it is asked for blocks, as a session with a waiting header is, and for
            // nothing else.
            AnswerHeaderRequest(taskManager, peer);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, ConsumeRequest(peer).Command);

            // Nothing more is sent to it while its header waits, and it is asked for headers again once
            // the header can be verified.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            taskManager.Receive(new TaskManager.Timer());
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            peer.ExpectNoMsg(Silence, cancellationToken: CancellationToken.None);
            taskManager.Receive(new TaskManager.Timer());
            Message resumed = ConsumeRequest(peer);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_SinglePeerReportingADifferentHeaderEachTime_NeverStalls()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterQuietPeer(taskManager, currentHeight);

            // One peer reporting a stream of waiting headers, each for a different height, is still
            // only one session: nobody else is held back.
            for (uint i = 2; i <= 10; i++)
                ReportHeaderStall(taskManager, peer, currentHeight + i);

            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_FromAPeerWithoutASession_IsIgnored()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var stranger1 = CreateTestProbe();
            var stranger2 = CreateTestProbe();

            // A stall is keyed by the session that reported it. A report with no session behind it
            // belongs to nobody and is dropped, so that it holds no peer back.
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 3), stranger1.Ref);
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 3), stranger2.Ref);
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_ResumesWhenTheSecondSessionIsGone()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            RegisterStalledPeer(taskManager, currentHeight, currentHeight + 3);
            var second = RegisterStalledPeer(taskManager, currentHeight, currentHeight + 3);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, RequestFromNewPeer(taskManager, currentHeight).Command);

            // The second session goes away: only one session is left with a waiting header, so header
            // sync goes on for everybody else, without waiting for the tick. TaskManager watches its
            // sessions; this is the message it gets for the peer when it disconnects.
            taskManager.Receive(new Terminated(second.Ref, existenceConfirmed: true, addressTerminated: false));
            Message resumed = RequestFromNewPeer(taskManager, currentHeight);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);

            Sys.Stop(taskManager);
        }
    }
}
