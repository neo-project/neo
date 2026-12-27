// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Header.cs file belongs to the neo project and is free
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
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Runtime.CompilerServices;

namespace Neo.UnitTests.Network.P2P.Payloads
{
    [TestClass]
    public class UT_Header
    {
        private static readonly string s_headerHex =
            "0000000000000000000000000000000000000000000000000000000000000000000000007227ba7b747f1a9" +
            "8f68679d4a98b68927646ab195a6f56b542ca5a0e6a412662493ed0e58f0100000000000000000000000000" +
            "0000000000000000000000000000000000000000000001000111";

        [TestMethod]
        public void Size_Get()
        {
            var val256 = UInt256.Zero;
            var uut = TestUtils.MakeHeader(null, val256);
            // blockbase 4 + 64 + 1 + 32 + 4 + 4 + 20 + 4
            // header 1
            Assert.AreEqual(113, uut.Size); // 105 + nonce
        }

        [TestMethod]
        public void GetHashCodeTest()
        {
            var val256 = UInt256.Zero;
            var uut = TestUtils.MakeHeader(null, val256);
            Assert.AreEqual(uut.Hash.GetHashCode(), uut.GetHashCode());
        }

        [TestMethod]
        public void TrimTest()
        {
            var val256 = UInt256.Zero;
            var snapshotCache = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var uut = TestUtils.MakeHeader(null, val256);
            uut.Witness = Witness.Empty;

            TestUtils.BlocksAdd(snapshotCache, uut.Hash, new TrimmedBlock()
            {
                Header = new Header
                {
                    Timestamp = uut.Timestamp,
                    PrevHash = uut.PrevHash,
                    MerkleRoot = uut.MerkleRoot,
                    NextConsensus = uut.NextConsensus,
                    Witness = uut.Witness
                },
                Hashes = []
            });

            var trim = NativeContract.Ledger.GetTrimmedBlock(snapshotCache, uut.Hash);
            var header = trim.Header;

            Assert.AreEqual(uut.Version, header.Version);
            Assert.AreEqual(uut.PrevHash, header.PrevHash);
            Assert.AreEqual(uut.MerkleRoot, header.MerkleRoot);
            Assert.AreEqual(uut.Timestamp, header.Timestamp);
            Assert.AreEqual(uut.Index, header.Index);
            Assert.AreEqual(uut.NextConsensus, header.NextConsensus);
            Assert.AreSequenceEqual(uut.Witness.InvocationScript.ToArray(), header.Witness.InvocationScript.ToArray());
            Assert.AreSequenceEqual(uut.Witness.VerificationScript.ToArray(), header.Witness.VerificationScript.ToArray());
            Assert.IsEmpty(trim.Hashes);
        }

        [TestMethod]
        public void Deserialize()
        {
            var uut = TestUtils.MakeHeader(null, UInt256.Zero);
            MemoryReader reader = new(s_headerHex.HexToBytes());
            uut.Deserialize(ref reader);
        }

        [TestMethod]
        public void CloneTest()
        {
            var uut = TestUtils.MakeHeader(null, UInt256.Zero);
            var clone = uut.Clone();
            Assert.AreSequenceEqual(uut.ToArray(), clone.ToArray());
            // Check not referenced
            uut.Witness = new Witness
            {
                InvocationScript = new byte[123],
                VerificationScript = uut.Witness.VerificationScript
            };
            Assert.AreNotSequenceEqual(clone.Witness.InvocationScript.ToArray(), uut.Witness.InvocationScript.ToArray());
        }

        [TestMethod]
        public void Equals_SameHeader()
        {
            var uut = (Header)RuntimeHelpers.GetUninitializedObject(typeof(Header));
            Assert.IsTrue(uut.Equals(uut));
        }

        [TestMethod]
        public void Equals_SameHash()
        {
            var prevHash = new UInt256(TestUtils.GetByteArray(32, 0x42));
            var uut = TestUtils.MakeHeader(null, prevHash);
            var header = TestUtils.MakeHeader(null, prevHash);

            Assert.IsTrue(uut.Equals(header));
        }

        [TestMethod]
        public void Equals_SameObject()
        {
            var uut = (Header)RuntimeHelpers.GetUninitializedObject(typeof(Header));
            Assert.IsTrue(uut.Equals((object)uut));
        }

