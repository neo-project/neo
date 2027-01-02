// Copyright (C) 2015-2027 The Neo Project.
//
// UT_UInt160.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

#pragma warning disable CS1718 // Comparison made to same variable

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.Extensions.Factories;
using Neo.IO;
using System;

namespace Neo.UnitTests.IO
{
    [TestClass]
    public class UT_UInt160
    {
        [TestMethod]
        public void ToStringPreservesByteOrderPaddingAndCasing()
        {
            var bytes = new byte[UInt160.Length];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)(0xff - i);
            bytes[^1] = 0;
            var hash = new UInt160(bytes);
            var expected = "0x" + ((ReadOnlySpan<byte>)bytes).ToHexString(reverse: true);

            Assert.AreEqual(expected, hash.ToString());
            Assert.AreSequenceEqual(bytes, hash.GetSpan().ToArray());
        }

        [TestMethod]
        public void TestFail()
        {
            Assert.ThrowsExactly<FormatException>(() => _ = new UInt160(new byte[UInt160.Length - 1]));
            Assert.ThrowsExactly<FormatException>(() => _ = new UInt160(new byte[UInt160.Length + 1]));
        }

        [TestMethod]
        public void TestGernerator1()
        {
            UInt160 uInt160 = new UInt160();
            Assert.IsNotNull(uInt160);
        }

        [TestMethod]
        public void TestGernerator2()
        {
            UInt160 uInt160 = new byte[20];
            Assert.IsNotNull(uInt160);
        }

        [TestMethod]
        public void TestGernerator3()
        {
            UInt160 uInt160 = "0xff00000000000000000000000000000000000001";
            Assert.IsNotNull(uInt160);
            Assert.AreEqual("0xff00000000000000000000000000000000000001", uInt160.ToString());

            UInt160 value = "0x0102030405060708090a0b0c0d0e0f1011121314";
            Assert.IsNotNull(value);
            Assert.AreEqual("0x0102030405060708090a0b0c0d0e0f1011121314", value.ToString());
        }

        [TestMethod]
        public void TestCompareTo()
        {
            var temp = new byte[20];
            temp[19] = 0x01;
            var result = new UInt160(temp);
            Assert.AreEqual(0, UInt160.Zero.CompareTo(UInt160.Zero));
            Assert.AreEqual(-1, UInt160.Zero.CompareTo(result));
            Assert.AreEqual(1, result.CompareTo(UInt160.Zero));
            Assert.AreEqual(0, result.CompareTo(temp));
        }

        [TestMethod]
        public void TestEquals()
        {
            byte[] temp = new byte[20];
            temp[19] = 0x01;
            UInt160 result = new UInt160(temp);
            Assert.IsTrue(UInt160.Zero.Equals(UInt160.Zero));
            Assert.IsFalse(UInt160.Zero.Equals(result));
            Assert.IsFalse(result.Equals(null));
            Assert.IsTrue(UInt160.Zero == UInt160.Zero);
            Assert.IsFalse(UInt160.Zero != UInt160.Zero);
            Assert.IsTrue(UInt160.Zero == "0x0000000000000000000000000000000000000000");
            Assert.IsFalse(UInt160.Zero == "0x0000000000000000000000000000000000000001");
        }

        [TestMethod]
        public void TestParse()
        {
            Action action = () => UInt160.Parse(null);
            Assert.ThrowsExactly<FormatException>(action);
            UInt160 result = UInt160.Parse("0x0000000000000000000000000000000000000000");
            Assert.AreEqual(UInt160.Zero, result);
            Action action1 = () => UInt160.Parse("000000000000000000000000000000000000000");
            Assert.ThrowsExactly<FormatException>(action1);
            UInt160 result1 = UInt160.Parse("0000000000000000000000000000000000000000");
            Assert.AreEqual(UInt160.Zero, result1);
        }

        [TestMethod]
        public void TestTryParse()
        {
            Assert.IsFalse(UInt160.TryParse(null, out _));
            Assert.IsTrue(UInt160.TryParse("0x0000000000000000000000000000000000000000", out var temp));
            Assert.AreEqual("0x0000000000000000000000000000000000000000", temp.ToString());
            Assert.AreEqual(UInt160.Zero, temp);
            Assert.IsTrue(UInt160.TryParse("0x1230000000000000000000000000000000000000", out temp));
            Assert.AreEqual("0x1230000000000000000000000000000000000000", temp.ToString());
            Assert.IsFalse(UInt160.TryParse("000000000000000000000000000000000000000", out _));
            Assert.IsFalse(UInt160.TryParse("0xKK00000000000000000000000000000000000000", out _));
            Assert.IsFalse(UInt160.TryParse(" 1 2 3 45 000000000000000000000000000000", out _));
        }

