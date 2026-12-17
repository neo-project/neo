// Copyright (C) 2015-2026 The Neo Project.
//
// UT_LocalNode_Coverage.cs file belongs to the neo project and is free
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
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;

namespace Neo.UnitTests.Network.P2P
{
    [TestClass]
    public class UT_LocalNode_Coverage : TestKit
    {
        private record TrackConnecting(IPEndPoint Endpoint);

        private record GetPeerState(IPEndPoint Endpoint, IActorRef Connection);

        private record PeerState(bool Connecting, bool Connected);

        private sealed class TestLocalNode(NeoSystem system) : LocalNode(system)
        {
            protected override void OnReceive(object message)
            {
                switch (message)
                {
                    case TrackConnecting track:
                        ConnectingPeers = ConnectingPeers.Add(track.Endpoint);
                        Sender.Tell(true);
                        break;
                    case GetPeerState query:
                        Sender.Tell(new PeerState(ConnectingPeers.Contains(query.Endpoint), ConnectedPeers.ContainsKey(query.Connection)));
                        break;
                    default:
                        base.OnReceive(message);
                        break;
                }
            }

            protected override Props ProtocolProps(object connection, IPEndPoint remote, IPEndPoint local) =>
                Akka.Actor.Props.Create(() => new ConnectionActor());
        }

        private sealed class ConnectionActor : UntypedActor
        {
            protected override void OnReceive(object message) { }
        }

        private sealed class RecordingActor : UntypedActor
        {
            public readonly List<object> Messages = [];

            protected override void OnReceive(object message) => Messages.Add(message);
        }

        [TestMethod]
        public void Peers_Message_AddsUnconnectedPeers()
        {
            // Isolated actor so we do not reconfigure the shared NeoSystem.LocalNode.
            var system = TestBlockchain.GetSystem();
            var localNode = ActorOf(LocalNode.Props(system));
            var sender = CreateTestProbe();

            // MinDesiredConnections = 0 keeps OnTimer from draining UnconnectedPeers.
            sender.Send(localNode, new ChannelsConfig
            {
                Tcp = new IPEndPoint(IPAddress.Loopback, 0),
                MinDesiredConnections = 0,
                MaxConnections = 10,
                MaxConnectionsPerAddress = 3
            });

            var ep = new IPEndPoint(IPAddress.Parse("203.0.113.10"), 20333);
            sender.Send(localNode, new Peer.Peers([ep]));

            sender.Send(localNode, new LocalNode.GetInstance());
            var local = sender.ExpectMsg<LocalNode>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.IsTrue(local.GetUnconnectedPeers().Any(p => p.Equals(ep)));
        }

        [TestMethod]
        public void Peers_Message_RejectsPrivateAndLoopbackAddresses()
        {
            var system = TestBlockchain.GetSystem();
            var localNode = ActorOf(LocalNode.Props(system));
            var sender = CreateTestProbe();
            sender.Send(localNode, new ChannelsConfig
            {
                MinDesiredConnections = 0,
                MaxConnections = 10,
                MaxConnectionsPerAddress = 3
            });

            var rejected = new[]
            {
                "127.0.0.2", "10.0.0.9", "100.64.0.0", "100.127.255.255",
                "::ffff:100.64.1.2",
                "172.16.0.1", "192.168.1.5",
                "169.254.1.1", "0.0.0.0", "::1", "::", "fe80::1",
                "fc00::1", "::ffff:127.0.0.1"
            }.Select(address => new IPEndPoint(IPAddress.Parse(address), 20333)).ToArray();
            var publicPeer = new IPEndPoint(IPAddress.Parse("203.0.113.10"), 20333);
            var publicV6Peer = new IPEndPoint(IPAddress.Parse("2606:4700:4700::1111"), 20333);
            var adjacentPeers = new[] { "100.63.255.255", "100.128.0.0" }
                .Select(address => new IPEndPoint(IPAddress.Parse(address), 20333)).ToArray();
            sender.Send(localNode, new Peer.Peers(rejected.Concat([publicPeer, publicV6Peer]).Concat(adjacentPeers)));

            sender.Send(localNode, new LocalNode.GetInstance());
            var local = sender.ExpectMsg<LocalNode>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            var unconnected = local.GetUnconnectedPeers();
            Assert.IsTrue(unconnected.Contains(publicPeer));
            Assert.IsTrue(unconnected.Contains(publicV6Peer));
            Assert.IsTrue(adjacentPeers.All(unconnected.Contains));
            Assert.IsFalse(rejected.Any(unconnected.Contains));
        }

