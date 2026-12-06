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
    /// Covers <see cref="TaskManager.HeaderStall"/>: header sync waits while a header can only be
    /// verified against the state of a parent block that is not persisted yet. The port of
    /// UT_TaskManager_HeaderStall of the reference implementation (neo-native-core).
    /// </summary>
    [TestClass]
    public class UT_TaskManager_HeaderStall : TestKit
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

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
        /// Registers a fresh peer that is ten blocks ahead and returns its first request.
        /// </summary>
        private Message RequestFromNewPeer(IActorRef taskManager, uint currentHeight)
        {
            var peer = CreateTestProbe();
            peer.Send(taskManager, new TaskManager.Register(MakeVersion(currentHeight + 10)));
            return peer.ExpectMsg<Message>(
                m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex,
                Timeout, cancellationToken: CancellationToken.None);
        }

        /// <summary>
        /// Registers a fresh peer that is ten blocks ahead and returns its first request, which has
        /// to be a block request.
        /// </summary>
        private Message RequestBlocksFromNewPeer(IActorRef taskManager, uint currentHeight)
        {
            Message request = RequestFromNewPeer(taskManager, currentHeight);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, request.Command);
            return request;
        }

        [TestMethod]
        public void HeaderStall_RequestsBlocksInsteadOfHeaders()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            // Without a stall a peer that far ahead is asked for headers.
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);

            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 3));

            // With a stall no headers are asked for: the waiting one can not be verified yet. The
            // blocks are asked for by height instead, in the ordinary window. The request is not cut
            // at the waiting header: the blocks beyond it are kept until their parent is persisted,
            // and they carry the headers that could not be taken now.
            var payload = (GetBlockByIndexPayload)RequestBlocksFromNewPeer(taskManager, currentHeight).Payload!;
            Assert.AreEqual(currentHeight + 1, payload.IndexStart);
            Assert.AreEqual((short)10, payload.Count);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_KeepsTheLowestIndex()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            // The lowest waiting header decides when headers are asked for again.
            var laterThenEarlier = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            laterThenEarlier.Receive(new TaskManager.HeaderStall(currentHeight + 5));
            laterThenEarlier.Receive(new TaskManager.HeaderStall(currentHeight + 3));
            laterThenEarlier.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            laterThenEarlier.Receive(new TaskManager.Timer());
            Message resumed = RequestFromNewPeer(laterThenEarlier, currentHeight + 2);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);
            Sys.Stop(laterThenEarlier);

            // The same the other way round: the earlier one is still the one that is waited for.
            var earlierThenLater = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            earlierThenLater.Receive(new TaskManager.HeaderStall(currentHeight + 4));
            earlierThenLater.Receive(new TaskManager.HeaderStall(currentHeight + 2));
            earlierThenLater.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            earlierThenLater.Receive(new TaskManager.Timer());
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(earlierThenLater, currentHeight + 1).Command);
            Sys.Stop(earlierThenLater);

            // A higher one reported afterwards does not move the waiting point up.
            var lowerThenHigher = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            lowerThenHigher.Receive(new TaskManager.HeaderStall(currentHeight + 3));
            lowerThenHigher.Receive(new TaskManager.HeaderStall(currentHeight + 5));
            lowerThenHigher.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            lowerThenHigher.Receive(new TaskManager.Timer());
            Message released = RequestFromNewPeer(lowerThenHigher, currentHeight + 2);
            Assert.AreEqual(MessageCommand.GetHeaders, released.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)released.Payload!).IndexStart);
            Sys.Stop(lowerThenHigher);
        }

        [TestMethod]
        public void HeaderStall_AHigherOneDoesNotShortenTheWait()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 5));
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 3));

            // The next block settles neither of them: still no headers.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            taskManager.Receive(new TaskManager.Timer());
            Assert.AreEqual(MessageCommand.GetBlockByIndex, RequestFromNewPeer(taskManager, currentHeight + 1).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_EndsOnTheNextTickOnceItsParentBlockIsPersisted()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 3));

            // The block right before the waiting header is not persisted yet: the tick changes nothing.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            taskManager.Receive(new TaskManager.Timer());
            Assert.AreEqual(MessageCommand.GetBlockByIndex, RequestFromNewPeer(taskManager, currentHeight + 1).Command);

            // It is persisted now. Headers are not asked for at once: that is left to the tick, so
            // that a stall reported again behind every block can not turn into a stream of requests.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            Assert.AreEqual(MessageCommand.GetBlockByIndex, RequestFromNewPeer(taskManager, currentHeight + 2).Command);

            taskManager.Receive(new TaskManager.Timer());
            Message resumed = RequestFromNewPeer(taskManager, currentHeight + 2);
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
            var peer = CreateTestProbe();
            peer.Send(taskManager, new TaskManager.Register(MakeVersion(currentHeight + 10)));
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            // A peer can report a waiting header right behind the block tip, and do so again after
            // every block. Its answer to the header request ends with that header, so the node asks
            // it for blocks instead.
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 2));
            peer.Send(taskManager, Array.Empty<Header>());
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);

            // Persisting a block sends nothing to the peer: no headers are asked for.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);

            // The tick releases it: the waiting header can be verified now.
            taskManager.Receive(new TaskManager.Timer());
            Message resumed = peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(currentHeight + 2, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);

            // The stall is spent: it does not come back.
            peer.Send(taskManager, Array.Empty<Header>());
            taskManager.Receive(new TaskManager.Timer());
            Assert.AreEqual(MessageCommand.GetHeaders,
                peer.ExpectMsg<Message>(m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_ASettledOneGivesWayToANewOne()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 2));

            // The first one is settled but not released yet when a higher one is reported: the higher
            // one is the one waited for now. Keeping the lower one would release the stall for a
            // header that still can not be verified.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 5));
            taskManager.Receive(new TaskManager.Timer());
            Assert.AreEqual(MessageCommand.GetBlockByIndex, RequestFromNewPeer(taskManager, currentHeight + 1).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_AtOrBelowTheBlockTip_IsIgnored()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            // A header whose parent is persisted can be verified right away, so a stall reported for
            // it carries no information and must not hold header sync back.
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 1));
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);

            // The same for one that lies even further behind.
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight));
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_NeverDisconnectsThePeerThatReportedIt()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = CreateTestProbe();

            peer.Send(taskManager, new TaskManager.Register(MakeVersion(currentHeight + 10)));
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            // A stall is a lack of information, not a fault of the peer: nothing is sent to it,
            // and in particular no disconnect.
            peer.Send(taskManager, new TaskManager.HeaderStall(currentHeight + 3));
            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);

            Assert.AreEqual(MessageCommand.GetBlockByIndex, RequestFromNewPeer(taskManager, currentHeight).Command);

            Sys.Stop(taskManager);
        }
    }
}
