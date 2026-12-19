// Copyright (C) 2015-2026 The Neo Project.
//
// UT_RemoteNode_ExtensibleAdmission.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Akka.IO;
using Akka.TestKit;
using Akka.TestKit.MsTest;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Capabilities;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Neo.UnitTests.Network.P2P
{
    /// <summary>
    /// Signature-gated admission of network ExtensiblePayloads: forged payloads must never reach
    /// the blockchain mailbox (they abort the connection instead), while validly signed payloads
    /// are admitted without checking the start of the valid-block window against a possibly stale
    /// snapshot. Payloads an honest peer at a different height could still relay (expired window,
    /// un-whitelisted sender) are ignored without closing the connection.
    /// Uses a dedicated system whose sole validator key is controlled by the test so payloads
    /// can be signed for real.
    /// </summary>
    [TestClass]
    public class UT_RemoteNode_ExtensibleAdmission : TestKit
    {
        private static TestBlockchain.TestNeoSystem s_system;
        private static KeyPair s_validatorKey;
        private static byte[] s_validatorScript;
        private static UInt160 s_validatorHash;
        private static uint s_nextNonce = 0xE00D;

        public UT_RemoteNode_ExtensibleAdmission()
            : base($"remote-node-mailbox {{ mailbox-type: \"{typeof(RemoteNodeMailbox).AssemblyQualifiedName}\" }}")
        {
        }

        [ClassInitialize]
        public static void TestSetup(TestContext ctx)
        {
            var privateKey = new byte[32];
            for (int i = 0; i < privateKey.Length; i++) privateKey[i] = (byte)(i + 1);
            s_validatorKey = new KeyPair(privateKey);
            s_validatorScript = Contract.CreateSignatureRedeemScript(s_validatorKey.PublicKey);
            s_validatorHash = s_validatorScript.ToScriptHash();
            var settings = TestProtocolSettings.Default with
            {
                StandbyCommittee = [s_validatorKey.PublicKey],
                ValidatorsCount = 1,
            };
            s_system = new TestBlockchain.TestNeoSystem(settings);
        }

        private static ExtensiblePayload MakeSignedPayload(uint validBlockStart, uint validBlockEnd, byte[] data)
        {
            var payload = new ExtensiblePayload
            {
                Category = "dBFT",
                ValidBlockStart = validBlockStart,
                ValidBlockEnd = validBlockEnd,
                Sender = s_validatorHash,
                Data = data,
                Witness = Witness.Empty
            };
            var signature = Crypto.Sign(payload.GetSignData(s_system.Settings.Network), s_validatorKey.PrivateKey, ECCurve.Secp256r1);
            var invocation = new byte[2 + signature.Length];
            invocation[0] = (byte)OpCode.PUSHDATA1;
            invocation[1] = (byte)signature.Length;
            signature.CopyTo(invocation, 2);
            payload.Witness = new Witness
            {
                InvocationScript = invocation,
                VerificationScript = s_validatorScript
            };
            return payload;
        }

        private static VersionPayload MakeVersion()
        {
            var nonce = s_nextNonce++;
            if (nonce == LocalNode.Nonce) nonce = s_nextNonce++;
            return new VersionPayload
            {
                UserAgent = "ExtensibleAdmissionUT",
                Nonce = nonce,
                Network = s_system.Settings.Network,
                Timestamp = 1,
                Version = LocalNode.ProtocolVersion,
                Capabilities =
                [
                    new FullNodeCapability(0),
                    new ServerCapability(NodeCapabilityType.TcpServer, 20333)
                ]
            };
        }

        private static Tcp.Received AsReceived(Message message) => new((ByteString)message.ToArray());

        private (TestActorRef<RemoteNode> remote, TestProbe connection) SpawnRemoteNode()
        {
            var connection = CreateTestProbe("conn-admission");
            var remoteEp = new IPEndPoint(IPAddress.Parse("192.0.2.30"), 20333);
            var localEp = new IPEndPoint(IPAddress.Loopback, 20335);
            var remote = ActorOfAsTestActorRef(() =>
                new RemoteNode(
                    s_system,
                    new LocalNode(s_system),
                    connection,
                    remoteEp,
                    localEp,
                    new ChannelsConfig()));
            return (remote, connection);
        }

        private void CompleteHandshake(TestActorRef<RemoteNode> remote, TestProbe connection, TestProbe sender)
        {
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Version, MakeVersion())));
            connection.ExpectMsg<Tcp.Write>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
            sender.Send(remote, Connection.Ack.Instance);
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Verack)));
            while (true)
            {
                var next = connection.ReceiveOne(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
                if (next is null) return;
                if (next is Tcp.Write)
                {
                    sender.Send(remote, Connection.Ack.Instance);
                    continue;
                }
                Assert.Fail($"Unexpected message while draining: {next.GetType().Name}");
            }
        }

        [TestMethod]
        public async Task ValidSignature_WithinWindow_IsAdmittedAndVerifiedByBlockchain()
        {
            var payload = MakeSignedPayload(0, uint.MaxValue, new byte[256]);
            Assert.AreEqual(NeoSystem.ExtensibleAdmissionResult.Verified, s_system.PreverifyExtensiblePayload(payload, out var verifiedHeight));
            Assert.IsNotNull(verifiedHeight);

            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender);

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Extensible, payload)));

            // Blockchain runs in s_system's own actor system, so observe the relay cache rather
            // than the TestKit system's event stream: the blockchain actor adds a successfully
            // verified extensible payload to RelayCache.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!s_system.RelayCache.TryGet(payload.Hash, out _))
            {
                if (DateTime.UtcNow > deadline)
                    Assert.Fail("Timed out waiting for the blockchain actor to verify and cache the payload.");
                await Task.Delay(20, CancellationToken.None);
            }
        }

        [TestMethod]
        public void ValidSignature_FutureWindow_IsNotRejectedAtArrival()
        {
            // Regression: a payload that becomes valid at the next height (e.g. a StateRoot for a
            // block already queued in the blockchain mailbox but not yet persisted) must not be
            // dropped against the stale arrival-time snapshot. The window is verified by the
            // blockchain actor in order, not by network admission.
            var height = NativeContract.Ledger.CurrentIndex(s_system.StoreView);
            var payload = MakeSignedPayload(height + 1, height + 10, new byte[64]);
            Assert.AreEqual(NeoSystem.ExtensibleAdmissionResult.Verified, s_system.PreverifyExtensiblePayload(payload, out var verifiedHeight));
            Assert.AreEqual(height, verifiedHeight);

            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender);

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Extensible, payload)));
            var next = connection.ReceiveOne(TimeSpan.FromMilliseconds(500), cancellationToken: CancellationToken.None);
            if (next is Tcp.Abort or Tcp.ConnectionClosed)
                Assert.Fail($"Connection was closed for a validly signed future-window payload: {next.GetType().Name}");
        }

        [TestMethod]
        public void ExpiredWindow_IsIgnoredWithoutSignatureCheckOrDisconnect()
        {
            // A peer that is one block behind may still relay a payload whose window has just
            // ended here. The expired window is rejected before any signature check and must not
            // close the connection, even when the signature is invalid.
            //
            // Advance the chain by one block (imported without verification) so that a well-formed
            // window [0, 1) is already expired at the current height.
            var genesis = s_system.GenesisBlock;
            var chain = CreateTestProbe();
            chain.Send(s_system.Blockchain, new Blockchain.Import(
            [
                new Block
                {
                    Header = new Header
                    {
                        Index = 1,
                        PrevHash = genesis.Hash,
                        MerkleRoot = UInt256.Zero,
                        NextConsensus = UInt160.Zero,
                        Timestamp = genesis.Timestamp + 1,
                        Witness = Witness.Empty
                    },
                    Transactions = []
                }
            ], Verify: false));
            chain.ExpectMsg<Blockchain.ImportCompleted>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);

            Assert.AreEqual(1u, NativeContract.Ledger.CurrentIndex(s_system.StoreView));
            var payload = MakeSignedPayload(0, 1, new byte[64]);
            payload.Witness = new Witness
            {
                InvocationScript = new byte[] { 0x0C, 0x40 },
                VerificationScript = s_validatorScript
            };
            Assert.AreEqual(NeoSystem.ExtensibleAdmissionResult.Expired, s_system.PreverifyExtensiblePayload(payload, out var verifiedHeight));
            Assert.IsNull(verifiedHeight);

            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender);

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Extensible, payload)));
            var unexpected = connection.ReceiveOne(TimeSpan.FromMilliseconds(500), cancellationToken: CancellationToken.None);
            Assert.IsNull(unexpected, $"Connection received {unexpected?.GetType().Name} for an expired-window payload.");
            Assert.IsNotNull(remote.UnderlyingActor.Version);
        }

        [TestMethod]
        public void InvalidSignature_WhitelistedSender_AbortsConnection()
        {
            var payload = MakeSignedPayload(0, uint.MaxValue, new byte[257]);
            payload.Witness = new Witness
            {
                InvocationScript = new byte[] { 0x0C, 0x40 }, // truncated PUSHDATA1: opcode and length, no signature
                VerificationScript = s_validatorScript
            };
            Assert.AreEqual(NeoSystem.ExtensibleAdmissionResult.InvalidSignature, s_system.PreverifyExtensiblePayload(payload, out var verifiedHeight));
            Assert.IsNull(verifiedHeight);

            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender);

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Extensible, payload)));
            connection.ExpectMsg<Tcp.Abort>(TimeSpan.FromSeconds(3), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public async Task BudgetRejection_DoesNotMarkReceived_AndSamePayloadCanBeRetried()
        {
            var budget = (NeoSystem.ExtensiblePayloadBudget)typeof(NeoSystem)
                .GetField("_verifiedExtensibleBudget", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(s_system)!;
            var payload = MakeSignedPayload(0, uint.MaxValue, [0x51, 0x49, 0x47]);
            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender);

            const int reserved = 32 * 1024 * 1024;
            Assert.IsTrue(budget.TryReserve(reserved));
            try
            {
                sender.Send(remote, AsReceived(Message.Create(MessageCommand.Extensible, payload)));
                Assert.IsFalse(s_system.RelayCache.TryGet(payload.Hash, out _));
            }
            finally
            {
                budget.Release(reserved);
            }

            // The first copy was not accepted. The same hash must still reach the blockchain
            // once there is room, instead of being suppressed as already received.
            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Extensible, payload)));
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!s_system.RelayCache.TryGet(payload.Hash, out _))
            {
                if (DateTime.UtcNow > deadline)
                    Assert.Fail("Timed out waiting for the retried payload.");
                await Task.Delay(20, CancellationToken.None);
            }
        }

        [TestMethod]
        public void ByteBudgets_AreIndependentAndReleaseCapacity()
        {
            var verified = new NeoSystem.ExtensiblePayloadBudget(100);
            var unverified = new NeoSystem.ExtensiblePayloadBudget(100);
            Assert.IsTrue(unverified.TryReserve(100));
            Assert.IsFalse(unverified.TryReserve(1));
            Assert.IsTrue(verified.TryReserve(100));
            unverified.Release(100);
            Assert.AreEqual(0L, unverified.UsedBytes);
            Assert.AreEqual(100L, verified.UsedBytes);
            Assert.IsTrue(unverified.TryReserve(100));
            verified.Release(100);
            Assert.AreEqual(0L, verified.UsedBytes);
        }

        [TestMethod]
        public void UnwhitelistedSender_IsIgnoredWithoutDisconnect()
        {
            // Honest nodes at different heights can disagree on the whitelist (e.g. right after a
            // validator change), so an un-whitelisted sender is ignored rather than punished.
            var payload = new ExtensiblePayload
            {
                Category = "dBFT",
                ValidBlockStart = 0,
                ValidBlockEnd = uint.MaxValue,
                Sender = Witness.Empty.ScriptHash,
                Data = new byte[] { 1, 2, 3 },
                Witness = Witness.Empty
            };
            Assert.AreEqual(NeoSystem.ExtensibleAdmissionResult.Unverified, s_system.PreverifyExtensiblePayload(payload, out var verifiedHeight));
            Assert.IsNull(verifiedHeight);

            var (remote, connection) = SpawnRemoteNode();
            var sender = CreateTestProbe();
            CompleteHandshake(remote, connection, sender);

            sender.Send(remote, AsReceived(Message.Create(MessageCommand.Extensible, payload)));
            Assert.IsNull(connection.ReceiveOne(TimeSpan.FromMilliseconds(500), cancellationToken: CancellationToken.None));
            Assert.IsNotNull(remote.UnderlyingActor.Version);
        }
    }
}
