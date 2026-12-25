// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine.PriceTable.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.Threading.Tasks;

namespace Neo.UnitTests.SmartContract
{
    public partial class UT_ApplicationEngine
    {
        [TestMethod]
        [DoNotParallelize]
        public void VerificationPricesAreReadOnlyBeforeInstanceHandlerRuns()
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            DynamicPriceTable observed = null;
            void OnCreated(ApplicationEngine engine)
            {
                if (engine.Trigger != TriggerType.Verification) return;
                observed = engine.DynamicPriceTable;
                Assert.ThrowsExactly<InvalidOperationException>(() => observed[OpCode.PUSH1] = _ => 5000);
            }

            ApplicationEngine.InstanceHandler += OnCreated;
            try
            {
                using var first = ApplicationEngine.Create(TriggerType.Verification, null, snapshot, settings: TestProtocolSettings.Default);
                Assert.AreSame(first.DynamicPriceTable, observed);
                using var second = ApplicationEngine.Create(TriggerType.Verification, null, snapshot, settings: TestProtocolSettings.Default);
                Assert.AreSame(first.DynamicPriceTable, second.DynamicPriceTable);
                Assert.IsTrue(observed.IsReadOnly);
                Assert.IsNull(observed[OpCode.PUSH1]);
            }
            finally
            {
                ApplicationEngine.InstanceHandler -= OnCreated;
            }
        }

        [TestMethod]
        public void PriceTableOverrideIsIsolatedAndNullRestoresStaticPricing()
        {
            byte[] script = [(byte)OpCode.PUSH1];
            using var first = CreateHuyaoGatingEngine(true, script);
            using var second = CreateHuyaoGatingEngine(true, script);
            first.DynamicPriceTable[OpCode.PUSH1] = _ => 5000;
            using var third = CreateHuyaoGatingEngine(true, script);
            Assert.AreEqual(1500000000L, first.OpcodeV1(300000, OpCode.PUSH1, new RunStats()));
            Assert.IsNull(second.DynamicPriceTable[OpCode.PUSH1]);
            Assert.IsNull(third.DynamicPriceTable[OpCode.PUSH1]);
            first.DynamicPriceTable[OpCode.PUSH1] = null;
            Assert.AreEqual(656100000L, first.OpcodeV1(300000, OpCode.PUSH1, new RunStats()));
            Assert.AreEqual(VMState.HALT, first.Execute());
            Assert.AreEqual(VMState.HALT, second.Execute());
            Assert.AreEqual(VMState.HALT, third.Execute());
            Assert.AreEqual(66L, first.FeeConsumed);
            Assert.AreEqual(66L, second.FeeConsumed);
            Assert.AreEqual(66L, third.FeeConsumed);
        }

        [TestMethod]
        public void ConcurrentEngineCreationIsolatesPriceTables()
        {
            byte[] script = [(byte)OpCode.PUSH1];
            var persistingBlock = new Block
            {
                Header = new Header
                {
                    PrevHash = UInt256.Zero,
                    MerkleRoot = UInt256.Zero,
                    Index = 10,
                    NextConsensus = UInt160.Zero,
                    Witness = Witness.Empty
                },
                Transactions = []
            };
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, 0u)
            };
            using var system = TestBlockchain.GetSystem();

            Parallel.For(0, 64, i =>
            {
                using var snapshot = system.GetSnapshotCache();
                using var customized = ApplicationEngine.Create(
                    TriggerType.Application, null, snapshot, persistingBlock, settings: settings);
                Assert.IsNull(customized.DynamicPriceTable[OpCode.PUSH1]);
                Assert.IsNotNull(customized.DynamicPriceTable[OpCode.APPEND]);

                long customPrice = 5000 + i;
                customized.DynamicPriceTable[OpCode.PUSH1] = _ => customPrice;

                using var baseline = ApplicationEngine.Create(
                    TriggerType.Application, null, snapshot, persistingBlock, settings: settings);
                Assert.IsNull(baseline.DynamicPriceTable[OpCode.PUSH1]);
                Assert.AreEqual(300000L * customPrice, customized.OpcodeV1(300000, OpCode.PUSH1, new RunStats()));
                Assert.AreEqual(656100000L, baseline.OpcodeV1(300000, OpCode.PUSH1, new RunStats()));

                customized.LoadScript(script);
                baseline.LoadScript(script);
                Assert.AreEqual(VMState.HALT, customized.Execute());
                Assert.AreEqual(VMState.HALT, baseline.Execute());
                Assert.AreEqual(66L, baseline.FeeConsumed);
            });
        }
    }
}
