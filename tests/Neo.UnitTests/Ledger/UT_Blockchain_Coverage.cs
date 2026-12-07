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

using Akka.Actor;
using Akka.TestKit;
using Akka.TestKit.MsTest;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Collections.Concurrent;
using System.Linq;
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

        /// <summary>A chain of one node, initialized with the height Iara starts on.</summary>
        private (TestBlockchain.TestNeoSystem System, KeyPair Key, ProtocolSettings Settings, Contract Consensus) CreateChain(TestProbe sender, uint iaraAt)
        {
            var keyBytes = new byte[32];
            keyBytes[0] = 0x42;
            var key = new KeyPair(keyBytes);
            var settings = TestProtocolSettings.SoleNode with
            {
                StandbyCommittee = [key.PublicKey],
                SeedList = []
            };
            var system = new TestBlockchain.TestNeoSystem(settings);
            sender.Send(system.Blockchain, new Blockchain.Import([], Verify: false));
            sender.ExpectMsg<Blockchain.ImportCompleted>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
            using (var snapshot = system.GetSnapshotCache())
            {
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray()), new StorageItem(iaraAt));
                snapshot.Commit();
            }
            return (system, key, settings, Contract.CreateMultiSigContract(1, [key.PublicKey]));
        }

        /// <summary>
        /// A header signed by the key of the chain. The consensus nodes of every block are the ones of
        /// the block before it, so from Iara on the witness of a block leaves the script out, while the
        /// witness of the first block carries it, as there is nothing to compare its consensus nodes with.
        /// </summary>
        private static Header CreateSignedHeader(KeyPair key, ProtocolSettings settings, Contract consensus, uint index, UInt256 prevHash, ulong timestamp, bool carryScript)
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
                VerificationScript = carryScript ? consensus.Script : ReadOnlyMemory<byte>.Empty
            };
            return header;
        }

        /// <summary>The block of a header, with no transactions.</summary>
        private static Block BlockOf(Header header)
        {
            return new Block { Header = header, Transactions = [] };
        }

        /// <summary>The same block with its witness carrying the script: the hash of a block leaves the witness out.</summary>
        private static Block CarryingTheScript(Block block, byte[] script)
        {
            Header header = block.Header.Clone();
            header.Witness = new Witness { InvocationScript = block.Header.Witness.InvocationScript, VerificationScript = script };
            return BlockOf(header);
        }

        /// <summary>Relays the inventory the way a node receiving it does, and returns the result.</summary>
        private static Blockchain.RelayResult Relay(TestProbe sender, TestBlockchain.TestNeoSystem system, IInventory inventory)
        {
            sender.Send(system.Blockchain, inventory);
            return sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
        }

        private static void PersistedHeightIs(NeoSystem system, uint height)
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => NativeContract.Ledger.CurrentIndex(system.StoreView) == height, TimeSpan.FromSeconds(5)),
                $"The chain is not persisted up to {height}.");
        }

        private static void IsNotPersistedAt(NeoSystem system, uint height)
        {
            Assert.IsFalse(SpinWait.SpinUntil(() => NativeContract.Ledger.CurrentIndex(system.StoreView) == height, TimeSpan.FromMilliseconds(500)),
                $"The chain is persisted up to {height}.");
        }

        /// <summary>Collects the relay results the blockchain of the chain publishes, in the system of the chain.</summary>
        private static ConcurrentQueue<Blockchain.RelayResult> RelayResultsOf(TestBlockchain.TestNeoSystem system)
        {
            var results = new ConcurrentQueue<Blockchain.RelayResult>();
            var collector = system.ActorSystem.ActorOf(Props.Create(() => new RelayResultCollector(results)));
            system.ActorSystem.EventStream.Subscribe(collector, typeof(Blockchain.RelayResult));
            return results;
        }

        private sealed class RelayResultCollector(ConcurrentQueue<Blockchain.RelayResult> results) : UntypedActor
        {
            protected override void OnReceive(object message)
            {
                if (message is Blockchain.RelayResult result) results.Enqueue(result);
            }
        }

        [TestMethod]
        public void Relay_BlockWithACachedHeader_AndAnotherWitness_IsRejected()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender, iaraAt: 2);
            using (system)
            {
                var genesis = system.GenesisBlock;
                var first = BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true));
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, first).Result);
                PersistedHeightIs(system, 1);

                // The header of the next block is received and verified on its own.
                var header = CreateSignedHeader(key, settings, consensus, 2, first.Hash, first.Timestamp + 1000, carryScript: false);
                sender.Send(system.Blockchain, new[] { header });
                Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)));

                // The block has the hash of that header and a witness that carries a script it has to
                // leave out. The hash does not cover the witness, so the witness is verified here, and
                // the failure is against the node that sent this copy alone.
                var carrying = CarryingTheScript(BlockOf(header), consensus.Script);
                Assert.AreEqual(header.Hash, carrying.Hash);
                var result = Relay(sender, system, carrying);
                Assert.AreEqual(VerifyResult.Invalid, result.Result);
                Assert.AreEqual(sender.TestActor, result.Source);
                IsNotPersistedAt(system, 2);

                // The block with the witness the header was verified with is persisted.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, BlockOf(header)).Result);
                PersistedHeightIs(system, 2);
            }
        }

        [TestMethod]
        public void Relay_BlockAheadOfTheState_IsPersistedOnlyWithTheWitnessTheChainRequires()
        {
            // The same block, with a witness that carries the script from Iara on, reaches the chain
            // with its header verified ahead of the state and without that: the verdict is the same.
            foreach (bool headerAheadOfTheState in new[] { true, false })
            {
                var sender = CreateTestProbe();
                var (system, key, settings, consensus) = CreateChain(sender, iaraAt: 2);
                using (system)
                {
                    var genesis = system.GenesisBlock;
                    var first = BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true));
                    // The consensus nodes of the second block are the ones of the first one: from Iara
                    // on, its witness leaves the script out.
                    var second = BlockOf(CreateSignedHeader(key, settings, consensus, 2, first.Hash, first.Timestamp + 1000, carryScript: false));
                    var carrying = CarryingTheScript(second, consensus.Script);
                    Assert.AreEqual(second.Hash, carrying.Hash);

                    if (headerAheadOfTheState)
                    {
                        // The headers are verified while the state holds the genesis block only: the
                        // second one is taken with the witness it comes with, in either form.
                        sender.Send(system.Blockchain, new[] { first.Header, carrying.Header });
                        Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)));
                    }

                    Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, first).Result);
                    PersistedHeightIs(system, 1);

                    // The block is not persisted with a witness that is not in the form the chain
                    // requires, whichever way its header was verified.
                    var result = Relay(sender, system, carrying);
                    Assert.AreEqual(VerifyResult.Invalid, result.Result, $"Header ahead of the state: {headerAheadOfTheState}");
                    Assert.AreEqual(sender.TestActor, result.Source);
                    IsNotPersistedAt(system, 2);

                    // The block with the witness the chain requires has the same hash, and is persisted.
                    Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, second).Result);
                    PersistedHeightIs(system, 2);
                }
            }
        }

        [TestMethod]
        public void Relay_BlockReceivedBeforeItsParent_IsDroppedWhenItsWitnessIsNotTheOneOfTheChain()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender, iaraAt: 2);
            using (system)
            {
                var results = RelayResultsOf(system);

                var genesis = system.GenesisBlock;
                var first = BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true));
                var second = BlockOf(CreateSignedHeader(key, settings, consensus, 2, first.Hash, first.Timestamp + 1000, carryScript: false));
                var carrying = CarryingTheScript(second, consensus.Script);

                // The headers are verified ahead of the state, and the block of the second one arrives
                // with a witness that carries the script before the block before it does: the signatures
                // are valid, so it is kept until the form the chain requires is known.
                sender.Send(system.Blockchain, new[] { first.Header, second.Header });
                Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)));
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, carrying).Result);

                // The block before it is persisted: the form is known, and the block is dropped. The
                // result is against the node that sent that copy alone, as the hash of a block leaves
                // the witness out.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, first).Result);
                Assert.IsTrue(SpinWait.SpinUntil(() => results.Any(r => r.Result == VerifyResult.Invalid), TimeSpan.FromSeconds(5)),
                    "The dropped block is not reported as invalid.");
                var result = results.First(r => r.Result == VerifyResult.Invalid);
                Assert.AreSame(carrying, result.Inventory);
                Assert.AreEqual(sender.TestActor, result.Source);
                PersistedHeightIs(system, 1);
                IsNotPersistedAt(system, 2);

                // The block with the witness the chain requires takes its place.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, second).Result);
                PersistedHeightIs(system, 2);
            }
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
