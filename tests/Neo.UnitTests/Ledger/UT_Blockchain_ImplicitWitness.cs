// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Blockchain_ImplicitWitness.cs file belongs to the neo project and is free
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
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Capabilities;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using ECPoint = Neo.Cryptography.ECC.ECPoint;

namespace Neo.UnitTests.Ledger
{
    /// <summary>
    /// Covers how <see cref="Blockchain"/> and <see cref="TaskManager"/> handle headers whose witness
    /// omits the verification script (the rule of <see cref="Hardfork.HF_Iara"/>) while the state of
    /// the parent block is not available yet, i.e. while header sync runs ahead of the blocks. The
    /// port of UT_Blockchain_ImplicitWitness of the reference implementation (neo-native-core).
    /// </summary>
    [TestClass]
    public class UT_Blockchain_ImplicitWitness : TestKit
    {
        private static readonly KeyPair[] s_currentKeys = Enumerable.Range(1, 7)
            .Select(i => new KeyPair(SHA256.HashData([(byte)i])))
            .ToArray();

        /// <summary>The set the current validators hand consensus over to.</summary>
        private static readonly KeyPair[] s_electedKeys = Enumerable.Range(11, 7)
            .Select(i => new KeyPair(SHA256.HashData([(byte)i])))
            .ToArray();

        private static ProtocolSettings Settings => TestProtocolSettings.Default with
        {
            StandbyCommittee = s_currentKeys.Select(k => k.PublicKey).ToArray()
        };

        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

        /// <summary>Nonces for the peers at the other end of a connection, one per peer.</summary>
        private uint _peerNonce = 0x50454552;

