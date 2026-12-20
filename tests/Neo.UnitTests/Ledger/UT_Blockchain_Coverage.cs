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
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.Wallets;
using System;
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

        /// <summary>A chain of one node.</summary>
        private (TestBlockchain.TestNeoSystem System, KeyPair Key, ProtocolSettings Settings, Contract Consensus) CreateChain(TestProbe sender)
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
            return (system, key, settings, Contract.CreateMultiSigContract(1, [key.PublicKey]));
        }

        /// <summary>
        /// A header signed by the key of the chain. A version 1 header leaves the script of its witness out
        /// when <paramref name="carryScript"/> is false; a version 0 header is only created with it.
        /// </summary>
        private static Header CreateSignedHeader(KeyPair key, ProtocolSettings settings, Contract consensus, uint index, UInt256 prevHash, ulong timestamp, bool carryScript, uint version = 1, UInt160 nextConsensus = null)
        {
            var header = new Header
            {
                Version = version,
                Index = index,
                PrevHash = prevHash,
                Timestamp = timestamp,
                Nonce = index,
                MerkleRoot = UInt256.Zero,
                NextConsensus = nextConsensus ?? consensus.ScriptHash,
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

        /// <summary>The same block with a witness whose signatures do not verify: the form is the one the chain requires.</summary>
        private static Block WithBadSignatures(Block block)
        {
            Header header = block.Header.Clone();
            var invocation = block.Header.Witness.InvocationScript.ToArray();
            invocation[^1] ^= 0xFF;
            header.Witness = new Witness { InvocationScript = invocation, VerificationScript = block.Header.Witness.VerificationScript };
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

        [TestMethod]
        public void RelayResult_PreservesTwoArgumentConstructorAndDeconstruction()
        {
            var result = new Blockchain.RelayResult(_system.GenesisBlock, VerifyResult.AlreadyExists);
            var (inventory, status) = result;
            Assert.AreSame(_system.GenesisBlock, inventory);
            Assert.AreEqual(VerifyResult.AlreadyExists, status);
            Assert.IsNull(result.Source);
        }

        [TestMethod]
        public void VerifyWitnesses_UsesTheConsensusAtTheBlockHeight()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                var keyBytes = new byte[32];
                keyBytes[0] = 0x43;
                var nextKey = new KeyPair(keyBytes);
                var nextConsensus = Contract.CreateMultiSigContract(1, [nextKey.PublicKey]);

                Block Append(Block parent, KeyPair signer, Contract validators, bool carryScript, UInt160 next = null)
                {
                    var header = CreateSignedHeader(signer, settings, validators, parent.Index + 1, parent.Hash,
                        parent.Timestamp + 1000, carryScript, nextConsensus: next);
                    var block = BlockOf(header);
                    Assert.IsTrue(header.VerifyWitnesses(settings, system.StoreView, Header.MaxVerificationGas));
                    Assert.IsTrue(block.VerifyWitnesses(settings, system.StoreView, Header.MaxVerificationGas));
                    Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, block).Result);
                    return block;
                }

                var first = Append(system.GenesisBlock, key, consensus, true);
                var second = Append(first, key, consensus, false);
                var third = Append(second, key, consensus, false, nextConsensus.ScriptHash);
                var fourth = Append(third, nextKey, nextConsensus, true);
                Append(fourth, nextKey, nextConsensus, false);

                // The ledger now points to the fourth header, but the third still uses the first one's script.
                Assert.IsTrue(third.VerifyWitnesses(settings, system.StoreView, Header.MaxVerificationGas));
                Assert.IsTrue(third.Witness.VerificationScript.IsEmpty);
                Assert.IsFalse(CarryingTheScript(third, consensus.Script).VerifyWitnesses(settings, system.StoreView, Header.MaxVerificationGas));
                Assert.IsFalse(WithBadSignatures(third).VerifyWitnesses(settings, system.StoreView, Header.MaxVerificationGas));
            }
        }

        [TestMethod]
        public void Relay_BlockWithACachedHeader_AndAnotherWitness_IsRejected()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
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
        public void Relay_CachedSuccessorWithATransactionWitnessOverTheLegacyLimits_IsNotPersisted()
        {
            var sender = CreateTestProbe();
            var badSender = CreateTestProbe();
            var events = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                system.ActorSystem.EventStream.Subscribe(events.TestActor, typeof(Blockchain.RelayResult));
                var genesis = system.GenesisBlock;
                var first = BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true));

                // The headers are verified ahead of the state, which does not know yet whether Iara is
                // scheduled. So the second block is cached with a transaction witness over the legacy
                // script limits, which only a block from Iara on may carry.
                var header = CreateSignedHeader(key, settings, consensus, 2, first.Hash, first.Timestamp + 1000, carryScript: false);
                sender.Send(system.Blockchain, new Header[] { first.Header, header });
                Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)));
                var transaction = new Transaction
                {
                    Nonce = 1,
                    ValidUntilBlock = uint.MaxValue,
                    Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.Global }],
                    Attributes = [],
                    Script = new[] { (byte)OpCode.RET },
                    Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }]
                };
                var oversizedSecond = new Block { Header = header, Transactions = [transaction] };
                Assert.AreEqual(VerifyResult.Succeed, Relay(badSender, system, oversizedSecond).Result);

                // The check is made when the block is taken for persisting: its parent succeeds and is persisted,
                // while the oversized cached successor is dropped and reported against badSender.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, first).Result);
                PersistedHeightIs(system, 1);
                IsNotPersistedAt(system, 2);
                var reported = events.FishForMessage(
                    msg => msg is Blockchain.RelayResult rr && ReferenceEquals(rr.Inventory, oversizedSecond) && rr.Result == VerifyResult.Invalid,
                    TimeSpan.FromSeconds(5),
                    cancellationToken: CancellationToken.None) as Blockchain.RelayResult;
                Assert.IsNotNull(reported);
                Assert.AreEqual(VerifyResult.Invalid, reported.Result);
                Assert.AreEqual(badSender.TestActor, reported.Source);

                // The copy that failed is dropped, so the block without that witness takes its place.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, BlockOf(header)).Result);
                PersistedHeightIs(system, 2);
            }
        }

        [TestMethod]
        public void Relay_CachedSuccessorIsJudgedAfterThePrecedingBlockRescheduledIara()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                // Iara is scheduled far ahead, so the check of the first block reads a scheduled height.
                using (var snapshot = system.GetSnapshotCache())
                {
                    snapshot.Add(
                        StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                        new StorageItem(10u));
                    snapshot.Commit();
                }

                // The first block reschedules Iara to the height of the second one.
                using var script = new ScriptBuilder();
                script.EmitDynamicCall(NativeContract.Policy.Hash, "activateHardfork", "Iara", (System.Numerics.BigInteger)1);
                var reschedule = new Transaction
                {
                    Version = 0,
                    Nonce = 1,
                    SystemFee = 1_000_000_000,
                    NetworkFee = 100_000_000,
                    ValidUntilBlock = uint.MaxValue,
                    Signers = [new Signer { Account = consensus.ScriptHash, Scopes = WitnessScope.Global }],
                    Attributes = [],
                    Script = script.ToArray(),
                    Witnesses = []
                };
                using (var invocation = new ScriptBuilder())
                {
                    invocation.EmitPush(reschedule.Sign(key, settings.Network));
                    reschedule.Witnesses = [new Witness { InvocationScript = invocation.ToArray(), VerificationScript = consensus.Script }];
                }

                var transaction = new Transaction
                {
                    Nonce = 2,
                    ValidUntilBlock = uint.MaxValue,
                    Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.Global }],
                    Attributes = [],
                    Script = new[] { (byte)OpCode.RET },
                    Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }]
                };

                // The first version 1 header carries the script of its witness; the second one leaves it out.
                var genesis = system.GenesisBlock;
                var firstHeader = new Header
                {
                    Version = 1,
                    Index = 1,
                    PrevHash = genesis.Hash,
                    Timestamp = genesis.Timestamp + 1000,
                    Nonce = 1,
                    MerkleRoot = Neo.Cryptography.MerkleTree.ComputeRoot([reschedule.Hash]),
                    NextConsensus = consensus.ScriptHash,
                    Witness = Witness.Empty
                };
                using (var invocation = new ScriptBuilder())
                {
                    invocation.EmitPush(firstHeader.Sign(key, settings.Network));
                    firstHeader.Witness = new Witness { InvocationScript = invocation.ToArray(), VerificationScript = consensus.Script };
                }
                var first = new Block { Header = firstHeader, Transactions = [reschedule] };

                var secondHeader = new Header
                {
                    Version = 1,
                    Index = 2,
                    PrevHash = firstHeader.Hash,
                    Timestamp = firstHeader.Timestamp + 1000,
                    Nonce = 2,
                    MerkleRoot = Neo.Cryptography.MerkleTree.ComputeRoot([transaction.Hash]),
                    NextConsensus = consensus.ScriptHash,
                    Witness = Witness.Empty
                };
                using (var invocation = new ScriptBuilder())
                {
                    invocation.EmitPush(secondHeader.Sign(key, settings.Network));
                    secondHeader.Witness = new Witness { InvocationScript = invocation.ToArray(), VerificationScript = ReadOnlyMemory<byte>.Empty };
                }
                var second = new Block { Header = secondHeader, Transactions = [transaction] };

                sender.Send(system.Blockchain, new Header[] { first.Header, second.Header });
                Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)),
                    $"The headers are not accepted: last={system.HeaderCache.Last?.Index}.");

                // The second block is cached: it is not the next one to be persisted.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, second).Result);

                // Persisting the first block reschedules Iara to height 2, so the second block passes
                // when it is judged against the state that follows it.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, first).Result);
                PersistedHeightIs(system, 2);
            }
        }

        [TestMethod]
        public void Relay_CleanCopyIsKeptAsFallbackForCachedSuccessorOverTheLegacyLimits()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                var genesis = system.GenesisBlock;
                var firstHeader = CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true);

                // The two copies of the second block share the header, so they share the hash: the transaction
                // witnesses are left out of it. Before Iara the copy over the legacy limits can only be persisted
                // from Iara, so the clean copy is kept as a fallback and the choice is made at persist time.
                Transaction Tx(byte[] invocation) => new()
                {
                    Nonce = 1,
                    ValidUntilBlock = uint.MaxValue,
                    Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.Global }],
                    Attributes = [],
                    Script = new[] { (byte)OpCode.RET },
                    Witnesses = [new Witness { InvocationScript = invocation }]
                };
                var txHash = Tx(new byte[10]).Hash;
                var secondHeader = new Header
                {
                    Version = 1,
                    Index = 2,
                    PrevHash = firstHeader.Hash,
                    Timestamp = firstHeader.Timestamp + 1000,
                    Nonce = 2,
                    MerkleRoot = Neo.Cryptography.MerkleTree.ComputeRoot([txHash]),
                    NextConsensus = consensus.ScriptHash,
                    Witness = Witness.Empty
                };
                using (var invocation = new ScriptBuilder())
                {
                    invocation.EmitPush(secondHeader.Sign(key, settings.Network));
                    secondHeader.Witness = new Witness { InvocationScript = invocation.ToArray(), VerificationScript = ReadOnlyMemory<byte>.Empty };
                }
                var bad = new Block { Header = secondHeader, Transactions = [Tx(new byte[Witness.MaxLegacyInvocationScript + 1])] };
                var clean = new Block { Header = secondHeader, Transactions = [Tx(new byte[10])] };
                Assert.AreEqual(bad.Hash, clean.Hash);

                sender.Send(system.Blockchain, new Header[] { firstHeader, secondHeader });
                Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)),
                    $"The headers are not accepted: last={system.HeaderCache.Last?.Index}.");

                // The bad copy is cached: it is not the next one to be persisted, so its transactions are not
                // judged yet. The clean copy is kept as a fallback for the same hash, not overwriting it.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, bad).Result);
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, clean).Result);

                // Persisting the first block judges the cached successor: the copy over the legacy limits fails
                // before Iara, so the clean fallback is the one persisted.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, BlockOf(firstHeader)).Result);
                PersistedHeightIs(system, 2);
            }
        }

        [TestMethod]
        public void Relay_StrippedCopyDoesNotDisplaceAPostIaraBlockOverTheLegacyLimits()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                // Iara is active for the second block, so a transaction witness over the legacy limits is valid.
                using (var snapshot = system.GetSnapshotCache())
                {
                    snapshot.Add(
                        StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                        new StorageItem(2u));
                    snapshot.Commit();
                }

                var genesis = system.GenesisBlock;
                var firstHeader = CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true);

                Transaction Tx(byte[] invocation) => new()
                {
                    Nonce = 1,
                    ValidUntilBlock = uint.MaxValue,
                    Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.Global }],
                    Attributes = [],
                    Script = new[] { (byte)OpCode.RET },
                    Witnesses = [new Witness { InvocationScript = invocation }]
                };
                var txHash = Tx(new byte[10]).Hash;
                var secondHeader = new Header
                {
                    Version = 1,
                    Index = 2,
                    PrevHash = firstHeader.Hash,
                    Timestamp = firstHeader.Timestamp + 1000,
                    Nonce = 2,
                    MerkleRoot = Neo.Cryptography.MerkleTree.ComputeRoot([txHash]),
                    NextConsensus = consensus.ScriptHash,
                    Witness = Witness.Empty
                };
                using (var invocation = new ScriptBuilder())
                {
                    invocation.EmitPush(secondHeader.Sign(key, settings.Network));
                    secondHeader.Witness = new Witness { InvocationScript = invocation.ToArray(), VerificationScript = ReadOnlyMemory<byte>.Empty };
                }

                // The honest copy carries a post-quantum-sized witness: over the legacy limits, valid from Iara.
                var honest = new Block { Header = secondHeader, Transactions = [Tx(new byte[Witness.MaxLegacyInvocationScript + 1])] };
                // A copy of the same block with the transaction witness stripped: same hash, within the legacy limits.
                var stripped = new Block { Header = secondHeader, Transactions = [Tx(new byte[10])] };
                Assert.AreEqual(honest.Hash, stripped.Hash);

                sender.Send(system.Blockchain, new Header[] { firstHeader, secondHeader });
                Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)),
                    $"The headers are not accepted: last={system.HeaderCache.Last?.Index}.");

                // The honest copy is cached. The stripped copy must not take its slot: from Iara the copy over
                // the legacy limits is the valid one, so overwriting it with the stripped copy would persist a
                // block whose transaction witnesses were removed.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, honest).Result);
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, stripped).Result);

                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, BlockOf(firstHeader)).Result);
                PersistedHeightIs(system, 2);

                // The persisted transaction carries the honest witness, not the stripped one.
                var persisted = NativeContract.Ledger.GetBlock(system.StoreView, 2);
                Assert.IsNotNull(persisted);
                Assert.AreEqual(Witness.MaxLegacyInvocationScript + 1, persisted.Transactions[0].Witnesses[0].InvocationScript.Length);
            }
        }

        [TestMethod]
        public void Relay_FallbackIsPersistedAndTheFailedCopyIsReportedAgainstItsSender()
        {
            var sender = CreateTestProbe();
            var badSender = CreateTestProbe();
            var events = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                system.ActorSystem.EventStream.Subscribe(events.TestActor, typeof(Blockchain.RelayResult));
                var genesis = system.GenesisBlock;
                var firstHeader = CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true);

                Transaction Tx(byte[] invocation) => new()
                {
                    Nonce = 1,
                    ValidUntilBlock = uint.MaxValue,
                    Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.Global }],
                    Attributes = [],
                    Script = new[] { (byte)OpCode.RET },
                    Witnesses = [new Witness { InvocationScript = invocation }]
                };
                var txHash = Tx(new byte[10]).Hash;
                var secondHeader = new Header
                {
                    Version = 1,
                    Index = 2,
                    PrevHash = firstHeader.Hash,
                    Timestamp = firstHeader.Timestamp + 1000,
                    Nonce = 2,
                    MerkleRoot = Neo.Cryptography.MerkleTree.ComputeRoot([txHash]),
                    NextConsensus = consensus.ScriptHash,
                    Witness = Witness.Empty
                };
                using (var invocation = new ScriptBuilder())
                {
                    invocation.EmitPush(secondHeader.Sign(key, settings.Network));
                    secondHeader.Witness = new Witness { InvocationScript = invocation.ToArray(), VerificationScript = ReadOnlyMemory<byte>.Empty };
                }
                var bad = new Block { Header = secondHeader, Transactions = [Tx(new byte[Witness.MaxLegacyInvocationScript + 1])] };
                var clean = new Block { Header = secondHeader, Transactions = [Tx(new byte[10])] };
                Assert.AreEqual(bad.Hash, clean.Hash);

                sender.Send(system.Blockchain, new Header[] { firstHeader, secondHeader });
                Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)),
                    $"The headers are not accepted: last={system.HeaderCache.Last?.Index}.");

                Assert.AreEqual(VerifyResult.Succeed, Relay(badSender, system, bad).Result);
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, clean).Result);

                // The clean fallback is persisted before Iara. The copy that failed is still reported against
                // its own sender: persisting the other copy does not make this one valid.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, BlockOf(firstHeader)).Result);
                PersistedHeightIs(system, 2);
                var reported = events.FishForMessage(
                    msg => msg is Blockchain.RelayResult rr && ReferenceEquals(rr.Inventory, bad) && rr.Result == VerifyResult.Invalid,
                    TimeSpan.FromSeconds(5),
                    cancellationToken: CancellationToken.None) as Blockchain.RelayResult;
                Assert.IsNotNull(reported);
                Assert.AreEqual(badSender.TestActor, reported.Source);
                Assert.AreEqual(10, NativeContract.Ledger.GetBlock(system.StoreView, 2).Transactions[0].Witnesses[0].InvocationScript.Length);
            }
        }

        [TestMethod]
        public void Relay_CachedSuccessorWithAHeaderWitnessOverTheLegacyLimits_IsJudgedAtPersistTime()
        {
            var sender = CreateTestProbe();
            var badSender = CreateTestProbe();
            var events = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                system.ActorSystem.EventStream.Subscribe(events.TestActor, typeof(Blockchain.RelayResult));
                var genesis = system.GenesisBlock;
                // The second block is signed by a trivially-true script, so its witness can be over the legacy
                // limits and still verify: the size gate is what rejects it before Iara.
                var verificationScript = new[] { (byte)OpCode.PUSH1 };
                var firstHeader = CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true, nextConsensus: verificationScript.ToScriptHash());
                var secondHeader = new Header
                {
                    Version = 1,
                    Index = 2,
                    PrevHash = firstHeader.Hash,
                    Timestamp = firstHeader.Timestamp + 1000,
                    Nonce = 2,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = verificationScript.ToScriptHash(),
                    Witness = Witness.Empty
                };
                using (var invocation = new ScriptBuilder())
                {
                    invocation.EmitPush(new byte[Witness.MaxLegacyInvocationScript + 1]);
                    invocation.Emit(OpCode.DROP);
                    secondHeader.Witness = new Witness { InvocationScript = invocation.ToArray(), VerificationScript = verificationScript };
                }

                // The headers are verified ahead of the state. The second one's parent is only in the header
                // cache, so its oversized witness is not judged yet: an unpersisted block can still schedule Iara.
                sender.Send(system.Blockchain, new Header[] { firstHeader, secondHeader });
                Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)),
                    $"The headers are not accepted: last={system.HeaderCache.Last?.Index}.");

                var second = BlockOf(secondHeader);
                Assert.AreEqual(VerifyResult.Succeed, Relay(badSender, system, second).Result);

                // At persist time the state can judge: before Iara the header witness is over the legacy limits,
                // so the cached successor is dropped and reported against its sender.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, BlockOf(firstHeader)).Result);
                PersistedHeightIs(system, 1);
                IsNotPersistedAt(system, 2);
                var reported = events.FishForMessage(
                    msg => msg is Blockchain.RelayResult rr && ReferenceEquals(rr.Inventory, second) && rr.Result == VerifyResult.Invalid,
                    TimeSpan.FromSeconds(5),
                    cancellationToken: CancellationToken.None) as Blockchain.RelayResult;
                Assert.IsNotNull(reported);
                Assert.AreEqual(badSender.TestActor, reported.Source);

                // From Iara the same witness is within the script limits, so the block is persisted.
                using (var snapshot = system.GetSnapshotCache())
                {
                    snapshot.Add(
                        StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                        new StorageItem(2u));
                    snapshot.Commit();
                }
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, second).Result);
                PersistedHeightIs(system, 2);
            }
        }

        [TestMethod]
        public void Relay_BlockWithAHeaderWitnessOverTheScriptLimits_IsRejectedOnReceipt()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                var genesis = system.GenesisBlock;
                var header = CreateSignedHeader(key, settings, consensus, 2, genesis.Hash, genesis.Timestamp + 1000, carryScript: true);
                using var invocation = new ScriptBuilder();
                invocation.EmitPush(new byte[Witness.MaxInvocationScript + 1]);
                invocation.Emit(OpCode.DROP);
                header.Witness = new Witness { InvocationScript = invocation.ToArray(), VerificationScript = consensus.Script };

                // The block is ahead of the state, so no hardfork gate can judge it; the absolute ceilings
                // still reject it on receipt, against the node that sent it, before it can take a cache slot.
                var result = Relay(sender, system, BlockOf(header));
                Assert.AreEqual(VerifyResult.Invalid, result.Result);
                Assert.AreEqual(sender.TestActor, result.Source);
            }
        }

        [TestMethod]
        public void Import_VerifiedBlockWithTransactionWitnessOverTheLegacyLimits_FollowsIara()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                var actor = ActorOfAsTestActorRef(() => new Blockchain(system));
                var genesis = system.GenesisBlock;
                var transaction = new Transaction
                {
                    Nonce = 1,
                    ValidUntilBlock = uint.MaxValue,
                    Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.Global }],
                    Attributes = [],
                    Script = new[] { (byte)OpCode.RET },
                    Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1] }]
                };
                var merkleRoot = Neo.Cryptography.MerkleTree.ComputeRoot([transaction.Hash]);
                var header = new Header
                {
                    Version = 0,
                    Index = 1,
                    PrevHash = genesis.Hash,
                    Timestamp = genesis.Timestamp + 1000,
                    Nonce = 1,
                    MerkleRoot = merkleRoot,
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
                var oversizedBlock = new Block { Header = header, Transactions = [transaction] };

                // Rejected before Iara on a verified import.
                Assert.ThrowsExactly<InvalidOperationException>(() =>
                    actor.Receive(new Blockchain.Import([oversizedBlock], Verify: true), sender.TestActor));

                // Also cover the block.Verify failure branch in verified import.
                var badSigBlock = WithBadSignatures(BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true, version: 0)));
                Assert.ThrowsExactly<InvalidOperationException>(() =>
                    actor.Receive(new Blockchain.Import([badSigBlock], Verify: true), sender.TestActor));

                // Accepted once Iara is active at height 1.
                using (var snapshot = system.GetSnapshotCache())
                {
                    snapshot.Add(
                        StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                        new StorageItem(1u));
                    snapshot.Commit();
                }
                var v1Header = CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true, version: 1);
                v1Header.MerkleRoot = merkleRoot;
                using var v1Invocation = new ScriptBuilder();
                v1Invocation.EmitPush(v1Header.Sign(key, settings.Network));
                v1Header.Witness = new Witness
                {
                    InvocationScript = v1Invocation.ToArray(),
                    VerificationScript = consensus.Script
                };
                actor.Receive(new Blockchain.Import([new Block { Header = v1Header, Transactions = [transaction] }], Verify: true), sender.TestActor);
                sender.ExpectMsg<Blockchain.ImportCompleted>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
                PersistedHeightIs(system, 1);
            }
        }

        [TestMethod]
        public void Relay_BlockAheadOfTheState_IsPersistedOnlyWithTheWitnessTheChainRequires()
        {
            // The same block, with a witness that carries the script where it has to leave it out,
            // reaches the chain with its header verified ahead of the state and without that: the
            // verdict is the same, as the headers alone decide the form.
            foreach (bool headerAheadOfTheState in new[] { true, false })
            {
                var sender = CreateTestProbe();
                var (system, key, settings, consensus) = CreateChain(sender);
                using (system)
                {
                    var genesis = system.GenesisBlock;
                    var first = BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true));
                    // The consensus nodes of the second block are the ones of the first one: its
                    // witness leaves the script out.
                    var second = BlockOf(CreateSignedHeader(key, settings, consensus, 2, first.Hash, first.Timestamp + 1000, carryScript: false));
                    var carrying = CarryingTheScript(second, consensus.Script);
                    Assert.AreEqual(second.Hash, carrying.Hash);

                    if (headerAheadOfTheState)
                    {
                        // The headers are verified while the state holds the genesis block only, in
                        // the form the chain requires.
                        sender.Send(system.Blockchain, new[] { first.Header, second.Header });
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
        public void Relay_WrongFormCopy_IsRejectedEvenBeforeItsParentIsPersisted()
        {
            var sender = CreateTestProbe();
            var other = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                var genesis = system.GenesisBlock;
                var first = BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true));
                var second = BlockOf(CreateSignedHeader(key, settings, consensus, 2, first.Hash, first.Timestamp + 1000, carryScript: false));
                var carrying = CarryingTheScript(second, consensus.Script);

                // The headers are verified ahead of the state, and the block of the second one arrives
                // with a witness that carries the script before the block before it is persisted: the
                // headers decide the form, so the copy is rejected right away, against the node that
                // sent it alone, as the hash of a block leaves the witness out.
                sender.Send(system.Blockchain, new[] { first.Header, second.Header });
                Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)));
                var result = Relay(sender, system, carrying);
                Assert.AreEqual(VerifyResult.Invalid, result.Result);
                Assert.AreEqual(sender.TestActor, result.Source);
                IsNotPersistedAt(system, 2);

                // The copy with the witness the chain requires is kept as well, and is persisted with the
                // block before it without being sent again.
                Assert.AreEqual(VerifyResult.Succeed, Relay(other, system, second).Result);
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, first).Result);
                PersistedHeightIs(system, 2);
                Assert.IsTrue(NativeContract.Ledger.GetBlock(system.StoreView, 2).Header.Witness.VerificationScript.IsEmpty);
            }
        }

        [TestMethod]
        public void Relay_BlockWithBadSignatures_IsReportedAgainstTheSender()
        {
            var sender = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                var genesis = system.GenesisBlock;
                var first = BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true));
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, first).Result);
                PersistedHeightIs(system, 1);

                // The witness is in the form the chain requires, but its signatures do not verify: the
                // failure is of this copy alone, and is reported against the node that sent it.
                var second = BlockOf(CreateSignedHeader(key, settings, consensus, 2, first.Hash, first.Timestamp + 1000, carryScript: false));
                var bad = WithBadSignatures(second);
                Assert.AreEqual(second.Hash, bad.Hash);
                var result = Relay(sender, system, bad);
                Assert.AreEqual(VerifyResult.Invalid, result.Result);
                Assert.AreEqual(sender.TestActor, result.Source);
                IsNotPersistedAt(system, 2);

                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, second).Result);
                PersistedHeightIs(system, 2);
            }
        }

        [TestMethod]
        public void Relay_BlockParkedBeforeItsParent_KeepsACopyOfEachWitnessWithItsSender()
        {
            var sender = CreateTestProbe();
            var other = CreateTestProbe();
            var third = CreateTestProbe();
            var (system, key, settings, consensus) = CreateChain(sender);
            using (system)
            {
                var genesis = system.GenesisBlock;
                var first = BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true));
                var second = BlockOf(CreateSignedHeader(key, settings, consensus, 2, first.Hash, first.Timestamp + 1000, carryScript: false));
                var bad = WithBadSignatures(second);
                var carrying = CarryingTheScript(second, consensus.Script);

                // The block arrives before its parent, and nodes keep sending it with other witnesses.
                Assert.AreEqual(VerifyResult.UnableToVerify, Relay(sender, system, bad).Result);
                Assert.AreEqual(VerifyResult.UnableToVerify, Relay(other, system, second).Result);
                // A witness that is kept already is not kept twice.
                Assert.AreEqual(VerifyResult.UnableToVerify, Relay(other, system, second).Result);
                // A copy beyond the bound is not kept, so that a node cannot make this one hold copies without end.
                Assert.AreEqual(VerifyResult.UnableToVerify, Relay(third, system, carrying).Result);

                // The parent is persisted and the parked copies are replayed: the copy that came first
                // fails by its witness, against the node that sent it alone, and the copy the chain
                // requires is persisted. The copy that was not kept is never replayed.
                Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, first).Result);
                var result = sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
                Assert.AreEqual(VerifyResult.Invalid, result.Result);
                Assert.AreSame(bad, result.Inventory);
                Assert.AreEqual(sender.TestActor, result.Source);
                PersistedHeightIs(system, 2);
                third.ExpectNoMsg(TimeSpan.FromMilliseconds(500), cancellationToken: CancellationToken.None);
            }
        }

        [TestMethod]
        public void Relay_NewValidatorSet_RequiresTheScriptOfTheNewSet()
        {
            // Whether the header of each block is verified ahead of the state or when the block arrives.
            foreach (bool headerAheadOfTheState in new[] { true, false })
            {
                var sender = CreateTestProbe();
                var (system, key, settings, consensus) = CreateChain(sender);
                using (system)
                {
                    var otherKeyBytes = new byte[32];
                    otherKeyBytes[0] = 0x24;
                    var otherKey = new KeyPair(otherKeyBytes);
                    var otherConsensus = Contract.CreateMultiSigContract(1, [otherKey.PublicKey]);
                    var genesis = system.GenesisBlock;
                    // A version 0 block, signed by the consensus nodes the genesis block names.
                    var first = BlockOf(CreateSignedHeader(key, settings, consensus, 1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true, version: 0));
                    // The first version 1 block: it carries the script of its own consensus nodes, and names the new set.
                    var second = BlockOf(CreateSignedHeader(key, settings, consensus, 2, first.Hash, first.Timestamp + 1000, carryScript: true, nextConsensus: otherConsensus.ScriptHash));
                    // The first block signed by the new set: it carries the script of that set.
                    var third = BlockOf(CreateSignedHeader(otherKey, settings, otherConsensus, 3, second.Hash, second.Timestamp + 1000, carryScript: true));
                    // The set does not change: the script is left out.
                    var fourth = BlockOf(CreateSignedHeader(otherKey, settings, otherConsensus, 4, third.Hash, third.Timestamp + 1000, carryScript: false));

                    if (headerAheadOfTheState)
                    {
                        sender.Send(system.Blockchain, new[] { first.Header, second.Header, third.Header, fourth.Header });
                        Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 4, TimeSpan.FromSeconds(5)), $"Header ahead of the state: {headerAheadOfTheState}");
                    }

                    Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, first).Result);
                    PersistedHeightIs(system, 1);

                    // The blocks that have to carry the script are not accepted without it, and the one that
                    // has to leave it out is not accepted with it.
                    foreach (var block in new[] { second, third })
                    {
                        var result = Relay(sender, system, CarryingTheScript(block, []));
                        Assert.AreEqual(VerifyResult.Invalid, result.Result, $"Header ahead of the state: {headerAheadOfTheState}, block {block.Index}");
                        Assert.AreEqual(sender.TestActor, result.Source);
                        Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, block).Result);
                        PersistedHeightIs(system, block.Index);
                    }
                    var carrying = CarryingTheScript(fourth, otherConsensus.Script);
                    Assert.AreEqual(fourth.Hash, carrying.Hash);
                    var rejected = Relay(sender, system, carrying);
                    Assert.AreEqual(VerifyResult.Invalid, rejected.Result, $"Header ahead of the state: {headerAheadOfTheState}");
                    Assert.AreEqual(sender.TestActor, rejected.Source);
                    IsNotPersistedAt(system, 4);

                    Assert.AreEqual(VerifyResult.Succeed, Relay(sender, system, fourth).Result);
                    PersistedHeightIs(system, 4);
                }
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