        [TestMethod]
        [DoNotParallelize]
        public void Peers_Message_RejectsOwnPublicAddress()
        {
            var localAddresses = (HashSet<IPAddress>)typeof(Peer)
                .GetField("s_localAddresses", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var ownAddress = IPAddress.Parse("203.0.113.77");
            Assert.IsTrue(localAddresses.Add(ownAddress));
            try
            {
                var system = TestBlockchain.GetSystem();
                var localNode = ActorOf(LocalNode.Props(system));
                var sender = CreateTestProbe();
                sender.Send(localNode, new ChannelsConfig
                {
                    MinDesiredConnections = 0,
                    MaxConnections = 10,
                    MaxConnectionsPerAddress = 3
                });

                var ownPeer = new IPEndPoint(ownAddress, 20333);
                var otherPeer = new IPEndPoint(IPAddress.Parse("203.0.113.78"), 20333);
                sender.Send(localNode, new Peer.Peers([ownPeer, otherPeer]));
                sender.Send(localNode, new LocalNode.GetInstance());
                var local = sender.ExpectMsg<LocalNode>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
                var unconnected = local.GetUnconnectedPeers();
                Assert.IsFalse(unconnected.Contains(ownPeer));
                Assert.IsTrue(unconnected.Contains(otherPeer));
            }
            finally
            {
                localAddresses.Remove(ownAddress);
            }
        }

        [TestMethod]
        public void Relay_Directly_Message_DoesNotFault()
        {
            var system = TestBlockchain.GetSystem();
            var localNode = ActorOf(LocalNode.Props(system));
            var sender = CreateTestProbe();
            sender.Send(localNode, new ChannelsConfig());

            var inv = InvPayload.Create(InventoryType.TX,
                UInt256.Parse("0x3333333333333333333333333333333333333333333333333333333333333333"));
            sender.Send(localNode, Message.Create(MessageCommand.Inv, inv));
            sender.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void GetInstance_ReturnsLocalNode()
        {
            var system = TestBlockchain.GetSystem();
            var localNode = ActorOf(LocalNode.Props(system));
            var sender = CreateTestProbe();
            sender.Send(localNode, new ChannelsConfig());
            sender.Send(localNode, new LocalNode.GetInstance());
            var local = sender.ExpectMsg<LocalNode>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.IsNotNull(local);
            Assert.IsNotNull(local.Config);
        }

        [TestMethod]
        public void TcpFailureAndTermination_AreProcessedAfterConfiguration()
        {
            var system = TestBlockchain.GetSystem();
            var actor = ActorOf(Props.Create(() => new TestLocalNode(system)));
            var sender = CreateTestProbe();
            var connection = CreateTestProbe();
            var endpoint = new IPEndPoint(IPAddress.Parse("203.0.113.10"), 20333);
            var localEndpoint = new IPEndPoint(IPAddress.Loopback, 20334);
            PeerState ReadState(IActorRef trackedConnection = null)
            {
                sender.Send(actor, new GetPeerState(endpoint, trackedConnection ?? connection.Ref));
                return sender.ExpectMsg<PeerState>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            }

            sender.Send(actor, new TrackConnecting(endpoint));
            sender.ExpectMsg<bool>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            sender.Send(actor, new Tcp.CommandFailed(new Tcp.Connect(endpoint)));
            Assert.IsTrue(ReadState().Connecting);

            sender.Send(actor, new ChannelsConfig { MinDesiredConnections = 0 });
            Assert.IsTrue(SpinWait.SpinUntil(() => !ReadState().Connecting, TimeSpan.FromSeconds(3)),
                "The failed TCP connection should be removed after configuration.");

            sender.Send(actor, new TrackConnecting(endpoint));
            sender.ExpectMsg<bool>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            sender.Send(actor, new Tcp.CommandFailed(new Tcp.Bind(sender.Ref, localEndpoint)));
            Assert.IsTrue(ReadState().Connecting, "A bind failure must not clear a pending connection.");
            sender.Send(actor, new Tcp.CommandFailed(new Tcp.Connect(endpoint)));
            Assert.IsFalse(ReadState().Connecting);

            connection.Send(actor, new Tcp.Connected(endpoint, localEndpoint));
            var registration = connection.ExpectMsg<Tcp.Register>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            Assert.IsTrue(ReadState(registration.Handler).Connected);
            Sys.Stop(registration.Handler);
            Assert.IsTrue(SpinWait.SpinUntil(() => !ReadState(registration.Handler).Connected, TimeSpan.FromSeconds(3)),
                "The terminated connection should be removed after configuration.");
        }

        [TestMethod]
        public void RelayBlock_OnlySendsToPeersBehindTheBlock()
        {
            var system = TestBlockchain.GetSystem();
            var actor = ActorOfAsTestActorRef(() => new LocalNode(system));
            var local = actor.UnderlyingActor;
            var behind = ActorOfAsTestActorRef(() => new RecordingActor());
            var current = ActorOfAsTestActorRef(() => new RecordingActor());
            var connection = CreateTestProbe();
            var remoteActor = ActorOfAsTestActorRef(() => new RemoteNode(system, new LocalNode(system),
                connection.Ref, null!, null!, new ChannelsConfig()));
            var remote = remoteActor.UnderlyingActor;
            Assert.IsTrue(local.RemoteNodes.TryAdd(behind, remote));

            var currentActor = ActorOfAsTestActorRef(() => new RemoteNode(system, new LocalNode(system),
                connection.Ref, null!, null!, new ChannelsConfig()));
            var currentRemote = currentActor.UnderlyingActor;
            typeof(RemoteNode).GetProperty(nameof(RemoteNode.LastBlockIndex))!.SetValue(currentRemote, 1u);
            Assert.IsTrue(local.RemoteNodes.TryAdd(current, currentRemote));

            var block = TestUtils.MakeBlock(null!, UInt256.Zero, 0);
            block.Header.Index = 1;
            actor.Tell(new LocalNode.RelayDirectly(block));

            // TestActorRef handles Tell synchronously, including the relay sent to each recording actor.
            Assert.HasCount(1, behind.UnderlyingActor.Messages);
            Assert.AreSame(block, ((RemoteNode.Relay)behind.UnderlyingActor.Messages[0]).Inventory);
            Assert.IsEmpty(current.UnderlyingActor.Messages);
        }
    }
}
