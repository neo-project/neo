// Copyright (C) 2015-2026 The Neo Project.
//
// UT_BinarySerializer.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Array = Neo.VM.Types.Array;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_BinarySerializer
    {
        [TestMethod]
        public void SerializeRejectsNullWriter()
        {
            var exception = Assert.ThrowsExactly<ArgumentNullException>(() =>
                BinarySerializer.Serialize(null!, StackItem.Null, 1, 1));
            Assert.AreEqual("writer", exception.ParamName);
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(252)]
        [DataRow(253)]
        [DataRow(65535)]
        [DataRow(65536)]
        public void ValidateMatchesSerializedSize(int length)
        {
            var item = new Array
            {
                StackItem.Null, true, -128, new byte[length],
                new Map { [1] = new Struct { new VM.Types.Buffer(4) } }
            };
            var size = BinarySerializer.Serialize(item, ExecutionEngineLimits.Default).Length;
            BinarySerializer.Validate(item, size, 9);
            Assert.ThrowsExactly<InvalidOperationException>(() => BinarySerializer.Validate(item, size - 1, 9));
            Assert.ThrowsExactly<FormatException>(() => BinarySerializer.Validate(item, size, 8));
        }

        [TestMethod]
        public void ValidateChecksLimitsInSerializationOrder()
        {
            var item = new Array { new byte[32], new InteropInterface(new object()) };
            Assert.ThrowsExactly<InvalidOperationException>(() => BinarySerializer.Validate(item, 16, 3));
            Assert.ThrowsExactly<NotSupportedException>(() => BinarySerializer.Validate(item, 64, 3));
            var shared = new Array();
            Assert.ThrowsExactly<NotSupportedException>(() => BinarySerializer.Validate(new Array { shared, shared }, 64, 3));
        }

        [TestMethod]
        public void DeserializeFieldRejectsMissingOrMalformedFields()
        {
            var limits = ExecutionEngineLimits.Default;
            var scalar = BinarySerializer.Serialize(1, limits);
            var single = BinarySerializer.Serialize(new Struct { 1 }, limits);
            var truncated = BinarySerializer.Serialize(new Array { true, new byte[3] }, limits)[..^1];
            Assert.ThrowsExactly<InvalidCastException>(() => BinarySerializer.DeserializeField(scalar, limits, 0, out _));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => BinarySerializer.DeserializeField(single, limits, 1, out _));
            Assert.ThrowsExactly<FormatException>(() => BinarySerializer.DeserializeField(truncated, limits, 1, out _));

            var invalidBoolean = new byte[] { (byte)StackItemType.Array, 2, (byte)StackItemType.Boolean, 2, (byte)StackItemType.Any };
            Assert.ThrowsExactly<FormatException>(() => BinarySerializer.DeserializeField(invalidBoolean, limits, 1, out _));
        }

        [TestMethod]
        public void DeserializeFieldValidatesNestedMapKeysAfterCompoundValues()
        {
            var limits = ExecutionEngineLimits.Default;
            byte[] Encode(byte keySize) =>
            [
                (byte)StackItemType.Struct, 2,
                (byte)StackItemType.Array, 2,
                (byte)StackItemType.Map, 2,
                (byte)StackItemType.Boolean, 1, (byte)StackItemType.Struct, 2, (byte)StackItemType.Any, (byte)StackItemType.Any,
                (byte)StackItemType.ByteString, keySize, .. new byte[keySize], (byte)StackItemType.Map, 0,
                (byte)StackItemType.Any,
                (byte)StackItemType.Integer, 1, 42
            ];

            var valid = Encode(Map.MaxKeySize);
            Assert.AreEqual(42, (int)BinarySerializer.DeserializeField(valid, limits, 1, out var bytes).GetInteger());
            Assert.AreEqual(valid.Length, bytes);
            var oversized = Encode(Map.MaxKeySize + 1);
            Assert.ThrowsExactly<ArgumentException>(() => BinarySerializer.Deserialize(oversized, limits));
            Assert.ThrowsExactly<ArgumentException>(() => BinarySerializer.DeserializeField(oversized, limits, 1, out _));
        }

        [TestMethod]
        [DataRow(252, 3)]
        [DataRow(253, 5)]
        public void DeserializeFieldCountsEncodedArrayHeader(int count, int expectedBytes)
        {
            var limits = ExecutionEngineLimits.Default;
            var value = BinarySerializer.Serialize(new Array(Enumerable.Repeat(StackItem.Null, count)), limits);
            var first = BinarySerializer.DeserializeField(value, limits, 0, out var bytes);
            Assert.IsTrue(first.IsNull);
            Assert.AreEqual(expectedBytes, bytes);
        }

        [TestMethod]
        public void DeserializeFieldSharesLimitsAcrossSkippedAndSelectedItems()
        {
            var first = new Struct { new VM.Types.Buffer(new byte[4]) };
            var value = BinarySerializer.Serialize(new Array { first, new Array { 42 } }, ExecutionEngineLimits.Default);
            var limits = ExecutionEngineLimits.Default with { MaxStackSize = 5, MaxItemSize = 4 };
            var selected = (Array)BinarySerializer.DeserializeField(value, limits, 1, out var bytes);
            Assert.AreEqual(42, (int)selected[0].GetInteger());
            Assert.AreEqual(value.Length, bytes);
            Assert.ThrowsExactly<FormatException>(() => BinarySerializer.DeserializeField(value, limits with { MaxStackSize = 4 }, 1, out _));
            Assert.ThrowsExactly<FormatException>(() => BinarySerializer.DeserializeField(value, limits with { MaxItemSize = 3 }, 1, out _));
        }

        [TestMethod]
        public void TestSerialize()
        {
            byte[] result1 = BinarySerializer.Serialize(new byte[5], ExecutionEngineLimits.Default);
            byte[] expectedArray1 = new byte[] {
                        0x28, 0x05, 0x00, 0x00, 0x00, 0x00, 0x00
                    };
            Assert.AreEqual(Encoding.Default.GetString(expectedArray1), Encoding.Default.GetString(result1));

            byte[] result2 = BinarySerializer.Serialize(true, ExecutionEngineLimits.Default);
            byte[] expectedArray2 = new byte[] {
                        0x20, 0x01
                    };
            Assert.AreEqual(Encoding.Default.GetString(expectedArray2), Encoding.Default.GetString(result2));

            byte[] result3 = BinarySerializer.Serialize(1, ExecutionEngineLimits.Default);
            byte[] expectedArray3 = new byte[] {
                        0x21, 0x01, 0x01
                    };
            Assert.AreEqual(Encoding.Default.GetString(expectedArray3), Encoding.Default.GetString(result3));

            StackItem stackItem4 = new InteropInterface(new object());
            Action action4 = () => BinarySerializer.Serialize(stackItem4, ExecutionEngineLimits.Default);
            Assert.ThrowsExactly<NotSupportedException>(action4);

            List<StackItem> list6 = new List<StackItem> { 1 };
            StackItem stackItem62 = new Array(list6);
            byte[] result6 = BinarySerializer.Serialize(stackItem62, ExecutionEngineLimits.Default);
            byte[] expectedArray6 = new byte[] {
                        0x40,0x01,0x21,0x01,0x01
                    };
            Assert.AreEqual(Encoding.Default.GetString(expectedArray6), Encoding.Default.GetString(result6));

            List<StackItem> list7 = new List<StackItem> { 1 };
            StackItem stackItem72 = new Struct(list7);
            byte[] result7 = BinarySerializer.Serialize(stackItem72, ExecutionEngineLimits.Default);
            byte[] expectedArray7 = new byte[] {
                        0x41,0x01,0x21,0x01,0x01
                    };
            Assert.AreEqual(Encoding.Default.GetString(expectedArray7), Encoding.Default.GetString(result7));

            StackItem stackItem82 = new Map { [2] = 1 };
            byte[] result8 = BinarySerializer.Serialize(stackItem82, ExecutionEngineLimits.Default);
            byte[] expectedArray8 = new byte[] {
                        0x48,0x01,0x21,0x01,0x02,0x21,0x01,0x01
                    };
            Assert.AreEqual(Encoding.Default.GetString(expectedArray8), Encoding.Default.GetString(result8));

            Map stackItem91 = new Map();
            stackItem91[1] = stackItem91;
            Action action9 = () => BinarySerializer.Serialize(stackItem91, ExecutionEngineLimits.Default);
            Assert.ThrowsExactly<NotSupportedException>(action9);

            Array stackItem10 = new Array();
            stackItem10.Add(stackItem10);
            Action action10 = () => BinarySerializer.Serialize(stackItem10, ExecutionEngineLimits.Default);
            Assert.ThrowsExactly<NotSupportedException>(action10);
        }

        [TestMethod]
        public void TestDeserializeStackItem()
        {
            StackItem stackItem1 = new ByteString(new byte[5]);
            byte[] byteArray1 = BinarySerializer.Serialize(stackItem1, ExecutionEngineLimits.Default);
            StackItem result1 = BinarySerializer.Deserialize(byteArray1, ExecutionEngineLimits.Default);
            Assert.AreEqual(stackItem1, result1);

            StackItem stackItem2 = StackItem.True;
            byte[] byteArray2 = BinarySerializer.Serialize(stackItem2, ExecutionEngineLimits.Default);
            StackItem result2 = BinarySerializer.Deserialize(byteArray2, ExecutionEngineLimits.Default);
            Assert.AreEqual(stackItem2, result2);

            StackItem stackItem3 = new Integer(1);
            byte[] byteArray3 = BinarySerializer.Serialize(stackItem3, ExecutionEngineLimits.Default);
            StackItem result3 = BinarySerializer.Deserialize(byteArray3, ExecutionEngineLimits.Default);
            Assert.AreEqual(stackItem3, result3);

            byte[] byteArray4 = BinarySerializer.Serialize(1, ExecutionEngineLimits.Default);
            byteArray4[0] = 0x40;
            Action action4 = () => BinarySerializer.Deserialize(byteArray4, ExecutionEngineLimits.Default);
            Assert.ThrowsExactly<FormatException>(action4);

            List<StackItem> list5 = new List<StackItem> { 1 };
            StackItem stackItem52 = new Array(list5);
            byte[] byteArray5 = BinarySerializer.Serialize(stackItem52, ExecutionEngineLimits.Default);
            StackItem result5 = BinarySerializer.Deserialize(byteArray5, ExecutionEngineLimits.Default);
            Assert.AreEqual(((Array)stackItem52).Count, ((Array)result5).Count);
            Assert.AreEqual(((Array)stackItem52).GetEnumerator().Current, ((Array)result5).GetEnumerator().Current);

            List<StackItem> list6 = new List<StackItem> { 1 };
            StackItem stackItem62 = new Struct(list6);
            byte[] byteArray6 = BinarySerializer.Serialize(stackItem62, ExecutionEngineLimits.Default);
            StackItem result6 = BinarySerializer.Deserialize(byteArray6, ExecutionEngineLimits.Default);
            Assert.AreEqual(((Struct)stackItem62).Count, ((Struct)result6).Count);
            Assert.AreEqual(((Struct)stackItem62).GetEnumerator().Current, ((Struct)result6).GetEnumerator().Current);

            StackItem stackItem72 = new Map { [2] = 1 };
            byte[] byteArray7 = BinarySerializer.Serialize(stackItem72, ExecutionEngineLimits.Default);
            StackItem result7 = BinarySerializer.Deserialize(byteArray7, ExecutionEngineLimits.Default);
            Assert.AreEqual(((Map)stackItem72).Count, ((Map)result7).Count);
            Assert.AreSequenceEqual(((Map)stackItem72).Keys.ToArray(), ((Map)result7).Keys.ToArray());
            Assert.AreSequenceEqual(((Map)stackItem72).Values.ToArray(), ((Map)result7).Values.ToArray());
        }
    }
}
