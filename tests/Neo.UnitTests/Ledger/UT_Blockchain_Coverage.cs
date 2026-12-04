// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Blockchain_Coverage.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.TestKit;
using Akka.TestKit.MsTest;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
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
using System.Numerics;
using System.Threading;

namespace Neo.UnitTests.Ledger
{
    [TestClass]
    public class UT_Blockchain_Coverage : TestKit
    {
        private NeoSystem _system;
        private TestProbe _sender;

        [TestInitialize]
        public void Initialize()
        {
            _system = TestBlockchain.GetSystem();
            _sender = CreateTestProbe();
        }

        [TestMethod]
        public void Import_EmptyBlocks_Completes()
        {
            _sender.Send(_system.Blockchain, new Blockchain.Import([], Verify: false));
            _sender.ExpectMsg<Blockchain.ImportCompleted>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void FillMemoryPool_Empty_Completes()
        {
            _sender.Send(_system.Blockchain, new Blockchain.FillMemoryPool([]));
            _sender.ExpectMsg<Blockchain.FillCompleted>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Headers_Genesis_IsAccepted()
        {
            var header = NativeContract.Ledger.GetHeader(_system.StoreView, 0);
            Assert.IsNotNull(header);
            _sender.Send(_system.Blockchain, new[] { header });
            // Headers processing may not reply; ensure no unexpected failure reply in short window.
            _sender.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Reverify_EmptyList_DoesNotFault()
        {
            _sender.Send(_system.Blockchain, new Blockchain.Reverify([]));
            _sender.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Relay_AlreadyKnownBlock_ReturnsAlreadyExists()
        {
            var genesis = NativeContract.Ledger.GetBlock(_system.StoreView, 0);
            Assert.IsNotNull(genesis);

            _sender.Send(_system.Blockchain, genesis);

            var result = _sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);

            Assert.AreSame(genesis, result.Inventory);
            Assert.AreEqual(VerifyResult.AlreadyExists, result.Result);
        }

        [TestMethod]
        public void Relay_OutOfOrderBlock_ReplaysAfterPredecessorPersists()
        {
            var keyBytes = new byte[32];
            keyBytes[0] = 0x42;
            var key = new KeyPair(keyBytes);
            var settings = TestProtocolSettings.SoleNode with
            {
                StandbyCommittee = [key.PublicKey],
                SeedList = []
            };
            using var system = new TestBlockchain.TestNeoSystem(settings);
            var sender = CreateTestProbe();
            var consensus = Contract.CreateMultiSigContract(1, [key.PublicKey]);

            Block CreateBlock(uint index, UInt256 prevHash, ulong timestamp)
            {
                var header = new Header
                {
                    Index = index,
                    PrevHash = prevHash,
                    Timestamp = timestamp,
                    Nonce = index,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = consensus.ScriptHash,
                    Witness = Witness.Empty
                };
                using var invocation = new ScriptBuilder();
                invocation.EmitPush(header.Sign(key, settings.Network));
                header.Witness = new Witness
                {
                    InvocationScript = invocation.ToArray(),
                    VerificationScript = consensus.Script
                };
                return new Block { Header = header, Transactions = [] };
            }

            sender.Send(system.Blockchain, new Blockchain.Import([], Verify: false));
            sender.ExpectMsg<Blockchain.ImportCompleted>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);

            var genesis = system.GenesisBlock;
            var first = CreateBlock(1, genesis.Hash, genesis.Timestamp + 1000);
            var second = CreateBlock(2, first.Hash, first.Timestamp + 1000);

            sender.Send(system.Blockchain, second);
            Assert.AreEqual(VerifyResult.UnableToVerify,
                sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None).Result);

            sender.Send(system.Blockchain, first);
            Assert.AreEqual(VerifyResult.Succeed,
                sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None).Result);
            Assert.IsTrue(SpinWait.SpinUntil(() => NativeContract.Ledger.CurrentIndex(system.StoreView) == 2,
                TimeSpan.FromSeconds(5)), "The cached successor block was not persisted.");
        }

        [TestMethod]
        public void EmptyScriptHeaders_DownloadParentThenResume()
        {
            var keyBytes = new byte[32];
            keyBytes[0] = 0x24;
            var key = new KeyPair(keyBytes);
            var settings = TestProtocolSettings.SoleNode with
            {
                StandbyCommittee = [key.PublicKey],
                SeedList = []
            };
            using var system = new TestBlockchain.TestNeoSystem(settings);
            using (var snapshot = system.GetSnapshotCache())
            {
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray()),
                    new StorageItem(BigInteger.One));
                snapshot.Commit();
            }

            var consensus = Contract.GetBFTAddress([key.PublicKey]);
            Block CreateBlock(uint index, UInt256 prevHash, ulong timestamp)
            {
                var header = new Header
                {
                    Index = index,
                    PrevHash = prevHash,
                    Timestamp = timestamp,
                    Nonce = index,
                    MerkleRoot = MerkleTree.ComputeRoot([]),
                    NextConsensus = consensus,
                    Witness = Witness.Empty
                };
                using var invocation = new ScriptBuilder();
                invocation.EmitPush(header.Sign(key, settings.Network));
                header.Witness = new Witness
                {
                    InvocationScript = invocation.ToArray(),
                    VerificationScript = ReadOnlyMemory<byte>.Empty
                };
                return new Block { Header = header, Transactions = [] };
            }

