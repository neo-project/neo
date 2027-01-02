// Copyright (C) 2015-2027 The Neo Project.
//
// UT_TaskManager.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Akka.IO;
using Akka.TestKit.MsTest;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.IO.Caching;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Capabilities;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;

namespace Neo.UnitTests.Network.P2P
{
    [TestClass]
    public class UT_TaskManager : TestKit
    {
        private static NeoSystem s_system;

        [ClassInitialize]
        public static void ClassSetup(TestContext _)
        {
            s_system = TestBlockchain.GetSystem();
        }

        private static VersionPayload MakeVersion(uint startHeight)
        {
            return new VersionPayload
            {
                UserAgent = "TaskManagerUT",
                Nonce = 0xBEEF,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 1,
                Version = LocalNode.ProtocolVersion,
                Capabilities = [new FullNodeCapability(startHeight)]
            };
        }

        // Keep wall-clock timers out of tests that inspect or seed actor state.
        public UT_TaskManager()
            : base($$"""
                remote-node-mailbox { mailbox-type: "{{typeof(RemoteNodeMailbox).AssemblyQualifiedName}}" }
                akka.scheduler.implementation = "Akka.TestKit.TestScheduler, Akka.TestKit"
                """)
        {
        }

        private static Block CreateBlock(uint index, ulong timestamp = 1)
        {
            return new Block
            {
                Header = new Header
                {
                    PrevHash = UInt256.Zero,
                    MerkleRoot = MerkleTree.ComputeRoot([]),
                    Timestamp = timestamp,
                    Index = index,
                    NextConsensus = UInt160.Zero,
                    Witness = new Witness()
                },
                Transactions = []
            };
        }

        private static Transaction CreateTransaction(uint nonce = 1)
        {
            return new Transaction
            {
                Nonce = nonce,
                ValidUntilBlock = uint.MaxValue,
                Signers =
                [
                    new Signer { Account = UInt160.Zero }
                ],
                Attributes = [],
                Script = new[] { (byte)OpCode.NOP },
                Witnesses =
                [
                    new Witness()
                ]
            };
        }

        private Akka.TestKit.TestProbe RegisterPeer(Akka.TestKit.TestActorRef<TaskManager> taskManager, uint startHeight)
        {
            var peer = CreateTestProbe();

            // Registration must finish before tests inspect the peer's session.
            taskManager.Receive(
                new TaskManager.Register(new VersionPayload
                {
                    UserAgent = "local-test",
                    Capabilities =
                    [
                        new FullNodeCapability(startHeight)
                    ]
                }), peer);

            return peer;
        }

        private static Dictionary<IActorRef, TaskSession> GetSessions(Akka.TestKit.TestActorRef<TaskManager> taskManager)
        {
            var sessionsField = typeof(TaskManager).GetField("sessions", BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Dictionary<IActorRef, TaskSession>)sessionsField.GetValue(taskManager.UnderlyingActor)!;
        }

        private static Dictionary<uint, int> GetGlobalIndexTasks(Akka.TestKit.TestActorRef<TaskManager> taskManager)
        {
            var field = typeof(TaskManager).GetField("globalIndexTasks", BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Dictionary<uint, int>)field.GetValue(taskManager.UnderlyingActor)!;
        }

        private static Dictionary<UInt256, int> GetGlobalInvTasks(Akka.TestKit.TestActorRef<TaskManager> taskManager)
        {
            var field = typeof(TaskManager).GetField("globalInvTasks", BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Dictionary<UInt256, int>)field.GetValue(taskManager.UnderlyingActor)!;
        }

