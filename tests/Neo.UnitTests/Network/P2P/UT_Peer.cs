// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Peer.cs file belongs to the neo project and is free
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
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;

namespace Neo.UnitTests.Network.P2P
{
    [TestClass]
    public class UT_Peer : TestKit
    {
        private record AdvanceClock(TimeSpan Delta);
        private record GetSnapshot;
        private record AddConnected(IActorRef Connection, IPEndPoint Endpoint);

        private record PeerSnapshot(
            IPEndPoint[] Unconnected,
            IPEndPoint[] Connecting,
            int BackoffCount,
            int OverflowBackoffCount,
            int NeedMorePeersCalls,
            IPEndPoint[] Dialed);

        private sealed class TestPeer(DateTimeOffset initialUtc) : Peer
        {
            private DateTimeOffset _utcNow = initialUtc;
            private readonly List<IPEndPoint> _dialed = [];
            private int _needMorePeersCalls;

            internal override DateTimeOffset GetUtcNow() => _utcNow;

            internal override void SendTcpConnect(IPEndPoint endPoint) => _dialed.Add(endPoint);

            internal override ICancelable ScheduleTimer() => new Cancelable(Context.System.Scheduler);

            protected override void NeedMorePeers(int count) => _needMorePeersCalls++;

            protected override Props ProtocolProps(object connection, IPEndPoint remote, IPEndPoint local) =>
                Akka.Actor.Props.Create(() => new DummyConnectionActor());

            protected override void OnReceive(object message)
            {
                switch (message)
                {
                    case AdvanceClock advance:
                        _utcNow += advance.Delta;
                        break;
                    case GetSnapshot:
                        Sender.Tell(new PeerSnapshot(
                            UnconnectedPeers.ToArray(),
                            ConnectingPeers.ToArray(),
                            BackoffCount,
                            OverflowBackoffCount,
                            _needMorePeersCalls,
                            _dialed.ToArray()));
                        break;
                    case AddConnected add:
                        ConnectedPeers.TryAdd(add.Connection, add.Endpoint);
                        Sender.Tell(true);
                        break;
                    default:
                        base.OnReceive(message);
                        break;
                }
            }
        }

        private sealed class DummyConnectionActor : UntypedActor
        {
            protected override void OnReceive(object message) { }
        }

        private (IActorRef Peer, Akka.TestKit.TestProbe Probe) CreatePeer(
            int minDesiredConnections = 10,
            int maxConnections = 40,
            int maxConnectionsPerAddress = 3)
        {
            var initialUtc = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
            var peer = ActorOf(Props.Create(() => new TestPeer(initialUtc)));
            var probe = CreateTestProbe();
            probe.Send(peer, new ChannelsConfig
            {
                MinDesiredConnections = minDesiredConnections,
                MaxConnections = maxConnections,
                MaxConnectionsPerAddress = maxConnectionsPerAddress
            });
            return (peer, probe);
        }

        private static PeerSnapshot ReadSnapshot(IActorRef peer, Akka.TestKit.TestProbe probe)
        {
            probe.Send(peer, new GetSnapshot());
            return probe.ExpectMsg<PeerSnapshot>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void TransientFailure_RetriesWithExponentialBackoff_AndClearsOnConnect()
        {
            var (peer, probe) = CreatePeer();
            var ep = new IPEndPoint(IPAddress.Parse("203.0.113.10"), 20333);

            probe.Send(peer, new Peer.Peers([ep]));
            probe.Send(peer, new Peer.Timer());

            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(1, snap.Dialed.Length);
            Assert.AreEqual(ep, snap.Dialed[0]);
            Assert.AreEqual(0, snap.Unconnected.Length);

            // Attempt 1 fails -> next retry due after 15s.
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));
            snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(0, snap.Connecting.Length);
            Assert.AreEqual(0, snap.Unconnected.Length);
            Assert.AreEqual(1, snap.BackoffCount);