        [TestMethod]
        public void Serialize()
        {
            var uut = TestUtils.MakeHeader(null, UInt256.Zero);
            Assert.AreEqual(s_headerHex, uut.ToArray().ToHexString());
        }

        [TestMethod]
        public void TestWitness()
        {
            IVerifiable item = (Header)RuntimeHelpers.GetUninitializedObject(typeof(Header));
            void Actual() => item.Witnesses = null;
            Assert.ThrowsExactly<ArgumentNullException>(Actual);

            item.Witnesses = [new()];
            Assert.HasCount(1, item.Witnesses);
        }

        [TestMethod]
        [DataRow(0u, 0u)]
        [DataRow(0u, 1u)]
        [DataRow(1u, 1u)]
        public void Verify_HeaderCacheUsesSameThreeGasLimit(uint parentVersion, uint version)
        {
            Assert.AreEqual(3_00000000L, Header.MaxVerificationGas);
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var previous = TestUtils.MakeHeader(null, UInt256.Zero);
            previous.Index = 1;
            previous.Version = parentVersion;
            previous.NextConsensus = previous.Witness.ScriptHash;
            TestUtils.BlocksAdd(snapshot, previous.Hash, TrimmedBlock.Create(previous, []));

            using var cache = new HeaderCache();
            Assert.IsTrue(cache.Add(previous));

            Header CreateHeader(long gas)
            {
                using var invocation = new ScriptBuilder();
                invocation.EmitPush(gas);
                invocation.EmitSysCall(ApplicationEngine.System_Runtime_BurnGas);

                var header = TestUtils.MakeHeader(snapshot, previous.Hash);
                header.Version = version;
                header.Timestamp = previous.Timestamp + 1;
                header.Witness = new Witness
                {
                    InvocationScript = invocation.ToArray(),
                    VerificationScript = parentVersion == 1 ? ReadOnlyMemory<byte>.Empty : previous.Witness.VerificationScript
                };
                return header;
            }

            var withinLimit = CreateHeader(50000000L);
            Assert.IsTrue(withinLimit.Verify(settings, snapshot));
            Assert.IsTrue(withinLimit.Verify(settings, snapshot, cache));

            var aboveGenericLimit = CreateHeader(global::Neo.SmartContract.Helper.MaxVerificationGas + 50000000L);
            Assert.IsFalse(aboveGenericLimit.VerifyWitnesses(settings, snapshot, Header.MaxVerificationGas));
            Assert.IsTrue(aboveGenericLimit.VerifyWitnesses(settings, snapshot, Header.MaxVerificationGas, capGas: false));
            Assert.IsFalse(aboveGenericLimit.VerifyWitnesses(settings, snapshot, 1, capGas: false));
            Assert.IsTrue(aboveGenericLimit.Verify(settings, snapshot));
            Assert.IsTrue(aboveGenericLimit.Verify(settings, snapshot, cache));

            var overLimit = CreateHeader(Header.MaxVerificationGas + 50000000L);
            Assert.IsFalse(overLimit.Verify(settings, snapshot));
            Assert.IsFalse(overLimit.Verify(settings, snapshot, cache));
        }

        [TestMethod]
        public void Verify_WitnessOverTheLegacyLimits_IsRejectedBeforeIara()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var previous = TestUtils.MakeHeader(null, UInt256.Zero);
            previous.Index = 1;
            previous.Version = 0;
            previous.NextConsensus = previous.Witness.ScriptHash;
            TestUtils.BlocksAdd(snapshot, previous.Hash, TrimmedBlock.Create(previous, []));

            Header CreateHeader(byte[] invocation)
            {
                var header = TestUtils.MakeHeader(snapshot, previous.Hash);
                header.Version = 0;
                header.Timestamp = previous.Timestamp + 1;
                header.Witness = new Witness
                {
                    InvocationScript = invocation,
                    VerificationScript = previous.Witness.VerificationScript
                };
                return header;
            }

            // The verification script returns true, so a witness within the legacy limits verifies.
            Assert.IsTrue(CreateHeader(Array.Empty<byte>()).Verify(settings, snapshot));