        /// <summary>
        /// Schedules HF_Iara from height 1 in the store of <paramref name="system"/>, the way the
        /// committee does on chain.
        /// </summary>
        private static void ActivateIara(NeoSystem system, uint height = 1)
        {
            using StoreCache snapshot = system.GetSnapshotCache();
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray()),
                new StorageItem(height));
            snapshot.Commit();
        }

        /// <summary>
        /// Builds a header that hands consensus over to <paramref name="signers"/> themselves, or to
        /// the set named by <paramref name="nextConsensusHash"/> when it is given, and is signed by the first
        /// <paramref name="signatures"/> of them, in the order the script lists them. The signatures
        /// are made once the header is complete.
        /// </summary>
        private static Header MakeHeader(
            uint index, UInt256 prevHash, ulong prevTimestamp, KeyPair[] signers, int signatures, bool scriptless,
            UInt160 nextConsensusHash = null!)
        {
            ECPoint[] publicKeys = signers.Select(k => k.PublicKey).ToArray();
            byte[] script = Contract.CreateMultiSigRedeemScript(publicKeys.Length - (publicKeys.Length - 1) / 3, publicKeys);
            ProtocolSettings settings = Settings;
            Header header = new()
            {
                PrevHash = prevHash,
                MerkleRoot = MerkleTree.ComputeRoot([]),
                Timestamp = prevTimestamp + 15_000,
                Index = index,
                PrimaryIndex = 0,
                NextConsensus = nextConsensusHash is null ? script.ToScriptHash() : nextConsensusHash,
                Witness = null!
            };

            using ScriptBuilder sb = new();
            foreach (KeyPair key in signers.OrderBy(k => k.PublicKey).Take(signatures))
                sb.EmitPush(header.Sign(key, settings.Network));
            header.Witness = new Witness
            {
                InvocationScript = sb.ToArray(),
                VerificationScript = scriptless ? ReadOnlyMemory<byte>.Empty : script
            };
            return header;
        }

        /// <summary>
        /// Block 1 on top of genesis, produced by the current validators; its header names the
        /// elected set as the producer of block 2.
        /// </summary>
        private static (Header Header1, Header Header2) MakeHeaders(NeoSystem system)
        {
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);
            // Block 1 is produced by the current set and hands over to the elected set.
            byte[] electedScript = Contract.CreateMultiSigRedeemScript(5, s_electedKeys.Select(k => k.PublicKey).ToArray());
            Header header1 = MakeHeader(1, genesis.Hash, genesis.Header.Timestamp, s_currentKeys, 5, scriptless: false,
                nextConsensusHash: electedScript.ToScriptHash());
            Header header2 = MakeHeader(2, header1.Hash, header1.Timestamp, s_electedKeys, 5, scriptless: true);
            return (header1, header2);
        }

        private TestProbe RegisterPeer(NeoSystem system, uint height)
        {
            TestProbe peer = CreateTestProbe();
            peer.Send(system.TaskManager, new TaskManager.Register(new VersionPayload
            {
                UserAgent = "implicit-witness-test",
                Nonce = 1,
                Network = Settings.Network,
                Timestamp = 1,
                Version = 0,
                Capabilities = [new FullNodeCapability(height)]
            }));
            return peer;
        }

        /// <summary>
        /// Replaces the committee cached by the NEO native contract, as a committee election would.
        /// </summary>
        private static void ReplaceCommittee(NeoSystem system, ECPoint[] publicKeys)
        {
            using StoreCache snapshot = system.GetSnapshotCache();
            NeoToken.CachedCommittee committee = new();
            committee.AddRange(publicKeys.Select(k => (k, BigInteger.Zero)));
            // NeoToken.Prefix_Committee
            StorageKey key = NativeContract.NEO.CreateStorageKey(14);
            snapshot.Delete(key);
            snapshot.Add(key, new StorageItem(committee));
            snapshot.Commit();
        }

        /// <summary>
        /// Watches the verdicts the <see cref="Blockchain"/> publishes, whatever sender they were made
        /// for. A block that is taken up again has no sender of its own, so its verdict is told to
        /// nobody directly: it can only be told apart from a block that was never taken up again by
        /// what the ledger publishes.
        /// </summary>
        private TestProbe WatchVerdicts(NeoSystem system)
        {
            TestProbe verdicts = CreateTestProbe();
            system.ActorSystem.EventStream.Subscribe(verdicts.Ref, typeof(Blockchain.RelayResult));
            return verdicts;
        }

        /// <summary>
        /// A peer at the other end of a connection of its own, as the node has them for real: the
        /// <see cref="RemoteNode"/> of the system is wired to a probe in place of the TCP connection, so
        /// whatever the node says to that peer is read off its wire. The handshake is done and the peer
        /// is left registered with the task manager.
        /// </summary>
        private (IActorRef Node, TestProbe Wire) ConnectPeer(NeoSystem system, uint height)
        {
            TestProbe wire = CreateTestProbe();
            IActorRef node = ActorOfAsTestActorRef(() => new RemoteNode(system, new LocalNode(system), wire,
                new IPEndPoint(IPAddress.Parse("192.0.2.10"), 20333), new IPEndPoint(IPAddress.Loopback, 20334), new ChannelsConfig()));
            uint nonce = _peerNonce++;
            if (nonce == LocalNode.Nonce) nonce = _peerNonce++;
            node.Tell(AsReceived(Message.Create(MessageCommand.Version, new VersionPayload
            {
                UserAgent = "implicit-witness-test",
                Nonce = nonce,
                Network = Settings.Network,
                Timestamp = 1,
                Version = LocalNode.ProtocolVersion,
                Capabilities =
                [
                    new FullNodeCapability(height),
                    new ServerCapability(NodeCapabilityType.TcpServer, 20333)
                ]
            })));
            // The node answers with its verack and holds its queue back until that is acked.
            wire.ExpectMsg<Tcp.Write>(Timeout, cancellationToken: CancellationToken.None);
            node.Tell(Connection.Ack.Instance);
            node.Tell(AsReceived(Message.Create(MessageCommand.Verack)));
            return (node, wire);
        }

        private static Tcp.Received AsReceived(Message message) => new((ByteString)message.ToArray(false));

        private static Message ParseOutbound(Tcp.Write write)
        {
            Assert.IsTrue(Message.TryDeserialize(write.Data, out var message) > 0, "the frame on the wire holds a message");
            Assert.IsNotNull(message);
            return message;
        }

        /// <summary>
        /// Reads the wire of a peer up to the next message of the command asked for, acking each
        /// frame on the way so that the queue of the node goes on. What the node asks a peer for,
        /// and when, is what the tests read off the wire.
        /// </summary>
        private static Message TakeOutbound(IActorRef node, TestProbe wire, MessageCommand command)
        {
            DateTime deadline = DateTime.UtcNow + Timeout;
            while (DateTime.UtcNow < deadline)
            {
                object next = wire.ReceiveOne(deadline - DateTime.UtcNow);
                Assert.IsInstanceOfType<Tcp.Write>(next, $"the node put on the wire in place of a {command}");
                var write = (Tcp.Write)next;
                node.Tell(Connection.Ack.Instance);
                Message message = ParseOutbound(write);
                if (message.Command == command) return message;
            }
            Assert.Fail($"The node put no {command} on the wire");
            return null!;
        }

        /// <summary>
        /// Reads all the node put on the wire of a peer since it was read last, until it has been
        /// quiet for a while, acking the frames on the way. Nothing is skipped over: whether the
        /// node cut the peer off is read here as well, as a TCP abort.
        /// </summary>
        private static IReadOnlyList<object> HearWire(IActorRef node, TestProbe wire, TimeSpan? quiet = null)
        {
            var heard = new List<object>();
            TimeSpan idle = quiet ?? TimeSpan.FromMilliseconds(300);
            for (int i = 0; i < 64; i++)
            {
                object next = wire.ReceiveOne(idle);
                if (next is null) break;
                if (next is Tcp.Write) node.Tell(Connection.Ack.Instance);
                heard.Add(next);
            }
            return heard;
        }

        [TestMethod]
        public void Block_InvalidScriptlessWitness_ParentPersisted_IsRejected()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            TestProbe sender = CreateTestProbe();
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);

            // The parent (genesis) is persisted, so the verdict is conclusive: one signature short.
            Header header = MakeHeader(1, genesis.Hash, genesis.Header.Timestamp, s_currentKeys, 4, scriptless: true);
            Block block = new() { Header = header, Transactions = [] };

            sender.Send(system.Blockchain, block);

            Blockchain.RelayResult result = sender.ExpectMsg<Blockchain.RelayResult>(Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(VerifyResult.Invalid, result.Result);
            Assert.AreEqual(0u, NativeContract.Ledger.CurrentIndex(system.StoreView));
        }

        [TestMethod]
        public void Block_ScriptlessWitness_ParentStateMissing_IsNotCalledInvalid()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            TestProbe sender = CreateTestProbe();
            (Header header1, Header header2) = MakeHeaders(system);
            // Header sync is one block ahead of the blocks: the state only reached genesis and
            // still holds the current validator set, which differs from the one that signed block 2.
            Assert.IsTrue(system.HeaderCache.Add(header1));
            Block block2 = new() { Header = header2, Transactions = [] };

            sender.Send(system.Blockchain, block2);

            // Reported as "not verifiable yet", never as invalid: an invalid verdict makes the
            // task manager disconnect every peer that relayed this honestly produced block.
            Blockchain.RelayResult result = sender.ExpectMsg<Blockchain.RelayResult>(Timeout, cancellationToken: CancellationToken.None);
            Assert.AreSame(block2, result.Inventory);
            Assert.AreEqual(VerifyResult.UnableToVerify, result.Result);
            Assert.AreEqual(0u, NativeContract.Ledger.CurrentIndex(system.StoreView));

            // No peer is disconnected over it.
            sender.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Block_ScriptlessWitness_StaleActivationRecord_IsNotCalledInvalid()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            // The store still schedules HF_Iara for block 3. Header 1, only cached so far, is taken to
            // have rescheduled it to block 2, so the validators produced block 2 without the script.
            ActivateIara(system, height: 3);
            TestProbe sender = CreateTestProbe();
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);
            Header header1 = MakeHeader(1, genesis.Hash, genesis.Header.Timestamp, s_currentKeys, 5, scriptless: false);
            Header header2 = MakeHeader(2, header1.Hash, header1.Timestamp, s_currentKeys, 5, scriptless: true);
            Assert.IsTrue(system.HeaderCache.Add(header1));
            Block block2 = new() { Header = header2, Transactions = [] };

            sender.Send(system.Blockchain, block2);

            // The record read from a state older than the parent proves nothing: this honest block is
            // "not verifiable yet", and no peer is disconnected over it.
            Blockchain.RelayResult result = sender.ExpectMsg<Blockchain.RelayResult>(Timeout, cancellationToken: CancellationToken.None);
            Assert.AreSame(block2, result.Inventory);
            Assert.AreEqual(VerifyResult.UnableToVerify, result.Result);
            Assert.AreEqual(0u, NativeContract.Ledger.CurrentIndex(system.StoreView));
            sender.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Block_ScriptlessWitness_IsVerifiedAgainOnceParentPersisted()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            TestProbe sender = CreateTestProbe();
            (Header header1, Header header2) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));
            Block block2 = new() { Header = header2, Transactions = [] };
            sender.Send(system.Blockchain, block2);
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);

            // The blocks catch up. Persisting block 1 brings the elected set into the state.
            ReplaceCommittee(system, s_electedKeys.Select(k => k.PublicKey).ToArray());
            Block block1 = new() { Header = header1, Transactions = [] };
            sender.Send(system.Blockchain, block1);
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.Succeed, Timeout, cancellationToken: CancellationToken.None);

            // Block 2 is taken up again on its own and accepted this time.
            AwaitAssert(
                () => Assert.AreEqual(header2.Hash, NativeContract.Ledger.CurrentHash(system.StoreView)),
                Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(2u, NativeContract.Ledger.CurrentIndex(system.StoreView));
        }

        [TestMethod]
        public void Block_ScriptlessWitness_StillBadOnceParentPersisted_IsRejected()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            TestProbe verdicts = WatchVerdicts(system);
            TestProbe sender = CreateTestProbe();
            (Header header1, _) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));
            // Honestly signed, but one signature short: it looks exactly like the undecided case
            // while the state of block 1 is missing.
            Header header2 = MakeHeader(2, header1.Hash, header1.Timestamp, s_electedKeys, 4, scriptless: true);
            Block block2 = new() { Header = header2, Transactions = [] };
            sender.Send(system.Blockchain, block2);
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);

            ReplaceCommittee(system, s_electedKeys.Select(k => k.PublicKey).ToArray());
            Block block1 = new() { Header = header1, Transactions = [] };
            sender.Send(system.Blockchain, block1);
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.Succeed, Timeout, cancellationToken: CancellationToken.None);

            // Now the verdict is conclusive: the block kept for height 2 is taken up again on its own
            // and refused. Nothing is said to the peer that sent it, a block taken up again having no
            // sender of its own, so the verdict is read where the ledger publishes it.
            AwaitAssert(
                () => Assert.AreEqual(1u, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                Timeout, cancellationToken: CancellationToken.None);
            Blockchain.RelayResult refused = verdicts.FishForMessage<Blockchain.RelayResult>(
                r => r.Inventory is Block && r.Result == VerifyResult.Invalid,
                Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(block2.Hash, ((Block)refused.Inventory).Hash, "the block that was kept is the one refused");
        }

        [TestMethod]
        public void Block_ScriptlessWitness_MoreDistinctCopiesThanKept_AreNotRetried()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            TestProbe verdicts = WatchVerdicts(system);
            TestProbe sender = CreateTestProbe();
            (Header header1, Header header2) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));

            // Distinct blocks at the same height can not all be honest. Only a few copies are kept
            // for the retry, so a peer can not pile up arbitrary many of them while the state lags.
            // These four are one signature short, which can not be told before the state catches up.
            var kept = new List<UInt256>();
            for (int i = 1; i <= 4; i++)
            {
                Header distinct = MakeHeader(2, header1.Hash, header1.Timestamp + (ulong)i * 15_000, s_electedKeys, 4, scriptless: true);
                Block block = new() { Header = distinct, Transactions = [] };
                kept.Add(block.Hash);
                TestProbe probe = CreateTestProbe();
                probe.Send(system.Blockchain, block);
                probe.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);
            }

            // The honest block is the fifth distinct one: nothing is kept for it.
            sender.Send(system.Blockchain, new Block { Header = header2, Transactions = [] });
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);

            ReplaceCommittee(system, s_electedKeys.Select(k => k.PublicKey).ToArray());
            sender.Send(system.Blockchain, new Block { Header = header1, Transactions = [] });
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.Succeed, Timeout, cancellationToken: CancellationToken.None);

            // The four that were kept are taken up again and refused; the honest one, which was not
            // kept, is not among them and has to come from the ordinary block sync. Reading the verdicts
            // where the ledger publishes them is what tells the two apart, a block taken up again
            // having no sender of its own.
            var refused = new List<UInt256>();
            for (int i = 0; i < kept.Count; i++)
                refused.Add(((Block)verdicts.FishForMessage<Blockchain.RelayResult>(
                    r => r.Inventory is Block && r.Result == VerifyResult.Invalid,
                    Timeout, cancellationToken: CancellationToken.None).Inventory).Hash);
            Assert.AreSequenceEqual(kept.OrderBy(h => h), refused.OrderBy(h => h),
                "every block that was kept is taken up again and refused, and only those");
            Assert.AreEqual(1u, NativeContract.Ledger.CurrentIndex(system.StoreView));
        }

        [TestMethod]
        public void Header_ScriptlessWitness_ParentStateMissing_HoldsBackOnlyThePeerThatReportedIt()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            (Header header1, Header header2) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));
            TestProbe peer = RegisterPeer(system, height: 10);

            // While nothing is in the way, headers are requested.
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            peer.Send(system.Blockchain, new[] { header2 });

            // The header is not accepted: the validator set it must be checked against is not in the
            // state. The peer is not asked for the same headers again; the blocks are fetched by height,
            // in the ordinary window, instead. The request for blocks comes once the header was taken
            // up, so the cache tells by then whether it was taken.
            Message request = peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
            Assert.IsNull(system.HeaderCache[2]);
            var payload = (GetBlockByIndexPayload)request.Payload!;
            Assert.AreEqual(1u, payload.IndexStart);
            Assert.AreEqual((short)10, payload.Count, "the request is not cut at the header that has to wait");
            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);

            // One peer reporting a waiting header holds nobody else back: a peer that connects after it
            // is asked for headers all the same.
            TestProbe other = RegisterPeer(system, height: 10);
            other.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            // Block 1 is persisted, and the peer delivered it, so its session is taken up again on that
            // block. The header could be verified now, but headers are asked for again on the periodic
            // tick, not on the spot.
            Block block1 = new() { Header = header1, Transactions = [] };
            system.TaskManager.Tell(block1, peer.Ref);
            system.TaskManager.Tell(new Blockchain.PersistCompleted(block1), ActorRefs.NoSender);
            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);

            system.TaskManager.Tell(new TaskManager.Timer(), ActorRefs.NoSender);
            Message resumed = peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(2u, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);
        }

        [TestMethod]
        public void Header_ScriptlessWitness_ParentStateMissing_TwoPeersReportingIt_HoldBackNobodyElse()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            (Header header1, Header header2) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));
            TestProbe peer = RegisterPeer(system, height: 10);
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
            peer.Send(system.Blockchain, new[] { header2 });
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);

            // A second peer reports one as well, for a header of its own making: one signature short.
            // While the state of the parent is missing that can not be told from the honest one, so the
            // report is taken like any other, and it holds that peer back in the same way.
            TestProbe second = RegisterPeer(system, height: 20);
            second.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
            Header forged = MakeHeader(2, header1.Hash, header1.Timestamp, s_electedKeys, 4, scriptless: true);
            second.Send(system.Blockchain, new[] { forged });
            Assert.AreEqual(MessageCommand.GetBlockByIndex, second.ExpectMsg<Message>(
                m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None).Command);

            // Nobody else is held back, not by two reports: a peer that connects after them is asked
            // for headers like always.
            TestProbe latePeer = RegisterPeer(system, height: 40);
            Assert.AreEqual(MessageCommand.GetHeaders, latePeer.ExpectMsg<Message>(
                m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None).Command);

            // Block 1 is persisted: the first peer's header could be verified now, but headers are
            // asked for again on the periodic tick, not on the spot.
            system.TaskManager.Tell(new Blockchain.PersistCompleted(new Block { Header = header1, Transactions = [] }), ActorRefs.NoSender);
            system.TaskManager.Tell(new TaskManager.Timer(), ActorRefs.NoSender);
            Message resumed = peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(2u, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);
        }

        [TestMethod]
        public void Sync_AcrossAValidatorChange_FetchesBlocksAheadAndDoesNotAskHeadersPerBlock()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);
            TestProbe peer = RegisterPeer(system, height: 10);
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            // An honest chain that hands consensus over to a new validator set in block 1, the way an
            // election does. From block 2 on the headers leave their script out. The state only reached
            // genesis and still holds the old set, so header sync can take block 1 but no further:
            // the others have to wait for the state of their parent.
            const int Length = 6;
            Block[] blocks = new Block[Length + 1];
            (Header header1, Header header2) = MakeHeaders(system);
            blocks[1] = new Block { Header = header1, Transactions = [] };
            blocks[2] = new Block { Header = header2, Transactions = [] };
            for (uint i = 3; i <= Length; i++)
            {
                Header header = MakeHeader(i, blocks[i - 1].Hash, blocks[i - 1].Header.Timestamp, s_electedKeys, 5, scriptless: true);
                blocks[i] = new Block { Header = header, Transactions = [] };
            }
            peer.Send(system.Blockchain, blocks.Skip(1).Select(b => b.Header).ToArray());
            AwaitAssert(
                () => Assert.AreEqual(1, system.HeaderCache.Count, $"only the header whose parent is persisted is taken (last={system.HeaderCache.Last?.Index})"),
                Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(0u, NativeContract.Ledger.CurrentIndex(system.StoreView));

            // The blocks are asked for by height in the ordinary window. A peer that is ten blocks
            // ahead has all of them, and they can be verified one after another as their parents land,
            // so nothing is gained by stopping the request at the waiting header.
            Message request = peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
            var payload = (GetBlockByIndexPayload)request.Payload!;
            Assert.AreEqual(1u, payload.IndexStart);
            Assert.AreEqual((short)10, payload.Count, "the whole range the peer announced is asked for");

            // The honest peer answers with the blocks, in whatever order they arrive. Each one reaches
            // the task manager first and the ledger right after, the way a remote node hands it on.
            for (int i = Length; i >= 2; i--)
            {
                peer.Send(system.TaskManager, blocks[i]);
                peer.Send(system.Blockchain, blocks[i]);
                peer.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);
            }
            Assert.AreEqual(0u, NativeContract.Ledger.CurrentIndex(system.StoreView), "nothing is persisted before block 1");

            // Block 1 arrives last. Persisting it brings the elected set into the state.
            ReplaceCommittee(system, s_electedKeys.Select(k => k.PublicKey).ToArray());
            peer.Send(system.TaskManager, blocks[1]);
            peer.Send(system.Blockchain, blocks[1]);

            // Everything the node tells this peer from here on, kept whole: a wait that skips what it
            // is not waiting for would throw a request for headers away with the rest. Block 1 is
            // accepted, and taking it up again on every block it delivered ends the wait for the next
            // header with the first of them. Headers are nevertheless asked for on the periodic tick
            // only, since asking after each block would pull the same headers over and over.
            var said = new List<object>();
            AwaitAssert(() =>
            {
                said.AddRange(peer.ReceiveWhile<object>(_ => true, TimeSpan.FromMilliseconds(200), cancellationToken: CancellationToken.None));
                Assert.IsTrue(said.OfType<Blockchain.RelayResult>().Any(r => r.Result == VerifyResult.Succeed), "block 1 is accepted");
            }, Timeout, cancellationToken: CancellationToken.None);
            AwaitAssert(
                () => Assert.AreEqual((uint)Length, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                Timeout, cancellationToken: CancellationToken.None);
            said.AddRange(peer.ReceiveWhile<object>(_ => true, TimeSpan.FromMilliseconds(200), cancellationToken: CancellationToken.None));
            IReadOnlyList<Message> asked = said.OfType<Message>().ToList();
            Assert.IsFalse(asked.Any(m => m.Command == MessageCommand.GetHeaders),
                $"headers were asked for: {string.Join(", ", asked.Select(m => m.Command))}");

            system.TaskManager.Tell(new TaskManager.Timer(), ActorRefs.NoSender);
            Message resumed = peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual((uint)Length + 1, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);
        }

        [TestMethod]
        public void Header_ScriptlessWitness_ParentPersisted_DoesNotHoldBackThePeer()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);
            TestProbe peer = RegisterPeer(system, height: 10);
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            // The parent is persisted, so a rejection here is a real one: the peer is not held back
            // for it. The request that follows comes once the header was taken up, so the cache tells
            // by then whether it was taken.
            Header header1 = MakeHeader(1, genesis.Hash, genesis.Header.Timestamp, s_currentKeys, 4, scriptless: true);
            peer.Send(system.Blockchain, new[] { header1 });

            Message request = peer.ExpectMsg<Message>(m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(0, system.HeaderCache.Count);
            Assert.AreEqual(MessageCommand.GetHeaders, request.Command);
        }

        [TestMethod]
        public void Sync_FromGenesis_AcrossTheActivationHeight_IsCarriedByTheBlocksAlone()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);

            // The way it happens on chain: the committee schedules the hardfork in block 2, for
            // block 4. A node that is still at genesis has no record of it in its state, so it can
            // not tell whether a header without a script is meant to be valid.
            const uint ScheduledIn = 2, Activation = 4, Length = 8;
            void OnCommitting(NeoSystem _, Block block, DataCache snapshot, IReadOnlyList<Blockchain.ApplicationExecuted> __)
            {
                if (block.Index != ScheduledIn) return;
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray()),
                    new StorageItem(Activation));
            }
            Blockchain.Committing += OnCommitting;
            try
            {
                Block[] blocks = new Block[Length + 1];
                blocks[1] = new Block { Header = MakeHeader(1, genesis.Hash, genesis.Header.Timestamp, s_currentKeys, 5, scriptless: false), Transactions = [] };
                for (uint i = 2; i <= Length; i++)
                {
                    Header header = MakeHeader(i, blocks[i - 1].Hash, blocks[i - 1].Header.Timestamp, s_currentKeys, 5, scriptless: i >= Activation);
                    blocks[i] = new Block { Header = header, Transactions = [] };
                }

                TestProbe peer = RegisterPeer(system, height: Length);
                peer.FishForMessage<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

                // Header sync takes the three headers that carry their script and stops at the first
                // one that does not: its parent state is not there yet.
                peer.Send(system.Blockchain, blocks.Skip(1).Select(b => b.Header).ToArray());
                AwaitAssert(
                    () => Assert.AreEqual((int)(Activation - 1), system.HeaderCache.Count, $"last={system.HeaderCache.Last?.Index}"),
                    Timeout, cancellationToken: CancellationToken.None);
                Message request = peer.FishForMessage<Message>(m => m.Command == MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
                Assert.AreEqual(1u, ((GetBlockByIndexPayload)request.Payload!).IndexStart);
                Assert.AreEqual((short)Length, ((GetBlockByIndexPayload)request.Payload!).Count);

                // The blocks come in by height. Each one is verified against the state of its parent
                // as soon as that is persisted, so the chain crosses the activation height without
                // ever seeing the headers again. Nothing is waited for on the way: a wait that skips
                // what it is not waiting for would throw a request for headers away with the rest.
                for (uint i = 1; i <= Length; i++)
                {
                    peer.Send(system.TaskManager, blocks[i]);
                    peer.Send(system.Blockchain, blocks[i]);
                }
                AwaitAssert(
                    () => Assert.AreEqual(Length, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                    Timeout, cancellationToken: CancellationToken.None);
                for (uint i = 1; i <= Length; i++)
                    Assert.AreEqual(i >= Activation, NativeContract.Ledger.GetBlock(system.StoreView, i).Header.Witness.VerificationScript.IsEmpty, $"block {i}");

                // Everything the node told this peer since the blocks went out, in one piece: every
                // block was accepted, and the peer was not asked for headers, whatever else it was
                // asked for in the meantime. The blocks had to carry the chain across the activation
                // height on their own.
                IReadOnlyList<object> said = peer.ReceiveWhile<object>(_ => true, TimeSpan.FromMilliseconds(500), cancellationToken: CancellationToken.None);
                Assert.AreEqual((int)Length, said.OfType<Blockchain.RelayResult>().Count(r => r.Result == VerifyResult.Succeed), "every block is accepted");
                IReadOnlyList<Message> asked = said.OfType<Message>().ToList();
                Assert.IsFalse(asked.Any(m => m.Command == MessageCommand.GetHeaders),
                    $"headers were asked for: {string.Join(", ", asked.Select(m => m.Command))}");
            }
            finally
            {
                Blockchain.Committing -= OnCommitting;
            }
        }

        [TestMethod]
        public void Sync_HeightWhoseBlocksWereAllDroppedOrInvalid_IsAskedForAgain()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            (Header header1, Header header2) = MakeHeaders(system);
            Block block1 = new() { Header = header1, Transactions = [] };
            Block block2 = new() { Header = header2, Transactions = [] };

            // One honest peer and four that send a block of their own for height 2. Every one of them
            // is a session, so the task manager records height 2 as received from each of them.
            TestProbe honest = RegisterPeer(system, height: 10);
            TestProbe[] others = Enumerable.Range(0, 4).Select(_ => RegisterPeer(system, height: 10)).ToArray();
            honest.Send(system.Blockchain, new[] { header1, header2 });
            AwaitAssert(
                () => Assert.AreEqual(1, system.HeaderCache.Count, $"last={system.HeaderCache.Last?.Index}"),
                Timeout, cancellationToken: CancellationToken.None);
            foreach (TestProbe probe in others.Append(honest))
                probe.ReceiveWhile<Message>(_ => true, TimeSpan.FromMilliseconds(200), cancellationToken: CancellationToken.None);

            // The state only reached genesis: none of these can be judged yet, and the honest block
            // arrives when all four places for this height are taken.
            for (int i = 0; i < others.Length; i++)
            {
                Header forged = MakeHeader(2, header1.Hash, header1.Timestamp + (ulong)(i + 1) * 15_000, s_electedKeys, 4, scriptless: true);
                Block block = new() { Header = forged, Transactions = [] };
                others[i].Send(system.TaskManager, block);
                others[i].Send(system.Blockchain, block);
                others[i].FishForMessage<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);
            }
            honest.Send(system.TaskManager, block2);
            honest.Send(system.Blockchain, block2);
            honest.FishForMessage<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);

            // The blocks catch up, and the four kept for height 2 are taken up again. Now the state
            // of the parent is there, so they are conclusively invalid and their senders are cut off.
            ReplaceCommittee(system, s_electedKeys.Select(k => k.PublicKey).ToArray());
            honest.Send(system.TaskManager, block1);
            honest.Send(system.Blockchain, block1);
            // Everything the node tells this peer from here on, in one piece: the verdict for block 1
            // and whatever it asks for next.
            IReadOnlyList<object> said = honest.ReceiveWhile<object>(_ => true, TimeSpan.FromSeconds(1), cancellationToken: CancellationToken.None);
            AwaitAssert(
                () => Assert.AreEqual(1u, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                Timeout, cancellationToken: CancellationToken.None);
            foreach (TestProbe other in others)
                other.FishForMessage<Connection.Close>(_ => true, Timeout, cancellationToken: CancellationToken.None);
            Assert.IsTrue(said.OfType<Blockchain.RelayResult>().Any(r => r.Result == VerifyResult.Succeed), "block 1 is accepted");

            // Height 2 is the one the chain needs next and no block for it was kept. The task manager
            // has it down as received from every session, so it would never ask for it again and the
            // node would sit at height 1 for good. It has to be asked for again, from the peers that
            // are still there.
            Message[] requests = said.OfType<Message>().Where(m => m.Command == MessageCommand.GetBlockByIndex).ToArray();
            Assert.AreEqual(1, requests.Count(m => ((GetBlockByIndexPayload)m.Payload!).IndexStart == 2u),
                "the height the chain is waiting for is asked for again, and once: instead "
                + string.Join(", ", requests.Select(m => $"blocks from {((GetBlockByIndexPayload)m.Payload!).IndexStart}")));

            // And the honest block that arrives for it is persisted.
            honest.Send(system.TaskManager, block2);
            honest.Send(system.Blockchain, block2);
            honest.FishForMessage<Blockchain.RelayResult>(r => r.Result == VerifyResult.Succeed, Timeout, cancellationToken: CancellationToken.None);
            AwaitAssert(
                () => Assert.AreEqual(2u, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                Timeout, cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Block_FurtherAheadThanTheWindow_IsNotKept()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);

            // Three different blocks for one height from the same peer. Once a block is kept, the
            // peer is cut off for any further block of another hash at that height; when nothing is
            // kept, it is not. That tells whether something was kept without looking into the
            // private cache.
            IReadOnlyList<object> SendThreeBlocksFor(uint index)
            {
                TestProbe probe = CreateTestProbe();
                for (int i = 0; i < 3; i++)
                {
                    Header header = MakeHeader(index, genesis.Hash, genesis.Header.Timestamp + (ulong)i * 15_000, s_currentKeys, 5, scriptless: false);
                    probe.Send(system.Blockchain, new Block { Header = header, Transactions = [] });
                }
                return probe.ReceiveWhile<object>(_ => true, TimeSpan.FromSeconds(1), cancellationToken: CancellationToken.None);
            }

            // The last height the node asks for by itself: blocks are fetched in windows of
            // InvPayload.MaxHashesCount from the height it is at.
            IReadOnlyList<object> within = SendThreeBlocksFor(InvPayload.MaxHashesCount);
            Assert.AreEqual(3, within.OfType<Blockchain.RelayResult>().Count(r => r.Result == VerifyResult.UnableToVerify));
            Assert.AreEqual(2, within.OfType<Connection.Close>().Count(), "the first block is kept, so the second and the third have the peer cut off");

            // One height further the node is never going to ask for that block before the chain gets
            // there, so nothing is kept: a peer can not pile up blocks for arbitrary heights while
            // the headers are behind, and no peer is cut off over a block that was not needed.
            IReadOnlyList<object> beyond = SendThreeBlocksFor(InvPayload.MaxHashesCount + 1);
            Assert.AreEqual(3, beyond.OfType<Blockchain.RelayResult>().Count(r => r.Result == VerifyResult.UnableToVerify));
            Assert.AreEqual(0, beyond.OfType<Connection.Close>().Count(), "nothing is kept for a height outside the window");
        }

        [TestMethod]
        public void Block_ScriptlessWitness_BreaksARuleThatNeedsNoParentState_IsRefusedAtOnce()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);
            (Header header1, Header header2) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));

            // The state of block 1 is missing and these witnesses omit their script, which is reason
            // enough to keep a block. But each of them breaks a rule that holds whatever the state of
            // the parent is, so each is refused on the spot instead of taking one of the few places
            // kept for height 2 away from a block that can still turn out to be right.
            Header wrongParent = MakeHeader(2, genesis.Hash, header1.Timestamp, s_electedKeys, 5, scriptless: true);
            Header notAValidator = MakeHeader(2, header1.Hash, header1.Timestamp, s_electedKeys, 5, scriptless: true);
            notAValidator.PrimaryIndex = (byte)Settings.ValidatorsCount;
            Header notAValidatorEither = MakeHeader(2, header1.Hash, header1.Timestamp, s_electedKeys, 5, scriptless: true);
            notAValidatorEither.PrimaryIndex = (byte)(Settings.ValidatorsCount + 1);
            Header backwards = MakeHeader(2, header1.Hash, header1.Timestamp, s_electedKeys, 5, scriptless: true);
            backwards.Timestamp = header1.Timestamp;

            foreach (Header header in new[] { wrongParent, notAValidator, notAValidatorEither, backwards })
            {
                TestProbe probe = CreateTestProbe();
                probe.Send(system.Blockchain, new Block { Header = header, Transactions = [] });
                Blockchain.RelayResult result = probe.ExpectMsg<Blockchain.RelayResult>(Timeout, cancellationToken: CancellationToken.None);
                Assert.AreEqual(VerifyResult.Invalid, result.Result,
                    $"header {header.Hash} breaks a rule that no state of its parent could mend");
            }

            // All four places for height 2 are still free, so the honest block is kept and taken up
            // again once block 1 is persisted. Had the four above been kept, it would have had none.
            TestProbe sender = CreateTestProbe();
            sender.Send(system.Blockchain, new Block { Header = header2, Transactions = [] });
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);

            ReplaceCommittee(system, s_electedKeys.Select(k => k.PublicKey).ToArray());
            sender.Send(system.Blockchain, new Block { Header = header1, Transactions = [] });
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.Succeed, Timeout, cancellationToken: CancellationToken.None);
            AwaitAssert(
                () => Assert.AreEqual(2u, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                Timeout, cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Block_ScriptlessWitness_NoPlaceLeft_StillCutsOffAPeerThatSendsTwoBlocks()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            (Header header1, _) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));

            // Four peers take the four places kept for height 2.
            for (int i = 1; i <= 4; i++)
            {
                Header distinct = MakeHeader(2, header1.Hash, header1.Timestamp + (ulong)i * 15_000, s_electedKeys, 4, scriptless: true);
                TestProbe probe = CreateTestProbe();
                probe.Send(system.Blockchain, new Block { Header = distinct, Transactions = [] });
                probe.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);
            }

            // A fifth peer sends two different blocks for that height. Neither is kept, the places being
            // taken, but the second one still has it cut off: running out of room is no licence to keep
            // sending blocks of another hash for a height the node already has one from that peer for.
            TestProbe fifth = CreateTestProbe();
            for (int i = 1; i <= 2; i++)
            {
                Header distinct = MakeHeader(2, header1.Hash, header1.Timestamp + (ulong)(10 + i) * 15_000, s_electedKeys, 4, scriptless: true);
                fifth.Send(system.Blockchain, new Block { Header = distinct, Transactions = [] });
            }
            IReadOnlyList<object> said = fifth.ReceiveWhile<object>(_ => true, TimeSpan.FromSeconds(1), cancellationToken: CancellationToken.None);
            Assert.AreEqual(2, said.OfType<Blockchain.RelayResult>().Count(r => r.Result == VerifyResult.UnableToVerify));
            Assert.IsTrue(said.OfType<Connection.Close>().Any(),
                "the second block of another hash from one peer has it cut off, places or no places");
        }

        [TestMethod]
        public void Header_ScriptlessWitness_BreaksARuleThatNeedsNoParentState_DoesNotHoldBackThePeer()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);
            (Header header1, _) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));
            TestProbe peer = RegisterPeer(system, height: 10);
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            // The header omits its script and the state of block 1 is missing, but it does not follow
            // its parent: no state that is still missing could ever make it valid. It is not one to
            // wait for: the peer is not held back for it, and is asked for headers again.
            Header header2 = MakeHeader(2, genesis.Hash, header1.Timestamp, s_electedKeys, 5, scriptless: true);
            peer.Send(system.Blockchain, new[] { header2 });

            Message request = peer.ExpectMsg<Message>(m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(1, system.HeaderCache.Count);
            Assert.AreEqual(MessageCommand.GetHeaders, request.Command);
        }

        [TestMethod]
        public void Sync_NoHeightIsAskedForBeyondTheWindowTheLedgerKeepsBlocksFor()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            (Header header1, Header header2) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));
            uint ledgerHeight = NativeContract.Ledger.CurrentIndex(system.StoreView);

            // A peer far ahead of the chain. Its headers wait for the state of block 1, so the blocks
            // are asked for by height instead.
            TestProbe peer = RegisterPeer(system, height: 100_000);
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
            peer.Send(system.Blockchain, new[] { header2 });

            var payload = (GetBlockByIndexPayload)peer.ExpectMsg<Message>(
                m => m.Command == MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None).Payload!;
            uint last = payload.IndexStart + (uint)payload.Count - 1;
            Assert.AreEqual(ledgerHeight + 1, payload.IndexStart);

            // The ledger drops a block further ahead than InvPayload.MaxHashesCount above its own
            // height. A height asked for past that would be dropped on arrival, so it would be asked
            // for again and again and never tracked as received.
            Assert.IsTrue(last - ledgerHeight <= InvPayload.MaxHashesCount,
                $"heights {payload.IndexStart}..{last} reach past {ledgerHeight} + {InvPayload.MaxHashesCount}");
        }

        [TestMethod]
        public void Header_ExplicitWitness_Rejected_DoesNotHoldBackThePeer()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            (Header header1, _) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));
            TestProbe peer = RegisterPeer(system, height: 10);
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            // A header that carries its script never depends on the state, so its rejection is final.
            Header header2 = MakeHeader(2, header1.Hash, header1.Timestamp, s_electedKeys, 4, scriptless: false);
            peer.Send(system.Blockchain, new[] { header2 });

            Message request = peer.ExpectMsg<Message>(m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(1, system.HeaderCache.Count);
            Assert.AreEqual(MessageCommand.GetHeaders, request.Command);
        }

        [TestMethod]
        public void Header_ScriptlessWitness_ActivationMovedByTheParent_IsNotTakenFromAnOlderState()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            TestProbe verdicts = WatchVerdicts(system);
            // The store schedules HF_Iara for block 2. The block whose header is only cached so far,
            // block 1, moves it to block 4, as the committee may while it is not in force yet. From
            // the state of block 1 on, the validators of block 2 sign with their script as before.
            const uint MovedTo = 4;
            ActivateIara(system, height: 2);
            void OnCommitting(NeoSystem _, Block block, DataCache snapshot, IReadOnlyList<Blockchain.ApplicationExecuted> __)
            {
                if (block.Index != 1) return;
                snapshot.GetAndChange(
                    StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray()),
                    () => new StorageItem())!.Set(MovedTo);
            }
            Blockchain.Committing += OnCommitting;
            try
            {
                Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);
                Header header1 = MakeHeader(1, genesis.Hash, genesis.Header.Timestamp, s_currentKeys, 5, scriptless: false);
                Header header2 = MakeHeader(2, header1.Hash, header1.Timestamp, s_currentKeys, 5, scriptless: true);
                TestProbe peer = RegisterPeer(system, height: 10);
                peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

                // First the header arrives while the state is still at genesis. Read there, the record
                // says the hardfork is in force at this header, and the witness is good under it. But the
                // block that is still missing may have moved the activation, and only its state can tell:
                // the header waits for it. It is not taken into the header cache, which keeps what it is
                // given for good.
                peer.Send(system.Blockchain, new[] { header1, header2 });
                AwaitAssert(
                    () => Assert.AreEqual(1, system.HeaderCache.Count, $"last={system.HeaderCache.Last?.Index}"),
                    Timeout, cancellationToken: CancellationToken.None);
                Assert.IsNull(system.HeaderCache[2]);
                Message request = peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
                Assert.AreEqual(1u, ((GetBlockByIndexPayload)request.Payload!).IndexStart);

                // The block order: the block itself arrives while the state is still at genesis, and is
                // kept for the state of its parent, its witness not judged yet.
                Block block2 = new() { Header = header2, Transactions = [] };
                peer.Send(system.Blockchain, block2);
                Assert.AreEqual(VerifyResult.UnableToVerify, verdicts.FishForMessage<Blockchain.RelayResult>(r => r.Inventory is Block, Timeout, cancellationToken: CancellationToken.None).Result);

                // Block 1 is persisted and moves the activation. The block kept for height 2 is taken up
                // again and judged from the state of its parent: the rule does not apply there, and the
                // witness is not what the rule before it asks for. The same verdict as the header order.
                Block block1 = new() { Header = header1, Transactions = [] };
                peer.Send(system.TaskManager, block1);
                peer.Send(system.Blockchain, block1);
                peer.FishForMessage<Blockchain.RelayResult>(r => r.Result == VerifyResult.Succeed, Timeout, cancellationToken: CancellationToken.None);
                Assert.AreEqual(VerifyResult.Invalid, verdicts.FishForMessage<Blockchain.RelayResult>(r => r.Inventory is Block && r.Result == VerifyResult.Invalid, Timeout, cancellationToken: CancellationToken.None).Result);
                AwaitAssert(
                    () => Assert.AreEqual(1u, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                    Timeout, cancellationToken: CancellationToken.None);
                Assert.IsTrue(NativeContract.Policy.TryGetActivationHeightFromStorage(system.StoreView, Hardfork.HF_Iara, out uint moved));
                Assert.AreEqual(MovedTo, moved);
                peer.ReceiveWhile<object>(_ => true, TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);

                // The header order once more: the same header arrives now that the state of its parent is
                // there. Headers are asked for on the periodic tick, and the session is not held back any
                // more, nothing being missing now. The verdict is the one the waiting header was given: not
                // taken. Both are read from the state of the parent, where block 1 moved the hardfork past
                // this header, so the rule does not apply and the witness is not what the rule before it asks for.
                system.TaskManager.Tell(new TaskManager.Timer(), ActorRefs.NoSender);
                peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
                peer.Send(system.Blockchain, new[] { header2 });
                Message again = peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
                Assert.AreEqual(2u, ((GetBlockByIndexPayload)again.Payload!).IndexStart, "asked for the same header again: it was not taken");
                // Block 1 left the header cache as it was persisted, so the cache holds nothing.
                Assert.AreEqual(0, system.HeaderCache.Count);
                Assert.IsNull(system.HeaderCache[2]);

                // The header is good where the activation is at the height the store had it, which is
                // all the state of genesis knew: it is the move that it is judged by.
                using StoreCache stale = system.GetSnapshotCache();
                StorageKey record = StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray());
                stale.Delete(record);
                stale.Add(record, new StorageItem(2u));
                Assert.IsTrue(header2.Verify(Settings, stale, system.HeaderCache));
            }
            finally
            {
                Blockchain.Committing -= OnCommitting;
            }
        }

        [TestMethod]
        public void Sync_HeightAskedForAgain_IsAnsweredOverTheConnection_AndOnlyTheBadCopyHasItsSenderCutOff()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            TestProbe verdicts = WatchVerdicts(system);
            (Header header1, Header header2) = MakeHeaders(system);
            Block block1 = new() { Header = header1, Transactions = [] };
            Block block2 = new() { Header = header2, Transactions = [] };
            // The same block as far as its hash goes, the hash leaving the witness out: one signature short.
            Block bad = new() { Header = MakeHeader(2, header1.Hash, header1.Timestamp, s_electedKeys, 4, scriptless: true), Transactions = [] };
            Assert.AreEqual(block2.Hash, bad.Hash);

            // Two peers, each at the other end of a connection of its own. The honest one brings the
            // headers; the other is asked for headers too, like any peer, and has nothing to say to that.
            (IActorRef honest, TestProbe honestWire) = ConnectPeer(system, height: 10);
            (IActorRef liar, TestProbe liarWire) = ConnectPeer(system, height: 10);
            TakeOutbound(honest, honestWire, MessageCommand.GetHeaders);
            TakeOutbound(liar, liarWire, MessageCommand.GetHeaders);

            honest.Tell(AsReceived(Message.Create(MessageCommand.Headers, HeadersPayload.Create(header1, header2))));
            AwaitAssert(
                () => Assert.AreEqual(1, system.HeaderCache.Count, $"last={system.HeaderCache.Last?.Index}"),
                Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(1u, ((GetBlockByIndexPayload)TakeOutbound(honest, honestWire, MessageCommand.GetBlockByIndex).Payload!).IndexStart);

            // The bad copy comes first and is kept for the height, the state of block 1 being missing.
            // The honest one, of the same hash, is not: the place for that hash is taken.
            liar.Tell(AsReceived(Message.Create(MessageCommand.Block, bad)));
            Assert.AreEqual(VerifyResult.UnableToVerify, verdicts.FishForMessage<Blockchain.RelayResult>(r => r.Inventory is Block, Timeout, cancellationToken: CancellationToken.None).Result);
            honest.Tell(AsReceived(Message.Create(MessageCommand.Block, block2)));
            Assert.AreEqual(VerifyResult.UnableToVerify, verdicts.FishForMessage<Blockchain.RelayResult>(r => r.Inventory is Block, Timeout, cancellationToken: CancellationToken.None).Result);

            // The blocks catch up: block 1 is persisted, with the elected set in the state. The copy
            // kept for height 2 is taken up again and judged, and it is bad. The peer that sent it is
            // cut off, and only that one: the honest peer sent the same hash, and is not taken for it.
            ReplaceCommittee(system, s_electedKeys.Select(k => k.PublicKey).ToArray());
            honest.Tell(AsReceived(Message.Create(MessageCommand.Block, block1)));
            liarWire.FishForMessage<Tcp.Abort>(_ => true, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(VerifyResult.Invalid, verdicts.FishForMessage<Blockchain.RelayResult>(r => r.Inventory is Block && r.Result == VerifyResult.Invalid, Timeout, cancellationToken: CancellationToken.None).Result);
            AwaitAssert(
                () => Assert.AreEqual(1u, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                Timeout, cancellationToken: CancellationToken.None);

            // Height 2 is the one the chain needs next and nothing is kept for it any more, so it is
            // asked for again, from the honest connection. That connection has the hash of the block
            // down as known, from the copy it sent before, and would drop the answer: it takes one copy again.
            IReadOnlyList<object> said = HearWire(honest, honestWire, TimeSpan.FromMilliseconds(500));
            Assert.IsFalse(said.OfType<Tcp.Abort>().Any() || said.OfType<Tcp.Close>().Any(),
                $"the honest peer is cut off over a bad copy of the same hash that another peer sent; on the wire: {string.Join(", ", said.Select(m => m.GetType().Name))}");
            Message[] requests = said.OfType<Tcp.Write>().Select(ParseOutbound).Where(m => m.Command == MessageCommand.GetBlockByIndex).ToArray();
            Assert.IsTrue(requests.Any(m => ((GetBlockByIndexPayload)m.Payload!).IndexStart == 2u),
                $"height 2 is asked for again over the connection; asked: {string.Join(", ", requests.Select(m => ((GetBlockByIndexPayload)m.Payload!).IndexStart))}");

            // The honest peer answers with the very block it sent before, and this time it is taken:
            // the chain goes on, and the honest peer stays connected.
            honest.Tell(AsReceived(Message.Create(MessageCommand.Block, block2)));
            AwaitAssert(
                () => Assert.AreEqual(2u, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                Timeout, cancellationToken: CancellationToken.None);
            IReadOnlyList<object> rest = HearWire(honest, honestWire, TimeSpan.FromMilliseconds(500));
            Assert.IsFalse(rest.OfType<Tcp.Abort>().Any() || rest.OfType<Tcp.Close>().Any(), "the honest peer stays connected");
            Sys.Stop(honest);
        }

        /// <summary>
        /// Reads the sessions the task manager keeps, one per connection, as the tests of the task
        /// manager do. It is the barrier the retry test waits on: both connections have the hash of
        /// the block down as received before the verdict on the bad copy is handled.
        /// </summary>
        private static Dictionary<IActorRef, TaskSession> SessionsOf(NeoSystem system)
        {
            // The task manager of the system is a plain actor reference; the sessions are read off the
            // actor behind it, the way the tests of the task manager read its underlying actor.
            object cell = system.TaskManager.GetType()
                .GetField("_underlying_DoNotCallMeDirectly", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(system.TaskManager)!;
            object actor = cell.GetType()
                .GetProperty("Actor", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .GetValue(cell)!;
            Assert.IsNotNull(actor, "the task manager actor is reachable");
            FieldInfo field = typeof(TaskManager).GetField("sessions", BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Dictionary<IActorRef, TaskSession>)field.GetValue(actor)!;
        }

        [TestMethod]
        public void Retry_BothConnectionsAnswerTheSameHash_OnlyTheBadCopyHasItsSenderCutOff()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            TestProbe verdicts = WatchVerdicts(system);
            (Header header1, Header header2) = MakeHeaders(system);
            Block block1 = new() { Header = header1, Transactions = [] };
            Block block2 = new() { Header = header2, Transactions = [] };
            // The same block as far as its hash goes, the hash leaving the witness out: one signature short.
            Block bad = new() { Header = MakeHeader(2, header1.Hash, header1.Timestamp, s_electedKeys, 4, scriptless: true), Transactions = [] };
            Assert.AreEqual(block2.Hash, bad.Hash);
            Assert.IsTrue(system.HeaderCache.Add(header1));

            // Two peers, each at the other end of a connection of its own. Four others take the four
            // places kept for height 2 with blocks of their own, so the copies these two send are not
            // kept: the place for that height is full. Both connections still have the hash down as
            // received, and both are alive, the state of block 1 being missing.
            (IActorRef honest, TestProbe honestWire) = ConnectPeer(system, height: 10);
            (IActorRef liar, TestProbe liarWire) = ConnectPeer(system, height: 10);
            TakeOutbound(honest, honestWire, MessageCommand.GetHeaders);
            TakeOutbound(liar, liarWire, MessageCommand.GetHeaders);
            TestProbe[] others = Enumerable.Range(0, 4).Select(_ => RegisterPeer(system, height: 10)).ToArray();
            for (int i = 0; i < others.Length; i++)
            {
                Header forged = MakeHeader(2, header1.Hash, header1.Timestamp + (ulong)(i + 1) * 15_000, s_electedKeys, 4, scriptless: true);
                Block block = new() { Header = forged, Transactions = [] };
                others[i].Send(system.TaskManager, block);
                others[i].Send(system.Blockchain, block);
                others[i].FishForMessage<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);
            }
            honest.Tell(AsReceived(Message.Create(MessageCommand.Block, block2)));
            liar.Tell(AsReceived(Message.Create(MessageCommand.Block, bad)));
            // The barrier: both connections have the hash of height 2 down as received.
            AwaitAssert(() =>
            {
                Dictionary<IActorRef, TaskSession> sessions = SessionsOf(system);
                Assert.IsTrue(sessions.TryGetValue(honest, out TaskSession hs) && hs.ReceivedBlockHashes.TryGetValue(2, out UInt256 hh) && hh == block2.Hash, "honest recorded");
                Assert.IsTrue(sessions.TryGetValue(liar, out TaskSession ls) && ls.ReceivedBlockHashes.TryGetValue(2, out UInt256 lh) && lh == bad.Hash, "liar recorded");
            }, Timeout, cancellationToken: CancellationToken.None);

            // The blocks catch up: block 1 is persisted, with the elected set in the state. The four
            // kept for height 2 are taken up again and judged bad, their senders cut off, and the height
            // is asked for again from the two connections that are left.
            ReplaceCommittee(system, s_electedKeys.Select(k => k.PublicKey).ToArray());
            honest.Tell(AsReceived(Message.Create(MessageCommand.Block, block1)));
            AwaitAssert(() => Assert.AreEqual(1u, NativeContract.Ledger.CurrentIndex(system.StoreView)), Timeout, cancellationToken: CancellationToken.None);
            foreach (TestProbe other in others)
                other.FishForMessage<Connection.Close>(_ => true, Timeout, cancellationToken: CancellationToken.None);
            Message honestRequest = TakeOutbound(honest, honestWire, MessageCommand.GetBlockByIndex);
            Assert.AreEqual(2u, ((GetBlockByIndexPayload)honestRequest.Payload!).IndexStart);
            // The height is asked for from one connection; the other is told to take one copy of it
            // again all the same, so it can answer with its own witness for the same hash.

            // Both answer the retry, over their own connections, with the same hash and different
            // witnesses. The bad copy is judged while the height is still the one the chain needs, and
            // the honest copy is the one persisted. Only the connection that sent the bad copy is cut
            // off; the honest one stays, although it has the same hash down as received.
            liar.Tell(AsReceived(Message.Create(MessageCommand.Block, bad)));
            honest.Tell(AsReceived(Message.Create(MessageCommand.Block, block2)));
            liarWire.FishForMessage<Tcp.Abort>(_ => true, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(VerifyResult.Invalid, verdicts.FishForMessage<Blockchain.RelayResult>(r => r.Inventory is Block && r.Result == VerifyResult.Invalid, Timeout, cancellationToken: CancellationToken.None).Result);
            AwaitAssert(() => Assert.AreEqual(2u, NativeContract.Ledger.CurrentIndex(system.StoreView)), Timeout, cancellationToken: CancellationToken.None);
            IReadOnlyList<object> said = HearWire(honest, honestWire, TimeSpan.FromMilliseconds(500));
            Assert.IsFalse(said.OfType<Tcp.Abort>().Any() || said.OfType<Tcp.Close>().Any(),
                $"the honest peer is cut off over the bad copy another connection sent; on the wire: {string.Join(", ", said.Select(m => m.GetType().Name))}");
            Sys.Stop(honest);
        }
    }
}
