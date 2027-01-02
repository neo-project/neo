// Copyright (C) 2015-2027 The Neo Project.
//
// LocalNode.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Neo.Extensions;
using Neo.Extensions.Exceptions;
using Neo.Extensions.Factories;
using Neo.IO;
using Neo.Network.P2P.Capabilities;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;

namespace Neo.Network.P2P
{
    /// <summary>
    /// Actor used to manage the connections of the local node.
    /// </summary>
    public class LocalNode : Peer
    {
        /// <summary>
        /// Sent to <see cref="LocalNode"/> to relay an <see cref="IInventory"/>.
        /// </summary>
        public record RelayDirectly(IInventory Inventory);

        /// <summary>
        /// Sent to <see cref="LocalNode"/> to send an <see cref="IInventory"/>.
        /// </summary>
        public record SendDirectly(IInventory Inventory);

        /// <summary>
        /// Sent to <see cref="LocalNode"/> to request for an instance of <see cref="LocalNode"/>.
        /// </summary>
        public record GetInstance;

        /// <summary>
        /// Indicates the protocol version of the local node.
        /// </summary>
        public const uint ProtocolVersion = 0;

        private const int MaxCountFromSeedList = 5;
        internal static readonly TimeSpan SeedCooldownDuration = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan SeedDiscoveryInterval = TimeSpan.FromSeconds(30);
        private DateTimeOffset _nextSeedDiscovery;
        private readonly IPEndPoint?[] SeedList;

        private readonly NeoSystem system;
        internal readonly ConcurrentDictionary<IActorRef, RemoteNode> RemoteNodes = new();

        /// <summary>
        /// Indicates the number of connected nodes.
        /// </summary>
        public int ConnectedCount => RemoteNodes.Count;

        /// <summary>
        /// Indicates the number of unconnected nodes. When the number of connections is not enough, it will automatically connect to these nodes.
        /// </summary>
        public int UnconnectedCount => UnconnectedPeers.Count;

        /// <summary>
        /// The random number used to identify the local node.
        /// </summary>
        public static readonly uint Nonce;

        /// <summary>
        /// The identifier of the client software of the local node.
        /// </summary>
        public static string UserAgent { get; set; }

