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
using System.Text;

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
            Assert.HasCount(130, prices);
            for (int i = 0; i <= byte.MaxValue; i++)
            {
                var name = ((OpCode)i).ToString();
                var expected = prices.TryGetValue(name, out var value) ? value!.GetInt32() : 0;
                Assert.AreEqual(expected, ApplicationEngine.StaticCoefficients[i], $"{name} static coefficient mismatch");
            }
            Assert.AreEqual(2798, ApplicationEngine.StaticCoefficients[(byte)OpCode.PUSHINT8]);
            Assert.AreEqual(1648443, ApplicationEngine.StaticCoefficients[(byte)OpCode.MODPOW]);
            Assert.AreEqual(2205000, ApplicationEngine.StaticCoefficients[(byte)OpCode.CALLT]);
        }

        [TestMethod]
        public void CalltPriceMatchesContractCallPrice()
        {
            // CALLT and System.Contract.Call share ContractCallPrice, which the InteropPrice
            // attribute needs as a constant, so the JSON entry must stay equal to it.
            var prices = (JObject)LoadPricesV1()["static"]!;
            Assert.AreEqual(ApplicationEngine.ContractCallPrice, prices[nameof(OpCode.CALLT)]!.GetInt32());
            Assert.AreEqual(ApplicationEngine.ContractCallPrice, ApplicationEngine.StaticCoefficients[(byte)OpCode.CALLT]);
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
            Assert.AreEqual(86L * 3 + 312 * 5 + 168 * 2 + 4758, engine.OpcodeV1(1, OpCode.VALUES, stats));
            Assert.AreEqual(77L * 3 + 134 * 5 + 3218, engine.OpcodeV1(1, OpCode.CONVERT, stats));
            Assert.AreEqual(93L * 3 - 15 * 5 + 1515, engine.OpcodeV1(1, OpCode.CLEAR, stats));
            Assert.AreEqual(2L * 3153, engine.OpcodeV1(2, OpCode.ADD, stats));
            Assert.AreEqual(86UL * 3 + 312 * 5 + 168 * 2 + 4758, engine.GetOpcodeV1Price(1, OpCode.VALUES, stats));
            Assert.AreEqual(77UL * 3 + 134 * 5 + 3218, engine.GetOpcodeV1Price(1, OpCode.CONVERT, stats));
            Assert.AreEqual(93UL * 3 - 15 * 5 + 1515, engine.GetOpcodeV1Price(1, OpCode.CLEAR, stats));
            Assert.AreEqual(2UL * 3153, engine.GetOpcodeV1Price(2, OpCode.ADD, stats));
        }

        // Prices for RefsDelta = 7, Length = 33, NClonedItems = 2, taken from the formulas before they moved to OpCodePricesV1.json.
        private static readonly (OpCode OpCode, StackItemType Type, long Price)[] PinnedDynamicPrices =
        [
            (OpCode.ASSERT, StackItemType.Any, 2837),
            (OpCode.THROW, StackItemType.Any, 2330),
            (OpCode.ENDFINALLY, StackItemType.Any, 1788),
            (OpCode.DROP, StackItemType.Any, 2179),
            (OpCode.NIP, StackItemType.Any, 2179),
            (OpCode.XDROP, StackItemType.Any, 2675),
            (OpCode.CLEAR, StackItemType.Any, 1671),
            (OpCode.ROT, StackItemType.Any, 2075),
            (OpCode.ROLL, StackItemType.Any, 2075),
            (OpCode.REVERSE3, StackItemType.Any, 2329),
            (OpCode.REVERSE4, StackItemType.Any, 2329),
            (OpCode.REVERSEN, StackItemType.Any, 2329),
            (OpCode.INITSSLOT, StackItemType.Any, 7451),
            (OpCode.INITSLOT, StackItemType.Any, 7451),
            (OpCode.STSFLD0, StackItemType.Any, 2285),
            (OpCode.STSFLD1, StackItemType.Any, 2285),
            (OpCode.STSFLD2, StackItemType.Any, 2285),
            (OpCode.STSFLD3, StackItemType.Any, 2285),
            (OpCode.STSFLD4, StackItemType.Any, 2285),
            (OpCode.STSFLD5, StackItemType.Any, 2285),
            (OpCode.STSFLD6, StackItemType.Any, 2285),
            (OpCode.STSFLD, StackItemType.Any, 2285),
            (OpCode.STLOC0, StackItemType.Any, 2285),
            (OpCode.STLOC1, StackItemType.Any, 2285),
            (OpCode.STLOC2, StackItemType.Any, 2285),
            (OpCode.STLOC3, StackItemType.Any, 2285),
            (OpCode.STLOC4, StackItemType.Any, 2285),
            (OpCode.STLOC5, StackItemType.Any, 2285),
            (OpCode.STLOC6, StackItemType.Any, 2285),
            (OpCode.STLOC, StackItemType.Any, 2285),
            (OpCode.STARG0, StackItemType.Any, 2285),
            (OpCode.STARG1, StackItemType.Any, 2285),
            (OpCode.STARG2, StackItemType.Any, 2285),
            (OpCode.STARG3, StackItemType.Any, 2285),
            (OpCode.STARG4, StackItemType.Any, 2285),
            (OpCode.STARG5, StackItemType.Any, 2285),
            (OpCode.STARG6, StackItemType.Any, 2285),
            (OpCode.STARG, StackItemType.Any, 2285),
            (OpCode.NEWBUFFER, StackItemType.Any, 2705),
            (OpCode.MEMCPY, StackItemType.Any, 3547),
            (OpCode.CAT, StackItemType.Any, 2970),
            (OpCode.SUBSTR, StackItemType.Any, 3139),
            (OpCode.LEFT, StackItemType.Any, 3139),
            (OpCode.RIGHT, StackItemType.Any, 3139),
            (OpCode.PACKMAP, StackItemType.Any, 178314),
            (OpCode.PACKSTRUCT, StackItemType.Any, 8358),
            (OpCode.PACK, StackItemType.Any, 8358),
            (OpCode.UNPACK, StackItemType.Any, 10986),
            (OpCode.NEWARRAY, StackItemType.Any, 6876),
            (OpCode.NEWARRAY, StackItemType.Integer, 7140),
            (OpCode.NEWARRAY, StackItemType.ByteString, 7140),
            (OpCode.NEWARRAY_T, StackItemType.Any, 6876),
            (OpCode.NEWARRAY_T, StackItemType.Integer, 7140),
            (OpCode.NEWSTRUCT, StackItemType.Any, 6876),
            (OpCode.NEWSTRUCT, StackItemType.Integer, 7140),
            (OpCode.SIZE, StackItemType.Any, 3393),
            (OpCode.HASKEY, StackItemType.Any, 3268),
            (OpCode.KEYS, StackItemType.Any, 8222),
            (OpCode.VALUES, StackItemType.Any, 15992),
            (OpCode.PICKITEM, StackItemType.Any, 3388),
            (OpCode.APPEND, StackItemType.Any, 3778),
            (OpCode.SETITEM, StackItemType.Any, 3360),
            (OpCode.REVERSEITEMS, StackItemType.Any, 3356),
            (OpCode.REVERSEITEMS, StackItemType.Buffer, 1987),
            (OpCode.REMOVE, StackItemType.Any, 2974),
            (OpCode.REMOVE, StackItemType.Map, 30746),
            (OpCode.CLEARITEMS, StackItemType.Any, 2176),
            (OpCode.POPITEM, StackItemType.Any, 3715),
            (OpCode.ISNULL, StackItemType.Any, 1915),
            (OpCode.ISTYPE, StackItemType.Any, 1833),
            (OpCode.CONVERT, StackItemType.Any, 2156),
            (OpCode.CONVERT, StackItemType.ByteString, 3648),
            (OpCode.CONVERT, StackItemType.Array, 8179),
            (OpCode.ASSERTMSG, StackItemType.Any, 2837),
        ];

        [TestMethod]
        public void DynamicPricesMatchPinnedValues()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, TestBlockchain.GetTestSnapshotCache(), settings: TestProtocolSettings.Default);
            foreach (var (opcode, type, price) in PinnedDynamicPrices)
            {
                var stats = new RunStats();
                stats.CollectType(type);
                stats.CollectOpLength(33);
                stats.CollectRefDelta(7);
                stats.CollectClonedItems(2);
                Assert.IsNotNull(engine.DynamicPriceTable[opcode], $"{opcode} has no dynamic price");
                Assert.AreEqual(price, engine.OpcodeV1(1, opcode, stats), $"{opcode} ({type}) price mismatch");
                Assert.AreEqual((ulong)price, engine.GetOpcodeV1Price(1, opcode, stats), $"{opcode} ({type}) ulong price mismatch");
            }
            var pinned = PinnedDynamicPrices.Select(p => p.OpCode).ToHashSet();
            foreach (OpCode opcode in Enum.GetValues<OpCode>())
            {
                if (engine.DynamicPriceTable[opcode] is not null)
                    Assert.Contains(opcode, pinned, $"{opcode} has a dynamic price but no pinned value");
            }
        }

        // SYSCALL is charged by the interop service it calls; ABORT and ABORTMSG always fault the engine.
        private static readonly OpCode[] ZeroPricedOpCodes = [OpCode.ABORT, OpCode.ABORTMSG, OpCode.SYSCALL];

        private static OpCode[] UnpricedOpCodes(long[] staticCoefficients, DynamicPriceTable dynamicPrices) =>
            Enum.GetValues<OpCode>()
                .Where(p => dynamicPrices[p] is null && staticCoefficients[(byte)p] == 0 && !ZeroPricedOpCodes.Contains(p))
                .ToArray();

        [TestMethod]
        public void EveryOpcodeHasStaticOrDynamicPrice()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, TestBlockchain.GetTestSnapshotCache(), settings: TestProtocolSettings.Default);
            var unpriced = UnpricedOpCodes(ApplicationEngine.StaticCoefficients, engine.DynamicPriceTable);
            Assert.IsEmpty(unpriced, $"Opcodes without price: {string.Join(", ", unpriced)}");

            // A missing JSON entry would otherwise silently price the opcode at 0.
            var prices = LoadPricesV1();
            Assert.IsTrue(((JObject)prices["static"]!).Properties.Remove(nameof(OpCode.ADD)));
            Assert.AreSequenceEqual(new[] { OpCode.ADD }, UnpricedOpCodes(ApplicationEngine.ParseStaticCoefficients(prices), engine.DynamicPriceTable));
        }

        private static JObject ParsePrices(string json) => ApplicationEngine.LoadPricesV1(new MemoryStream(Encoding.UTF8.GetBytes(json)));

        [TestMethod]
        public void LoadPricesV1_RejectsInvalidData()
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => ApplicationEngine.LoadPricesV1(null));
            Assert.ThrowsExactly<FormatException>(() => ParsePrices("{\"static\": {\"PUSH0\": 1, \"PUSH0\": 2}}"));
            Assert.ThrowsExactly<FormatException>(() => ParsePrices("{\"static\": "));

            Assert.ThrowsExactly<FormatException>(() => ApplicationEngine.ParseStaticCoefficients(ParsePrices("{}")));
            Assert.ThrowsExactly<FormatException>(() => ApplicationEngine.ParseStaticCoefficients(ParsePrices("{\"static\": {\"PUSHX\": 1}}")));
            Assert.ThrowsExactly<FormatException>(() => ApplicationEngine.ParseStaticCoefficients(ParsePrices("{\"static\": {\"16\": 1}}")));
            Assert.ThrowsExactly<InvalidCastException>(() => ApplicationEngine.ParseStaticCoefficients(ParsePrices("{\"static\": {\"PUSH0\": 1.5}}")));

            Assert.ThrowsExactly<FormatException>(() => ApplicationEngine.ParseDynamicWeights(ParsePrices("{}"), "Append"));
            Assert.ThrowsExactly<FormatException>(() => ApplicationEngine.ParseDynamicWeights(ParsePrices("{\"dynamic\": {}}"), "Append"));
            Assert.ThrowsExactly<FormatException>(() => ApplicationEngine.ParseDynamicWeights(ParsePrices("{\"dynamic\": {\"Append\": {\"refs\": 1, \"base\": 2}}}"), "Append"));
            Assert.ThrowsExactly<FormatException>(() => ApplicationEngine.ParseDynamicWeights(ParsePrices("{\"dynamic\": {\"Append\": {\"refsDelta\": 1}}}"), "Append"));
        }

        [TestMethod]
        public void LoadPricesV1_ParsesValidData()
        {
            var prices = ParsePrices("{\"static\": {\"PUSH0\": 7, \"ADD\": 9}, \"dynamic\": {\"Cat\": {\"length\": -2, \"base\": 5}}}");
            var coefficients = ApplicationEngine.ParseStaticCoefficients(prices);
            Assert.AreEqual(7, coefficients[(byte)OpCode.PUSH0]);
            Assert.AreEqual(9, coefficients[(byte)OpCode.ADD]);
            Assert.AreEqual(254, coefficients.Count(p => p == 0));
            Assert.AreEqual(new OpCodePriceWeights(0, -2, 0, 5), ApplicationEngine.ParseDynamicWeights(prices, "Cat"));
        }
    }
}
