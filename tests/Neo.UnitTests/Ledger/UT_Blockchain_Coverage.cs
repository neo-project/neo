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

        [TestMethod]
        public void Relay_BlockWithACachedHeader_AndAnotherWitness_IsRejected()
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

            sender.Send(system.Blockchain, new Blockchain.Import([], Verify: false));
            sender.ExpectMsg<Blockchain.ImportCompleted>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None);
            using (var snapshot = system.GetSnapshotCache())
            {
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray()), new StorageItem(1u));
                snapshot.Commit();
            }

            // The consensus nodes of every block here are the ones of the block before it, except for the
            // first one, which has nothing to compare them with: its witness carries the script, and the
            // witness of the headers after it leaves it out.
            Header CreateHeader(uint index, UInt256 prevHash, ulong timestamp, bool carryScript)
            {
                var header = new Header
                {
                    Version = 1,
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

            var genesis = system.GenesisBlock;
            var first = new Block { Header = CreateHeader(1, genesis.Hash, genesis.Timestamp + 1000, carryScript: true), Transactions = [] };
            sender.Send(system.Blockchain, first);
            Assert.AreEqual(VerifyResult.Succeed,
                sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None).Result);
            Assert.IsTrue(SpinWait.SpinUntil(() => NativeContract.Ledger.CurrentIndex(system.StoreView) == 1, TimeSpan.FromSeconds(5)));

            // The header of the next block is received and verified on its own.
            var header = CreateHeader(2, first.Hash, first.Timestamp + 1000, carryScript: false);
            sender.Send(system.Blockchain, new[] { header });
            Assert.IsTrue(SpinWait.SpinUntil(() => system.HeaderCache.Last?.Index == 2, TimeSpan.FromSeconds(5)));

            // The block has the hash of that header and a witness that carries a script it has to leave
            // out: the hash does not cover the witness, so it is verified here.
            var unsigned = new Block
            {
                Header = new Header
                {
                    Version = header.Version,
                    Index = header.Index,
                    PrevHash = header.PrevHash,
                    Timestamp = header.Timestamp,
                    Nonce = header.Nonce,
                    MerkleRoot = header.MerkleRoot,
                    NextConsensus = header.NextConsensus,
                    Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = consensus.Script }
                },
                Transactions = []
            };
            Assert.AreEqual(header.Hash, unsigned.Hash);
            sender.Send(system.Blockchain, unsigned);
            Assert.AreEqual(VerifyResult.Invalid,
                sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None).Result);
            Assert.IsFalse(SpinWait.SpinUntil(() => NativeContract.Ledger.CurrentIndex(system.StoreView) == 2, TimeSpan.FromMilliseconds(500)));

            // The block with the witness the header was verified with is persisted.
            sender.Send(system.Blockchain, new Block { Header = header, Transactions = [] });
            Assert.AreEqual(VerifyResult.Succeed,
                sender.ExpectMsg<Blockchain.RelayResult>(TimeSpan.FromSeconds(5), cancellationToken: CancellationToken.None).Result);
            Assert.IsTrue(SpinWait.SpinUntil(() => NativeContract.Ledger.CurrentIndex(system.StoreView) == 2, TimeSpan.FromSeconds(5)));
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