        private static void AwaitMessageProcessing(Akka.TestKit.TestProbe peer, IActorRef actor)
        {
            // Keep TCP delivery through the mailbox; Identify follows the previous messages from this probe.
            peer.Send(actor, new Identify(nameof(AwaitMessageProcessing)));
            peer.ExpectMsg<ActorIdentity>(cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void UnsolicitedInWindowBlock_IsTrackedByHashOnly()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            var peer = RegisterPeer(taskManager, currentHeight);

            var block = CreateBlock(currentHeight + 1);
            var session = GetSessions(taskManager)[peer.Ref];

            // No InvTasks/IndexTasks entry is registered: the block is unsolicited.
            taskManager.Receive(block, peer);

            Assert.IsTrue(session.ReceivedBlockHashes.TryGetValue(block.Index, out var storedHash),
                "An unsolicited block within the synchronization window must still be tracked by hash.");
            Assert.AreEqual(block.Hash, storedHash);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void UnsolicitedFarFutureBlock_IsNotTrackedByTaskManager()
        {
            const int TransactionCount = 510;

            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            // Large but extremely compressible script
            var script = new byte[ushort.MaxValue];
            script[0] = (byte)OpCode.NOP;

            var transactions = Enumerable.Range(1, TransactionCount)
                .Select(nonce => new Transaction
                {
                    Nonce = (uint)nonce,
                    ValidUntilBlock = uint.MaxValue,
                    Signers =
                    [
                        new Signer { Account = UInt160.Zero }
                    ],
                    Attributes = [],
                    Script = script,
                    Witnesses =
                    [
                        new Witness()
                    ]
                })
                .ToArray();

            var block = new Block
            {
                Header = new Header
                {
                    PrevHash = UInt256.Zero,
                    MerkleRoot = MerkleTree.ComputeRoot([.. transactions.Select(tx => tx.Hash)]),
                    Timestamp = 1,

                    // Height far above the 500 block limit
                    Index = checked(currentHeight + InvPayload.MaxHashesCount + 10_000),

                    NextConsensus = UInt160.Zero,
                    Witness = new Witness()
                },
                Transactions = transactions
            };

            // Serialization and compression through the real P2P path
            var outbound = Message.Create(MessageCommand.Block, block);

            var frame = outbound.ToArray(enablecompression: true);

            Assert.IsTrue(outbound.IsCompressed, "The message should have been compressed.");

            Assert.IsLessThanOrEqualTo(Message.PayloadMaxSize, block.Size, "The block must be within the payload limit.");

            // Decompression and deserialization through the real P2P path
            var consumed = Message.TryDeserialize(ByteString.FromBytes(frame), out var inbound);

            Assert.AreEqual(frame.Length, consumed);

            var parsedBlock = (Block)inbound.Payload;

            Assert.IsLessThan(200_000, frame.Length, $"Unexpected network size: {frame.Length:N0}");

            Assert.IsGreaterThan(33_000_000, parsedBlock.Size, $"Unexpected decompressed size: {parsedBlock.Size:N0}");

            var amplification = (double)parsedBlock.Size / frame.Length;

            Assert.IsGreaterThan(200, amplification, $"Insufficient amplification: {amplification:F1}x");

            // Create a real TaskManager and register a simulated peer
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);

            // Simulate the sending of the block by the peer
            taskManager.Receive(parsedBlock, peer);

            // Verify that the deserialized block is not retained by the peer session
            var session = GetSessions(taskManager)[peer.Ref];

            Assert.IsFalse(session.ReceivedBlockHashes.ContainsKey(parsedBlock.Index), "An unsolicited block outside the synchronization window must not be tracked.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void BlockRequestedByIndex_IsTrackedUsingOnlyItsHash()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            var peer = RegisterPeer(taskManager, currentHeight);

            var block = CreateBlock(currentHeight + 1);

            var session = GetSessions(taskManager)[peer.Ref];

            // Simulate an index-based request assigned to this peer
            session.IndexTasks.Add(block.Index, TimeProvider.Current.UtcNow);

            taskManager.Receive(block, peer);

            Assert.IsFalse(session.IndexTasks.ContainsKey(block.Index), "The completed index task must be removed");
            Assert.IsTrue(session.ReceivedBlockHashes.TryGetValue(block.Index, out var storedHash), "A requested block must be tracked by its index");
            Assert.AreEqual(block.Hash, storedHash, "Only the block hash must be retained");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void FarFutureBlock_DoesNotUpdateLastBlockIndex()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var connectionTestProbe = CreateTestProbe();
            var remoteNodeActor = ActorOfAsTestActorRef(() =>
                new RemoteNode(neoSystem,
                    new LocalNode(neoSystem),
                    connectionTestProbe,
                    new IPEndPoint(IPAddress.Parse("192.168.1.2"), 8080),
                    new IPEndPoint(IPAddress.Parse("192.168.1.1"), 8080),
                    new ChannelsConfig()));

            var remoteNode = remoteNodeActor.UnderlyingActor;

            var versionMessage = Message.Create(MessageCommand.Version, new VersionPayload
            {
                UserAgent = "local-test",
                Nonce = 1,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 5,
                Version = 6,
                Capabilities =
                [
                    new FullNodeCapability(currentHeight)
                ]
            });

            var peer = CreateTestProbe();
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)versionMessage.ToArray()));
            connectionTestProbe.ExpectMsg<Tcp.Write>(cancellationToken: CancellationToken.None);
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)Message.Create(MessageCommand.Verack).ToArray()));

            Assert.AreEqual(currentHeight, remoteNode.LastBlockIndex);

            // A block outside the synchronization window must not update LastBlockIndex
            var farFutureBlock = CreateBlock(checked(currentHeight + InvPayload.MaxHashesCount + 10));
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)Message.Create(MessageCommand.Block, farFutureBlock).ToArray()));

            var nextHeight = checked(currentHeight + 1);
            var pong = Message.Create(MessageCommand.Pong, PingPayload.Create(nextHeight, 1));

            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)pong.ToArray()));

            AwaitAssert(
                () => Assert.AreEqual(
                    nextHeight,
                    remoteNode.LastBlockIndex,
                    "The out-of-window block must be ignored before processing the subsequent height update."),
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);

            Sys.Stop(remoteNodeActor);
        }

        [TestMethod]
        public void BlockRequestedByHash_IsTrackedUsingOnlyItsHash()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            var peer = RegisterPeer(taskManager, currentHeight);

            var block = CreateBlock(currentHeight + 1);
            var session = GetSessions(taskManager)[peer.Ref];

            session.InvTasks.Add(block.Hash, TimeProvider.Current.UtcNow);

            taskManager.Receive(block, peer);

            Assert.IsFalse(session.InvTasks.ContainsKey(block.Hash));

            Assert.IsTrue(session.ReceivedBlockHashes.TryGetValue(block.Index, out var storedHash));

            Assert.AreEqual(block.Hash, storedHash);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void DivergentBlockForSameIndex_AbortsPeer()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);
            var session = GetSessions(taskManager)[peer.Ref];

            var blockA = CreateBlock(currentHeight + 1, timestamp: 1);
            session.IndexTasks.Add(blockA.Index, TimeProvider.Current.UtcNow);
            taskManager.Receive(blockA, peer);

            Assert.IsTrue(session.ReceivedBlockHashes.ContainsKey(blockA.Index));

            // A second block for the same index with a different hash must abort the peer.
            var blockB = CreateBlock(currentHeight + 1, timestamp: 2);
            Assert.AreNotEqual(blockA.Hash, blockB.Hash);

            session.IndexTasks.Add(blockB.Index, TimeProvider.Current.UtcNow);
            peer.Send(taskManager, blockB);

            peer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void DuplicateBlockWithSameHash_IsNotAbortedAndStaysTracked()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);
            var session = GetSessions(taskManager)[peer.Ref];

            var block = CreateBlock(currentHeight + 1);

            session.IndexTasks.Add(block.Index, TimeProvider.Current.UtcNow);
            taskManager.Receive(block, peer);

            // Deliver the same block again for the same index after the first task is completed.
            session.IndexTasks.Add(block.Index, TimeProvider.Current.UtcNow);
            taskManager.Receive(block, peer);

            Assert.IsTrue(session.ReceivedBlockHashes.TryGetValue(block.Index, out var storedHash));
            Assert.AreEqual(block.Hash, storedHash);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void Transaction_CompletesInvTask_AndRequestsMoreTasks()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);
            var session = GetSessions(taskManager)[peer.Ref];

            var tx = CreateTransaction();
            session.InvTasks.Add(tx.Hash, TimeProvider.Current.UtcNow);

            taskManager.Receive(tx, peer);

            Assert.IsFalse(session.InvTasks.ContainsKey(tx.Hash), "The completed inventory task must be removed.");
            Assert.IsEmpty(session.ReceivedBlockHashes, "Transactions must not be tracked as received blocks.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void InventoryFromUnregisteredPeer_IsIgnored()
        {
            using var neoSystem = TestBlockchain.GetSystem();

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            var unregisteredPeer = CreateTestProbe();

            // A transaction from an unregistered peer completes global bookkeeping and returns.
            taskManager.Receive(CreateTransaction(), unregisteredPeer);

            Assert.IsFalse(GetSessions(taskManager).ContainsKey(unregisteredPeer.Ref));

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void UnsolicitedInWindowBlock_FromUnregisteredPeer_DoesNotThrow()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var unregisteredPeer = CreateTestProbe();

            taskManager.Receive(CreateBlock(currentHeight + 1), unregisteredPeer);

            Assert.IsFalse(GetSessions(taskManager).ContainsKey(unregisteredPeer.Ref));

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void UnsolicitedInvalidBlock_AllowsImmediateRetryFromAnotherPeer()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var index = currentHeight + 1;

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var assignedPeer = RegisterPeer(taskManager, currentHeight);
            var unsolicitedPeer = RegisterPeer(taskManager, currentHeight);
            var assignedSession = GetSessions(taskManager)[assignedPeer.Ref];

            assignedSession.IndexTasks.Add(index, TimeProvider.Current.UtcNow);
            GetGlobalIndexTasks(taskManager)[index] = 1;

            var block = CreateBlock(index);
            taskManager.Receive(block, unsolicitedPeer);

            Assert.IsFalse(GetGlobalIndexTasks(taskManager).ContainsKey(index), "An unsolicited in-window block must still complete global index bookkeeping so the height can be retried.");

            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid), unsolicitedPeer);
            unsolicitedPeer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3; // skip GetHeaders

            var retryPeer = RegisterPeer(taskManager, currentHeight + 10);
            var request = retryPeer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);

            var payload = (GetBlockByIndexPayload)request.Payload!;
            Assert.AreEqual(index, payload.IndexStart, "After the unsolicited block is rejected, another peer must be asked for that height immediately.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void UnsolicitedInWindowBlock_LaterFoundInvalid_AbortsPeer()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);
            var session = GetSessions(taskManager)[peer.Ref];

            var block = CreateBlock(currentHeight + 1);

            // No InvTasks/IndexTasks entry: the block is unsolicited but still in-window.
            taskManager.Receive(block, peer.Ref);

            Assert.IsTrue(session.ReceivedBlockHashes.ContainsKey(block.Index),
                "The unsolicited in-window block must be tracked by hash.");

            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid), peer.Ref);

            peer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void InvalidBlock_AbortsThePeerThatSuppliedIt()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);
            var session = GetSessions(taskManager)[peer.Ref];

            var block = CreateBlock(currentHeight + 1);
            session.IndexTasks.Add(block.Index, TimeProvider.Current.UtcNow);
            // Receive runs the actor on this thread. peer.Send/Tell can return before the
            // mailbox records the hash, which failed this assert on the macOS CI runner.
            taskManager.Receive(block, peer.Ref);

            Assert.IsTrue(session.ReceivedBlockHashes.ContainsKey(block.Index));

            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid), peer.Ref);

            peer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void InvalidWitness_AbortsOnlyThePeerThatSuppliedThatCopy()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            // Two nodes sent a block with the same hash; only the witness of the copy the first one sent is invalid.
            var sender = RegisterPeer(taskManager, currentHeight);
            // The other node has blocks to serve, so that it can be asked for the block again.
            var other = RegisterPeer(taskManager, currentHeight + 10);
            var senderSession = GetSessions(taskManager)[sender.Ref];
            var otherSession = GetSessions(taskManager)[other.Ref];

            var block = CreateBlock(currentHeight + 1);
            taskManager.Receive(block, sender.Ref);
            taskManager.Receive(block, other.Ref);

            Assert.IsTrue(senderSession.ReceivedBlockHashes.ContainsKey(block.Index));
            Assert.IsTrue(otherSession.ReceivedBlockHashes.ContainsKey(block.Index));
            while (other.ReceiveOne(TimeSpan.FromMilliseconds(100), cancellationToken: CancellationToken.None) is not null) { }

            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid) { Source = sender.Ref }, other.Ref);

            sender.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            // The copy kept for the hash is the one that failed, so the other node is asked for the block again.
            Assert.IsFalse(otherSession.ReceivedBlockHashes.ContainsKey(block.Index));
            Assert.IsTrue(otherSession.IndexTasks.ContainsKey(block.Index));
            // It is told to accept one more copy of the same hash, which it drops as known otherwise.
            var expectRepeat = other.FishForMessage(m => m is RemoteNode.ExpectRepeat, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(block.Hash, ((RemoteNode.ExpectRepeat)expectRepeat).Hash);
            ExpectBlockRequest(other, block.Index);
            taskManager.Receive(block, other.Ref);
            Assert.AreEqual(block.Hash, otherSession.ReceivedBlockHashes[block.Index]);
            // The other node gets what the task management sends it, and no close.
            while (other.ReceiveOne(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None) is { } message)
                Assert.IsNotInstanceOfType<Connection.Close>(message);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void InvalidWitness_AbortsThePeerThatSentItBeforeTheBlockIsRecorded()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            // The result of the verification gets to the task management before the block itself does:
            // nothing is recorded for the session of the node that sent the copy.
            var sender = RegisterPeer(taskManager, currentHeight);
            var other = RegisterPeer(taskManager, currentHeight + 10);
            foreach (var peer in new[] { sender, other })
                while (peer.ReceiveOne(TimeSpan.FromMilliseconds(100), cancellationToken: CancellationToken.None) is not null) { }

            var block = CreateBlock(currentHeight + 1);
            Assert.IsFalse(GetSessions(taskManager)[sender.Ref].ReceivedBlockHashes.ContainsKey(block.Index));

            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid) { Source = sender.Ref }, other.Ref);

            sender.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            // The other node sent nothing: it is neither disconnected nor asked for the block.
            other.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void InvalidWitness_ResultBeforeOtherPeerReceipt_RetriesThatPeer()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var invalidPeer = RegisterPeer(taskManager, currentHeight);
            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3; // Request blocks from the other peer, not headers.
            var healthyPeer = RegisterPeer(taskManager, currentHeight + 10);
            var invalidSession = GetSessions(taskManager)[invalidPeer.Ref];
            var healthySession = GetSessions(taskManager)[healthyPeer.Ref];
            var block = CreateBlock(currentHeight + 1);

            // Both peers have sent this hash, but TaskManager has only processed the invalid peer's receipt.
            // The healthy copy was dropped by the bounded parking cache before its parent was available.
            taskManager.Receive(block, invalidPeer.Ref);
            Assert.IsTrue(invalidSession.ReceivedBlockHashes.ContainsKey(block.Index));
            Assert.IsFalse(healthySession.ReceivedBlockHashes.ContainsKey(block.Index));
            while (healthyPeer.ReceiveOne(TimeSpan.FromMilliseconds(100), cancellationToken: CancellationToken.None) is not null) { }

            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid) { Source = invalidPeer.Ref }, healthyPeer.Ref);
            invalidPeer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            // The delayed receipt must trigger a repeat request; otherwise the recorded hash blocks retries.
            taskManager.Receive(block, healthyPeer.Ref);
            var repeat = healthyPeer.FishForMessage(m => m is RemoteNode.ExpectRepeat, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(block.Hash, ((RemoteNode.ExpectRepeat)repeat).Hash);
            ExpectBlockRequest(healthyPeer, block.Index);
            Assert.IsFalse(healthySession.ReceivedBlockHashes.ContainsKey(block.Index));

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void InvalidWitness_OffendingReceiptBeforeHealthy_DoesNotConsumeRetryMarker()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var invalidPeer = RegisterPeer(taskManager, currentHeight);
            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3; // Request blocks from the other peer, not headers.
            var healthyPeer = RegisterPeer(taskManager, currentHeight + 10);
            var healthySession = GetSessions(taskManager)[healthyPeer.Ref];
            var block = CreateBlock(currentHeight + 1);

            // The verdict reaches the task manager before either receipt: the offending peer is closed.
            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid) { Source = invalidPeer.Ref }, healthyPeer.Ref);
            invalidPeer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            // The offending peer's queued receipt arrives before its termination is processed. It must not
            // consume the retry marker, so the healthy peer's later receipt is still answered with a repeat.
            taskManager.Receive(block, invalidPeer.Ref);
            taskManager.Receive(block, healthyPeer.Ref);

            var repeat = healthyPeer.FishForMessage(m => m is RemoteNode.ExpectRepeat, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(block.Hash, ((RemoteNode.ExpectRepeat)repeat).Hash);
            ExpectBlockRequest(healthyPeer, block.Index);
            Assert.IsFalse(healthySession.ReceivedBlockHashes.ContainsKey(block.Index));

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void InvalidWitness_TwoOffendingPeers_NeitherConsumesRetryMarker()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            // Both copies kept for the hash fail by their witness, each from a node of its own.
            var firstInvalidPeer = RegisterPeer(taskManager, currentHeight);
            var secondInvalidPeer = RegisterPeer(taskManager, currentHeight);
            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3; // Request blocks from the other peer, not headers.
            var healthyPeer = RegisterPeer(taskManager, currentHeight + 10);
            var healthySession = GetSessions(taskManager)[healthyPeer.Ref];
            var block = CreateBlock(currentHeight + 1);

            // Both verdicts reach the task manager before any receipt: both offending peers are closed.
            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid) { Source = firstInvalidPeer.Ref }, healthyPeer.Ref);
            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid) { Source = secondInvalidPeer.Ref }, healthyPeer.Ref);
            firstInvalidPeer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            secondInvalidPeer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            // The queued receipts of both offending peers arrive before their termination is processed. None of
            // them may consume the retry marker, so the healthy peer's later receipt is still answered with a
            // repeat: a single offending node per hash would let the second one consume it.
            taskManager.Receive(block, firstInvalidPeer.Ref);
            taskManager.Receive(block, secondInvalidPeer.Ref);
            taskManager.Receive(block, healthyPeer.Ref);

            var repeat = healthyPeer.FishForMessage(m => m is RemoteNode.ExpectRepeat, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(block.Hash, ((RemoteNode.ExpectRepeat)repeat).Hash);
            ExpectBlockRequest(healthyPeer, block.Index);
            Assert.IsFalse(healthySession.ReceivedBlockHashes.ContainsKey(block.Index));

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void InvalidWitness_MultipleLateHealthyReceipts_EachPeerGetsARetry()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var firstInvalidPeer = RegisterPeer(taskManager, currentHeight);
            var secondInvalidPeer = RegisterPeer(taskManager, currentHeight);
            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3; // Request blocks from the healthy peers, not headers.
            var firstHealthyPeer = RegisterPeer(taskManager, currentHeight + 10);
            var secondHealthyPeer = RegisterPeer(taskManager, currentHeight + 10);
            var firstSession = GetSessions(taskManager)[firstHealthyPeer.Ref];
            var secondSession = GetSessions(taskManager)[secondHealthyPeer.Ref];
            var block = CreateBlock(currentHeight + 1);

            foreach (var peer in new[] { firstHealthyPeer, secondHealthyPeer })
                while (peer.ReceiveOne(TimeSpan.FromMilliseconds(100), cancellationToken: CancellationToken.None) is not null) { }

            // Both parked copies fail, and both healthy copies were dropped by the two-copy cache.
            // Their receipts reach TaskManager only after the invalid verdicts.
            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid) { Source = firstInvalidPeer.Ref }, firstHealthyPeer.Ref);
            taskManager.Receive(new Blockchain.RelayResult(block, VerifyResult.Invalid) { Source = secondInvalidPeer.Ref }, firstHealthyPeer.Ref);
            firstInvalidPeer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            secondInvalidPeer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            taskManager.Receive(block, firstHealthyPeer.Ref);
            taskManager.Receive(block, secondHealthyPeer.Ref);

            foreach (var peer in new[] { firstHealthyPeer, secondHealthyPeer })
            {
                var repeat = peer.FishForMessage(m => m is RemoteNode.ExpectRepeat, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
                Assert.AreEqual(block.Hash, ((RemoteNode.ExpectRepeat)repeat).Hash);
                ExpectBlockRequest(peer, block.Index);
            }
            Assert.IsFalse(firstSession.ReceivedBlockHashes.ContainsKey(block.Index));
            Assert.IsFalse(secondSession.ReceivedBlockHashes.ContainsKey(block.Index));

            // The first retrying peer leaves before answering. The second still has a usable request.
            Sys.Stop(firstHealthyPeer.Ref);
            AwaitAssert(() => Assert.IsFalse(GetSessions(taskManager).ContainsKey(firstHealthyPeer.Ref)), TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            taskManager.Receive(block, secondHealthyPeer.Ref);
            Assert.AreEqual(block.Hash, secondSession.ReceivedBlockHashes[block.Index]);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void PersistCompleted_WithMatchingHash_RemovesTrackedBlock()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);
            var session = GetSessions(taskManager)[peer.Ref];

            var block = CreateBlock(currentHeight + 1);
            session.IndexTasks.Add(block.Index, TimeProvider.Current.UtcNow);
            taskManager.Receive(block, peer.Ref);

            Assert.IsTrue(session.ReceivedBlockHashes.ContainsKey(block.Index));

            taskManager.Receive(new Blockchain.PersistCompleted(block), peer.Ref);

            Assert.IsEmpty(session.ReceivedBlockHashes, "The tracked hash must be removed once the height is persisted.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void PersistCompleted_WithDivergentHash_AbortsPeer()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);
            var session = GetSessions(taskManager)[peer.Ref];

            var receivedBlock = CreateBlock(currentHeight + 1, timestamp: 1);
            session.IndexTasks.Add(receivedBlock.Index, TimeProvider.Current.UtcNow);
            taskManager.Receive(receivedBlock, peer.Ref);

            Assert.IsTrue(session.ReceivedBlockHashes.ContainsKey(receivedBlock.Index));

            // The chain persists a different block at the same height.
            var persistedBlock = CreateBlock(currentHeight + 1, timestamp: 2);
            Assert.AreNotEqual(receivedBlock.Hash, persistedBlock.Hash);

            taskManager.Receive(new Blockchain.PersistCompleted(persistedBlock), peer.Ref);

            peer.FishForMessage(m => m is Connection.Close { Abort: true }, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void RemoteNode_InWindowBlock_UpdatesLastBlockIndex_AndDuplicateIsIgnored()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var connectionTestProbe = CreateTestProbe();
            var remoteNodeActor = ActorOfAsTestActorRef(() =>
                new RemoteNode(neoSystem,
                    new LocalNode(neoSystem),
                    connectionTestProbe,
                    new IPEndPoint(IPAddress.Parse("192.168.1.2"), 8080),
                    new IPEndPoint(IPAddress.Parse("192.168.1.1"), 8080),
                    new ChannelsConfig()));

            var remoteNode = remoteNodeActor.UnderlyingActor;

            var versionMessage = Message.Create(MessageCommand.Version, new VersionPayload
            {
                UserAgent = "local-test",
                Nonce = 1,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 5,
                Version = 6,
                Capabilities =
                [
                    new FullNodeCapability(currentHeight)
                ]
            });

            var peer = CreateTestProbe();
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)versionMessage.ToArray()));
            connectionTestProbe.ExpectMsg<Tcp.Write>(cancellationToken: CancellationToken.None);
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)Message.Create(MessageCommand.Verack).ToArray()));

            // An in-window block is accepted, forwarded and updates LastBlockIndex.
            var block = CreateBlock(currentHeight + 1);
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)Message.Create(MessageCommand.Block, block).ToArray()));

            AwaitAssert(
                () => Assert.AreEqual(currentHeight + 1, remoteNode.LastBlockIndex),
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);

            // The same block delivered again is ignored by the known-hash cache.
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)Message.Create(MessageCommand.Block, block).ToArray()));
            AwaitMessageProcessing(peer, remoteNodeActor);

            Assert.AreEqual(currentHeight + 1, remoteNode.LastBlockIndex);

            Sys.Stop(remoteNodeActor);
        }

        [TestMethod]
        public void RemoteNode_Transaction_IsRoutedForPreverification()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var connectionTestProbe = CreateTestProbe();
            var remoteNodeActor = ActorOfAsTestActorRef(() =>
                new RemoteNode(neoSystem,
                    new LocalNode(neoSystem),
                    connectionTestProbe,
                    new IPEndPoint(IPAddress.Parse("192.168.1.2"), 8080),
                    new IPEndPoint(IPAddress.Parse("192.168.1.1"), 8080),
                    new ChannelsConfig()));

            var remoteNode = remoteNodeActor.UnderlyingActor;

            var versionMessage = Message.Create(MessageCommand.Version, new VersionPayload
            {
                UserAgent = "local-test",
                Nonce = 1,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 5,
                Version = 6,
                Capabilities =
                [
                    new FullNodeCapability(currentHeight)
                ]
            });

            var peer = CreateTestProbe();
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)versionMessage.ToArray()));
            connectionTestProbe.ExpectMsg<Tcp.Write>(cancellationToken: CancellationToken.None);
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)Message.Create(MessageCommand.Verack).ToArray()));

            var tx = CreateTransaction();
            peer.Send(remoteNodeActor, new Tcp.Received((ByteString)Message.Create(MessageCommand.Transaction, tx).ToArray()));
            AwaitMessageProcessing(peer, remoteNodeActor);

            // Transactions must not affect the peer's LastBlockIndex.
            Assert.AreEqual(currentHeight, remoteNode.LastBlockIndex);

            Sys.Stop(remoteNodeActor);
        }

        [TestMethod]
        public void Register_AtOrBelowLocalHeight_RequestsMempool()
        {
            var remote = CreateTestProbe("remote-mempool");
            var height = NativeContract.Ledger.CurrentIndex(s_system.StoreView);
            remote.Send(s_system.TaskManager, new TaskManager.Register(MakeVersion(height)));

            var msg = remote.FishForMessage<Message>(
                m => m.Command == MessageCommand.Mempool,
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);
            Assert.IsNotNull(msg);
            Assert.AreEqual(MessageCommand.Mempool, msg.Command);
        }

        [TestMethod]
        public void Register_HigherPeer_RequestsWork()
        {
            var remote = CreateTestProbe("remote-headers");
            var height = NativeContract.Ledger.CurrentIndex(s_system.StoreView);
            remote.Send(s_system.TaskManager, new TaskManager.Register(MakeVersion(height + 50)));

            var msg = remote.FishForMessage<Message>(
                m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex or MessageCommand.Mempool,
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);
            Assert.IsNotNull(msg);
        }

        [TestMethod]
        public void Update_WithoutSession_IsIgnored()
        {
            var remote = CreateTestProbe("remote-orphan-update");
            remote.Send(s_system.TaskManager, new TaskManager.Update(123));
            remote.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Update_AfterRegister_DoesNotThrow()
        {
            var remote = CreateTestProbe("remote-update");
            var height = NativeContract.Ledger.CurrentIndex(s_system.StoreView);
            remote.Send(s_system.TaskManager, new TaskManager.Register(MakeVersion(height)));
            remote.ReceiveOne(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);

            remote.Send(s_system.TaskManager, new TaskManager.Update(height + 10));
            remote.ReceiveOne(TimeSpan.FromMilliseconds(500), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        [DataRow(InventoryType.TX, 1, false)]
        [DataRow(InventoryType.Block, InvPayload.MaxHashesCount, true)]
        [DataRow(InventoryType.Block, InvPayload.MaxHashesCount + 1, false)]
        [DataRow(InventoryType.Extensible, 1, true)]
        public void NewTasks_WhileHeadersAreAhead(InventoryType type, int peerLead, bool shouldRequest)
        {
            using var system = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(system.StoreView);
            Assert.IsTrue(system.HeaderCache.Add(CreateBlock(height + 1).Header));
            var manager = ActorOfAsTestActorRef(() => new TaskManager(system));
            var peer = RegisterPeer(manager, height + (uint)peerLead);
            var session = GetSessions(manager)[peer.Ref];
            var hash = CreateTransaction().Hash;

            manager.Receive(new TaskManager.NewTasks(InvPayload.Create(type, hash)), peer);

            Assert.AreEqual(shouldRequest, session.InvTasks.ContainsKey(hash));
            Assert.AreEqual(shouldRequest, GetGlobalInvTasks(manager).ContainsKey(hash));
            Assert.IsFalse(session.DeferredTasks.ContainsKey(hash));
            Sys.Stop(manager);
        }

        [TestMethod]
        public void NewTasks_TxInventory_DoesNotFaultActor()
        {
            var remote = CreateTestProbe("remote-newtasks");
            var height = NativeContract.Ledger.CurrentIndex(s_system.StoreView);
            remote.Send(s_system.TaskManager, new TaskManager.Register(MakeVersion(height)));
            remote.ReceiveOne(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);

            var hash = UInt256.Parse("0x1111111111111111111111111111111111111111111111111111111111111111");
            remote.Send(s_system.TaskManager, new TaskManager.NewTasks(
                InvPayload.Create(InventoryType.TX, hash)));

            // TX NewTasks may produce GetData (or nothing); either is fine — actor must stay healthy.
            _ = remote.ReceiveOne(TimeSpan.FromMilliseconds(400), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void RestartTasks_DoesNotFaultActor()
        {
            var remote = CreateTestProbe("remote-restart");
            var height = NativeContract.Ledger.CurrentIndex(s_system.StoreView);
            remote.Send(s_system.TaskManager, new TaskManager.Register(MakeVersion(height)));
            remote.ReceiveOne(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);

            var hash = UInt256.Parse("0x2222222222222222222222222222222222222222222222222222222222222222");
            remote.Send(s_system.TaskManager, new TaskManager.RestartTasks(
                InvPayload.Create(InventoryType.Block, hash)));

            remote.ExpectNoMsg(TimeSpan.FromMilliseconds(200), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void PersistCompleted_IsAccepted()
        {
            var remote = CreateTestProbe("remote-persist");
            var height = NativeContract.Ledger.CurrentIndex(s_system.StoreView);
            remote.Send(s_system.TaskManager, new TaskManager.Register(MakeVersion(height + 5)));
            remote.ReceiveOne(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);

            var block = NativeContract.Ledger.GetBlock(s_system.StoreView, 0);
            Assert.IsNotNull(block);
            s_system.TaskManager.Tell(new Blockchain.PersistCompleted(block), remote);
            remote.ReceiveOne(TimeSpan.FromMilliseconds(500), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void InventoryCompleted_IsAccepted()
        {
            var remote = CreateTestProbe("remote-inv-done");
            var height = NativeContract.Ledger.CurrentIndex(s_system.StoreView);
            remote.Send(s_system.TaskManager, new TaskManager.Register(MakeVersion(height)));
            remote.ReceiveOne(TimeSpan.FromSeconds(2), cancellationToken: CancellationToken.None);

            var block = NativeContract.Ledger.GetBlock(s_system.StoreView, 0);
            remote.Send(s_system.TaskManager, block);
            remote.ReceiveOne(TimeSpan.FromMilliseconds(500), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void UnsolicitedBlock_ReleasesHashBasedGlobalTask()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var index = currentHeight + 1;

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var assignedPeer = RegisterPeer(taskManager, currentHeight);
            var unsolicitedPeer = RegisterPeer(taskManager, currentHeight);
            var assignedSession = GetSessions(taskManager)[assignedPeer.Ref];

            var block = CreateBlock(index);

            // The block was assigned to a peer by hash, not by index.
            assignedSession.InvTasks.Add(block.Hash, TimeProvider.Current.UtcNow);
            GetGlobalInvTasks(taskManager)[block.Hash] = 1;

            taskManager.Receive(block, unsolicitedPeer);

            Assert.IsFalse(GetGlobalInvTasks(taskManager).ContainsKey(block.Hash), "The hash-based global task must be released once the block is delivered by another peer.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void UnsolicitedBlock_ClearsAssignedSessionTasks()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var index = currentHeight + 1;

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var assignedPeer = RegisterPeer(taskManager, currentHeight);
            var unsolicitedPeer = RegisterPeer(taskManager, currentHeight);
            var assignedSession = GetSessions(taskManager)[assignedPeer.Ref];

            var block = CreateBlock(index);

            assignedSession.IndexTasks.Add(index, TimeProvider.Current.UtcNow);
            assignedSession.InvTasks.Add(block.Hash, TimeProvider.Current.UtcNow);
            GetGlobalIndexTasks(taskManager)[index] = 1;
            GetGlobalInvTasks(taskManager)[block.Hash] = 1;

            taskManager.Receive(block, unsolicitedPeer);

            Assert.IsFalse(assignedSession.IndexTasks.ContainsKey(index), "The originally assigned session's index task must be cleared, otherwise it could later steal the slot from a peer reassigned to that height.");
            Assert.IsFalse(assignedSession.InvTasks.ContainsKey(block.Hash), "The originally assigned session's hash task must be cleared for the same reason.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void PersistCompleted_PrunesStaleReceivedBlockHashes()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);
            var session = GetSessions(taskManager)[peer.Ref];

            var persistedBlock = NativeContract.Ledger.GetBlock(neoSystem.StoreView, currentHeight);
            Assert.IsNotNull(persistedBlock);

            // These entries would no longer be added by TrackReceivedBlockHash itself, but
            // this exercises the pruning safety net for any entry that might otherwise
            // outlive the height it refers to.
            session.ReceivedBlockHashes[currentHeight] = persistedBlock.Hash;
            if (currentHeight > 0)
                session.ReceivedBlockHashes[currentHeight - 1] = UInt256.Parse("0x3333333333333333333333333333333333333333333333333333333333333333");

            taskManager.Receive(new Blockchain.PersistCompleted(persistedBlock), peer);

            Assert.IsEmpty(session.ReceivedBlockHashes, "All entries for heights at or below the persisted one must be pruned, not just the exact match.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void AlreadyPersistedBlock_IsNotTrackedByHash()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);
            var session = GetSessions(taskManager)[peer.Ref];

            var historicalBlock = NativeContract.Ledger.GetBlock(neoSystem.StoreView, currentHeight);
            Assert.IsNotNull(historicalBlock);

            // The block for this height was already persisted, so delivering it again
            // (e.g. unsolicited from another peer) must not be tracked by hash: nothing
            // consults an already-persisted height afterwards.
            // Process it before asserting that no hash was recorded.
            taskManager.Receive(historicalBlock, peer);

            Assert.IsFalse(session.ReceivedBlockHashes.ContainsKey(historicalBlock.Index), "An already-persisted height must not be recorded in ReceivedBlockHashes.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void CompletedTask_ClearsIndexTaskOnEveryAssignedSession()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var index = currentHeight + 1;

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var firstPeer = RegisterPeer(taskManager, currentHeight);
            var secondPeer = RegisterPeer(taskManager, currentHeight);
            var firstSession = GetSessions(taskManager)[firstPeer.Ref];
            var secondSession = GetSessions(taskManager)[secondPeer.Ref];

            var block = CreateBlock(index);

            // The same height was concurrently assigned to two sessions, as allowed by MaxConcurrentTasks.
            firstSession.IndexTasks.Add(index, TimeProvider.Current.UtcNow);
            secondSession.IndexTasks.Add(index, TimeProvider.Current.UtcNow);
            GetGlobalIndexTasks(taskManager)[index] = 2;

            taskManager.Receive(block, firstPeer);

            Assert.IsFalse(firstSession.IndexTasks.ContainsKey(index), "The completing session's index task must be cleared.");
            Assert.IsFalse(secondSession.IndexTasks.ContainsKey(index), "Every other session assigned to the same height must also be cleared, otherwise a later timeout could steal the slot from whoever is reassigned to it.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void UnsolicitedBlock_IsMarkedAsKnownHash()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var index = currentHeight + 1;

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight);

            var block = CreateBlock(index);

            var knownHashesField = typeof(TaskManager).GetField("_knownHashes", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var knownHashes = (HashSetCache<UInt256>)knownHashesField.GetValue(taskManager.UnderlyingActor)!;

            taskManager.Receive(block, peer);

            Assert.IsTrue(knownHashes.Contains(block.Hash), "An unsolicited block must be recorded as a known hash so it is not requested again via INV.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void RequestTasks_DoesNotOverflowNearMaxHeight()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = uint.MaxValue - 1;

            var lastSeenPersistedIndexField = typeof(TaskManager).GetField("lastSeenPersistedIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            lastSeenPersistedIndexField.SetValue(taskManager.UnderlyingActor, currentHeight);

            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3; // skip GetHeaders

            // Registering a peer whose reported height is far above currentHeight used to
            // overflow the uint arithmetic in RequestTasks (currentHeight + MaxHashesCount),
            // and can still wrap the end-height scan (++endHeight) when it reaches uint.MaxValue.
            var peer = RegisterPeer(taskManager, uint.MaxValue);

            var request = peer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);

            var payload = (GetBlockByIndexPayload)request.Payload!;
            var session = GetSessions(taskManager)[peer.Ref];

            Assert.AreEqual(currentHeight + 1, payload.IndexStart, "The requested range must start right after the current height, not a wrapped value.");
            Assert.AreEqual(1, payload.Count, "Only the single remaining height (uint.MaxValue itself) may be requested; the end-height scan must not wrap and inflate the count.");

            Assert.IsFalse(session.IndexTasks.ContainsKey(0), "The end-height scan must stop at uint.MaxValue instead of wrapping and assigning already-processed low heights.");
            Assert.IsFalse(GetGlobalIndexTasks(taskManager).ContainsKey(0), "The end-height scan must not wrap past uint.MaxValue and pollute global index bookkeeping for height 0.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void RequestTasks_DoesNotWrapStartHeightWhenTopHeightAlreadyAssigned()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = uint.MaxValue - 1;

            var lastSeenPersistedIndexField = typeof(TaskManager).GetField("lastSeenPersistedIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            lastSeenPersistedIndexField.SetValue(taskManager.UnderlyingActor, currentHeight);

            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3; // skip GetHeaders

            // The only height RequestTasks could offer (uint.MaxValue) is already assigned to
            // another session. The startHeight-skipping loop used to increment past it with no
            // upper bound wrapping uint.MaxValue + 1 back to 0 and requesting from height 0.
            GetGlobalIndexTasks(taskManager)[uint.MaxValue] = 1;

            var peer = RegisterPeer(taskManager, uint.MaxValue);

            peer.ExpectNoMsg(TimeSpan.FromSeconds(1), CancellationToken.None);

            var session = GetSessions(taskManager)[peer.Ref];
            Assert.IsFalse(session.IndexTasks.ContainsKey(0), "The startHeight scan must not wrap and assign the already-processed height 0.");
            Assert.AreEqual(1, GetGlobalIndexTasks(taskManager)[uint.MaxValue], "The pre-existing assignment at uint.MaxValue must be left untouched.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void OnTaskCompleted_UnsolicitedBlockFromUnregisteredPeer_StillClearsGlobalTasks()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var index = currentHeight + 1;

            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            var block = CreateBlock(index);
            GetGlobalIndexTasks(taskManager)[index] = 1;
            GetGlobalInvTasks(taskManager)[block.Hash] = 1;

            var unregisteredPeer = CreateTestProbe();
            taskManager.Receive(block, unregisteredPeer);

            Assert.IsFalse(GetSessions(taskManager).ContainsKey(unregisteredPeer.Ref));
            Assert.IsFalse(GetGlobalIndexTasks(taskManager).ContainsKey(index), "The global index task must be released even when the delivering session no longer exists.");
            Assert.IsFalse(GetGlobalInvTasks(taskManager).ContainsKey(block.Hash), "The global hash-based task must be released even when the delivering session no longer exists.");

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void ReannouncedBlock_DoesNotDuplicateSessionAssignment()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, height);
            var hash = CreateBlock(height + 1).Hash;
            var announcement = new TaskManager.NewTasks(InvPayload.Create(InventoryType.Block, hash));
            peer.Send(taskManager, announcement);
            peer.FishForMessage<Message>(m => m.Command == MessageCommand.GetData, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            var session = GetSessions(taskManager)[peer.Ref];
            var assignedAt = session.InvTasks[hash];

            taskManager.Receive(announcement, peer);
            taskManager.Receive(announcement, peer);
            Assert.AreEqual(1, GetGlobalInvTasks(taskManager)[hash]);
            Assert.AreEqual(assignedAt, session.InvTasks[hash]);
            Assert.IsFalse(session.AvailableTasks.Contains(hash));
            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(100), CancellationToken.None);

            // Also discard a queued hash if it is already assigned to this session.
            session.AvailableTasks.Add(hash);
            SendTimer(taskManager);
            Assert.AreEqual(1, GetGlobalInvTasks(taskManager)[hash]);
            Assert.IsFalse(session.AvailableTasks.Contains(hash));

            var other = RegisterPeer(taskManager, height);
            other.Send(taskManager, announcement);
            other.FishForMessage<Message>(m => m.Command == MessageCommand.GetData, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(2, GetGlobalInvTasks(taskManager)[hash]);
            Sys.Stop(peer.Ref);
            Sys.Stop(other.Ref);
            AwaitAssert(() => Assert.IsFalse(GetGlobalInvTasks(taskManager).ContainsKey(hash)), TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void SaturatedBlockTasks_DoNotPreventHeaderRequests()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var hash = CreateBlock(height + 1).Hash;
            var announcement = new TaskManager.NewTasks(InvPayload.Create(InventoryType.Block, hash));
            for (int i = 0; i < 3; i++)
            {
                var owner = RegisterPeer(taskManager, height);
                owner.Send(taskManager, announcement);
                owner.FishForMessage<Message>(m => m.Command == MessageCommand.GetData, TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            }
            var peer = RegisterPeer(taskManager, height);
            taskManager.Receive(new TaskManager.Update(height + 10), peer);
            taskManager.Receive(announcement, peer);
            Assert.IsTrue(HoldsHeaderTask(taskManager, peer));
            ExpectGetHeaders(peer);
            Assert.IsTrue(GetSessions(taskManager)[peer.Ref].AvailableTasks.Contains(hash));
            Assert.AreEqual(3, GetGlobalInvTasks(taskManager)[hash]);
            Sys.Stop(taskManager);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void RestartTasks_ClearsOldAssignmentsBeforeReassignment(bool timeout)
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var first = RegisterPeer(taskManager, height);
            var second = RegisterPeer(taskManager, height);
            var hash = CreateTransaction(99).Hash;
            var payload = InvPayload.Create(InventoryType.TX, hash);
            taskManager.Receive(new TaskManager.NewTasks(payload), first);
            var oldSession = GetSessions(taskManager)[first.Ref];
            oldSession.InvTasks[hash] = TimeProvider.Current.UtcNow.AddMinutes(-5);
            GetSessions(taskManager)[second.Ref].AvailableTasks.Add(hash);

            taskManager.Receive(new TaskManager.RestartTasks(payload));
            Assert.IsFalse(GetGlobalInvTasks(taskManager).ContainsKey(hash));
            foreach (var session in GetSessions(taskManager).Values)
            {
                Assert.IsFalse(session.InvTasks.ContainsKey(hash));
                Assert.IsFalse(session.AvailableTasks.Contains(hash));
            }
            taskManager.Receive(new TaskManager.NewTasks(payload), second);
            Assert.AreEqual(1, GetGlobalInvTasks(taskManager)[hash]);
            if (timeout)
                SendTimer(taskManager);
            else
            {
                Sys.Stop(first.Ref);
                AwaitAssert(() => Assert.IsFalse(GetSessions(taskManager).ContainsKey(first.Ref)), TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            }
            Assert.AreEqual(1, GetGlobalInvTasks(taskManager)[hash]);
            Assert.IsTrue(GetSessions(taskManager)[second.Ref].InvTasks.ContainsKey(hash));
            Sys.Stop(taskManager);
        }

        private static void SendTimer(Akka.TestKit.TestActorRef<TaskManager> taskManager, bool throughMailbox = false)
        {
            var timerType = typeof(TaskManager).GetNestedType("Timer", BindingFlags.NonPublic)!;
            var timer = Activator.CreateInstance(timerType, true)!;
            // After stopping a peer, let the mailbox serialize the tick with DeathWatch processing.
            if (throughMailbox)
                taskManager.Tell(timer);
            else
                taskManager.Receive(timer);
        }

        private static GetBlockByIndexPayload ExpectBlockRequest(Akka.TestKit.TestProbe peer, uint indexStart)
            => (GetBlockByIndexPayload)peer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex && ((GetBlockByIndexPayload)m.Payload!).IndexStart == indexStart,
                TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None).Payload!;

        private static void ExpireIndexTasks(TaskSession session)
        {
            foreach (var key in session.IndexTasks.Keys.ToArray())
                session.IndexTasks[key] = TimeProvider.Current.UtcNow.AddMinutes(-5);
        }

        // X holds [h+1, h+4] and never answers. Q requests up to its session limit and receives [h+5, h+150].
        private (Akka.TestKit.TestProbe x, Akka.TestKit.TestProbe q) SetupGapScenario(Akka.TestKit.TestActorRef<TaskManager> taskManager, uint height)
        {
            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3; // Isolate index scheduling from header requests.
            var x = RegisterPeer(taskManager, height + 4);
            Assert.AreEqual(4, ExpectBlockRequest(x, height + 1).Count);
            var q = RegisterPeer(taskManager, height + 150);
            Assert.AreEqual(TaskSession.MaxTasks, ExpectBlockRequest(q, height + 5).Count);

            for (uint i = 5; i <= 150; i++)
                taskManager.Receive(CreateBlock(height + i), q);

            ExpireIndexTasks(GetSessions(taskManager)[x.Ref]);
            return (x, q);
        }

        [TestMethod]
        public void RequestTasks_DoesNotRequestAgainHeightsAlreadyReceivedFromSamePeer()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var (x, q) = SetupGapScenario(taskManager, height);

            SendTimer(taskManager);

            var retry = ExpectBlockRequest(q, height + 1);
            Assert.AreEqual(4, retry.Count, "Only the missing gap must be requested.");
            var qSession = GetSessions(taskManager)[q.Ref];
            Assert.AreSequenceEqual(
                new[] { height + 1, height + 2, height + 3, height + 4 },
                qSession.IndexTasks.Keys.Order().ToArray());
            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void PersistCompleted_RemovesStaleIndexTasksWithoutTimeoutPenalty()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, height);
            var session = GetSessions(taskManager)[peer.Ref];
            var global = GetGlobalIndexTasks(taskManager);

            for (uint i = 1; i <= 100; i++)
            {
                session.IndexTasks[height + i] = TimeProvider.Current.UtcNow;
                global[height + i] = 1;
            }
            session.ReceivedBlockHashes[height + 30] = CreateBlock(height + 30).Hash;
            Assert.IsTrue(session.HasTooManyTasks);

            taskManager.Receive(new Blockchain.PersistCompleted(CreateBlock(height + 60)), peer);

            Assert.IsFalse(session.HasTooManyTasks);
            Assert.AreEqual(40, session.IndexTasks.Count);
            Assert.IsTrue(session.IndexTasks.Keys.All(k => k > height + 60));
            Assert.AreEqual(40, global.Count);
            Assert.IsTrue(global.Keys.All(k => k > height + 60));
            Assert.AreEqual(0, session.ReceivedBlockHashes.Count);
            Assert.AreEqual(0u, session.BlockTaskTimeouts);
            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void GapScenario_HonestPeerIsNotPenalizedAndKeepsSyncing()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var (x, q) = SetupGapScenario(taskManager, height);
            var sessions = GetSessions(taskManager);

            SendTimer(taskManager);
            Assert.AreEqual(4, ExpectBlockRequest(q, height + 1).Count);
            Assert.AreEqual(4u, sessions[x.Ref].BlockTaskTimeouts);

            for (uint i = 1; i <= 4; i++)
                q.Send(taskManager, CreateBlock(height + i));
            q.Send(taskManager, new TaskManager.Update(height + 160));
            q.Send(taskManager, new Blockchain.PersistCompleted(CreateBlock(height + 150)));

            Assert.AreEqual(10, ExpectBlockRequest(q, height + 151).Count);
            Assert.AreEqual(0u, sessions[q.Ref].BlockTaskTimeouts);
            Assert.AreEqual(4u, sessions[x.Ref].BlockTaskTimeouts);
            Assert.IsFalse(sessions[q.Ref].HasTooManyTasks);
            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void PersistCompleted_KeepsGlobalIndexTasksConsistentAcrossPeers()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var first = RegisterPeer(taskManager, height);
            var second = RegisterPeer(taskManager, height);
            var sessions = GetSessions(taskManager);
            var global = GetGlobalIndexTasks(taskManager);
            var now = TimeProvider.Current.UtcNow;

            sessions[first.Ref].IndexTasks[height + 1] = now;
            sessions[second.Ref].IndexTasks[height + 1] = now;
            sessions[second.Ref].IndexTasks[height + 5] = now;
            global[height + 1] = 2;
            global[height + 5] = 1;

            taskManager.Receive(new Blockchain.PersistCompleted(CreateBlock(height + 1)), first);

            Assert.IsFalse(global.ContainsKey(height + 1), "Both references must be released exactly once.");
            Assert.AreEqual(1, global[height + 5]);
            Assert.AreEqual(0, sessions[first.Ref].IndexTasks.Count);
            Assert.AreSequenceEqual(new[] { height + 5 }, sessions[second.Ref].IndexTasks.Keys.ToArray());
            Assert.AreEqual(0u, sessions[first.Ref].BlockTaskTimeouts);
            Assert.AreEqual(0u, sessions[second.Ref].BlockTaskTimeouts);
            Sys.Stop(taskManager);
        }

        private static Header[] CreateHeaders(uint firstIndex, int count)
            => [.. Enumerable.Range(0, count).Select(i => CreateBlock(firstIndex + (uint)i).Header)];

        private static int HeaderRefs(Akka.TestKit.TestActorRef<TaskManager> taskManager)
            => GetGlobalInvTasks(taskManager).GetValueOrDefault(UInt256.Zero);

        private static bool HoldsHeaderTask(Akka.TestKit.TestActorRef<TaskManager> taskManager, Akka.TestKit.TestProbe peer)
            => GetSessions(taskManager)[peer.Ref].InvTasks.ContainsKey(UInt256.Zero);

        private static void ExpectGetHeaders(Akka.TestKit.TestProbe peer)
            => peer.FishForMessage<Message>(m => m.Command == MessageCommand.GetHeaders, TimeSpan.FromSeconds(3));

        // Fails if the peer receives a GetHeaders while draining its queue.
        private static void ExpectNoGetHeaders(Akka.TestKit.TestProbe peer, string message)
        {
            while (peer.ReceiveOne(TimeSpan.FromMilliseconds(100)) is { } received)
                Assert.IsFalse(received is Message { Command: MessageCommand.GetHeaders }, message);
        }

        private void AwaitNoHeaderRefs(Akka.TestKit.TestActorRef<TaskManager> taskManager)
        {
            AwaitAssert(
                () => Assert.IsFalse(GetGlobalInvTasks(taskManager).ContainsKey(UInt256.Zero), "Header references were not released."),
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);
        }

        private void AwaitHeaderRefs(Akka.TestKit.TestActorRef<TaskManager> taskManager, int expected)
        {
            AwaitAssert(
                () => Assert.AreEqual(expected, HeaderRefs(taskManager)),
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void RequestTasks_DoesNotLeakHeaderTaskReferenceCount_AcrossRepeatedTriggers()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            var peer1 = RegisterPeer(taskManager, currentHeight + 10);
            ExpectGetHeaders(peer1);
            Assert.AreEqual(1, HeaderRefs(taskManager));

            for (int i = 0; i < 5; i++) SendTimer(taskManager);
            Assert.AreEqual(1, HeaderRefs(taskManager), "Repeated triggers inflated the counter.");
            ExpectNoGetHeaders(peer1, "Duplicate GetHeaders sent to peer1.");

            var peer2 = RegisterPeer(taskManager, currentHeight + 10);
            ExpectGetHeaders(peer2);
            Assert.AreEqual(2, HeaderRefs(taskManager));

            for (int i = 0; i < 5; i++) SendTimer(taskManager);
            Assert.AreEqual(2, HeaderRefs(taskManager), "Repeated triggers inflated the counter.");
            ExpectNoGetHeaders(peer1, "Duplicate GetHeaders sent to peer1.");
            ExpectNoGetHeaders(peer2, "Duplicate GetHeaders sent to peer2.");

            Sys.Stop(peer1.Ref);
            Sys.Stop(peer2.Ref);
            AwaitNoHeaderRefs(taskManager);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void HeadersResponse_ReleasesPreviousAssignmentAndSchedulesSingleReplacement()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            var peer1 = RegisterPeer(taskManager, currentHeight + 10);
            var peer2 = RegisterPeer(taskManager, currentHeight + 10);
            ExpectGetHeaders(peer1);
            ExpectGetHeaders(peer2);
            Assert.AreEqual(2, HeaderRefs(taskManager));

            // peer1 is still behind, so it gets a new request. A leaked reference would make this 3.
            peer1.Send(taskManager, CreateHeaders(currentHeight + 1, 3));

            ExpectGetHeaders(peer1);
            Assert.AreEqual(2, HeaderRefs(taskManager), "Expected one release and one new assignment.");
            Assert.IsTrue(HoldsHeaderTask(taskManager, peer1));
            Assert.IsTrue(HoldsHeaderTask(taskManager, peer2));

            // Same again for a second response
            peer1.Send(taskManager, CreateHeaders(currentHeight + 1, 3));
            ExpectGetHeaders(peer1);
            Assert.AreEqual(2, HeaderRefs(taskManager));

            Sys.Stop(peer1.Ref);
            AwaitHeaderRefs(taskManager, 1);
            Sys.Stop(peer2.Ref);
            AwaitNoHeaderRefs(taskManager);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void TaskTimeout_ReleasesExpiredHeaderReferenceAndSchedulesReplacement()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            var peer1 = RegisterPeer(taskManager, currentHeight + 10);
            var peer2 = RegisterPeer(taskManager, currentHeight + 10);
            ExpectGetHeaders(peer1);
            ExpectGetHeaders(peer2);
            Assert.AreEqual(2, HeaderRefs(taskManager));

            var expiredAt = TimeProvider.Current.UtcNow.AddMinutes(-5);
            var session1 = GetSessions(taskManager)[peer1.Ref];
            session1.InvTasks[UInt256.Zero] = expiredAt;

            SendTimer(taskManager);

            // The expired entry is dropped and peer1 gets a fresh one
            ExpectGetHeaders(peer1);
            Assert.AreEqual(2, HeaderRefs(taskManager), "Expected one release and one new assignment.");
            Assert.IsTrue(session1.InvTasks.TryGetValue(UInt256.Zero, out var assignedAt));
            Assert.IsTrue(assignedAt > expiredAt, "The expired assignment was not replaced.");
            ExpectNoGetHeaders(peer2, "Duplicate GetHeaders sent to peer2.");

            Sys.Stop(peer1.Ref);
            AwaitHeaderRefs(taskManager, 1);
            Sys.Stop(peer2.Ref);
            AwaitNoHeaderRefs(taskManager);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void ExpiredIndexTask_IsReassignedToAnotherEligiblePeer()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var index = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView) + 1;
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3; // Isolate index scheduling from header requests.

            var withholdingPeer = RegisterPeer(taskManager, index);
            var firstRequest = withholdingPeer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(index, ((GetBlockByIndexPayload)firstRequest.Payload!).IndexStart);

            var honestPeer = RegisterPeer(taskManager, index);
            Assert.IsFalse(GetSessions(taskManager)[honestPeer.Ref].IndexTasks.ContainsKey(index));

            GetSessions(taskManager)[withholdingPeer.Ref].IndexTasks[index] = TimeProvider.Current.UtcNow.AddMinutes(-2);
            SendTimer(taskManager);

            var retry = honestPeer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(index, ((GetBlockByIndexPayload)retry.Payload!).IndexStart);
            Assert.IsFalse(GetSessions(taskManager)[withholdingPeer.Ref].IndexTasks.ContainsKey(index));
            Assert.IsTrue(GetSessions(taskManager)[honestPeer.Ref].IndexTasks.ContainsKey(index));
            Assert.AreEqual(1, GetGlobalIndexTasks(taskManager)[index]);
            Assert.AreEqual(1u, GetSessions(taskManager)[withholdingPeer.Ref].BlockTaskTimeouts);
            Assert.AreEqual(0u, GetSessions(taskManager)[honestPeer.Ref].BlockTaskTimeouts);
            withholdingPeer.ExpectNoMsg(TimeSpan.FromMilliseconds(100), CancellationToken.None);
            SendTimer(taskManager);
            Assert.AreEqual(1u, GetSessions(taskManager)[withholdingPeer.Ref].BlockTaskTimeouts);
            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void ExpiredIndexTask_RetriesFormerOwnerWhenNoOtherPeerCanServeIt()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var index = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView) + 1;
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3;

            var peer = RegisterPeer(taskManager, index);
            peer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            GetSessions(taskManager)[peer.Ref].IndexTasks[index] = TimeProvider.Current.UtcNow.AddMinutes(-2);

            SendTimer(taskManager);

            var retry = peer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(index, ((GetBlockByIndexPayload)retry.Payload!).IndexStart);
            Assert.IsTrue(GetSessions(taskManager)[peer.Ref].IndexTasks.ContainsKey(index));
            Assert.AreEqual(1, GetGlobalIndexTasks(taskManager)[index]);
            Assert.AreEqual(1u, GetSessions(taskManager)[peer.Ref].BlockTaskTimeouts);
            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void ExpiredIndexTasks_PreferPeerWithoutTimedOutRequests()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var index = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView) + 1;
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            GetGlobalInvTasks(taskManager)[UInt256.Zero] = 3;

            var firstOwner = RegisterPeer(taskManager, index);
            var secondOwner = RegisterPeer(taskManager, index + 1);
            var honestPeer = RegisterPeer(taskManager, index + 1);
            firstOwner.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            secondOwner.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            GetSessions(taskManager)[firstOwner.Ref].IndexTasks[index] = TimeProvider.Current.UtcNow.AddMinutes(-2);
            GetSessions(taskManager)[secondOwner.Ref].IndexTasks[index + 1] = TimeProvider.Current.UtcNow.AddMinutes(-2);
            SendTimer(taskManager);

            var request = honestPeer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            var payload = (GetBlockByIndexPayload)request.Payload!;
            Assert.AreEqual(index, payload.IndexStart);
            Assert.AreEqual(2, payload.Count);
            Assert.IsTrue(GetSessions(taskManager)[honestPeer.Ref].IndexTasks.ContainsKey(index));
            Assert.IsTrue(GetSessions(taskManager)[honestPeer.Ref].IndexTasks.ContainsKey(index + 1));
            Assert.IsFalse(GetSessions(taskManager)[firstOwner.Ref].IndexTasks.ContainsKey(index));
            Assert.IsFalse(GetSessions(taskManager)[secondOwner.Ref].IndexTasks.ContainsKey(index + 1));
            Assert.AreEqual(1u, GetSessions(taskManager)[firstOwner.Ref].BlockTaskTimeouts);
            Assert.AreEqual(1u, GetSessions(taskManager)[secondOwner.Ref].BlockTaskTimeouts);
            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void RequestTasks_HeaderTasksLimitedToMaxConcurrentAcrossDistinctSessions()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));

            var peers = Enumerable.Range(0, 4).Select(_ => RegisterPeer(taskManager, currentHeight + 10)).ToArray();

            for (int i = 0; i < 3; i++) ExpectGetHeaders(peers[i]);
            ExpectNoGetHeaders(peers[3], "All slots are taken, peer 4 should not get GetHeaders.");
            Assert.AreEqual(3, HeaderRefs(taskManager));
            Assert.IsFalse(HoldsHeaderTask(taskManager, peers[3]));

            for (int i = 0; i < 5; i++) SendTimer(taskManager);
            Assert.AreEqual(3, HeaderRefs(taskManager), "Counter went above the limit.");
            Assert.IsFalse(HoldsHeaderTask(taskManager, peers[3]));
            foreach (var p in peers) ExpectNoGetHeaders(p, "Unexpected GetHeaders.");

            // Once a slot is free the fourth peer can take it
            Sys.Stop(peers[0].Ref);
            AwaitHeaderRefs(taskManager, 2);
            SendTimer(taskManager, throughMailbox: true);
            ExpectGetHeaders(peers[3]);
            Assert.AreEqual(3, HeaderRefs(taskManager));

            foreach (var p in peers.Skip(1)) Sys.Stop(p.Ref);
            AwaitNoHeaderRefs(taskManager);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void NewTasks_MixedKnownAndNewHash_AssignsOnlyTheNewHash()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, height);
            var knownHash = CreateBlock(height + 1).Hash;
            var newHash = CreateBlock(height + 2).Hash;

            peer.Send(taskManager, new TaskManager.NewTasks(InvPayload.Create(InventoryType.Block, knownHash)));
            peer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetData,
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);

            var session = GetSessions(taskManager)[peer.Ref];
            var assignedAt = session.InvTasks[knownHash];

            peer.Send(taskManager, new TaskManager.NewTasks(InvPayload.Create(InventoryType.Block, knownHash, newHash)));
            var getData = peer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetData,
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);
            var inv = (InvPayload)getData.Payload!;

            Assert.AreEqual(InventoryType.Block, inv.Type);
            Assert.AreEqual(1, inv.Hashes.Length);
            Assert.AreEqual(newHash, inv.Hashes[0]);
            Assert.AreEqual(1, GetGlobalInvTasks(taskManager)[knownHash]);
            Assert.AreEqual(1, GetGlobalInvTasks(taskManager)[newHash]);
            Assert.AreEqual(assignedAt, session.InvTasks[knownHash]);
            Assert.IsTrue(session.InvTasks.ContainsKey(newHash));
            Assert.IsFalse(session.AvailableTasks.Contains(knownHash));
            Assert.IsFalse(session.AvailableTasks.Contains(newHash));
            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(100), CancellationToken.None);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void SaturatedBlockTask_ReassignsFreedSlotWithoutExceedingLimit()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var height = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var hash = CreateBlock(height + 1).Hash;
            var announcement = new TaskManager.NewTasks(InvPayload.Create(InventoryType.Block, hash));

            var owners = Enumerable.Range(0, 3).Select(_ => RegisterPeer(taskManager, height)).ToArray();
            foreach (var owner in owners)
            {
                owner.Send(taskManager, announcement);
                owner.FishForMessage<Message>(
                    m => m.Command == MessageCommand.GetData,
                    TimeSpan.FromSeconds(3),
                    cancellationToken: CancellationToken.None);
            }
            Assert.AreEqual(3, GetGlobalInvTasks(taskManager)[hash]);

            var waiter = RegisterPeer(taskManager, height);
            taskManager.Receive(announcement, waiter);
            Assert.AreEqual(3, GetGlobalInvTasks(taskManager)[hash]);
            Assert.IsTrue(GetSessions(taskManager)[waiter.Ref].AvailableTasks.Contains(hash));
            Assert.IsFalse(GetSessions(taskManager)[waiter.Ref].InvTasks.ContainsKey(hash));

            Sys.Stop(owners[0].Ref);
            AwaitAssert(
                () => Assert.AreEqual(2, GetGlobalInvTasks(taskManager)[hash]),
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);

            SendTimer(taskManager, throughMailbox: true);

            var getData = waiter.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetData,
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);
            var inv = (InvPayload)getData.Payload!;
            Assert.AreEqual(InventoryType.Block, inv.Type);
            Assert.AreEqual(1, inv.Hashes.Length);
            Assert.AreEqual(hash, inv.Hashes[0]);
            Assert.AreEqual(3, GetGlobalInvTasks(taskManager)[hash], "A freed slot must be reused, not stacked past the limit.");
            Assert.IsTrue(GetSessions(taskManager)[waiter.Ref].InvTasks.ContainsKey(hash));
            Assert.IsFalse(GetSessions(taskManager)[waiter.Ref].AvailableTasks.Contains(hash));

            foreach (var owner in owners.Skip(1))
                owner.ExpectNoMsg(TimeSpan.FromMilliseconds(100), CancellationToken.None);

            var extra = RegisterPeer(taskManager, height);
            extra.FishForMessage<Message>(
                m => m.Command == MessageCommand.Mempool,
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);
            taskManager.Receive(announcement, extra);
            Assert.AreEqual(3, GetGlobalInvTasks(taskManager)[hash]);
            Assert.IsFalse(GetSessions(taskManager)[extra.Ref].InvTasks.ContainsKey(hash));
            Assert.IsTrue(GetSessions(taskManager)[extra.Ref].AvailableTasks.Contains(hash));
            extra.ExpectNoMsg(TimeSpan.FromMilliseconds(100), CancellationToken.None);

            Sys.Stop(taskManager);
        }

        [TestMethod]
        public void PendingHeaderTask_TimerRequestsASingleBlockBatch()
        {
            using var neoSystem = TestBlockchain.GetSystem();
            var currentHeight = NativeContract.Ledger.CurrentIndex(neoSystem.StoreView);
            var taskManager = ActorOfAsTestActorRef(() => new TaskManager(neoSystem));
            var peer = RegisterPeer(taskManager, currentHeight + 10);

            ExpectGetHeaders(peer);
            Assert.AreEqual(1, HeaderRefs(taskManager));

            SendTimer(taskManager);

            var request = peer.FishForMessage<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex,
                TimeSpan.FromSeconds(3),
                cancellationToken: CancellationToken.None);
            var payload = (GetBlockByIndexPayload)request.Payload!;
            Assert.AreEqual(currentHeight + 1, payload.IndexStart);
            Assert.AreEqual(10, payload.Count);
            Assert.AreEqual(1, HeaderRefs(taskManager));
            Assert.IsTrue(HoldsHeaderTask(taskManager, peer));

            var session = GetSessions(taskManager)[peer.Ref];
            Assert.AreEqual(10, session.IndexTasks.Count);
            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(100), CancellationToken.None);

            SendTimer(taskManager);

            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(100), CancellationToken.None);
            Assert.AreEqual(1, HeaderRefs(taskManager));
            Assert.IsTrue(HoldsHeaderTask(taskManager, peer));
            Assert.AreEqual(10, session.IndexTasks.Count);

            Sys.Stop(taskManager);
        }
    }
}
