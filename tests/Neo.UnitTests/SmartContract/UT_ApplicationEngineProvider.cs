// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngineProvider.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.VM;
using System.Numerics;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_ApplicationEngineProvider
    {
        private DataCache _snapshotCache;

        [TestInitialize]
        public void TestSetup()
        {
            _snapshotCache = TestBlockchain.GetTestSnapshotCache();
            ApplicationEngine.Provider = null;
        }

        [TestCleanup]
        public void TestCleanup()
        {
            ApplicationEngine.Provider = null;
        }

        [TestMethod]
        public void TestSetAppEngineProvider()
        {
            ApplicationEngine.Provider = new TestProvider();
            var snapshot = _snapshotCache.CloneCache();

            using var appEngine = ApplicationEngine.Create(TriggerType.Application,
                null, snapshot, gas: 0, settings: TestProtocolSettings.Default);
            Assert.IsTrue(appEngine is TestEngine);
        }

        [TestMethod]
        public void TestDefaultAppEngineProvider()
        {
            var snapshot = _snapshotCache.CloneCache();
            using var appEngine = ApplicationEngine.Create(TriggerType.Application,
                null, snapshot, gas: 0, settings: TestProtocolSettings.Default);
            Assert.IsTrue(appEngine is ApplicationEngine);
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public void TestInitNonce(bool withTransaction, bool withBlock)
        {
            var tx = withTransaction ? TestUtils.GetTransaction(UInt160.Zero) : null;
            var block = withBlock ? new Block
            {
                Header = new()
                {
                    PrevHash = UInt256.Zero,
                    MerkleRoot = UInt256.Zero,
                    Nonce = 0x0102030405060708,
                    NextConsensus = UInt160.Zero,
                    Witness = null!
                },
                Transactions = []
            } : null;
            using var app = new TestEngine(TriggerType.Application,
                tx, null, block, TestProtocolSettings.Default, 1_00000000, null, null);

            var nonce = withBlock ? "08070605040302010000000000000000".HexToBytes() : new byte[16];
            if (tx is not null)
            {
                var hash = tx.Hash.GetSpan();
                for (int i = 0; i < nonce.Length; i++)
                    nonce[i] ^= hash[i];
            }
            var expected = nonce.Murmur128(TestProtocolSettings.Default.Network);
            Assert.AreEqual(new BigInteger(expected, isUnsigned: true), app.GetRandom());
        }

        [TestMethod]
        public void GetRandomBeforeAspidocheloneUsesModernCounter()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.Clear().Add(Hardfork.HF_Aspidochelone, 1)
            };
            using var app = new TestEngine(TriggerType.Application,
                null, null, null, settings, 1_00000000, null, null);
            Assert.IsFalse(app.IsHardforkEnabled(Hardfork.HF_Aspidochelone));

            var nonce = new byte[16];
            var first = nonce.Murmur128(settings.Network);
            var second = nonce.Murmur128(settings.Network + 1);
            Assert.AreEqual(new BigInteger(first, isUnsigned: true), app.GetRandom());
            Assert.AreEqual(new BigInteger(second, isUnsigned: true), app.GetRandom());
        }

        class TestProvider : IApplicationEngineProvider
        {
            public ApplicationEngine Create(TriggerType trigger, IVerifiable container, DataCache snapshot,
                Block persistingBlock, ProtocolSettings settings, long gas, IDiagnostic diagnostic, JumpTable jumpTable)
            {
                return new TestEngine(trigger, container, snapshot, persistingBlock, settings, gas, diagnostic, jumpTable);
            }
        }

        class TestEngine : ApplicationEngine
        {
            public TestEngine(TriggerType trigger, IVerifiable container, DataCache snapshotCache,
                Block persistingBlock, ProtocolSettings settings, long gas, IDiagnostic diagnostic, JumpTable jumpTable)
                : base(trigger, container, snapshotCache, persistingBlock, settings, gas, diagnostic, jumpTable)
            {
            }
        }
    }
}