        static LocalNode()
        {
            Nonce = RandomNumberFactory.NextUInt32();
            UserAgent = $"/{Assembly.GetExecutingAssembly().GetName().Name}:{Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}/";
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="LocalNode"/> class.
        /// </summary>
        /// <param name="system">The <see cref="NeoSystem"/> object that contains the <see cref="LocalNode"/>.</param>
        public LocalNode(NeoSystem system)
        {
            this.system = system;
            SeedList = new IPEndPoint[system.Settings.SeedList.Length];

            // Start dns resolution in parallel
            var seedList = system.Settings.SeedList;
            for (var i = 0; i < seedList.Length; i++)
            {
                var index = i;
                Task.Run(() => SeedList[index] = GetIpEndPoint(seedList[index]));
            }
        }

        /// <summary>
        /// Packs a MessageCommand to a full Message with an optional ISerializable payload.
        /// Forwards it to <see cref="BroadcastMessage(Message)"/>.
        /// </summary>
        /// <param name="command">The message command to be packed.</param>
        /// <param name="payload">Optional payload to be Serialized along the message.</param>
        private void BroadcastMessage(MessageCommand command, ISerializable? payload = null)
        {
            BroadcastMessage(Message.Create(command, payload));
        }

        /// <summary>
        /// Broadcast a message to all connected nodes.
        /// </summary>
        /// <param name="message">The message to be broadcast.</param>
        private void BroadcastMessage(Message message) => SendToRemoteNodes(message);

        /// <summary>
        /// Send message to all the RemoteNodes connected to other nodes, faster than ActorSelection.
        /// </summary>
        private void SendToRemoteNodes(object message)
        {
            foreach (var connection in RemoteNodes.Keys)
            {
                connection.Tell(message);
            }
        }

        private static IPEndPoint GetIPEndpointFromHostPort(string hostNameOrAddress, int port)
        {
            if (IPAddress.TryParse(hostNameOrAddress, out var ipAddress))
                return new IPEndPoint(ipAddress, port);
            var entry = hostNameOrAddress.TryCatchThrow<string, SocketException, IPHostEntry>(Dns.GetHostEntry);
            ipAddress = entry.AddressList.FirstOrDefault(p => p.AddressFamily == AddressFamily.InterNetwork || p.IsIPv6Teredo);
            if (ipAddress == null) throw new ArgumentException("Can not resolve DNS name or IP address.");
            return new IPEndPoint(ipAddress, port);
        }

        internal static IPEndPoint? GetIpEndPoint(string hostAndPort)
        {
            if (string.IsNullOrEmpty(hostAndPort)) return null;

            return hostAndPort.Split(':')
                .TryCatch<IList<string>, Exception, IPEndPoint?>(
                    t => GetIPEndpointFromHostPort(t[0], int.Parse(t[1], CultureInfo.InvariantCulture)), static (_, _) => null);
        }

        /// <summary>
        /// Checks the new connection.
        /// If it is equal to the nonce of local or any remote node, it'll return false,
        /// else we'll return true and update the Listener address of the connected remote node.
        /// </summary>
        /// <param name="actor">Remote node actor.</param>
        /// <param name="node">Remote node object.</param>
        /// <returns><see langword="true"/> if the new connection is allowed; otherwise, <see langword="false"/>.</returns>
        public bool AllowNewConnection(IActorRef actor, RemoteNode node)
        {
            if (node.Version!.Network != system.Settings.Network) return false;
            if (node.Version.Nonce == Nonce) return false;

            // filter duplicate connections
            foreach (var other in RemoteNodes.Values)
                if (other != node && other.Remote.Address.Equals(node.Remote.Address) && other.Version?.Nonce == node.Version.Nonce)
                    return false;

            if (node.Remote.Port != node.ListenerTcpPort && node.ListenerTcpPort != 0)
                ConnectedPeers.TryUpdate(actor, node.Listener, node.Remote);

            return true;
        }

        /// <summary>
        /// Gets the connected remote nodes.
        /// </summary>
        /// <returns></returns>
        public IEnumerable<RemoteNode> GetRemoteNodes()
        {
            return RemoteNodes.Values;
        }

        /// <summary>
        /// Gets the unconnected nodes.
        /// </summary>
        /// <returns></returns>
        public IEnumerable<IPEndPoint> GetUnconnectedPeers()
        {
            return UnconnectedPeers;
        }

        internal override TimeSpan GetCooldownDuration(IPEndPoint endPoint)
        {
            endPoint = endPoint.UnMap();
            for (int i = 0; i < SeedList.Length; i++)
            {
                var seed = SeedList[i];
                if (seed is not null && seed.UnMap().Equals(endPoint))
                    return SeedCooldownDuration;
            }
            return base.GetCooldownDuration(endPoint);
        }

        /// <summary>
        /// Performs a broadcast with the command <see cref="MessageCommand.GetAddr"/>,
        /// which, eventually, tells all known connections.
        /// Falls back to the configured seeds immediately without connections,
        /// or periodically while peer discovery needs more endpoints.
        /// </summary>
        /// <param name="count">Number of peers that are being requested.</param>
        protected override void NeedMorePeers(int count)
        {
            count = Math.Max(count, MaxCountFromSeedList);
            var hasConnectedPeers = !ConnectedPeers.IsEmpty;
            if (hasConnectedPeers)
                BroadcastMessage(MessageCommand.GetAddr);

            // Connected peers may have no addresses to share. Do not let them
            // suppress the configured seeds, but limit the discovery frequency.
            var now = GetUtcNow();
            if (hasConnectedPeers && now < _nextSeedDiscovery)
                return;

            _nextSeedDiscovery = now + SeedDiscoveryInterval;

            var candidates = SeedList
                .Where(p => p != null)
                .Select(p => p!.UnMap())
                .Where(p => !ConnectingPeers.Contains(p) && !ConnectedPeers.Values.Contains(p));
            AddPeers(ShuffleSeeds(candidates).Take(count));
        }

        internal virtual IEnumerable<IPEndPoint> ShuffleSeeds(IEnumerable<IPEndPoint> seeds) =>
            seeds.OrderBy(p => RandomNumberFactory.NextInt32());

        protected override void OnReceive(object message)
        {
            base.OnReceive(message);
            switch (message)
            {
                case Message msg:
                    BroadcastMessage(msg);
                    break;
                case RelayDirectly relay:
                    OnRelayDirectly(relay.Inventory);
                    break;
                case SendDirectly send:
                    OnSendDirectly(send.Inventory);
                    break;
                case GetInstance _:
                    Sender.Tell(this);
                    break;
            }
        }

        private void OnRelayDirectly(IInventory inventory)
        {
            var message = new RemoteNode.Relay(inventory);
            // When relaying a block, if the block's index is greater than
            // 'LastBlockIndex' of the RemoteNode, relay the block;
            // otherwise, don't relay.
            if (inventory is Block block)
            {
                foreach (KeyValuePair<IActorRef, RemoteNode> kvp in RemoteNodes)
                {
                    if (block.Index > kvp.Value.LastBlockIndex)
                        kvp.Key.Tell(message);
                }
            }
            else
                SendToRemoteNodes(message);
        }

        public NodeCapability[] GetNodeCapabilities()
        {
            var capabilities = new List<NodeCapability>
            {
                new FullNodeCapability(NativeContract.Ledger.CurrentIndex(system.StoreView)),
                new ArchivalNodeCapability(),
            };

            if (!Config.EnableCompression)
            {
                capabilities.Add(new DisableCompressionCapability());
            }

            if (ListenerTcpPort > 0) capabilities.Add(new ServerCapability(NodeCapabilityType.TcpServer, (ushort)ListenerTcpPort));

            return [.. capabilities];
        }

        private void OnSendDirectly(IInventory inventory) => SendToRemoteNodes(inventory);

        protected override void OnTcpConnected(IActorRef connection)
        {
            connection.Tell(new RemoteNode.StartProtocol());
        }

        /// <summary>
        /// Gets a <see cref="Akka.Actor.Props"/> object used for creating the <see cref="LocalNode"/> actor.
        /// </summary>
        /// <param name="system">The <see cref="NeoSystem"/> object that contains the <see cref="LocalNode"/>.</param>
        /// <returns>The <see cref="Akka.Actor.Props"/> object used for creating the <see cref="LocalNode"/> actor.</returns>
        public static Props Props(NeoSystem system)
        {
            return Akka.Actor.Props.Create(() => new LocalNode(system));
        }

        protected override Props ProtocolProps(object connection, IPEndPoint remote, IPEndPoint local)
        {
            return RemoteNode.Props(system, this, connection, remote, local, Config);
        }
    }
}