            // Too early (14s) -> no retry.
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(14)));
            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(1, ReadSnapshot(peer, probe).Dialed.Length);

            // Due at 15s -> retry #1.
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(1)));
            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(2, ReadSnapshot(peer, probe).Dialed.Length);

            // Retry #1 fails -> next retry due after 30s.
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(29)));
            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(2, ReadSnapshot(peer, probe).Dialed.Length);

            // Due at +30s -> retry #2 succeeds.
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(1)));
            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(3, ReadSnapshot(peer, probe).Dialed.Length);

            var connectionProbe = CreateTestProbe();
            connectionProbe.Send(peer, new Tcp.Connected(ep, new IPEndPoint(IPAddress.Loopback, 20334)));
            connectionProbe.ExpectMsg<Tcp.Register>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(0, snap.BackoffCount);
            Assert.AreEqual(0, snap.Connecting.Length);
        }

        [TestMethod]
        public void RepeatedFailures_StopAfterMaxRetries_AndSuppressAddrGossipUntilCooldownExpires()
        {
            var (peer, probe) = CreatePeer();
            var ep = new IPEndPoint(IPAddress.Parse("203.0.113.11"), 20333);
            var mappedEp = new IPEndPoint(ep.Address.MapToIPv6(), ep.Port);

            probe.Send(peer, new Peer.Peers([ep]));
            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(1, ReadSnapshot(peer, probe).Dialed.Length);

            // Fail initial attempt + 3 retries (15s, 30s, 60s).
            var delays = new[] { 15, 30, 60 };
            for (int i = 0; i < delays.Length; i++)
            {
                probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));
                probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(delays[i])));
                probe.Send(peer, new Peer.Timer());
                Assert.AreEqual(i + 2, ReadSnapshot(peer, probe).Dialed.Length);
            }

            // Final retry fails -> enters 10-minute cooldown with no automatic retries.
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));
            probe.Send(peer, new AdvanceClock(TimeSpan.FromMinutes(5)));
            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(4, ReadSnapshot(peer, probe).Dialed.Length);

            // Addr gossip (both IPv4 and IPv4-mapped IPv6) must be ignored during cooldown.
            probe.Send(peer, new Peer.Peers([ep, mappedEp]));
            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(0, snap.Unconnected.Length);
            Assert.AreEqual(1, snap.BackoffCount);

            // Still suppressed at 9m59s.
            probe.Send(peer, new AdvanceClock(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59)));
            probe.Send(peer, new Peer.Peers([ep]));
            Assert.AreEqual(0, ReadSnapshot(peer, probe).Unconnected.Length);

            // Cooldown expires at 10m -> endpoint can be discovered and dialed again.
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(1)));
            probe.Send(peer, new Peer.Peers([ep]));
            snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(1, snap.Unconnected.Length);
            Assert.AreEqual(0, snap.BackoffCount);

            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(5, ReadSnapshot(peer, probe).Dialed.Length);
        }

        [TestMethod]
        public void FailedPeers_DoNotStarveNeedMorePeersDiscovery_AndFreshPeersHavePriority()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 1);
            var failedEp = new IPEndPoint(IPAddress.Parse("203.0.113.12"), 20333);
            var freshEp = new IPEndPoint(IPAddress.Parse("203.0.113.13"), 20333);

            probe.Send(peer, new Peer.Peers([failedEp]));
            probe.Send(peer, new Peer.Timer());
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(failedEp)));

            // UnconnectedPeers is empty, so OnTimer must call NeedMorePeers even while failedEp is in backoff.
            probe.Send(peer, new Peer.Timer());
            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(1, snap.NeedMorePeersCalls);
            Assert.AreEqual(0, snap.Unconnected.Length);

            // Advance until failedEp is due, then add a fresh peer: fresh peer must be picked first.
            probe.Send(peer, new AdvanceClock(Peer.RetryBaseDelay));
            probe.Send(peer, new Peer.Peers([freshEp]));
            probe.Send(peer, new Peer.Timer());

            snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(2, snap.Dialed.Length);
            Assert.AreEqual(freshEp, snap.Dialed[1]);
        }

        [TestMethod]
        public void MultipleDueRetries_DialEarliestDueFirstWithinRemainingCapacity()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 1);
            var earlierEp = new IPEndPoint(IPAddress.Parse("203.0.113.14"), 20333);
            var laterEp = new IPEndPoint(IPAddress.Parse("203.0.113.15"), 20333);

            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(earlierEp)));
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(5)));
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(laterEp)));

            // Both are due at t = 25s, but MinDesiredConnections = 1 so earlierEp must be dialed first.
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(20)));
            probe.Send(peer, new Peer.Timer());

            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(1, snap.Dialed.Length);
            Assert.AreEqual(earlierEp, snap.Dialed[0]);
        }

        [TestMethod]
        public void BackoffTable_IsBounded_AndRetainsSuppressedDeadPeerUnderFlood()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 0);
            var deadEp = new IPEndPoint(IPAddress.Parse("203.0.113.20"), 20333);

            // Exhaust retries so deadEp enters the 10-minute cooldown.
            for (int i = 0; i <= Peer.MaxConnectionRetries; i++)
                probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(deadEp)));

            // Flood MaxBackoffEntries single-strike failures (shorter 5m15s expiry).
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(1)));
            for (int i = 0; i < Peer.MaxBackoffEntries + 25; i++)
            {
                var ip = new IPAddress(new byte[] { 198, 51, (byte)(i / 250), (byte)(i % 250 + 1) });
                var floodEp = new IPEndPoint(ip, 20333);
                probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(floodEp)));
            }

            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(Peer.MaxBackoffEntries, snap.BackoffCount);

            // The suppressed dead peer must still be blocked from Addr gossip.
            probe.Send(peer, new Peer.Peers([deadEp]));
            Assert.AreEqual(0, ReadSnapshot(peer, probe).Unconnected.Length);
        }

        [TestMethod]
        public void BackoffTableFullOfSuppressedPeers_DoesNotEvictForShorterSingleStrike()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 0);
            var firstDeadEp = new IPEndPoint(IPAddress.Parse("198.51.0.1"), 20333);

            // Fill all MaxBackoffEntries slots with suppressed 10-minute cooldown peers.
            for (int i = 0; i < Peer.MaxBackoffEntries; i++)
            {
                var ip = new IPAddress(new byte[] { 198, 51, (byte)(i / 250), (byte)(i % 250 + 1) });
                var ep = new IPEndPoint(ip, 20333);
                for (int attempt = 0; attempt <= Peer.MaxConnectionRetries; attempt++)
                    probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));
            }

            // A new single-strike failure (5m15s expiry) expires earlier than every suppressed entry (10m),
            // so it must not evict firstDeadEp and must instead enter the bounded overflow suppression table.
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(1)));
            var singleStrikeEp = new IPEndPoint(IPAddress.Parse("203.0.113.99"), 20333);
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(singleStrikeEp)));

            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(Peer.MaxBackoffEntries, snap.BackoffCount);
            Assert.AreEqual(1, snap.OverflowBackoffCount);

            // Re-advertising either the protected cooled-down peer or the overflowed peer must not trigger an immediate redial.
            probe.Send(peer, new Peer.Peers([firstDeadEp, singleStrikeEp]));
            Assert.AreEqual(0, ReadSnapshot(peer, probe).Unconnected.Length);
            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(0, ReadSnapshot(peer, probe).Dialed.Length);

            // Overflow suppression itself remains strictly bounded under sustained flooding.
            for (int i = 0; i < Peer.MaxOverflowBackoffEntries + 5; i++)
            {
                var ip = new IPAddress(new byte[] { 198, 51, (byte)(100 + i / 250), (byte)(i % 250 + 1) });
                var ep = new IPEndPoint(ip, 20334);
                probe.Send(peer, new AdvanceClock(TimeSpan.FromMilliseconds(1)));
                probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));
            }

            snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(Peer.MaxBackoffEntries, snap.BackoffCount);
            Assert.AreEqual(Peer.MaxOverflowBackoffEntries, snap.OverflowBackoffCount);

            // Once the overflow suppression window expires, the peer can be learned again via gossip.
            probe.Send(peer, new AdvanceClock(Peer.RetryBaseDelay));
            probe.Send(peer, new Peer.Peers([singleStrikeEp]));
            snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(0, snap.OverflowBackoffCount);
            Assert.AreEqual(1, snap.Unconnected.Length);
            Assert.AreEqual(singleStrikeEp, snap.Unconnected[0]);
        }

        [TestMethod]
        public void EvictedBackoffEntry_WithUnelapsedRetryDelay_MovesToOverflowSuppression()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 0);
            var firstSingleStrikeEp = new IPEndPoint(IPAddress.Parse("198.51.0.1"), 20333);

            // Fill all MaxBackoffEntries slots with single-strike peers (retry delay 15s, expires 5m15s).
            for (int i = 0; i < Peer.MaxBackoffEntries; i++)
            {
                var ip = new IPAddress(new byte[] { 198, 51, (byte)(i / 250), (byte)(i % 250 + 1) });
                var ep = new IPEndPoint(ip, 20333);
                probe.Send(peer, new AdvanceClock(TimeSpan.FromMilliseconds(1)));
                probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));
            }

            // A new peer entering 10-minute cooldown (later expiry than 5m15s) evicts firstSingleStrikeEp.
            // Because firstSingleStrikeEp's 15s retry delay has not elapsed yet, it must move to _overflowBackoff.
            var deadEp = new IPEndPoint(IPAddress.Parse("203.0.113.88"), 20333);
            for (int attempt = 0; attempt <= Peer.MaxConnectionRetries; attempt++)
                probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(deadEp)));

            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(Peer.MaxBackoffEntries, snap.BackoffCount);
            Assert.AreEqual(1, snap.OverflowBackoffCount);

            // Addr gossip must not reintroduce the evicted endpoint before its retry delay elapses.
            probe.Send(peer, new Peer.Peers([firstSingleStrikeEp]));
            Assert.AreEqual(0, ReadSnapshot(peer, probe).Unconnected.Length);

            // Once the retry delay elapses, gossip can learn it again.
            probe.Send(peer, new AdvanceClock(Peer.RetryBaseDelay));
            probe.Send(peer, new Peer.Peers([firstSingleStrikeEp]));
            snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(0, snap.OverflowBackoffCount);
            Assert.AreEqual(1, snap.Unconnected.Length);
            Assert.AreEqual(firstSingleStrikeEp, snap.Unconnected[0]);
        }

        [TestMethod]
        public void TrustedConnect_BypassesCooldownSuppression()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 0);
            var ep = new IPEndPoint(IPAddress.Parse("203.0.113.30"), 20333);

            for (int i = 0; i <= Peer.MaxConnectionRetries; i++)
                probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));

            probe.Send(peer, new Peer.Connect(ep, IsTrusted: true));
            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(1, snap.Dialed.Length);
            Assert.AreEqual(ep, snap.Dialed[0]);
            Assert.IsTrue(snap.Connecting.Contains(ep));
        }

        [TestMethod]
        public void DuplicateRetryIsNotIssued_WhileEndpointIsAlreadyConnecting()
        {
            var (peer, probe) = CreatePeer();
            var ep = new IPEndPoint(IPAddress.Parse("203.0.113.31"), 20333);

            probe.Send(peer, new Peer.Peers([ep]));
            probe.Send(peer, new Peer.Timer());
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));

            // Due at 15s -> starts retry #1 (remains in ConnectingPeers).
            probe.Send(peer, new AdvanceClock(Peer.RetryBaseDelay));
            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(2, ReadSnapshot(peer, probe).Dialed.Length);

            // Another tick while retry #1 is still in-flight must not send a second Tcp.Connect.
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(5)));
            probe.Send(peer, new Peer.Timer());
            Assert.AreEqual(2, ReadSnapshot(peer, probe).Dialed.Length);
        }

        [TestMethod]
        public void DirectConnectFailure_RemovesEndpointFromUnconnectedPeers()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 0);
            var ep = new IPEndPoint(IPAddress.Parse("203.0.113.32"), 20333);

            probe.Send(peer, new Peer.Peers([ep]));
            Assert.AreEqual(1, ReadSnapshot(peer, probe).Unconnected.Length);

            probe.Send(peer, new Peer.Connect(ep, IsTrusted: false));
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));

            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(0, snap.Unconnected.Length);
            Assert.AreEqual(1, snap.BackoffCount);
        }

        [TestMethod]
        public void AlreadyConnectedPeerInBackoff_IsClearedWithoutRedialing()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 2);
            var ep = new IPEndPoint(IPAddress.Parse("203.0.113.33"), 20333);

            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(ep)));
            Assert.AreEqual(1, ReadSnapshot(peer, probe).BackoffCount);

            // Simulate an inbound connection whose listener matches ep.
            probe.Send(peer, new AddConnected(CreateTestProbe().Ref, ep));
            probe.ExpectMsg<bool>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            probe.Send(peer, new AdvanceClock(Peer.RetryBaseDelay));
            probe.Send(peer, new Peer.Timer());

            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(0, snap.BackoffCount);
            Assert.AreEqual(0, snap.Dialed.Length);
        }

        [TestMethod]
        public void RetrySkipped_WhenMaxConnectionsPerAddressReached()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 2, maxConnectionsPerAddress: 1);
            var sameIpConnected = new IPEndPoint(IPAddress.Parse("203.0.113.34"), 20333);
            var sameIpFailed = new IPEndPoint(IPAddress.Parse("203.0.113.34"), 20334);
            var otherFailed = new IPEndPoint(IPAddress.Parse("203.0.113.35"), 20333);

            // Establish one real connection to 203.0.113.34 so ConnectedAddresses[ip] == 1.
            var connProbe = CreateTestProbe();
            connProbe.Send(peer, new Tcp.Connected(sameIpConnected, new IPEndPoint(IPAddress.Loopback, 20335)));
            connProbe.ExpectMsg<Tcp.Register>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(sameIpFailed)));
            probe.Send(peer, new AdvanceClock(TimeSpan.FromSeconds(1)));
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(otherFailed)));

            probe.Send(peer, new AdvanceClock(Peer.RetryBaseDelay));
            probe.Send(peer, new Peer.Timer());

            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(1, snap.Dialed.Length);
            Assert.AreEqual(otherFailed, snap.Dialed[0]);
        }

        [TestMethod]
        public void DueRetryDialed_WhenFreshCandidateRejectedByMaxConnectionsPerAddress()
        {
            var (peer, probe) = CreatePeer(minDesiredConnections: 2, maxConnectionsPerAddress: 1);
            var sameIpConnected = new IPEndPoint(IPAddress.Parse("203.0.113.36"), 20333);
            var sameIpFresh = new IPEndPoint(IPAddress.Parse("203.0.113.36"), 20334);
            var dueRetry = new IPEndPoint(IPAddress.Parse("203.0.113.37"), 20333);

            // Establish one real connection so needed == 1 and ConnectedAddresses[203.0.113.36] == 1.
            var connProbe = CreateTestProbe();
            connProbe.Send(peer, new Tcp.Connected(sameIpConnected, new IPEndPoint(IPAddress.Loopback, 20335)));
            connProbe.ExpectMsg<Tcp.Register>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);

            // Put dueRetry into backoff and advance until it is due.
            probe.Send(peer, new Tcp.CommandFailed(new Tcp.Connect(dueRetry)));
            probe.Send(peer, new AdvanceClock(Peer.RetryBaseDelay));

            // Add a fresh candidate whose IP is already at MaxConnectionsPerAddress.
            probe.Send(peer, new Peer.Peers([sameIpFresh]));
            Assert.AreEqual(1, ReadSnapshot(peer, probe).Unconnected.Length);

            // The rejected fresh candidate must not consume the retry budget, so dueRetry is dialed.
            probe.Send(peer, new Peer.Timer());
            var snap = ReadSnapshot(peer, probe);
            Assert.AreEqual(1, snap.Dialed.Length);
            Assert.AreEqual(dueRetry, snap.Dialed[0]);
        }

        [TestMethod]
        public void LocalNode_UsesShorterCooldownForSeedPeers()
        {
            // Empty SeedList avoids spawning background DNS resolution tasks in LocalNode's constructor.
            using var system = new TestBlockchain.TestNeoSystem(TestProtocolSettings.Default with { SeedList = [] });
            var actor = ActorOfAsTestActorRef(() => new LocalNode(system));
            var local = actor.UnderlyingActor;
            var seedEp = new IPEndPoint(IPAddress.Parse("203.0.113.40"), 20333);
            var otherEp = new IPEndPoint(IPAddress.Parse("203.0.113.41"), 20333);

            var seedListField = typeof(LocalNode).GetField("SeedList", BindingFlags.Instance | BindingFlags.NonPublic)!;
            seedListField.SetValue(local, new IPEndPoint[] { new IPEndPoint(seedEp.Address.MapToIPv6(), seedEp.Port) });

            Assert.AreEqual(LocalNode.SeedCooldownDuration, local.GetCooldownDuration(seedEp));
            Assert.AreEqual(LocalNode.SeedCooldownDuration, local.GetCooldownDuration(new IPEndPoint(seedEp.Address.MapToIPv6(), seedEp.Port)));
            Assert.AreEqual(Peer.DefaultCooldownDuration, local.GetCooldownDuration(otherEp));
        }
    }
}
