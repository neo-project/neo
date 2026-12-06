// Copyright (C) 2015-2026 The Neo Project.
//
// UT_OpCodePrices.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Json;
using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_OpCodePrices
    {
        [TestMethod]
        public void AllOpcodePriceAreSet()
        {
            foreach (OpCode opcode in Enum.GetValues(typeof(OpCode)))
            {
#pragma warning disable CS0618 // Type or member is obsolete
                Assert.IsTrue(ApplicationEngine.OpCodePrices.ContainsKey(opcode), opcode.ToString(), $"{opcode} without price");
                Assert.AreEqual(ApplicationEngine.OpCodePrices[opcode], ApplicationEngine.OpCodePriceTable[(byte)opcode], $"{opcode} price mismatch");
#pragma warning restore CS0618 // Type or member is obsolete

                if (opcode == OpCode.RET ||
                    opcode == OpCode.SYSCALL ||
                    opcode == OpCode.ABORT ||
                    opcode == OpCode.ABORTMSG)
                    continue;

                Assert.AreNotEqual(0, ApplicationEngine.OpCodePriceTable[(byte)opcode], $"{opcode} without price");
            }
        }

        private static JObject LoadPricesV1()
        {
            using var stream = typeof(ApplicationEngine).Assembly.GetManifestResourceStream("Neo.SmartContract.OpCodePricesV1.json");
            Assert.IsNotNull(stream, "OpCodePricesV1.json is not embedded");
            using var reader = new StreamReader(stream);
            return (JObject)JToken.Parse(reader.ReadToEnd())!;
        }

        [TestMethod]
        public void StaticCoefficientsComeFromPricesV1()
        {
            var prices = ((JObject)LoadPricesV1()["static"]!).Properties;
            Assert.HasCount(129, prices);
            for (int i = 0; i <= byte.MaxValue; i++)
            {
                var name = ((OpCode)i).ToString();
                if (i == (byte)OpCode.CALLT) continue;
                var expected = prices.TryGetValue(name, out var value) ? value!.GetInt32() : 0;
                Assert.AreEqual(expected, ApplicationEngine.StaticCoefficients[i], $"{name} static coefficient mismatch");
            }
            Assert.AreEqual(2798, ApplicationEngine.StaticCoefficients[(byte)OpCode.PUSHINT8]);
            Assert.AreEqual(1648443, ApplicationEngine.StaticCoefficients[(byte)OpCode.MODPOW]);
            Assert.AreEqual(2205000, ApplicationEngine.StaticCoefficients[(byte)OpCode.CALLT]);
        }

        [TestMethod]
        public void DynamicWeightsComeFromPricesV1()
        {
            var weights = ((JObject)LoadPricesV1()["dynamic"]!).Properties;
            var fields = typeof(ApplicationEngine).GetFields(BindingFlags.NonPublic | BindingFlags.Static)
                .Where(p => p.FieldType == typeof(OpCodePriceWeights))
                .ToDictionary(p => p.Name[..^1], p => (OpCodePriceWeights)p.GetValue(null)!);
            Assert.AreSequenceEqual(weights.Keys.Order(), fields.Keys.Order());
            foreach (var (name, json) in weights)
            {
                var expected = new OpCodePriceWeights(
                    json!["refsDelta"]?.GetInt32() ?? 0,
                    json["length"]?.GetInt32() ?? 0,
                    json["nClonedItems"]?.GetInt32() ?? 0,
                    json["base"]!.GetInt32());
                Assert.AreEqual(expected, fields[name], $"{name} weights mismatch");
            }
            Assert.AreEqual(new OpCodePriceWeights(86, 312, 168, 4758), fields["Values"]);
        }

        [TestMethod]
        public void DynamicPricesUseAllWeights()
        {
            var stats = new RunStats();
            stats.CollectType(StackItemType.Array);
            stats.CollectOpLength(5);
            stats.CollectRefDelta(3);
            stats.CollectClonedItems(2);
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, TestBlockchain.GetTestSnapshotCache(), settings: TestProtocolSettings.Default);
            Assert.AreEqual(86 * 3 + 312 * 5 + 168 * 2 + 4758, engine.OpcodeV1(1, OpCode.VALUES, stats));
            Assert.AreEqual(77 * 3 + 134 * 5 + 3218, engine.OpcodeV1(1, OpCode.CONVERT, stats));
            Assert.AreEqual(93 * 3 - 15 * 5 + 1515, engine.OpcodeV1(1, OpCode.CLEAR, stats));
            Assert.AreEqual(2 * 3153, engine.OpcodeV1(2, OpCode.ADD, stats));
        }
    }
}
