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
using Neo.Persistence;
using Neo.SmartContract;
using Neo.VM;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Neo.UnitTests.SmartContract
{
    public partial class UT_ApplicationEngine
    {
        private sealed class CustomPriceEngine(DataCache snapshot, DynamicPriceTable prices)
            : ApplicationEngine(TriggerType.Application, null, snapshot, null, TestProtocolSettings.Default,
                TestModeGas, dynamicPriceTable: prices);

        [TestMethod]
        public void ConstructorOverridesDoNotAffectOtherEngines()
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var baseline = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            var overrides = new Dictionary<OpCode, DynamicPriceTable.PriceFunc> { [OpCode.PUSH1] = _ => 5000 };
            var prices = new DynamicPriceTable(overrides, baseline.DynamicPriceTable);
            using var customized = new CustomPriceEngine(snapshot, prices);
            overrides[OpCode.PUSH1] = _ => 0;

            Assert.AreSame(prices, customized.DynamicPriceTable);
            Assert.IsNull(baseline.DynamicPriceTable[OpCode.PUSH1]);
            Assert.IsNotNull(customized.DynamicPriceTable[OpCode.APPEND]);
            byte[] script = [(byte)OpCode.PUSH1];
            customized.LoadScript(script);
            baseline.LoadScript(script);
            Assert.AreEqual(VMState.HALT, customized.Execute());
            Assert.AreEqual(VMState.HALT, baseline.Execute());
            Assert.AreEqual(150L, customized.FeeConsumed);
            Assert.AreEqual(66L, baseline.FeeConsumed);
        }

        [TestMethod]
        [DoNotParallelize]
        public void InstanceHandlerObservesTheFinalPriceTable()
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            DynamicPriceTable observed = null;
            void OnCreated(ApplicationEngine engine)
            {
                if (engine.Trigger == TriggerType.Verification)
                    observed = engine.DynamicPriceTable;
            }

            ApplicationEngine.InstanceHandler += OnCreated;
            try
            {
                using var engine = ApplicationEngine.Create(TriggerType.Verification, null, snapshot, settings: TestProtocolSettings.Default);
                Assert.AreSame(engine.DynamicPriceTable, observed);
                Assert.IsFalse(typeof(ApplicationEngine).GetProperty(nameof(ApplicationEngine.DynamicPriceTable))!.CanWrite);
                var alternative = new DynamicPriceTable(new Dictionary<OpCode, DynamicPriceTable.PriceFunc>
                {
                    [OpCode.PUSH1] = _ => 5000
                }, observed);
                Assert.IsNotNull(alternative[OpCode.PUSH1]);
                Assert.IsNull(engine.DynamicPriceTable[OpCode.PUSH1]);
            }
            finally
            {
                ApplicationEngine.InstanceHandler -= OnCreated;
            }
        }

        [TestMethod]
        public void ConcurrentEnginesShareDefaultPrices()
        {
            using var system = TestBlockchain.GetSystem();
            using var snapshot = system.GetSnapshotCache();
            using var baseline = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            Parallel.For(0, 64, i =>
            {
                using var local = system.GetSnapshotCache();
                var trigger = i % 2 == 0 ? TriggerType.Verification : TriggerType.Application;
                using var engine = ApplicationEngine.Create(trigger, null, local, settings: TestProtocolSettings.Default);
                Assert.AreSame(baseline.DynamicPriceTable, engine.DynamicPriceTable);
                engine.LoadScript(new byte[] { (byte)OpCode.PUSH1 });
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.AreEqual(66L, engine.FeeConsumed);
            });
        }
    }
}
