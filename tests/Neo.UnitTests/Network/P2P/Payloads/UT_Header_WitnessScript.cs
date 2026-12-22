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
using Neo.Extensions;
using Neo.IO;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;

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
        /// Creates a header of the given version whose witness carries the given verification script
        /// or leaves it out when there is none.
        /// </summary>
        private static Header CreateHeader(DataCache snapshot, UInt256 prevHash, uint index, UInt160 nextConsensus, byte[] witnessScript = null, uint version = 1)
        {
            var header = TestUtils.MakeHeader(snapshot, prevHash);
            header.Version = version;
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

        private static void AddBlock(DataCache snapshot, Header header)
        {
            TestUtils.BlocksAdd(snapshot, header.Hash, TrimmedBlock.Create(header, []));
        }

        /// <summary>
        /// Records <paramref name="header"/> as the last header that carries the script, the way the
        /// ledger does when it persists a block.
        /// </summary>
        private static void RecordHeaderWithScript(DataCache snapshot, Header header)
        {
            snapshot.Add(new KeyBuilder(NativeContract.Ledger.Id, 13).ToArray(), new StorageItem(header.Hash.ToArray()));
        }

        /// <summary>
        /// Adds a block of version 0 at the height after genesis, which records <see cref="s_scriptHash"/>
        /// as its next consensus, and returns its header.
        /// </summary>
        private static Header AddVersion0Block(DataCache snapshot)
        {
            var header = CreateHeader(snapshot, NativeContract.Ledger.CurrentHash(snapshot), 1, s_scriptHash, s_script, version: 0);
            AddBlock(snapshot, header);
            return header;
        }

        /// <summary>
        /// Adds the first block of version 1 after the version 0 one: it carries the script, as the
        /// first version 1 block of the chain does.
        /// </summary>
        private static Header AddFirstVersion1Block(DataCache snapshot, Header parent)
        {
            var header = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            AddBlock(snapshot, header);
            return header;
        }

        [TestMethod]
        public void Deserialize_RejectsVersionAbove1()
        {
            var header = TestUtils.MakeHeader(null, UInt256.Zero);
            using var stream = new System.IO.MemoryStream();
            using (var writer = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                ((IVerifiable)header).SerializeUnsigned(writer);
                writer.Write(new Witness[] { header.Witness });
            }
            var data = stream.ToArray();
            data[0] = 2;
            Assert.ThrowsExactly<FormatException>(DeserializeVersion2);

            void DeserializeVersion2()
            {
                MemoryReader reader = new(data);
                header.Deserialize(ref reader);
            }
        }

        [TestMethod]
        public void Verify_Version0_CarriesTheScript()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);

            // A version 0 header carries the script, though the consensus nodes are the ones of the
            // block before it.
            var header = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, version: 0);
            Assert.IsFalse(header.Verify(settings, snapshot));
            header.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsTrue(header.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_FirstVersion1Block_CarriesTheScript()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);

            // The first version 1 block carries the script, so that the chain never has to look for a
            // script that is not there.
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
            var parent = AddVersion0Block(snapshot);
            var first = AddFirstVersion1Block(snapshot, parent);

            // The consensus nodes of this block are the ones of the block before it: the witness leaves
            // the script out, and it is not allowed to carry it.
            var second = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            Assert.IsTrue(second.Verify(settings, snapshot));
            second.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsFalse(second.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_CarriesTheScriptWhenTheNextConsensusChanges()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            var first = AddFirstVersion1Block(snapshot, parent);

            // This header leaves the script out, and records another next consensus for the block after it.
            var second = CreateHeader(snapshot, first.Hash, 3, s_otherScriptHash);
            Assert.IsTrue(second.Verify(settings, snapshot));
            AddBlock(snapshot, second);

            // So the witness of the next header has to carry the script of that next consensus.
            var third = CreateHeader(snapshot, second.Hash, 4, s_otherScriptHash);
            Assert.IsFalse(third.Verify(settings, snapshot));
            third.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsFalse(third.Verify(settings, snapshot));
            third.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_otherScript };
            Assert.IsTrue(third.Verify(settings, snapshot));
            AddBlock(snapshot, third);

            // The consensus nodes are the ones of the block before it again: the script is left out.
            var fourth = CreateHeader(snapshot, third.Hash, 5, s_otherScriptHash);
            Assert.IsTrue(fourth.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_ScriptIsFoundBehindTheHeadersThatLeaveItOut()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            var first = AddFirstVersion1Block(snapshot, parent);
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
        public void Verify_ScriptIsReadFromTheHeaderTheStateRecords()
        {
            var settings = TestProtocolSettings.Default;

            // Scripts of this chain alone, so that no script another test resolved stands for its next consensus.
            byte[] script = [(byte)OpCode.PUSH1, (byte)OpCode.NOP];
            var scriptHash = script.ToScriptHash();

            // The header that carries the script is persisted, and the headers between it and the one before
            // the header to verify are not at hand: the state records where the script is.
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var carrier = CreateHeader(snapshot, UInt256.Zero, 1, scriptHash, script);
            AddBlock(snapshot, carrier);
            var parent = CreateHeader(snapshot, UInt256.Parse("0x0101010101010101010101010101010101010101010101010101010101010101"), 3, scriptHash);
            AddBlock(snapshot, parent);
            var header = CreateHeader(snapshot, parent.Hash, 4, scriptHash);

            // Without the record, the script is looked for from the header before, which is not there.
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(parent));
            Assert.IsNull(NativeContract.Ledger.GetLastHeaderWithScript(snapshot));
            Assert.IsFalse(header.Verify(settings, snapshot));
            Assert.IsFalse(header.Verify(settings, snapshot, cache));

            RecordHeaderWithScript(snapshot, carrier);
            Assert.AreEqual(carrier.Hash, NativeContract.Ledger.GetLastHeaderWithScript(snapshot)?.Hash);
            Assert.IsTrue(header.Verify(settings, snapshot));
            Assert.IsTrue(header.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void VerifyWitness_AnotherHeaderAtTheHeightBefore_IsRejected()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            var first = AddFirstVersion1Block(snapshot, parent);
            var header = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);

            // The state holds the header of the block before it, but the cache holds another one at its height:
            // the witness is not verified.
            var other = CreateHeader(snapshot, parent.Hash, 2, s_otherScriptHash);
            using var otherCache = new HeaderCache();
            Assert.IsTrue(otherCache.Add(other));
            Assert.IsFalse(header.VerifyWitness(settings, snapshot, otherCache));

            // The cache holds the header of the block before it: the witness is verified.
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(first));
            Assert.IsTrue(header.VerifyWitness(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_RejectedWhenTheScriptFoundIsNotTheOneOfTheNextConsensus()
        {
            var settings = TestProtocolSettings.Default;

            // Scripts of this chain alone, so that no script another test resolved stands for its next consensus.
            byte[] announced = [(byte)OpCode.PUSH3];
            byte[] carried = [(byte)OpCode.PUSH4];

            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = CreateHeader(snapshot, NativeContract.Ledger.CurrentHash(snapshot), 1, announced.ToScriptHash(), s_script, version: 0);
            AddBlock(snapshot, parent);

            // The block before the scriptless one carries a script the next consensus does not stand for.
            var first = CreateHeader(snapshot, parent.Hash, 2, announced.ToScriptHash(), carried);
            AddBlock(snapshot, first);

            // The consensus nodes are the ones of the block before it, so the witness leaves the script out,
            // and the script the chain carries for it is not the one that next consensus stands for.
            var second = CreateHeader(snapshot, first.Hash, 3, announced.ToScriptHash());
            Assert.IsFalse(second.Verify(settings, snapshot));

            // With the script that next consensus stands for, the same header is valid.
            var other = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var otherParent = CreateHeader(other, NativeContract.Ledger.CurrentHash(other), 1, announced.ToScriptHash(), s_script, version: 0);
            AddBlock(other, otherParent);
            var otherFirst = CreateHeader(other, otherParent.Hash, 2, announced.ToScriptHash(), announced);
            AddBlock(other, otherFirst);
            var otherSecond = CreateHeader(other, otherFirst.Hash, 3, announced.ToScriptHash());
            Assert.IsTrue(otherSecond.Verify(settings, other));
        }

        [TestMethod]
        public void Verify_RejectedWhenNoHeaderBeforeCarriesTheScript()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();

            // Scripts of this chain alone, so that no script another test resolved stands for its next consensus.
            byte[] announced = [(byte)OpCode.PUSH5];

            // The chain starts with a header no node would have accepted, so that no header of it carries
            // a script: there is nothing to verify a scriptless witness with.
            var root = CreateHeader(snapshot, UInt256.Zero, 0, announced.ToScriptHash(), version: 0);
            AddBlock(snapshot, root);
            var first = CreateHeader(snapshot, root.Hash, 1, announced.ToScriptHash());
            AddBlock(snapshot, first);

            var second = CreateHeader(snapshot, first.Hash, 2, announced.ToScriptHash());
            Assert.IsFalse(second.Verify(settings, snapshot));

            // With the script of its next consensus at the start of the chain, the same header is valid.
            var other = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var otherRoot = CreateHeader(other, UInt256.Zero, 0, announced.ToScriptHash(), announced, version: 0);
            AddBlock(other, otherRoot);
            var otherFirst = CreateHeader(other, otherRoot.Hash, 1, announced.ToScriptHash());
            AddBlock(other, otherFirst);
            var otherSecond = CreateHeader(other, otherFirst.Hash, 2, announced.ToScriptHash());
            Assert.IsTrue(otherSecond.Verify(settings, other));
        }

        [TestMethod]
        public void Verify_Version0AfterVersion1_IsRejected()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            var first = AddFirstVersion1Block(snapshot, parent);

            // Once the blocks are of version 1 they stay so: a version 0 header after one of version 1 is
            // rejected, though it carries its script and would verify as a version 0 header otherwise.
            var header = CreateHeader(snapshot, first.Hash, 3, s_scriptHash, s_script, version: 0);
            Assert.IsFalse(header.Verify(settings, snapshot));
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(first));
            Assert.IsFalse(header.Verify(settings, snapshot, cache));
            Assert.IsFalse(header.IsWitnessInvalid(settings, snapshot, cache));

            // The same header of version 1 is valid, as the consensus nodes are the ones of the block before it.
            header.Version = 1;
            Assert.IsFalse(header.Verify(settings, snapshot, cache));
            header.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = ReadOnlyMemory<byte>.Empty };
            Assert.IsTrue(header.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_HeaderCacheHoldsTheHeadersBefore()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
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
            var parent = AddVersion0Block(snapshot);
            var first = AddFirstVersion1Block(snapshot, parent);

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
        public void Verify_HeaderCacheAheadOfTheState_RequiresTheSameForm()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(first));
            var second = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            Assert.IsTrue(second.Verify(settings, snapshot, cache));
            Assert.IsTrue(cache.Add(second));

            // The state does not hold the blocks before this header, but the headers of the cache decide
            // the form the same way: the witness leaves the script out, and carrying it is invalid.
            var third = CreateHeader(snapshot, second.Hash, 4, s_scriptHash);
            Assert.IsTrue(third.Verify(settings, snapshot, cache));
            third.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsFalse(third.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_Version0_HeaderCacheHoldsTheHeadersBefore()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = CreateHeader(snapshot, NativeContract.Ledger.CurrentHash(snapshot), 1, s_scriptHash, s_script, version: 0);
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(parent));

            // The state does not hold the block before this header: a version 0 header is verified with
            // the witness it carries, against the next consensus of the cached header, as before.
            var second = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script, version: 0);
            Assert.IsFalse(second.Verify(settings, snapshot));
            Assert.IsTrue(second.Verify(settings, snapshot, cache));
            second.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = ReadOnlyMemory<byte>.Empty };
            Assert.IsFalse(second.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_HeaderCacheFirstVersion1Block_CarriesTheScript()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = CreateHeader(snapshot, NativeContract.Ledger.CurrentHash(snapshot), 1, s_scriptHash, s_script, version: 0);
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(parent));

            // The block before the first version 1 header is of version 0 and is held by the cache only.
            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            Assert.IsTrue(first.Verify(settings, snapshot, cache));
            first.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = ReadOnlyMemory<byte>.Empty };
            Assert.IsFalse(first.Verify(settings, snapshot, cache));
            Assert.IsTrue(cache.Add(first));

            var second = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            Assert.IsTrue(second.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_HeaderCacheConsensusChange_CarriesTheScript()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            var first = CreateHeader(snapshot, parent.Hash, 2, s_scriptHash, s_script);
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(first));

            // The header of the cache records another next consensus: the header after it carries the
            // script of that consensus, with the state holding none of these blocks.
            var second = CreateHeader(snapshot, first.Hash, 3, s_otherScriptHash);
            Assert.IsTrue(second.Verify(settings, snapshot, cache));
            Assert.IsTrue(cache.Add(second));
            var third = CreateHeader(snapshot, second.Hash, 4, s_otherScriptHash);
            Assert.IsFalse(third.Verify(settings, snapshot, cache));
            third.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_otherScript };
            Assert.IsTrue(third.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void IsWitnessInvalid_OnlyWhenTheWitnessAloneFails()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            var first = AddFirstVersion1Block(snapshot, parent);
            using var cache = new HeaderCache();

            // The witness leaves the script out where it has to: the header is valid.
            var header = CreateHeader(snapshot, first.Hash, 3, s_scriptHash);
            Assert.IsFalse(header.IsWitnessInvalid(settings, snapshot, cache));

            // The witness carries the script where it has to leave it out: the failure is of the witness alone.
            header.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsTrue(header.IsWitnessInvalid(settings, snapshot, cache));

            // The unsigned part does not hold against the block before it: the failure is not of the witness alone.
            header.Index = 9;
            Assert.IsFalse(header.IsWitnessInvalid(settings, snapshot, cache));

            // The block before it is not known: the failure is not of the witness alone either.
            header = CreateHeader(snapshot, UInt256.Zero, 3, s_scriptHash, s_script);
            Assert.IsFalse(header.IsWitnessInvalid(settings, snapshot, cache));
        }
    }
}
