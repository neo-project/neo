// Copyright (C) 2015-2026 The Neo Project.
//
// UT_StdLib.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Array = System.Array;

namespace Neo.UnitTests.SmartContract.Native
{
    [TestClass]
    public class UT_StdLib
    {
        [TestMethod]
        [DataRow(Hardfork.HF_Echidna)]
        [DataRow(Hardfork.HF_Faun)]
        public void DispatchUsesActiveMethodOffsets(Hardfork fork)
        {
            // Faun inserts hexDecode and hexEncode before itoa in the native script.
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = Enum.GetValues<Hardfork>().Where(hf => hf <= fork).ToImmutableDictionary(hf => hf, _ => 0u)
            };
            using var system = new TestBlockchain.TestNeoSystem(settings);
            using var snapshot = system.GetSnapshotCache();
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "atoi", "42");
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "itoa", 42);
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "itoa", 42, 16);

            using var engine = TestEngineRunner.Create(snapshot, settings: settings);
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.AreEqual("2a", engine.ResultStack.Pop().GetString());
            Assert.AreEqual("42", engine.ResultStack.Pop().GetString());
            Assert.AreEqual(42, (int)engine.ResultStack.Pop().GetInteger());
        }

        private static byte[] ItoaThroughVM(string culture)
        {
            var prev = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);

                var snapshotCache = TestBlockchain.GetTestSnapshotCache();
                using var script = new ScriptBuilder();
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "itoa", BigInteger.MinusOne, 10);

                using var engine = ApplicationEngine.Create(
                    TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                return engine.ResultStack.Pop<ByteString>().GetSpan().ToArray();
            }
            finally { CultureInfo.CurrentCulture = prev; }
        }

        [TestMethod]
        public void ItoaCultureInfoTests()
        {
            var nodeUS = ItoaThroughVM("en-US");
            var nodeFI = ItoaThroughVM("fi-FI");

            Assert.AreSequenceEqual(nodeUS, nodeFI);
        }

        [TestMethod]
        public void TestBinary()
        {
            var data = Array.Empty<byte>();

            Assert.AreSequenceEqual(data, StdLib.Base64Decode(StdLib.Base64Encode(data)));
            Assert.AreSequenceEqual(data, StdLib.Base58Decode(StdLib.Base58Encode(data)));

            data = new byte[] { 1, 2, 3 };

            Assert.AreSequenceEqual(data, StdLib.Base64Decode(StdLib.Base64Encode(data)));
            Assert.AreSequenceEqual(data, StdLib.Base64Decode("A \r Q \t I \n D"));
            Assert.AreSequenceEqual(data, StdLib.Base58Decode(StdLib.Base58Encode(data)));
            Assert.AreEqual("AQIDBA==", StdLib.Base64Encode(new byte[] { 1, 2, 3, 4 }));
            Assert.AreEqual("2VfUX", StdLib.Base58Encode(new byte[] { 1, 2, 3, 4 }));
        }

        [TestMethod]
        public void TestItoaAtoi()
        {
            Assert.AreEqual("1", StdLib.Itoa(BigInteger.One, 10));
            Assert.AreEqual("1", StdLib.Itoa(BigInteger.One, 16));
            Assert.AreEqual("-1", StdLib.Itoa(BigInteger.MinusOne, 10));
            Assert.AreEqual("f", StdLib.Itoa(BigInteger.MinusOne, 16));
            Assert.AreEqual("3b9aca00", StdLib.Itoa(1_000_000_000, 16));
            Assert.AreEqual(-1, StdLib.Atoi("-1", 10));
            Assert.AreEqual(1, StdLib.Atoi("+1", 10));
            Assert.AreEqual(-1, StdLib.Atoi("ff", 16));
            Assert.AreEqual(-1, StdLib.Atoi("FF", 16));
            Assert.ThrowsExactly<FormatException>(() => _ = StdLib.Atoi("", 10));
            Assert.ThrowsExactly<FormatException>(() => _ = StdLib.Atoi("", 16));
            Assert.ThrowsExactly<FormatException>(() => _ = StdLib.Atoi("a", 10));
            Assert.ThrowsExactly<FormatException>(() => _ = StdLib.Atoi("g", 16));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = StdLib.Atoi("a", 11));

            Assert.AreEqual(BigInteger.One, StdLib.Atoi(StdLib.Itoa(BigInteger.One, 10)));
            Assert.AreEqual(BigInteger.MinusOne, StdLib.Atoi(StdLib.Itoa(BigInteger.MinusOne, 10)));
        }

        [TestMethod]
        public void MemoryCompare()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            using (var script = new ScriptBuilder())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memoryCompare", "abc", "c");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memoryCompare", "abc", "d");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memoryCompare", "abc", "abc");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memoryCompare", "abc", "abcd");

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(4, engine.ResultStack);

                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(0, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
            }
        }

        [TestMethod]
        public void CheckDecodeEncode()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            using (ScriptBuilder script = new())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "base58CheckEncode", new byte[] { 1, 2, 3 });

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);

                Assert.AreEqual("3DUz7ncyT", engine.ResultStack.Pop<ByteString>().GetString());
            }

            using (ScriptBuilder script = new())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "base58CheckDecode", "3DUz7ncyT");

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);

                Assert.AreSequenceEqual(new byte[] { 1, 2, 3 }, engine.ResultStack.Pop<ByteString>().GetSpan().ToArray());
            }

            // Error

            using (ScriptBuilder script = new())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "base58CheckDecode", "AA");

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.FAULT, engine.Execute());
            }

            using (ScriptBuilder script = new())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "base58CheckDecode", null);

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.FAULT, engine.Execute());
            }
        }

        [TestMethod]
        public void MemorySearch()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            using (var script = new ScriptBuilder())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 0);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 1);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 2);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 3);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "d", 0);

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(5, engine.ResultStack);

                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(2, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(2, engine.ResultStack.Pop<Integer>().GetInteger());
            }

            using (var script = new ScriptBuilder())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 0, false);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 1, false);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 2, false);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 3, false);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "d", 0, false);

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(5, engine.ResultStack);

                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(2, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(2, engine.ResultStack.Pop<Integer>().GetInteger());
            }

            using (var script = new ScriptBuilder())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 0, true);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 1, true);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 2, true);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "c", 3, true);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abc", "d", 0, true);

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(5, engine.ResultStack);

                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(2, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
                Assert.AreEqual(-1, engine.ResultStack.Pop<Integer>().GetInteger());
            }
        }

        [TestMethod]
        public void StringSplit()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "stringSplit", "abcbbbd", "b", true);
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "stringSplit", "abcbbbd", "b", false);
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "stringSplit", "abc", "");
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "stringSplit", "a,b", ",");

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.HasCount(4, engine.ResultStack);

            var arr = engine.ResultStack.Pop<VM.Types.Array>();
            Assert.HasCount(2, arr);
            Assert.AreEqual("a", arr[0].GetString());
            Assert.AreEqual("b", arr[1].GetString());

            arr = engine.ResultStack.Pop<VM.Types.Array>();
            Assert.HasCount(1, arr);
            Assert.AreEqual("abc", arr[0].GetString());

            arr = engine.ResultStack.Pop<VM.Types.Array>();
            Assert.HasCount(5, arr);
            Assert.AreEqual("a", arr[0].GetString());
            Assert.AreEqual("c", arr[1].GetString());
            Assert.AreEqual("", arr[2].GetString());
            Assert.AreEqual("", arr[3].GetString());
            Assert.AreEqual("d", arr[4].GetString());

            arr = engine.ResultStack.Pop<VM.Types.Array>();
            Assert.HasCount(3, arr);
            Assert.AreEqual("a", arr[0].GetString());
            Assert.AreEqual("c", arr[1].GetString());
            Assert.AreEqual("d", arr[2].GetString());
        }

        [TestMethod]
        public void StrLen()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "strLen", "🦆");
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "strLen", "ã");
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "strLen", "a");

            foreach (var engine in new List<ApplicationEngine>() {
                ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default with { Hardforks = TestProtocolSettings.Default.Hardforks.Remove(Hardfork.HF_Huyao)}),
                ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default with { Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, 1)})})
            {
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(3, engine.ResultStack);
                Assert.AreEqual(1, engine.ResultStack.Pop().GetInteger());
                Assert.AreEqual(1, engine.ResultStack.Pop().GetInteger());
                Assert.AreEqual(1, engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        [DataRow("a + combining tilde", new byte[] { 0x61, 0xCC, 0x83 }, 2)]
        [DataRow("thumbsup + skin tone", new byte[] { 0xF0, 0x9F, 0x91, 0x8D, 0xF0, 0x9F, 0x8F, 0xBD }, 2)]
        [DataRow("family ZWJ", new byte[] { 0xF0, 0x9F, 0x91, 0xA8, 0xE2, 0x80, 0x8D, 0xF0, 0x9F, 0x91, 0xA9, 0xE2, 0x80, 0x8D, 0xF0, 0x9F, 0x91, 0xA7, 0xE2, 0x80, 0x8D, 0xF0, 0x9F, 0x91, 0xA6 }, 7)]
        [DataRow("flag US", new byte[] { 0xF0, 0x9F, 0x87, 0xBA, 0xF0, 0x9F, 0x87, 0xB8 }, 2)]
        [DataRow("e + two combining marks", new byte[] { 0x65, 0xCC, 0x81, 0xCC, 0x82 }, 3)]
        public void StrLen_UsesCodepointsAtAnyHeight(string name, byte[] input, int expectedCodepoints)
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "strLen", input);

            foreach (var (engine, expected) in new List<(ApplicationEngine, int)>() {
                (ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default with { Hardforks = TestProtocolSettings.Default.Hardforks.Remove(Hardfork.HF_Huyao)}), expectedCodepoints),
                (ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default with { Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, 1)}), expectedCodepoints)})
            {
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);
                Assert.AreEqual(expected, engine.ResultStack.Pop().GetInteger());
            }
        }

        [TestMethod]
        public void TestInvalidUtf8Sequence()
        {
            // Simulating invalid UTF-8 byte (0xff) decoded as a UTF-16 char
            const char badChar = (char)0xff;
            var badStr = badChar.ToString();
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "strLen", badStr);
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "strLen", badStr + "ab");

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.HasCount(2, engine.ResultStack);
            Assert.AreEqual(3, engine.ResultStack.Pop().GetInteger());
            Assert.AreEqual(1, engine.ResultStack.Pop().GetInteger());
        }

        [TestMethod]
        public void Json_Deserialize()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            // Good

            using (var script = new ScriptBuilder())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "9007199254740993e+34");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "9.007199254740993e+34");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "9.07199254740993e+34");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "11039175000000000000");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "2.2218116666666666e+21");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "4.389364916666667e+34");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "9007199254740993");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "1e3");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "123");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "null");

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                Assert.IsFalse(engine.IsHardforkEnabled(Hardfork.HF_Iara));
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(10, engine.ResultStack);

                engine.ResultStack.Pop<Null>();
                Assert.IsTrue(engine.ResultStack.Pop().GetInteger() == 123);
                Assert.IsTrue(engine.ResultStack.Pop().GetInteger() == 1000);
                Assert.AreEqual("9007199254740992", engine.ResultStack.Pop().GetInteger().ToString("R"));
                Assert.AreEqual("43893649166666670000000000000000000", engine.ResultStack.Pop().GetInteger().ToString("R"));
                Assert.AreEqual("2221811666666666600000", engine.ResultStack.Pop().GetInteger().ToString("R"));
                Assert.AreEqual("11039175000000000000", engine.ResultStack.Pop().GetInteger().ToString("R"));
                Assert.AreEqual("90719925474099300000000000000000000", engine.ResultStack.Pop().GetInteger().ToString("R"));
                Assert.AreEqual("90071992547409940000000000000000000", engine.ResultStack.Pop().GetInteger().ToString("R"));
                Assert.AreEqual("90071992547409930000000000000000000000000000000000", engine.ResultStack.Pop().GetInteger().ToString("R"));
            }

            // Error 1 - Wrong Json

            using (ScriptBuilder script = new())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "***");

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.IsEmpty(engine.ResultStack);
            }

            // Error 2 - No decimals

            using (var script = new ScriptBuilder())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "123.45");

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.IsEmpty(engine.ResultStack);
            }

            // Error 3 - Duplicate object entries

            using (ScriptBuilder script = new())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "{\"z\":42,\"z\":100500}");

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.IsEmpty(engine.ResultStack);
            }
        }

        [TestMethod]
        [DataRow("1e-400")]
        [DataRow("-1e-400")]
        [DataRow("1e-100000")]
        [DataRow("[{\"value\":-1E-400}]")]
        public void Json_Deserialize_RejectsNonzeroUnderflowAtIara(string json)
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", json);

            using var oldEngine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
            Assert.IsFalse(oldEngine.IsHardforkEnabled(Hardfork.HF_Iara));
            oldEngine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.HALT, oldEngine.Execute());

            snapshotCache.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
            Assert.IsTrue(engine.IsHardforkEnabled(Hardfork.HF_Iara));
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.IsEmpty(engine.ResultStack);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Json_Deserialize_PreservesLargeNumbersAndZero(bool iara)
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            if (iara)
                snapshotCache.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "0e-400");
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "9.05E+28");
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "1e16");
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "-9007199254740992");
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", "{\"a\":1e20}");

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
            Assert.AreEqual(iara, engine.IsHardforkEnabled(Hardfork.HF_Iara));
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(BigInteger.Pow(10, 20), engine.ResultStack.Pop<Map>()["a"].GetInteger());
            Assert.AreEqual(-9007199254740992L, engine.ResultStack.Pop().GetInteger());
            Assert.AreEqual(BigInteger.Pow(10, 16), engine.ResultStack.Pop().GetInteger());
            Assert.AreEqual(905 * BigInteger.Pow(10, 26), engine.ResultStack.Pop().GetInteger());
            Assert.AreEqual(0, engine.ResultStack.Pop().GetInteger());
        }

        [TestMethod]
        public void Json_Serialize()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            // Good

            using (var script = new ScriptBuilder())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonSerialize", 5);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonSerialize", true);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonSerialize", "test");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonSerialize", new object[] { null });
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonSerialize", new ContractParameter(ContractParameterType.Map)
                {
                    Value = new List<KeyValuePair<ContractParameter, ContractParameter>>() {
                        { new KeyValuePair<ContractParameter, ContractParameter>(
                            new ContractParameter(ContractParameterType.String){ Value="key" },
                            new ContractParameter(ContractParameterType.String){ Value= "value" })
                        }
                    }
                });

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(5, engine.ResultStack);

                Assert.AreEqual("{\"key\":\"value\"}", engine.ResultStack.Pop<ByteString>().GetString());
                Assert.AreEqual("null", engine.ResultStack.Pop<ByteString>().GetString());
                Assert.AreEqual("\"test\"", engine.ResultStack.Pop<ByteString>().GetString());
                Assert.AreEqual("true", engine.ResultStack.Pop<ByteString>().GetString());
                Assert.AreEqual("5", engine.ResultStack.Pop<ByteString>().GetString());
            }

            // Error

            using (var script = new ScriptBuilder())
            {
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonSerialize");

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.IsEmpty(engine.ResultStack);
            }
        }

        [TestMethod]
        public void JsonSerializeSharedReferences()
        {
            using var system = TestBlockchain.GetSystem();
            using var snapshot = system.GetSnapshotCache();
            using var script = new ScriptBuilder();
            // Construct [child, child] inside the VM, then pack it as the one native argument.
            script.Emit(OpCode.NEWARRAY0);
            script.Emit(OpCode.DUP);
            script.EmitPush(2);
            script.Emit(OpCode.PACK);
            script.EmitPush(1);
            script.Emit(OpCode.PACK);
            script.EmitPush(CallFlags.All);
            script.EmitPush("jsonSerialize");
            script.EmitPush(NativeContract.StdLib.Hash);
            script.EmitSysCall(ApplicationEngine.System_Contract_Call);
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot);
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual("[[],[]]", engine.ResultStack.Pop().GetString());
        }

        [TestMethod]
        public void JsonSerializeCycle()
        {
            using var system = TestBlockchain.GetSystem();
            using var snapshot = system.GetSnapshotCache();
            using var script = new ScriptBuilder();
            script.Emit(OpCode.NEWARRAY0);
            script.Emit(OpCode.DUP);
            script.Emit(OpCode.DUP);
            script.Emit(OpCode.APPEND);
            script.EmitPush(1);
            script.Emit(OpCode.PACK);
            script.EmitPush(CallFlags.All);
            script.EmitPush("jsonSerialize");
            script.EmitPush(NativeContract.StdLib.Hash);
            script.EmitSysCall(ApplicationEngine.System_Contract_Call);
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot);
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.IsInstanceOfType<NotSupportedException>(engine.FaultException.GetBaseException());
        }

        [TestMethod]
        public void JsonSerializeSharedExpansionKeepsResultsAcrossIara()
        {
            using var script = new ScriptBuilder();
            for (int i = 0; i < 256; i++) script.Emit(OpCode.PUSH0);
            script.EmitPush(256);
            script.Emit(OpCode.PACK);
            for (int i = 1; i < 254; i++) script.Emit(OpCode.DUP);
            script.EmitPush(254);
            script.Emit(OpCode.PACK);
            script.EmitPush(1);
            script.Emit(OpCode.PACK);
            script.EmitPush(CallFlags.All);
            script.EmitPush("jsonSerialize");
            script.EmitPush(NativeContract.StdLib.Hash);
            script.EmitSysCall(ApplicationEngine.System_Contract_Call);
            var scriptBytes = script.ToArray();

            byte[] oldJson;
            var oldSnapshot = TestBlockchain.GetTestSnapshotCache();
            using (var oldEngine = ApplicationEngine.Create(TriggerType.Application, null, oldSnapshot, settings: TestProtocolSettings.Default))
            {
                Assert.IsFalse(oldEngine.IsHardforkEnabled(Hardfork.HF_Iara));
                oldEngine.LoadScript(scriptBytes);
                Assert.AreEqual(VMState.HALT, oldEngine.Execute());
                oldJson = oldEngine.ResultStack.Pop<ByteString>().GetSpan().ToArray();
                Assert.AreEqual(130_557, oldJson.Length);

                using var decodeScript = new ScriptBuilder();
                decodeScript.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", oldJson);
                using var decoder = ApplicationEngine.Create(TriggerType.Application, null, oldSnapshot, settings: TestProtocolSettings.Default);
                decoder.LoadScript(decodeScript.ToArray());
                Assert.AreEqual(VMState.FAULT, decoder.Execute());
                Assert.AreEqual("Max stack size reached", decoder.FaultException.GetBaseException().Message);
            }

            var iaraSnapshot = TestBlockchain.GetTestSnapshotCache();
            iaraSnapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));
            using var iaraEngine = ApplicationEngine.Create(TriggerType.Application, null, iaraSnapshot, settings: TestProtocolSettings.Default);
            Assert.IsTrue(iaraEngine.IsHardforkEnabled(Hardfork.HF_Iara));
            iaraEngine.LoadScript(scriptBytes);
            Assert.AreEqual(VMState.HALT, iaraEngine.Execute());
            Assert.AreSequenceEqual(oldJson, iaraEngine.ResultStack.Pop<ByteString>().GetSpan().ToArray());
        }

        [TestMethod]
        public void JsonDeserializeStopsAtItemLimitBeforeMalformedTail()
        {
            // The limit is exhausted before the parser reaches the invalid trailing token.
            var json = "[" + string.Join(',', Enumerable.Repeat("0", 2_048)) + ",x]";
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "jsonDeserialize", json);
            using var engine = ApplicationEngine.Create(TriggerType.Application, null,
                TestBlockchain.GetTestSnapshotCache(), settings: TestProtocolSettings.Default);
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.AreEqual("Max stack size reached", engine.FaultException.GetBaseException().Message);
        }

        [TestMethod]
        public void TestRuntime_Serialize()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            // Good

            using ScriptBuilder script = new();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "serialize", 100);
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "serialize", "test");

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.HasCount(2, engine.ResultStack);

            Assert.AreEqual("280474657374", engine.ResultStack.Pop<ByteString>().GetSpan().ToHexString());
            Assert.AreEqual("210164", engine.ResultStack.Pop<ByteString>().GetSpan().ToHexString());
        }

        [TestMethod]
        public void TestRuntime_Deserialize()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            // Good

            using ScriptBuilder script = new();
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "deserialize", "280474657374".HexToBytes());
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "deserialize", "210164".HexToBytes());

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.HasCount(2, engine.ResultStack);

            Assert.AreEqual(100, engine.ResultStack.Pop<Integer>().GetInteger());
            Assert.AreEqual("test", engine.ResultStack.Pop<ByteString>().GetString());
        }

        [TestMethod]
        public void TestBase64Url()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            using (var script = new ScriptBuilder())
            {
                // Test encoding
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "base64UrlEncode", "Subject=test@example.com&Issuer=https://example.com");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "base64UrlDecode", "U3ViamVjdD10ZXN0QGV4YW1wbGUuY29tJklzc3Vlcj1odHRwczovL2V4YW1wbGUuY29t");
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "base64UrlDecode", "U 3 \t V \n \riamVjdD10ZXN0QGV4YW1wbGUuY29tJklzc3Vlcj1odHRwczovL2V4YW1wbGUuY29t");

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(3, engine.ResultStack);
                Assert.AreEqual("Subject=test@example.com&Issuer=https://example.com", engine.ResultStack.Pop<ByteString>());
                Assert.AreEqual("Subject=test@example.com&Issuer=https://example.com", engine.ResultStack.Pop<ByteString>());
                Assert.AreEqual("U3ViamVjdD10ZXN0QGV4YW1wbGUuY29tJklzc3Vlcj1odHRwczovL2V4YW1wbGUuY29t", engine.ResultStack.Pop<ByteString>().GetString());
            }
        }

        [TestMethod]
        public void TestHexEncodeDecode()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var expectedBytes = new byte[] { 0x00, 0x01, 0x02, 0x03 };
            var expectedString = "00010203";

            using (var script = new ScriptBuilder())
            {
                // Test encoding
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "hexEncode", expectedBytes);
                script.EmitDynamicCall(NativeContract.StdLib.Hash, "hexDecode", expectedString);

                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray());

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(2, engine.ResultStack);
                Assert.AreEqual(expectedBytes, engine.ResultStack.Pop<ByteString>());
                Assert.AreEqual(expectedString, engine.ResultStack.Pop<ByteString>());
            }
        }

        [TestMethod]
        public void TestMemorySearch()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var expectedBytes = new byte[] { 0x00, 0x01, 0x02, 0x03 };
            var expectedValue = new byte[] { 0x03 };

            using var sb = new ScriptBuilder()
                .EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", expectedBytes, expectedValue, 0, false)
                .EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", expectedBytes, expectedValue, expectedBytes.Length - 1, false)
                .EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", expectedBytes, expectedValue, expectedBytes.Length, true);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
            engine.LoadScript(sb.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.HasCount(3, engine.ResultStack);

            Assert.AreEqual(3, engine.ResultStack.Pop<Integer>());
            Assert.AreEqual(3, engine.ResultStack.Pop<Integer>());
            Assert.AreEqual(3, engine.ResultStack.Pop<Integer>());
        }
    }
}
