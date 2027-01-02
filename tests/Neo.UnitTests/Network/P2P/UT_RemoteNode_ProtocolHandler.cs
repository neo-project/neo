// Copyright (C) 2015-2027 The Neo Project.
//
// UT_RemoteNode_ProtocolHandler.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.IO;
using Akka.TestKit;
using Akka.TestKit.MsTest;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Capabilities;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract.Native;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;

namespace Neo.UnitTests.Network.P2P
{
    /// <summary>
    /// Behavioral coverage for <see cref="RemoteNode"/> protocol handling via Akka.TestKit.
    /// Drives framed <see cref="Tcp.Received"/> messages and asserts outbound <see cref="Tcp.Write"/> replies.
    /// </summary>
    [TestClass]
    public class UT_RemoteNode_ProtocolHandler : TestKit
    {
        private static NeoSystem s_system;
        private static uint s_nextNonce = 0xA11CE;

        public UT_RemoteNode_ProtocolHandler()
            : base($"remote-node-mailbox {{ mailbox-type: \"{typeof(RemoteNodeMailbox).AssemblyQualifiedName}\" }}")
        {
        }

        [ClassInitialize]
        public static void TestSetup(TestContext ctx)
        {
            s_system = TestBlockchain.GetSystem();
        }

        private static VersionPayload MakeVersion(uint startHeight = 7, ushort tcpPort = 20333, string userAgent = "ProtocolHandlerUT")
        {
            // Nonce must not equal LocalNode.Nonce or AllowNewConnection rejects the peer.
            var nonce = s_nextNonce++;
            if (nonce == LocalNode.Nonce)
                nonce = s_nextNonce++;

            return new VersionPayload
            {
                UserAgent = userAgent,
                Nonce = nonce,
                Network = TestProtocolSettings.Default.Network,
                Timestamp = 1,
                Version = LocalNode.ProtocolVersion,
                Capabilities =
                [
                    new FullNodeCapability(startHeight),
                    new ServerCapability(NodeCapabilityType.TcpServer, tcpPort)
                ]
            };
        }

        private static VersionPayload MakeVersionWithAgent(string userAgent, uint startHeight = 0)
            => MakeVersion(startHeight, userAgent: userAgent);

        private static Tcp.Received AsReceived(Message message)
        {
            return new Tcp.Received((ByteString)message.ToArray());
        }

        private (TestActorRef<RemoteNode> remote, TestProbe connection) SpawnRemoteNode(NeoSystem system = null, LocalNode localNode = null)
        {
            system ??= s_system;
            var connection = CreateTestProbe("conn");
            var remoteEp = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 20333);
            var localEp = new IPEndPoint(IPAddress.Loopback, 20334);
            var remote = ActorOfAsTestActorRef(() =>
                new RemoteNode(
                    system,
                    localNode ?? new LocalNode(system),
                    connection,
                    remoteEp,
                    localEp,
                    new ChannelsConfig()));
            return (remote, connection);
        }

