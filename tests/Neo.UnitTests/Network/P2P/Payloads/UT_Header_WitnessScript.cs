// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Header_WitnessScript.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Text;

namespace Neo.UnitTests.Network.P2P.Payloads
{
    [TestClass]
    public class UT_Header_WitnessScript
    {
        private static readonly byte[] s_script = [(byte)OpCode.PUSH1];
        private static readonly UInt160 s_scriptHash = s_script.ToScriptHash();
        private static readonly byte[] s_otherScript = [(byte)OpCode.PUSH2];
        private static readonly UInt160 s_otherScriptHash = s_otherScript.ToScriptHash();

        /// <summary>
        /// Creates a header whose witness carries the given verification script or leaves it out when
        /// there is none.
        /// </summary>
        private static Header CreateHeader(DataCache snapshot, UInt256 prevHash, uint index, UInt160 nextConsensus, byte[] witnessScript = null)
        {
            var header = TestUtils.MakeHeader(snapshot, prevHash);
            header.Index = index;
            header.Timestamp = header.Timestamp + index;
            header.NextConsensus = nextConsensus;
            header.Witness = new Witness
            {
                InvocationScript = ReadOnlyMemory<byte>.Empty,
                VerificationScript = witnessScript is null ? ReadOnlyMemory<byte>.Empty : witnessScript
            };
            return header;
        }

        private static Header CreateVersion0Header(UInt256 prevHash, uint index, UInt160 nextConsensus)
        {
            var header = TestUtils.MakeHeader(null, prevHash);
            header.Index = index;
            header.Timestamp = header.Timestamp + index;
            header.NextConsensus = nextConsensus;
            header.Witness = new Witness
            {
                InvocationScript = ReadOnlyMemory<byte>.Empty,
                VerificationScript = s_script
            };
            return header;
        }

        private static void AddBlock(DataCache snapshot, Header header)
        {
            TestUtils.BlocksAdd(snapshot, header.Hash, TrimmedBlock.Create(header, []));
        }

        /// <summary>
        /// Adds a block of version 0 at the height after genesis, which records <see cref="s_scriptHash"/>
        /// as its next consensus, and returns its header.
        /// </summary>
        private static Header AddVersion0Block(DataCache snapshot)
        {
            var header = CreateVersion0Header(NativeContract.Ledger.CurrentHash(snapshot), 1, s_scriptHash);
            AddBlock(snapshot, header);
            return header;
        }

        /// <summary>
        /// Records the activation height of Iara in the snapshot, as the Policy contract does.
        /// </summary>
        private static void ActivateIara(DataCache snapshot, uint height)
        {
            snapshot.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(height));
        }

        [TestMethod]
        public void Verify_CarriesTheScriptWhenTheConsensusChanged()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            ActivateIara(snapshot, 2);
            var parent = AddVersion0Block(snapshot);

