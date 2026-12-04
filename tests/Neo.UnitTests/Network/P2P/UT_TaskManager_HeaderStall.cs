// Copyright (C) 2015-2026 The Neo Project.
//
// UT_TaskManager_HeaderStall.cs file belongs to the neo project and is free
// software distributed under the MIT license, see the
// accompanying LICENSE file in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistributions in source and binary forms with or without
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

        [TestMethod]
        public void HeaderStall_RequestsBlocksUpToTheStalledHeaderInsteadOfHeaders()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            // Without a stall a peer that far ahead is asked for headers.
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight).Command);

            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 3));

            // With a stall the blocks are fetched instead, up to and including the waiting header.
            Message request = RequestFromNewPeer(taskManager, currentHeight);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, request.Command);
            var payload = (GetBlockByIndexPayload)request.Payload!;
            Assert.AreEqual(currentHeight + 1, payload.IndexStart);
            Assert.AreEqual((short)3, payload.Count);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeaderStall_KeepsTheLowestIndex()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            // A later stall does not move the waiting point past an earlier one.
            var laterThenEarlier = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            laterThenEarlier.Receive(new TaskManager.HeaderStall(currentHeight + 5));
            laterThenEarlier.Receive(new TaskManager.HeaderStall(currentHeight + 3));
            Assert.AreEqual((short)3, ((GetBlockByIndexPayload)RequestFromNewPeer(laterThenEarlier, currentHeight).Payload!).Count);
            Sys.Stop(laterThenEarlier);

            // An earlier one does pull it back.
            var earlierThenLater = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            earlierThenLater.Receive(new TaskManager.HeaderStall(currentHeight + 4));
            earlierThenLater.Receive(new TaskManager.HeaderStall(currentHeight + 2));
            Assert.AreEqual((short)2, ((GetBlockByIndexPayload)RequestFromNewPeer(earlierThenLater, currentHeight).Payload!).Count);
            Sys.Stop(earlierThenLater);
        }

        [TestMethod]
        public void HeaderStall_EndsOnceTheParentBlockIsPersisted()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            uint currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            taskManager.Receive(new TaskManager.HeaderStall(currentHeight + 3));

            // The block right before the waiting header is not persisted yet.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 1)));
            Assert.AreEqual(MessageCommand.GetBlockByIndex, RequestFromNewPeer(taskManager, currentHeight + 1).Command);

            // It is now: headers are requested again, from after the persisted block.
            taskManager.Receive(new Blockchain.PersistCompleted(MakeBlock(currentHeight + 2)));
            Message resumed = RequestFromNewPeer(taskManager, currentHeight + 2);
            Assert.AreEqual(MessageCommand.GetHeaders, resumed.Command);
            Assert.AreEqual(currentHeight + 3, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);

            // The stall is spent: it does not come back on the next request.
            Assert.AreEqual(MessageCommand.GetHeaders, RequestFromNewPeer(taskManager, currentHeight + 2).Command);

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