        [TestMethod]
        public void TryParseAcceptsMixedCaseAndPreservesByteOrder()
        {
            var hex = "0XAb" + new string('0', UInt160.Length * 2 - 4) + "f1";

            foreach (var input in new[] { hex, hex[2..] })
            {
                Assert.IsTrue(UInt160.TryParse(input, out var parsed));
                Assert.AreEqual(UInt160.Parse(input), parsed);
                Assert.AreEqual((byte)0xf1, parsed.GetSpan()[0]);
                Assert.AreEqual((byte)0xab, parsed.GetSpan()[^1]);
            }

            var value = UInt160.Zero;
            Assert.IsFalse(UInt160.TryParse(hex[..^1] + "g", out value));
            Assert.IsNull(value);
        }

        [TestMethod]
        public void TestOperatorLarger()
        {
            Assert.IsFalse(UInt160.Zero > UInt160.Zero);
            Assert.IsFalse(UInt160.Zero > "0x0000000000000000000000000000000000000000");
        }

        [TestMethod]
        public void TestOperatorLargerAndEqual()
        {
            Assert.IsTrue(UInt160.Zero >= UInt160.Zero);
            Assert.IsTrue(UInt160.Zero >= "0x0000000000000000000000000000000000000000");
        }

        [TestMethod]
        public void TestOperatorSmaller()
        {
            Assert.IsFalse(UInt160.Zero < UInt160.Zero);
            Assert.IsFalse(UInt160.Zero < "0x0000000000000000000000000000000000000000");
        }

        [TestMethod]
        public void TestOperatorSmallerAndEqual()
        {
            Assert.IsTrue(UInt160.Zero <= UInt160.Zero);
            Assert.IsTrue(UInt160.Zero >= "0x0000000000000000000000000000000000000000");
        }

        [TestMethod]
        public void TestSpanAndSerialize()
        {
            // random data
            var data = RandomNumberFactory.NextBytes(UInt160.Length);

            var value = new UInt160(data);
            var span = value.GetSpan();
            Assert.IsTrue(span.SequenceEqual(value.ToArray()));

            data = new byte[UInt160.Length];
            value.Serialize(data.AsSpan());
            Assert.AreSequenceEqual(data, value.ToArray());

            data = new byte[UInt160.Length];
            ((ISerializableSpan)value).Serialize(data.AsSpan());
            Assert.AreSequenceEqual(data, value.ToArray());
        }

        [TestMethod]
        public void TestSpanAndSerializeLittleEndian()
        {
            // random data
            var data = RandomNumberFactory.NextBytes(UInt160.Length);

            var value = new UInt160(data);

            var spanLittleEndian = value.GetSpanLittleEndian();
            Assert.AreSequenceEqual(data, spanLittleEndian.ToArray());

            var dataLittleEndian = new byte[UInt160.Length];
            value.SafeSerialize(dataLittleEndian.AsSpan());
            Assert.AreSequenceEqual(data, dataLittleEndian);

            // Check that Serialize LittleEndian and Serialize BigEndian are equals
            var dataSerialized = new byte[UInt160.Length];
            value.Serialize(dataSerialized.AsSpan());
            Assert.AreSequenceEqual(value.ToArray(), dataSerialized);

            var shortBuffer = new byte[UInt160.Length - 1];
            Assert.ThrowsExactly<ArgumentException>(() => value.Serialize(shortBuffer.AsSpan()));
            Assert.ThrowsExactly<ArgumentException>(() => value.SafeSerialize(shortBuffer.AsSpan()));
        }

        [TestMethod]
        public void SpanConstructorMatchesWireDeserialization()
        {
            byte[] data = Convert.FromHexString("00899AABBCCDDEEF00112233445566778899AABBCC");
            MemoryReader reader = new(data.AsMemory(1));
            var expected = new UInt160();
            expected.Deserialize(ref reader);
            var actual = new UInt160(data.AsSpan(1));

            Assert.AreEqual(expected, actual);
            Assert.AreSequenceEqual(data[1..], actual.GetSpan().ToArray());
        }
    }
}

#pragma warning restore CS1718 // Comparison made to same variable