            // A witness whose invocation is over the legacy limits still verifies cryptographically, but before
            // Iara it is rejected: an unupgraded node could not even have deserialized it.
            using var large = new ScriptBuilder();
            large.EmitPush(new byte[Witness.MaxLegacyInvocationScript + 1]);
            large.Emit(OpCode.DROP);
            var overLegacy = CreateHeader(large.ToArray());
            Assert.IsFalse(overLegacy.Verify(settings, snapshot));

            // From Iara the wider limits apply, so the same witness is accepted.
            snapshot.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(overLegacy.Index));
            Assert.IsTrue(overLegacy.Verify(settings, snapshot));

            // Past the wider limits the witness is rejected even after Iara.
            using var tooLarge = new ScriptBuilder();
            tooLarge.EmitPush(new byte[Witness.MaxInvocationScript + 1]);
            tooLarge.Emit(OpCode.DROP);
            Assert.IsFalse(CreateHeader(tooLarge.ToArray()).Verify(settings, snapshot));
        }

        [TestMethod]
        public void Verify_WitnessOverTheLegacyLimits_IsNotJudgedWhileTheParentIsNotPersisted()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var previous = TestUtils.MakeHeader(null, UInt256.Zero);
            previous.Index = 1;
            previous.Version = 0;
            previous.NextConsensus = previous.Witness.ScriptHash;

            using var large = new ScriptBuilder();
            large.EmitPush(new byte[Witness.MaxLegacyInvocationScript + 1]);
            large.Emit(OpCode.DROP);
            var overLegacy = TestUtils.MakeHeader(null, previous.Hash);
            overLegacy.Index = 2;
            overLegacy.Version = 0;
            overLegacy.Timestamp = previous.Timestamp + 1;
            overLegacy.Witness = new Witness
            {
                InvocationScript = large.ToArray(),
                VerificationScript = previous.Witness.VerificationScript
            };

            // The parent is only held by the header cache, not persisted: an unpersisted block can still
            // schedule or reschedule HF_Iara, so the size gate is deferred to persist time and the witness
            // verifies. The state cannot judge the hardfork for this header yet.
            using var headerCache = new HeaderCache();
            Assert.IsTrue(headerCache.Add(previous));
            Assert.IsTrue(overLegacy.Verify(settings, snapshot, headerCache));

            // Once the parent is persisted the state can judge: before Iara the witness is over the legacy
            // limits, so the same header is rejected.
            TestUtils.BlocksAdd(snapshot, previous.Hash, TrimmedBlock.Create(previous, []));
            Assert.IsTrue(headerCache.TryRemoveFirst(out _));
            Assert.IsFalse(overLegacy.Verify(settings, snapshot, headerCache));
        }

        [TestMethod]
        public void Verify_WitnessOverTheScriptLimits_IsRejectedEvenWhileTheParentIsNotPersisted()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var previous = TestUtils.MakeHeader(null, UInt256.Zero);
            previous.Index = 1;
            previous.Version = 0;
            previous.NextConsensus = previous.Witness.ScriptHash;

            using var tooLarge = new ScriptBuilder();
            tooLarge.EmitPush(new byte[Witness.MaxInvocationScript + 1]);
            tooLarge.Emit(OpCode.DROP);
            var overScript = TestUtils.MakeHeader(null, previous.Hash);
            overScript.Index = 2;
            overScript.Version = 0;
            overScript.Timestamp = previous.Timestamp + 1;
            overScript.Witness = new Witness
            {
                InvocationScript = tooLarge.ToArray(),
                VerificationScript = previous.Witness.VerificationScript
            };

            // The parent is only held by the header cache, so the legacy gate is deferred; but the absolute
            // ceilings hold in every hardfork state, so a witness over them is rejected even for a header built
            // in memory whose parent is not persisted yet. The signature itself would verify (trivially-true
            // script, clean stack), so it is the size alone that rejects it.
            using var headerCache = new HeaderCache();
            Assert.IsTrue(headerCache.Add(previous));
            Assert.IsFalse(overScript.Verify(settings, snapshot, headerCache));

            // Activating Iara does not lift the absolute ceilings either.
            snapshot.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(overScript.Index));
            Assert.IsFalse(overScript.Verify(settings, snapshot, headerCache));
        }
    }
}
