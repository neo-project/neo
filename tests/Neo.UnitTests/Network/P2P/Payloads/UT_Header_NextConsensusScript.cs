// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Header_NextConsensusScript.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.IO;
using Neo.Json;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.Wallets;
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Neo.UnitTests.Network.P2P.Payloads
{
    [TestClass]
    public class UT_Header_NextConsensusScript
    {
        private static readonly byte[] s_script = [(byte)OpCode.PUSH1];
        private static readonly UInt160 s_scriptHash = s_script.ToScriptHash();
        private static readonly UInt256 s_stateRoot = UInt256.Parse("0x1234567890abcdef1234567890abcdef1234567890abcdef1234567890abcdef");

        /// <summary>
        /// The size of the fields of a header that are the same for every version, up to and
        /// including the primary index.
        /// </summary>
        private const int FixedFieldsSize = sizeof(uint) + UInt256.Length + UInt256.Length + sizeof(ulong) + sizeof(ulong) + sizeof(uint) + sizeof(byte);

        /// <summary>
        /// Creates a header of version 1, verified with the script the header before it records:
        /// the witness leaves the verification script out, unless the header before it records
        /// a script hash only, in which case the witness has to carry the script.
        /// </summary>
        private static Header CreateHeader(DataCache snapshot, UInt256 prevHash, uint index, byte[] nextConsensus, byte[] witnessScript = null)
        {
            var header = TestUtils.MakeHeader(snapshot, prevHash);
            header.Index = index;
            header.Timestamp = header.Timestamp + index;
            header.Version = 1;
            header.NextConsensus = nextConsensus;
            header.PrevStateRoot = s_stateRoot;
            header.Witness = new Witness
            {
                InvocationScript = ReadOnlyMemory<byte>.Empty,
                VerificationScript = witnessScript is null ? ReadOnlyMemory<byte>.Empty : witnessScript
            };
            return header;
        }

        private static Header CreateVersion0Header(DataCache snapshot, UInt256 prevHash, uint index, UInt160 nextConsensus)
        {
            var header = TestUtils.MakeHeader(snapshot, prevHash);
            header.Index = index;
            header.Timestamp = header.Timestamp + index;
            header.NextConsensus = nextConsensus.ToArray();
            return header;
        }

        /// <summary>
        /// Adds a block of version 0 at the height after genesis, which records the hash of
        /// <see cref="s_script"/> as its next consensus, and returns its header.
        /// </summary>
        private static Header AddVersion0Block(DataCache snapshot)
        {
            var header = CreateVersion0Header(snapshot, NativeContract.Ledger.CurrentHash(snapshot), 1, s_scriptHash);
            TestUtils.BlocksAdd(snapshot, header.Hash, TrimmedBlock.Create(header, []));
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
        public void SerializeDeserialize_Version1()
        {
            byte[] script = [0x51, 0x21, .. new byte[32], (byte)OpCode.PUSH1, (byte)OpCode.RET];
            var header = CreateHeader(TestBlockchain.GetTestSnapshotCache().CloneCache(), UInt256.Zero, 1, script);

            var serialized = header.ToArray();
            // The fixed fields, the script with its length prefix, the state root, the witness count and the witness.
            Assert.AreEqual(FixedFieldsSize + script.GetVarSize() + UInt256.Length + 1 + header.Witness.Size, serialized.Length);
            Assert.AreEqual(header.Size, serialized.Length);
            MemoryReader reader = new(serialized);
            var deserialized = TestUtils.MakeHeader(null, UInt256.Zero);
            deserialized.Deserialize(ref reader);

            Assert.AreEqual(1u, deserialized.Version);
            Assert.AreSequenceEqual(script, deserialized.NextConsensus);
            Assert.AreEqual(s_stateRoot, deserialized.PrevStateRoot);
            Assert.AreEqual(header.Hash, deserialized.Hash);

            // The script is a part of the block hash: another script is another block.
            var other = CreateHeader(TestBlockchain.GetTestSnapshotCache().CloneCache(), UInt256.Zero, 1, s_script);
            Assert.AreNotEqual(header.Hash, other.Hash);

            // So is the state root of the block before.
            var otherRoot = CreateHeader(TestBlockchain.GetTestSnapshotCache().CloneCache(), UInt256.Zero, 1, script);
            otherRoot.PrevStateRoot = UInt256.Zero;
            Assert.AreNotEqual(header.Hash, otherRoot.Hash);

            // A header of version 0 keeps its format: the script hash takes 20 bytes without a length prefix.
            var version0 = TestUtils.MakeHeader(null, UInt256.Zero);
            var serialized0 = version0.ToArray();
            Assert.AreEqual(0u, version0.Version);
            Assert.AreEqual(FixedFieldsSize + UInt160.Length + 1 + version0.Witness.Size, serialized0.Length);
            Assert.AreEqual(version0.Size, serialized0.Length);
            Assert.IsNull(version0.PrevStateRoot);
            Assert.AreSequenceEqual(version0.NextConsensus, serialized0[^(UInt160.Length + 1 + version0.Witness.Size)..^(1 + version0.Witness.Size)]);
        }

        [TestMethod]
        public void SerializeDeserialize_Version1_WithoutScript()
        {
            var header = CreateHeader(TestBlockchain.GetTestSnapshotCache().CloneCache(), UInt256.Zero, 1, []);

            var serialized = header.ToArray();
            Assert.AreEqual(FixedFieldsSize + 1 + UInt256.Length + 1 + header.Witness.Size, serialized.Length);
            MemoryReader reader = new(serialized);
            var deserialized = TestUtils.MakeHeader(null, UInt256.Zero);
            deserialized.Deserialize(ref reader);

            Assert.AreEqual(1u, deserialized.Version);
            Assert.IsEmpty(deserialized.NextConsensus);
            Assert.AreEqual(s_stateRoot, deserialized.PrevStateRoot);
            Assert.AreEqual(header.Hash, deserialized.Hash);
        }

        [TestMethod]
        public void SerializeDeserialize_Version1_PrevStateRoot()
        {
            // The state root follows the next consensus: it is read from where the script ends.
            byte[] script = [0x51, 0x21, .. new byte[32], (byte)OpCode.PUSH1, (byte)OpCode.RET];
            var header = CreateHeader(TestBlockchain.GetTestSnapshotCache().CloneCache(), UInt256.Zero, 1, script);
            byte[] serialized = header.ToArray();
            int rootOffset = serialized.Length - 1 - header.Witness.Size - UInt256.Length;
            Assert.AreSequenceEqual(s_stateRoot.ToArray(), serialized[rootOffset..(rootOffset + UInt256.Length)]);

            // A header of version 1 can not be serialized without the root.
            header.PrevStateRoot = null;
            Assert.ThrowsExactly<InvalidOperationException>(() => header.ToArray());
            Assert.AreEqual(header.Size, serialized.Length);
        }

        [TestMethod]
        public void Deserialize_Version1WithoutStateRootIsMalformed()
        {
            // The bytes of a header of version 1 without the state root: the witness count is read as a part of the root.
            var header = CreateHeader(null, UInt256.Zero, 1, s_script);
            byte[] serialized = header.ToArray();
            byte[] truncated = serialized[..(serialized.Length - 1 - header.Witness.Size - UInt256.Length)];
            var deserialized = TestUtils.MakeHeader(null, UInt256.Zero);
            void DeserializeWithoutRoot()
            {
                MemoryReader reader = new(truncated);
                deserialized.Deserialize(ref reader);
            }
            Assert.ThrowsExactly<FormatException>(DeserializeWithoutRoot);
        }

        [TestMethod]
        public void Deserialize_RejectsUnknownVersion()
        {
            byte[] bytes = TestUtils.MakeHeader(null, UInt256.Zero).ToArray();
            bytes[0] = 2;

            void DeserializeUnknownVersion()
            {
                MemoryReader reader = new(bytes);
                var header = TestUtils.MakeHeader(null, UInt256.Zero);
                header.Deserialize(ref reader);
            }
            Assert.ThrowsExactly<FormatException>(DeserializeUnknownVersion);
        }

        [TestMethod]
        public void ToJson_Version1()
        {
            var settings = TestProtocolSettings.Default;
            var recorded = CreateHeader(TestBlockchain.GetTestSnapshotCache().CloneCache(), UInt256.Zero, 1, s_script);
            JObject json = recorded.ToJson(settings);
            Assert.AreEqual(s_scriptHash.ToAddress(settings.AddressVersion), json["nextconsensus"].AsString());
            Assert.AreEqual(s_script.ToHexString(), json["nextconsensusscript"].AsString());
            Assert.AreEqual(s_stateRoot.ToString(), json["previousstateroot"].AsString());

            // A header that leaves the script out tells nothing about the next consensus on its own.
            var omitted = CreateHeader(TestBlockchain.GetTestSnapshotCache().CloneCache(), UInt256.Zero, 1, []);
            json = omitted.ToJson(settings);
            Assert.IsNull(json["nextconsensus"]);
            Assert.IsNull(json["nextconsensusscript"]);

            var version0 = TestUtils.MakeHeader(null, UInt256.Zero);
            json = version0.ToJson(settings);
            Assert.AreEqual(new UInt160(version0.NextConsensus).ToAddress(settings.AddressVersion), json["nextconsensus"].AsString());
            Assert.IsNull(json["nextconsensusscript"]);
            Assert.IsNull(json["previousstateroot"]);
        }

        [TestMethod]
        public void ToStackItem_Version1CarriesTheStateRoot()
        {
            var header = CreateHeader(null, UInt256.Zero, 1, s_script);
            var items = ((Neo.VM.Types.Array)((IInteroperable)TrimmedBlock.Create(header, [UInt256.Zero, UInt256.Zero])).ToStackItem()).ToArray();

            // The root of the state comes after the next consensus, before the number of transactions.
            Assert.AreEqual(11, items.Length);
            Assert.AreEqual(1u, items[1].GetInteger());
            Assert.AreSequenceEqual(s_script, items[8].GetSpan().ToArray());
            Assert.AreSequenceEqual(s_stateRoot.ToArray(), items[9].GetSpan().ToArray());
            Assert.AreEqual(2, items[10].GetInteger());

            // A block of version 0 has no state root: the array keeps its layout.
            var version0 = TestUtils.MakeHeader(null, UInt256.Zero);
            items = ((Neo.VM.Types.Array)((IInteroperable)TrimmedBlock.Create(version0, [])).ToStackItem()).ToArray();
            Assert.AreEqual(10, items.Length);
            Assert.AreEqual(0, items[9].GetInteger());
        }

        [TestMethod]
        public void Verify_ScriptLeftOutIsTakenFromTheHeaderBefore()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            ActivateIara(snapshot, 2);

            // The header before records a script hash only: the witness has to carry the script.
            var recorded = CreateHeader(snapshot, parent.Hash, 2, s_script);
            Assert.IsFalse(recorded.Verify(settings, snapshot));
            recorded.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsTrue(recorded.Verify(settings, snapshot));
            TestUtils.BlocksAdd(snapshot, recorded.Hash, TrimmedBlock.Create(recorded, []));

            // Now the chain records the script: the witness of the next header leaves it out.
            var omitted = CreateHeader(snapshot, recorded.Hash, 3, []);
            Assert.IsTrue(omitted.Verify(settings, snapshot));

            // A witness that carries the script is verified with it as well.
            omitted.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsTrue(omitted.Verify(settings, snapshot));

            // Another script does not verify the witness of the next header.
            omitted.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = new byte[] { (byte)OpCode.PUSH0 } };
            Assert.IsFalse(omitted.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_ScriptOfTheHeaderBeforeDecides()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            ActivateIara(snapshot, 2);

            var recorded = CreateHeader(snapshot, parent.Hash, 2, [(byte)OpCode.PUSH0], s_script);
            TestUtils.BlocksAdd(snapshot, recorded.Hash, TrimmedBlock.Create(recorded, []));

            // The witness of the next header is verified with the script recorded for it, whatever
            // that header records for the header after it.
            var next = CreateHeader(snapshot, recorded.Hash, 3, s_script);
            Assert.IsFalse(next.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_ScriptIsFoundBehindHeadersThatLeaveItOut()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            ActivateIara(snapshot, 2);

            var first = CreateHeader(snapshot, parent.Hash, 2, s_script, s_script);
            TestUtils.BlocksAdd(snapshot, first.Hash, TrimmedBlock.Create(first, []));
            var second = CreateHeader(snapshot, first.Hash, 3, []);
            TestUtils.BlocksAdd(snapshot, second.Hash, TrimmedBlock.Create(second, []));
            var third = CreateHeader(snapshot, second.Hash, 4, []);
            TestUtils.BlocksAdd(snapshot, third.Hash, TrimmedBlock.Create(third, []));
            var fourth = CreateHeader(snapshot, third.Hash, 5, []);
            TestUtils.BlocksAdd(snapshot, fourth.Hash, TrimmedBlock.Create(fourth, []));
            var fifth = CreateHeader(snapshot, fourth.Hash, 6, []);

            Assert.IsTrue(fifth.Verify(settings, snapshot));
            Assert.AreEqual(s_scriptHash, ((IVerifiable)fifth).GetScriptHashesForVerifying(snapshot)[0]);
            Assert.AreEqual(s_scriptHash, Header.GetNextConsensusHash(snapshot, NativeContract.Ledger.GetTrimmedBlock(snapshot, third.Hash)!));
            Assert.AreEqual(s_scriptHash, Header.GetNextConsensusHash(snapshot, NativeContract.Ledger.GetTrimmedBlock(snapshot, fourth.Hash)!));
            Assert.AreSequenceEqual(s_script, Header.GetNextConsensusScript(snapshot, NativeContract.Ledger.GetTrimmedBlock(snapshot, fourth.Hash)!));
        }

        [TestMethod]
        public void Verify_FirstHeaderOfVersion1HasToRecordTheScript()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            ActivateIara(snapshot, 2);

            // The header before is of version 0: it records a script hash only, so there is no script
            // to leave to it, and the hash can not be a part of a header of version 1.
            var omitted = CreateHeader(snapshot, parent.Hash, 2, [], s_script);
            Assert.IsFalse(omitted.Verify(settings, snapshot));

            var recorded = CreateHeader(snapshot, parent.Hash, 2, s_script, s_script);
            Assert.IsTrue(recorded.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_VersionFollowsTheActivationHeight()
        {
            var settings = TestProtocolSettings.Default;
            var recorded = CreateHeader(null, UInt256.Zero, 2, s_script, s_script);
            var version0 = CreateVersion0Header(null, UInt256.Zero, 2, UInt160.Zero);
            version0.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };

            // Not activated: the header has to be of version 0.
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            recorded.PrevHash = parent.Hash;
            version0.PrevHash = parent.Hash;
            Assert.IsFalse(recorded.Verify(settings, snapshot));
            Assert.IsTrue(version0.Verify(settings, snapshot));

            // Activated at the height of the header: it has to be of version 1.
            snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            parent = AddVersion0Block(snapshot);
            ActivateIara(snapshot, 2);
            recorded.PrevHash = parent.Hash;
            version0.PrevHash = parent.Hash;
            Assert.IsTrue(recorded.Verify(settings, snapshot));
            Assert.IsFalse(version0.Verify(settings, snapshot));

            // Activated one height later: the header is still of version 0.
            snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            parent = AddVersion0Block(snapshot);
            ActivateIara(snapshot, 3);
            recorded.PrevHash = parent.Hash;
            version0.PrevHash = parent.Hash;
            Assert.IsFalse(recorded.Verify(settings, snapshot));
            Assert.IsTrue(version0.Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_HeaderCacheNeedsNoStateForTheScript()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            ActivateIara(snapshot, 2);

            var recorded = CreateHeader(snapshot, parent.Hash, 2, s_script, s_script);
            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(recorded));

            // The state knows nothing of the block before this header: the cache has it.
            var second = CreateHeader(snapshot, recorded.Hash, 3, []);
            Assert.IsFalse(second.Verify(settings, snapshot));
            Assert.IsTrue(second.Verify(settings, snapshot, cache));
            Assert.IsTrue(cache.Add(second));

            var third = CreateHeader(snapshot, second.Hash, 4, []);
            Assert.IsTrue(third.Verify(settings, snapshot, cache));
            Assert.IsTrue(cache.Add(third));

            var fourth = CreateHeader(snapshot, third.Hash, 5, []);
            Assert.IsTrue(fourth.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_HeaderCacheKeepsTheScriptWhenTheHeaderRecordingItIsGone()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            ActivateIara(snapshot, 2);

            var recorded = CreateHeader(snapshot, parent.Hash, 2, s_script, s_script);
            TestUtils.BlocksAdd(snapshot, recorded.Hash, TrimmedBlock.Create(recorded, []));
            var second = CreateHeader(snapshot, recorded.Hash, 3, []);
            TestUtils.BlocksAdd(snapshot, second.Hash, TrimmedBlock.Create(second, []));
            var third = CreateHeader(snapshot, second.Hash, 4, []);

            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(recorded));
            Assert.IsTrue(cache.Add(second));
            Assert.IsTrue(cache.Add(third));
            Assert.IsTrue(cache.TryRemoveFirst(out _));
            Assert.IsTrue(cache.TryRemoveFirst(out _));

            // The header that recorded the script is not in the cache any more, and the headers in it leave the script out.
            Assert.AreEqual((s_scriptHash, s_script), cache.GetNextConsensus());
            var fourth = CreateHeader(snapshot, third.Hash, 5, []);
            Assert.IsTrue(fourth.Verify(settings, snapshot, cache));

            // With nothing recorded in the cache, the state tells: the headers of the cache are persisted by then.
            TestUtils.BlocksAdd(snapshot, third.Hash, TrimmedBlock.Create(third, []));
            Assert.IsTrue(cache.TryRemoveFirst(out _));
            Assert.AreEqual((null, null), cache.GetNextConsensus());
            var afterThird = CreateHeader(snapshot, third.Hash, 5, []);
            Assert.IsTrue(afterThird.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_HeaderCacheVersions()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var parent = AddVersion0Block(snapshot);
            ActivateIara(snapshot, 2);

            var recorded = CreateHeader(snapshot, parent.Hash, 2, s_script, s_script);
            TestUtils.BlocksAdd(snapshot, recorded.Hash, TrimmedBlock.Create(recorded, []));
            var second = CreateHeader(snapshot, recorded.Hash, 3, []);
            TestUtils.BlocksAdd(snapshot, second.Hash, TrimmedBlock.Create(second, []));

            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(second));

            // A header of version 0 can not follow one of version 1.
            var version0 = CreateVersion0Header(snapshot, second.Hash, 4, UInt160.Zero);
            version0.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsFalse(version0.Verify(settings, snapshot, cache));

            // The headers received so far are all there is to tell the version of a header far ahead.
            var farAhead = CreateHeader(snapshot, second.Hash, 4, []);
            Assert.IsTrue(farAhead.Verify(settings, snapshot, cache));

            // A header of version 1 can not follow a header of version 0 without recording the script,
            // and the state can not tell either when it does not hold that header.
            var behind = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var v0 = CreateVersion0Header(behind, UInt256.Zero, 1, s_scriptHash);
            var after = CreateHeader(behind, v0.Hash, 2, []);
            using var cacheOfV0 = new HeaderCache();
            Assert.IsTrue(cacheOfV0.Add(v0));
            Assert.IsFalse(after.Verify(settings, behind, cacheOfV0));
            after.NextConsensus = s_script;
            after.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = s_script };
            Assert.IsTrue(after.Verify(settings, behind, cacheOfV0));
        }
    }
}