            var genesis = system.GenesisBlock;
            var first = CreateBlock(1, genesis.Hash, genesis.Timestamp + 1000);
            var second = CreateBlock(2, first.Hash, first.Timestamp + 1000);

            var peer = CreateTestProbe();
            peer.Send(system.TaskManager, new TaskManager.Register(new VersionPayload
            {
                UserAgent = "empty-script-sync-test",
                Capabilities = [new FullNodeCapability(2)]
            }));
            var initial = peer.ExpectMsg<Message>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
            Assert.AreEqual(MessageCommand.GetHeaders, initial.Command);

            // Header 1 can use the exact parent snapshot. Header 2 cannot be verified until block 1
            // persists, so the task manager must request block 1 rather than spin on GetHeaders.
            peer.Send(system.Blockchain, new[] { first.Header, second.Header });
            var blockRequest = peer.ExpectMsg<Message>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
            Assert.AreEqual(MessageCommand.GetBlockByIndex, blockRequest.Command);
            var blockRequestPayload = (GetBlockByIndexPayload)blockRequest.Payload!;
            Assert.AreEqual(1u, blockRequestPayload.IndexStart);
            Assert.AreEqual(2, blockRequestPayload.Count);

            peer.Send(system.TaskManager, first);
            peer.Send(system.Blockchain, first);
            var firstResult = peer.FishForMessage<Blockchain.RelayResult>(r => r.Inventory == first,
                TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
            Assert.AreEqual(VerifyResult.Succeed, firstResult.Result);
            Assert.IsTrue(SpinWait.SpinUntil(() => NativeContract.Ledger.CurrentIndex(system.StoreView) == 1,
                TimeSpan.FromSeconds(5)));
            Assert.IsNotNull(NativeContract.NEO.GetBlockValidators(system.StoreView, first.Hash, 2, settings),
                "Persisting the activation block must write historical validators for its child.");

            // Retry the deferred header against the newly persisted parent. It must now verify from the
            // historical record, after which its full block can be accepted and persisted normally.
            peer.Send(system.Blockchain, new[] { second.Header });
            Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2,
                TimeSpan.FromSeconds(5)), "The deferred header was not accepted after its parent persisted.");
            // Height 2 was already covered by the first block request, so it must not be requested twice.
            peer.Send(system.TaskManager, second);
            peer.Send(system.Blockchain, second);
            var secondResult = peer.FishForMessage<Blockchain.RelayResult>(r => r.Inventory == second,
                TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
            Assert.AreEqual(VerifyResult.Succeed, secondResult.Result);
            Assert.IsTrue(SpinWait.SpinUntil(() => NativeContract.Ledger.CurrentIndex(system.StoreView) == 2,
                TimeSpan.FromSeconds(5)));
        }

        [TestMethod]
        public void FutureEmptyScriptBlock_IsDeferredUntilParentPersists()
        {
            var keyBytes = new byte[32];
            keyBytes[0] = 0x25;
            var key = new KeyPair(keyBytes);
            var settings = TestProtocolSettings.SoleNode with
            {
                StandbyCommittee = [key.PublicKey],
                SeedList = []
            };
            using var system = new TestBlockchain.TestNeoSystem(settings);
            using (var snapshot = system.GetSnapshotCache())
            {
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray()),
                    new StorageItem(BigInteger.One));
                snapshot.Commit();
            }

            Block CreateBlock(uint index, UInt256 prevHash, ulong timestamp)
            {
                var header = new Header
                {
                    Index = index,
                    PrevHash = prevHash,
                    Timestamp = timestamp,
                    Nonce = index,
                    MerkleRoot = MerkleTree.ComputeRoot([]),
                    NextConsensus = Contract.GetBFTAddress([key.PublicKey]),
                    Witness = Witness.Empty
                };
                using var invocation = new ScriptBuilder();
                invocation.EmitPush(header.Sign(key, settings.Network));
                header.Witness = new Witness
                {
                    InvocationScript = invocation.ToArray(),
                    VerificationScript = ReadOnlyMemory<byte>.Empty
                };
                return new Block { Header = header, Transactions = [] };
            }

            var genesis = system.GenesisBlock;
            var first = CreateBlock(1, genesis.Hash, genesis.Timestamp + 1000);
            var second = CreateBlock(2, first.Hash, first.Timestamp + 1000);
            var sender = CreateTestProbe();

            // Cache only the parent header, leaving the block state at genesis. The child block arrives
            // before its parent and must be deferred, not reported as invalid.
            sender.Send(system.Blockchain, new[] { first.Header });
            Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 1,
                TimeSpan.FromSeconds(5)));
            sender.Send(system.Blockchain, second);
            Assert.AreEqual(VerifyResult.UnableToVerify,
                sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None).Result);

            sender.Send(system.Blockchain, first);
            Assert.AreEqual(VerifyResult.Succeed,
                sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None).Result);
            Assert.IsTrue(SpinWait.SpinUntil(() => NativeContract.Ledger.CurrentIndex(system.StoreView) == 2,
                TimeSpan.FromSeconds(5)), "The deferred child was not replayed after its parent persisted.");
        }

        [TestMethod]
        public void Idle_DoesNotFault()
        {
            _sender.Send(_system.Blockchain, Neo.IO.Actors.Idle.Instance);
            _sender.ExpectNoMsg(TimeSpan.FromMilliseconds(300), cancellationToken: CancellationToken.None);
        }

        [TestMethod]
        public void Props_CreatesActor()
        {
            var props = Blockchain.Props(_system);
            Assert.IsNotNull(props);
        }
    }
}