            // The consensus nodes of this block are not the ones of the block before it: the witness has
            // to carry the script.
            var header = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash);
            Assert.IsFalse(header.Verify(settings, snapshot));
            header.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsTrue(header.Verify(settings, snapshot));

            // Another script is not the one the next consensus of the block before stands for.
            header.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_otherScript };
            Assert.IsFalse(header.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_LeavesTheScriptOutWhenTheConsensusIsTheSame()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            ActivateIara(snapshot, 2);
            var parent = AddVersion0Block(snapshot);
            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            Assert.IsTrue(first.Verify(settings, snapshot));
            AddBlock(snapshot, first);

            // The consensus nodes of this block are the ones of the block before it: the witness leaves
            // the script out, and it is not allowed to carry it.
            var second = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            Assert.IsTrue(second.Verify(settings, snapshot));
            second.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsFalse(second.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_CarriesTheScriptWhenTheNextConsensusChangesAgain()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            ActivateIara(snapshot, 2);
            var parent = AddVersion0Block(snapshot);
            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            AddBlock(snapshot, first);

            // This header leaves the script out, and records another next consensus for the block after it.
            var second = CreateHeader(snapshot, first.Hash, 3, s_otherScriptHash);
            Assert.IsTrue(second.Verify(settings, snapshot));
            AddBlock(snapshot, second);

            // So the witness of the next header has to carry the script of that next consensus.
            var third = CreateHeader(snapshot, second.Hash, 4, s_otherScriptHash, s_script);
            Assert.IsFalse(third.Verify(settings, snapshot));
            third.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_otherScript };
            Assert.IsTrue(third.Verify(settings, snapshot));

            // The script of the header before it is not the one either.
            var fourth = CreateHeader(snapshot, second.Hash, 4, s_otherScriptHash);
            Assert.IsFalse(fourth.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_ScriptIsFoundBehindTheHeadersThatLeaveItOut()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            ActivateIara(snapshot, 2);
            var parent = AddVersion0Block(snapshot);

            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            AddBlock(snapshot, first);
            var second = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            AddBlock(snapshot, second);
            var third = CreateHeader(snapshot, second.Hash, 4, s_scriptHash);
            AddBlock(snapshot, third);
            var fourth = CreateHeader(snapshot, third.Hash, 5, s_scriptHash);
            AddBlock(snapshot, fourth);

            // The script is the one the first header carries, four headers back.
            var fifth = CreateHeader(snapshot, fourth.Hash, 6, s_scriptHash);
            Assert.IsTrue(fifth.Verify(settings, snapshot));
            Assert.AreEqual(s_scriptHash, ((IVerifiable)fifth).GetScriptHashesForVerifying(snapshot)[0]);
        }

        [TestMethod]
        public void Verify_BeforeActivation_CarriesTheScript()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            ActivateIara(snapshot, 4);
            var parent = AddVersion0Block(snapshot);
            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            AddBlock(snapshot, first);

            // Before the activation a header carries the script, though the consensus nodes are the ones
            // of the block before it.
            var second = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            Assert.IsFalse(second.Verify(settings, snapshot));
            second.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsTrue(second.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_HeaderCacheHoldsTheHeadersBefore()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            ActivateIara(snapshot, 2);
            var parent = AddVersion0Block(snapshot);

            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            Assert.IsTrue(first.Verify(settings, snapshot));
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(first));

            // The state knows nothing of the block before this header: the cache has it.
            var second = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            Assert.IsFalse(second.Verify(settings, snapshot));
            Assert.IsTrue(second.Verify(settings, snapshot, cache));
            Assert.IsTrue(cache.Add(second));

            var third = CreateHeader(snapshot, second.Hash, 4, s_scriptHash);
            Assert.IsTrue(third.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_HeaderCacheTakesTheScriptFromTheChain()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            ActivateIara(snapshot, 2);
            var parent = AddVersion0Block(snapshot);
            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            AddBlock(snapshot, first);

            // The node syncs headers ahead of its state: the header that carries the script is persisted,
            // and the headers of the cache leave the script to it.
            var second = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            using var cache = new HeaderCache();
            Assert.IsTrue(second.Verify(settings, snapshot));
            Assert.IsTrue(cache.Add(second));

            var third = CreateHeader(snapshot, second.Hash, 4, s_scriptHash);
            Assert.IsTrue(third.Verify(settings, snapshot, cache));
            Assert.IsTrue(cache.Add(third));

            var fourth = CreateHeader(snapshot, third.Hash, 5, s_scriptHash);
            Assert.IsTrue(fourth.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_HeaderCacheAheadOfTheState_TakesEitherWitness()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            ActivateIara(snapshot, 2);
            var parent = AddVersion0Block(snapshot);
            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(first));
            var second = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            Assert.IsTrue(second.Verify(settings, snapshot, cache));
            Assert.IsTrue(cache.Add(second));

            // The state does not hold the block before this header: whether Iara is active at its height
            // is not known yet, and the witness is taken in either form.
            var third = CreateHeader(snapshot, second.Hash, 4, s_scriptHash);
            Assert.IsTrue(third.Verify(settings, snapshot, cache));
            third.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsTrue(third.Verify(settings, snapshot, cache));
        }
    }
}