        /// <summary>
        /// Completes Version/Verack handshake. Leaves the connection ready for post-handshake commands.
        /// Default peer height is 0 so TaskManager only enqueues Mempool (not GetHeaders/GetBlocks).
        /// </summary>
        private void CompleteHandshake(
            TestActorRef<RemoteNode> remote,
            TestProbe connection,
            uint startHeight = 0,
            TestProbe sender = null)
        {
            sender ??= CreateTestProbe();
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Version, MakeVersion(startHeight))));

            // Remote replies with Verack via Tcp.Write (ack token is Connection.Ack).
            connection.ExpectMsg<Tcp.Write>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            // Re-enable outbound queue (Tcp layer would normally deliver this ack).
            sender.Send(remote, Connection.Ack.Instance);

            // Peer sends Verack to finish handshake.
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Verack)));

            Assert.IsNotNull(remote.UnderlyingActor.Version);
            Assert.IsTrue(remote.UnderlyingActor.IsFullNode);
            Assert.AreEqual(startHeight, remote.UnderlyingActor.LastBlockIndex);

            // OnVerack → TaskManager.Register → RequestTasks may Tell Mempool/GetHeaders/GetBlocks
            // back to this RemoteNode (cross NeoSystem actor system). Drain those first.
            DrainTaskManagerOutbound(remote, connection, sender);
        }

        /// <summary>
        /// Consumes outbound Tcp.Write frames produced by TaskManager after Register, acking each.
        /// Bounded loop + fixed idle wait (no <c>while (true)</c>).
        /// </summary>
        private static void DrainTaskManagerOutbound(
            TestActorRef<RemoteNode> remote,
            TestProbe connection,
            TestProbe sender,
            TimeSpan? quiet = null,
            int maxMessages = 32)
        {
            var idle = quiet ?? TimeSpan.FromMilliseconds(400);
            for (var i = 0; i < maxMessages; i++)
            {
                var next = connection.ReceiveOne(idle);
                if (next is null) return;
                if (next is Tcp.Write)
                {
                    sender.Send(remote, Connection.Ack.Instance);
                    continue;
                }
                // Unexpected non-Write; put back is not supported — fail loudly.
                Assert.Fail($"Unexpected message while draining TaskManager outbound: {next.GetType().Name}");
            }
            Assert.Fail($"Drained {maxMessages} outbound messages without a quiet period; possible runaway TaskManager traffic.");
        }

        /// <summary>
        /// Waits for an outbound wire message with the given command, acking intermediate writes
        /// (TaskManager noise or queue siblings).
        /// </summary>
        private static Message ExpectOutboundCommand(
            TestActorRef<RemoteNode> remote,
            TestProbe connection,
            TestProbe sender,
            MessageCommand command,
            TimeSpan? timeout = null)
        {
            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(3));
            while (DateTime.UtcNow < deadline)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
                var next = connection.ReceiveOne(remaining);
                Assert.IsNotNull(next, $"Timed out waiting for outbound {command}");
                Assert.IsInstanceOfType<Tcp.Write>(next);
                var write = (Tcp.Write)next;
                sender.Send(remote, Connection.Ack.Instance);
                var msg = ParseOutbound(write);
                if (msg.Command == command)
                    return msg;
            }
            Assert.Fail($"Timed out waiting for outbound {command}");
            return null;
        }

        private static Message ParseOutbound(Tcp.Write write)
        {
            var length = Message.TryDeserialize(write.Data, out var msg);
            Assert.IsTrue(length > 0, "Outbound Tcp.Write did not contain a parseable Message");
            Assert.IsNotNull(msg);
            return msg;
        }

        [TestMethod]
        public void Handshake_Version_SetsCapabilities_And_SendsVerack()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Version, MakeVersion(42, 10333))));
            var write = connection.ExpectMsg<Tcp.Write>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            var reply = ParseOutbound(write);
            Assert.AreEqual(MessageCommand.Verack, reply.Command);

            Assert.IsTrue(remote.UnderlyingActor.IsFullNode);
            Assert.AreEqual(42u, remote.UnderlyingActor.LastBlockIndex);
            Assert.AreEqual(10333, remote.UnderlyingActor.ListenerTcpPort);
        }

        [TestMethod]
        public void AfterHandshake_Ping_RepliesWithPong_AndUpdatesLastBlockIndex()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);

            const uint peerHeight = 99;
            const uint nonce = 0xC0FFEE;
            sender.Send(remote, AsReceived(Message.Create(
                MessageCommand.Ping,
                PingPayload.Create(peerHeight, nonce))));

            var pong = ExpectOutboundCommand(remote, connection, sender, MessageCommand.Pong);
            var payload = (PingPayload)pong.Payload;
            Assert.AreEqual(nonce, payload.Nonce);
            Assert.AreEqual(peerHeight, remote.UnderlyingActor.LastBlockIndex);
        }

        [TestMethod]
        public void AfterHandshake_Pong_UpdatesLastBlockIndex_WithoutWrite()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);

            sender.Send(remote, AsReceived(Message.Create(
                MessageCommand.Pong,
                PingPayload.Create(55, 1))));

            connection.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
            Assert.AreEqual(55u, remote.UnderlyingActor.LastBlockIndex);
        }

        [TestMethod]
        public void MessageReceived_ReturningFalse_StopsProtocolHandling()
        {
            // MessageReceived is static and shared by every RemoteNode in the process.
            // Scope the short-circuit to this test's Version only so other nodes (or residual
            // actors) are not blocked and we do not count unrelated traffic.
            const string marker = "UT-MessageReceived-ShortCircuit";
            var intercepted = 0;
            MessageReceivedHandler handler = (_, msg) =>
            {
                if (msg.Command == MessageCommand.Version
                    && msg.Payload is VersionPayload vp
                    && vp.UserAgent == marker)
                {
                    intercepted++;
                    return false; // stop OnMessage for this Version only
                }
                return true;
            };
            RemoteNode.MessageReceived += handler;
            try
            {
                var (remote, connection) = SpawnRemoteNode();
                var sender = CreateTestProbe();
                var version = MakeVersion();
                version.UserAgent = marker;
                sender.Send(remote, AsReceived(Message.Create(MessageCommand.Version, version)));

                connection.ExpectNoMsg(TimeSpan.FromMilliseconds(400), cancellationToken: CancellationToken.None);
                Assert.IsNull(remote.UnderlyingActor.Version);
                Assert.AreEqual(1, intercepted);
            }
            finally
            {
                RemoteNode.MessageReceived -= handler;
            }
        }

        [TestMethod]
        public void MessageReceived_ReturningTrue_IsInvoked_AndAllowsHandshake()
        {
            // Scope observation to this handshake's UserAgent so static-event noise is ignored.
            // Verack has no payload, so it cannot be attributed safely on the process-wide event;
            // count only the uniquely marked Version, and prove handshake via actor state.
            const string marker = "UT-MessageReceived-Allow";
            var versionSeen = 0;
            MessageReceivedHandler handler = (system, msg) =>
            {
                if (!ReferenceEquals(system, s_system))
                    return true;
                if (msg.Command == MessageCommand.Version
                    && msg.Payload is VersionPayload vp
                    && vp.UserAgent == marker)
                {
                    versionSeen++;
                }
                return true;
            };
            RemoteNode.MessageReceived += handler;
            try
            {
                var (remote, connection) = SpawnRemoteNode();
                var sender = CreateTestProbe();
                // Handshake with a unique UserAgent so Version is attributable to this test.
                sender.Send(remote, AsReceived(Message.Create(MessageCommand.Version, MakeVersionWithAgent(marker))));
                connection.ExpectMsg<Tcp.Write>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
                sender.Send(remote, Connection.Ack.Instance);
                sender.Send(remote, AsReceived(Message.Create(MessageCommand.Verack)));
                DrainTaskManagerOutbound(remote, connection, sender);

                Assert.IsNotNull(remote.UnderlyingActor.Version);
                Assert.AreEqual(marker, remote.UnderlyingActor.Version.UserAgent);
                Assert.AreEqual(1, versionSeen);
            }
            finally
            {
                RemoteNode.MessageReceived -= handler;
            }
        }

        [TestMethod]
        public void AfterHandshake_GetHeaders_FromGenesis_ReturnsHeaders()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);

            sender.Send(remote, AsReceived(Message.Create(
                MessageCommand.GetHeaders,
                GetBlockByIndexPayload.Create(0, 1))));

            var msg = ExpectOutboundCommand(remote, connection, sender, MessageCommand.Headers);
            var headers = (HeadersPayload)msg.Payload;
            Assert.IsTrue(headers.Headers.Length >= 1);
            Assert.AreEqual(0u, headers.Headers[0].Index);
        }

        [TestMethod]
        public void AfterHandshake_GetHeaders_PrefersPersistedOverCachedHeader()
        {
            using var system = new TestBlockchain.TestNeoSystem(TestProtocolSettings.Default);
            var connection = CreateTestProbe("conn");
            var sender = CreateTestProbe();
            var remote = ActorOfAsTestActorRef(() =>
                new RemoteNode(
                    system,
                    new LocalNode(system),
                    connection,
                    new IPEndPoint(IPAddress.Parse("192.0.2.10"), 20333),
                    new IPEndPoint(IPAddress.Loopback, 20334),
                    new ChannelsConfig()));
            CompleteHandshake(remote, connection, sender: sender);

            var persistedGenesis = NativeContract.Ledger.GetHeader(system.StoreView, 0)!;
            var cachedAtPersistedHeight = new Header
            {
                Version = persistedGenesis.Version,
                PrevHash = persistedGenesis.PrevHash,
                MerkleRoot = persistedGenesis.MerkleRoot,
                Timestamp = persistedGenesis.Timestamp,
                Nonce = persistedGenesis.Nonce,
                Index = persistedGenesis.Index,
                PrimaryIndex = persistedGenesis.PrimaryIndex,
                NextConsensus = persistedGenesis.NextConsensus,
                Witness = new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }
            };
            var validCachedAhead = new Header
            {
                Index = 1,
                PrevHash = persistedGenesis.Hash,
                Timestamp = persistedGenesis.Timestamp + 1000,
                Nonce = 1,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript] }
            };
            var oversizedCachedAhead = new Header
            {
                Index = 2,
                PrevHash = validCachedAhead.Hash,
                Timestamp = persistedGenesis.Timestamp + 2000,
                Nonce = 2,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }
            };
            system.HeaderCache.Add(cachedAtPersistedHeight);
            system.HeaderCache.Add(validCachedAhead);
            system.HeaderCache.Add(oversizedCachedAhead);
            Assert.IsTrue(system.HeaderCache[0]!.Witness.ExceedsLegacyScriptLimits());

            sender.Send(remote, AsReceived(Message.Create(
                MessageCommand.GetHeaders,
                GetBlockByIndexPayload.Create(0, 5))));

            var msg = ExpectOutboundCommand(remote, connection, sender, MessageCommand.Headers);
            var headers = (HeadersPayload)msg.Payload;
            Assert.HasCount(2, headers.Headers);
            Assert.AreEqual(0u, headers.Headers[0].Index);
            Assert.AreEqual(persistedGenesis.Hash, headers.Headers[0].Hash);
            Assert.AreEqual(persistedGenesis.Witness, headers.Headers[0].Witness);
            Assert.IsFalse(headers.Headers[0].Witness.ExceedsLegacyScriptLimits());
            Assert.AreEqual(1u, headers.Headers[1].Index);
            Assert.AreEqual(validCachedAhead.Hash, headers.Headers[1].Hash);
            Assert.AreEqual(validCachedAhead.Witness, headers.Headers[1].Witness);
        }

        [TestMethod]
        public void AfterHandshake_GetHeaders_OmitsCachedHeaderOverLegacyLimitsBeforeIara()
        {
            using var system = new TestBlockchain.TestNeoSystem(TestProtocolSettings.Default);
            var connection = CreateTestProbe("conn");
            var sender = CreateTestProbe();
            var remote = ActorOfAsTestActorRef(() =>
                new RemoteNode(
                    system,
                    new LocalNode(system),
                    connection,
                    new IPEndPoint(IPAddress.Parse("192.0.2.10"), 20333),
                    new IPEndPoint(IPAddress.Loopback, 20334),
                    new ChannelsConfig()));
            CompleteHandshake(remote, connection, sender: sender);

            var genesis = system.GenesisBlock;
            var cached = new Header
            {
                Index = 1,
                PrevHash = genesis.Hash,
                Timestamp = genesis.Timestamp + 1000,
                Nonce = 1,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }
            };
            system.HeaderCache.Add(cached);

            sender.Send(remote, AsReceived(Message.Create(
                MessageCommand.GetHeaders,
                GetBlockByIndexPayload.Create(0, 5))));

            var msg = ExpectOutboundCommand(remote, connection, sender, MessageCommand.Headers);
            var headers = (HeadersPayload)msg.Payload;
            Assert.HasCount(1, headers.Headers);
            Assert.AreEqual(0u, headers.Headers[0].Index);
        }

        [TestMethod]
        public void AfterHandshake_GetHeaders_ServesCachedHeaderOverLegacyLimitsWhenIaraActive()
        {
            using var system = new TestBlockchain.TestNeoSystem(TestProtocolSettings.Default);
            using (var snapshot = system.GetSnapshotCache())
            {
                snapshot.Add(
                    Neo.SmartContract.StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                    new Neo.SmartContract.StorageItem(0u));
                snapshot.Commit();
            }

            var connection = CreateTestProbe("conn");
            var sender = CreateTestProbe();
            var remote = ActorOfAsTestActorRef(() =>
                new RemoteNode(
                    system,
                    new LocalNode(system),
                    connection,
                    new IPEndPoint(IPAddress.Parse("192.0.2.10"), 20333),
                    new IPEndPoint(IPAddress.Loopback, 20334),
                    new ChannelsConfig()));
            CompleteHandshake(remote, connection, sender: sender);

            var genesis = system.GenesisBlock;
            var cached = new Header
            {
                Index = 1,
                PrevHash = genesis.Hash,
                Timestamp = genesis.Timestamp + 1000,
                Nonce = 1,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }
            };
            system.HeaderCache.Add(cached);

            sender.Send(remote, AsReceived(Message.Create(
                MessageCommand.GetHeaders,
                GetBlockByIndexPayload.Create(0, 5))));

            var msg = ExpectOutboundCommand(remote, connection, sender, MessageCommand.Headers);
            var headers = (HeadersPayload)msg.Payload;
            Assert.HasCount(2, headers.Headers);
            Assert.AreEqual(0u, headers.Headers[0].Index);
            Assert.AreEqual(1u, headers.Headers[1].Index);
        }

        [TestMethod]
        public void AfterHandshake_Addr_AcceptsOneRequestedListWithTcpEndpoints()
        {
            using var system = TestBlockchain.GetSystem();
            var (remote, connection) = SpawnRemoteNode(system);
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);
            var tcp = new ServerCapability(NodeCapabilityType.TcpServer, 20333);
            var wanted = NetworkAddressWithTime.Create(IPAddress.Parse("203.0.113.1"), 1, tcp);
            var noPort = NetworkAddressWithTime.Create(IPAddress.Parse("203.0.113.2"), 1);
            var extra = NetworkAddressWithTime.Create(IPAddress.Parse("203.0.113.3"), 1, tcp);

            sender.Send(remote, Message.Create(MessageCommand.GetAddr));
            ExpectOutboundCommand(remote, connection, sender, MessageCommand.GetAddr);
            remote.Receive(AsReceived(Message.Create(MessageCommand.Addr, AddrPayload.Create(wanted, noPort))), sender.Ref);
            remote.Receive(AsReceived(Message.Create(MessageCommand.Addr, AddrPayload.Create(extra))), sender.Ref);

            // The local node stashes addresses until configured. Keep discovery offline.
            sender.Send(system.LocalNode, new ChannelsConfig { MinDesiredConnections = 0 });
            sender.Send(system.LocalNode, new LocalNode.GetInstance());
            var local = sender.ExpectMsg<LocalNode>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(wanted.EndPoint, local.GetUnconnectedPeers().Single());
        }

        [TestMethod]
        public void AfterHandshake_TransactionFilter_AppliesToRelayAndDirectSend()
        {
            using var system = TestBlockchain.GetSystem();
            var local = ActorOfAsTestActorRef(() => new LocalNode(system));
            var (remote, connection) = SpawnRemoteNode(system, local.UnderlyingActor);
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            var filter = new BloomFilter(256, 2, 1);
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.FilterLoad, FilterLoadPayload.Create(filter))));
            local.Tell(new LocalNode.RelayDirectly(tx));
            local.Tell(new LocalNode.SendDirectly(tx));

            // A pong must be the first frame because neither filtered message should be sent.
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Ping, PingPayload.Create(0))));
            var first = connection.ExpectMsg<Tcp.Write>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.AreEqual(MessageCommand.Pong, ParseOutbound(first).Command);
            sender.Send(remote, Connection.Ack.Instance);

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.FilterClear)));
            local.Tell(new LocalNode.RelayDirectly(tx));
            var inv = (InvPayload)ExpectOutboundCommand(remote, connection, sender, MessageCommand.Inv).Payload;
            Assert.AreEqual(InventoryType.TX, inv.Type);
            Assert.AreEqual(tx.Hash, inv.Hashes.Single());

            local.Tell(new LocalNode.SendDirectly(tx));
            var reply = ExpectOutboundCommand(remote, connection, sender, MessageCommand.Transaction);
            Assert.AreEqual(tx.Hash, ((Transaction)reply.Payload).Hash);
        }

        [TestMethod]
        [DataRow(MessageCommand.GetData)]
        [DataRow(MessageCommand.GetBlockByIndex)]
        public void AfterHandshake_FilteredBlockRequest_ReturnsMerkleBlock(MessageCommand command)
        {
            using var system = TestBlockchain.GetSystem();
            var (remote, connection) = SpawnRemoteNode(system);
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);
            var filter = new BloomFilter(256, 2, 1);
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.FilterLoad, FilterLoadPayload.Create(filter))));
            var request = command == MessageCommand.GetData
                ? Message.Create(command, InvPayload.Create(InventoryType.Block, system.GenesisBlock.Hash))
                : Message.Create(command, GetBlockByIndexPayload.Create(0, 1));

            sender.Send(remote, AsReceived(request));
            var reply = ExpectOutboundCommand(remote, connection, sender, MessageCommand.MerkleBlock);
            var proof = (MerkleBlockPayload)reply.Payload;
            Assert.AreEqual(system.GenesisBlock.Hash, proof.Header.Hash);
            Assert.AreEqual(system.GenesisBlock.Transactions.Length, proof.TxCount);
        }

        [TestMethod]
        public void ConnectionClosed_RemovesRemoteNode()
        {
            using var system = TestBlockchain.GetSystem();
            var local = ActorOfAsTestActorRef(() => new LocalNode(system));
            var (remote, connection) = SpawnRemoteNode(system, local.UnderlyingActor);
            Assert.AreSame(remote.UnderlyingActor, local.UnderlyingActor.GetRemoteNodes().Single());

            connection.Send(remote, new Tcp.ConnectionClosed());
            connection.ExpectMsg<Tcp.Close>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.IsEmpty(local.UnderlyingActor.GetRemoteNodes());
        }

        [TestMethod]
        public void AfterHandshake_Relay_AdvertisesAndServesCachedPayload()
        {
            using var system = TestBlockchain.GetSystem();
            var (remote, connection) = SpawnRemoteNode(system);
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);
            var payload = new ExtensiblePayload
            {
                Category = "test",
                ValidBlockEnd = 1,
                Sender = Witness.Empty.ScriptHash,
                Witness = Witness.Empty
            };
            system.RelayCache.Add(payload);

            sender.Send(remote, new RemoteNode.Relay(payload));
            var inv = (InvPayload)ExpectOutboundCommand(remote, connection, sender, MessageCommand.Inv).Payload;
            Assert.AreEqual(InventoryType.Extensible, inv.Type);
            Assert.AreSequenceEqual(new[] { payload.Hash }, inv.Hashes);

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.GetData, inv)));
            var reply = ExpectOutboundCommand(remote, connection, sender, MessageCommand.Extensible);
            Assert.AreEqual(payload.Hash, ((ExtensiblePayload)reply.Payload).Hash);
        }

        [TestMethod]
        [DataRow(InventoryType.Block)]
        [DataRow(InventoryType.Extensible)]
        public void AfterHandshake_Inv_RequestsOnlyUnknownInventory(InventoryType type)
        {
            using var system = TestBlockchain.GetSystem();
            var (remote, connection) = SpawnRemoteNode(system);
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);
            var inv = type == InventoryType.Block
                ? InvPayload.Create(type, system.GenesisBlock.Hash, UInt256.Zero)
                : InvPayload.Create(type, UInt256.Zero);

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Inv, inv)));
            var request = (InvPayload)ExpectOutboundCommand(remote, connection, sender, MessageCommand.GetData).Payload;
            Assert.AreEqual(type, request.Type);
            Assert.AreSequenceEqual(new[] { UInt256.Zero }, request.Hashes);
        }

        [TestMethod]
        public void AfterHandshake_GetData_MissingTx_SendsNotFound()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);

            var missing = new UInt256(Crypto.Hash256(new byte[] { 1, 2, 3, 4 }));
            sender.Send(remote, AsReceived(Message.Create(
                MessageCommand.GetData,
                InvPayload.Create(InventoryType.TX, missing))));

            var msg = ExpectOutboundCommand(remote, connection, sender, MessageCommand.NotFound);
            var inv = (InvPayload)msg.Payload;
            Assert.AreEqual(InventoryType.TX, inv.Type);
            Assert.HasCount(1, inv.Hashes);
            Assert.AreEqual(missing, inv.Hashes[0]);
        }

        private sealed class PoolTransaction : Transaction
        {
            public override VerifyResult VerifyStateDependent(ProtocolSettings settings, DataCache snapshot,
                TransactionVerificationContext context, IEnumerable<Transaction> conflictsList) => VerifyResult.Succeed;
        }

        [TestMethod]
        public void AfterHandshake_Mempool_SendsVerifiedHashesInGroups()
        {
            using var system = TestBlockchain.GetSystem();
            using var snapshot = system.GetSnapshotCache();
            var expected = new UInt256[InvPayload.MaxHashesCount + 1];
            for (int i = 0; i < expected.Length; i++)
            {
                var tx = new PoolTransaction
                {
                    Nonce = (uint)i,
                    Signers = [new Signer { Account = UInt160.Zero }],
                    Attributes = [],
                    Witnesses = [Witness.Empty],
                    Script = new byte[] { 0x40 }
                };
                Assert.AreEqual(VerifyResult.Succeed, system.MemPool.TryAdd(tx, snapshot));
                expected[i] = tx.Hash;
            }

            var (remote, connection) = SpawnRemoteNode(system);
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Mempool)));

            var first = (InvPayload)ExpectOutboundCommand(remote, connection, sender, MessageCommand.Inv).Payload;
            var second = (InvPayload)ExpectOutboundCommand(remote, connection, sender, MessageCommand.Inv).Payload;
            Assert.AreEqual(InventoryType.TX, first.Type);
            Assert.AreEqual(InventoryType.TX, second.Type);
            Assert.AreSequenceEqual(expected[..InvPayload.MaxHashesCount], first.Hashes);
            Assert.AreSequenceEqual(expected[InvPayload.MaxHashesCount..], second.Hashes);
        }

        [TestMethod]
        public void AfterHandshake_Mempool_WithEmptyPool_SendsNoInv()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);

            // TaskManager may already have marked MempoolSent during drain; peer-initiated Mempool
            // with an empty pool still produces no Inv writes.
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Mempool)));
            connection.ExpectNoMsg(TimeSpan.FromMilliseconds(400), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void AfterHandshake_FilterLoad_And_FilterClear_DoNotThrow()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);

            var filter = new BloomFilter(256, 2, 0xDEADBEEF);
            sender.Send(remote, AsReceived(Message.Create(
                MessageCommand.FilterLoad,
                FilterLoadPayload.Create(filter))));
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.FilterClear)));
            sender.Send(remote, AsReceived(Message.Create(
                MessageCommand.FilterAdd,
                new FilterAddPayload { Data = new byte[] { 9, 9, 9 } })));

            // Filter ops have no direct wire reply; ensure actor stays alive (no unexpected write).
            connection.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
            Assert.IsNotNull(remote.UnderlyingActor.Version);
        }

        [TestMethod]
        public void AfterHandshake_DuplicateVersion_IsProtocolViolation()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);

            // Second Version after handshake throws ProtocolViolationException inside OnMessage;
            // Connection.OnReceived catches Exception and Disconnect(true) → Tcp.Abort.
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Version, MakeVersion())));
            connection.ExpectMsg<Tcp.Abort>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void AfterHandshake_TrailingPayloadBytes_DisconnectsPeer()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);

            var buffer = Message.Create(MessageCommand.Ping, PingPayload.Create(1)).ToArray();
            Array.Resize(ref buffer, buffer.Length + 1);
            buffer[2]++;

            sender.Send(remote, new Tcp.Received((ByteString)buffer));
            connection.ExpectMsg<Tcp.Abort>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void AfterHandshake_BlockAskedForAgain_IsAcceptedOnceMore()
        {
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender: sender);

            var results = CreateTestProbe();
            s_system.ActorSystem.EventStream.Subscribe(results.Ref, typeof(Blockchain.RelayResult));

            // The genesis block is known to the chain, so relaying it yields a result without persisting anything.
            var block = NativeContract.Ledger.GetBlock(s_system.StoreView, 0);
            Assert.IsNotNull(block);

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Block, block)));
            results.FishForMessage(m => m is Blockchain.RelayResult, TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);

            // A copy that was already received is dropped: the hash of a block leaves its witness out,
            // so the copy a node sends again is another witness of the same block.
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Block, block)));
            results.ExpectNoMsg(TimeSpan.FromMilliseconds(400), cancellationToken: CancellationToken.None);

            // The node is asked for the block again: one more copy of it is accepted, and verified.
            remote.Tell(new RemoteNode.ExpectRepeat(block.Hash));
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Block, block)));
            results.FishForMessage(m => m is Blockchain.RelayResult, TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);

            // One more copy only.
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Block, block)));
            results.ExpectNoMsg(TimeSpan.FromMilliseconds(400), cancellationToken: CancellationToken.None);
        }
    }
}
