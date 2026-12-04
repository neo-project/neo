// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Blockchain_ImplicitWitness.cs file belongs to the neo project and is free
// software distributed under the MIT license, see the
// accompanying LICENSE file in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistributions in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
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
using System.Linq;
using System.Numerics;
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
        /// Builds a header that hands consensus over to <paramref name="signers"/> themselves and is
        /// signed by the first <paramref name="signatures"/> of them, in the order the script lists them.
        /// </summary>
        private static Header MakeHeader(
            uint index, UInt256 prevHash, ulong prevTimestamp, KeyPair[] signers, int signatures, bool scriptless)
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
                NextConsensus = script.ToScriptHash(),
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
            Header header1 = MakeHeader(1, genesis.Hash, genesis.Header.Timestamp, s_currentKeys, 5, scriptless: false);
            // Block 1 keeps the current set: the script built from s_currentKeys hashes to their address.
            // It has to hand over to the elected set, so NextConsensus is replaced accordingly.
            byte[] electedScript = Contract.CreateMultiSigRedeemScript(5, s_electedKeys.Select(k => k.PublicKey).ToArray());
            header1.NextConsensus = electedScript.ToScriptHash();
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

            // Now the verdict is conclusive.
            AwaitAssert(
                () => Assert.AreEqual(1u, NativeContract.Ledger.CurrentIndex(system.StoreView)),
                Timeout, cancellationToken: CancellationToken.None);
            sender.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Block_ScriptlessWitness_MoreDistinctCopiesThanKept_AreNotRetried()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            TestProbe sender = CreateTestProbe();
            (Header header1, Header header2) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));

            // Distinct blocks at the same height can not all be honest. Only a few copies are kept
            // for the retry, so a peer can not pile up arbitrary many of them while the state lags.
            // These four are one signature short, which can not be told before the state catches up.
            for (int i = 1; i <= 4; i++)
            {
                Header distinct = MakeHeader(2, header1.Hash, header1.Timestamp + (ulong)i * 15_000, s_electedKeys, 4, scriptless: true);
                TestProbe probe = CreateTestProbe();
                probe.Send(system.Blockchain, new Block { Header = distinct, Transactions = [] });
                probe.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);
            }

            // The honest block is the fifth distinct one: nothing is kept for it.
            sender.Send(system.Blockchain, new Block { Header = header2, Transactions = [] });
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.UnableToVerify, Timeout, cancellationToken: CancellationToken.None);

            ReplaceCommittee(system, s_electedKeys.Select(k => k.PublicKey).ToArray());
            sender.Send(system.Blockchain, new Block { Header = header1, Transactions = [] });
            sender.ExpectMsg<Blockchain.RelayResult>(r => r.Result == VerifyResult.Succeed, Timeout, cancellationToken: CancellationToken.None);

            // It is not taken up again by itself; the ordinary block sync fetches it again.
            sender.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
            Assert.AreEqual(1u, NativeContract.Ledger.CurrentIndex(system.StoreView));
        }

        [TestMethod]
        public void Header_ScriptlessWitness_ParentStateMissing_PausesHeaderSync()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            (Header header1, Header header2) = MakeHeaders(system);
            Assert.IsTrue(system.HeaderCache.Add(header1));
            TestProbe peer = RegisterPeer(system, height: 10);

            // While nothing is in the way, headers are requested.
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            peer.Send(system.Blockchain, new[] { header2 });

            // The header is not accepted: the validator set it must be checked against is not in
            // the state. Header sync pauses here instead of hammering the same request, and the
            // blocks are fetched up to (and including) the waiting header.
            Assert.IsNull(system.HeaderCache[2]);
            Message request = peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
            var payload = (GetBlockByIndexPayload)request.Payload!;
            Assert.AreEqual(1u, payload.IndexStart);
            Assert.AreEqual((short)2, payload.Count, "the request stops at the header that has to wait");
            peer.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);

            // Block 1 is persisted: the wait is over and headers are requested again.
            system.TaskManager.Tell(new Blockchain.PersistCompleted(new Block { Header = header1, Transactions = [] }), ActorRefs.NoSender);
            TestProbe latePeer = RegisterPeer(system, height: 10);
            Message resumed = latePeer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(2u, ((GetBlockByIndexPayload)resumed.Payload!).IndexStart);
        }

        [TestMethod]
        public void Header_ScriptlessWitness_ParentPersisted_DoesNotPauseHeaderSync()
        {
            using TestBlockchain.TestNeoSystem system = new(Settings);
            ActivateIara(system);
            Block genesis = NativeContract.Ledger.GetBlock(system.StoreView, 0);
            TestProbe peer = RegisterPeer(system, height: 10);
            peer.ExpectMsg<Message>(m => m.Command == MessageCommand.GetHeaders, Timeout, cancellationToken: CancellationToken.None);

            // The parent is persisted, so a rejection here is a real one and must not pause anything.
            Header header1 = MakeHeader(1, genesis.Hash, genesis.Header.Timestamp, s_currentKeys, 4, scriptless: true);
            peer.Send(system.Blockchain, new[] { header1 });

            Assert.AreEqual(0, system.HeaderCache.Count);
            Message request = peer.ExpectMsg<Message>(m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(MessageCommand.GetHeaders, request.Command);
        }

        [TestMethod]
        public void Header_ExplicitWitness_Rejected_DoesNotPauseHeaderSync()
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

            Assert.AreEqual(1, system.HeaderCache.Count);
            Message request = peer.ExpectMsg<Message>(m => m.Command is MessageCommand.GetHeaders or MessageCommand.GetBlockByIndex, Timeout, cancellationToken: CancellationToken.None);
            Assert.AreEqual(MessageCommand.GetHeaders, request.Command);
        }
    }
}
