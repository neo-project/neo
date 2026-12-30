// Copyright (C) 2015-2026 The Neo Project.
//
// UT_UInt256.cs file belongs to the neo project and is free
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
using System.IO;

namespace Neo.UnitTests.IO
{
    [TestClass]
    public class UT_UInt256
    {
        [TestMethod]
        public void ToStringPreservesByteOrderPaddingAndCasing()
        {
            var bytes = new byte[UInt256.Length];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)(0xff - i);
            bytes[^1] = 0;
            var hash = new UInt256(bytes);
            var expected = "0x" + ((ReadOnlySpan<byte>)bytes).ToHexString(reverse: true);

            Assert.AreEqual(expected, hash.ToString());
            Assert.AreSequenceEqual(bytes, hash.GetSpan().ToArray());
        }

        [TestMethod]
        public void TestFail()
        {
            Assert.ThrowsExactly<FormatException>(() => _ = new UInt256(new byte[UInt256.Length - 1]));
            Assert.ThrowsExactly<FormatException>(() => _ = new UInt256(new byte[UInt256.Length + 1]));
        }

        [TestMethod]
        public void TestGernerator1()
        {
            UInt256 uInt256 = new();
            Assert.IsNotNull(uInt256);
        }

        [TestMethod]
        public void TestGernerator2()
        {
            UInt256 uInt256 = new byte[32];
            Assert.IsNotNull(uInt256);
            Assert.AreEqual(UInt256.Zero, uInt256);
        }

        [TestMethod]
        public void TestGernerator3()
        {
            UInt256 uInt256 = "0xff00000000000000000000000000000000000000000000000000000000000001";
            Assert.IsNotNull(uInt256);
            Assert.AreEqual("0xff00000000000000000000000000000000000000000000000000000000000001", uInt256.ToString());

            UInt256 value = "0x0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f20";
            Assert.IsNotNull(value);
            Assert.AreEqual("0x0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f20", value.ToString());
        }

        [TestMethod]
        public void TestCompareTo()
        {
            byte[] temp = new byte[32];
            temp[31] = 0x01;
            UInt256 result = new(temp);
            Assert.AreEqual(0, UInt256.Zero.CompareTo(UInt256.Zero));
            Assert.AreEqual(-1, UInt256.Zero.CompareTo(result));
            Assert.AreEqual(1, result.CompareTo(UInt256.Zero));
            Assert.AreEqual(0, result.CompareTo(temp));
        }

        [TestMethod]
        public void TestDeserialize()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(new byte[20]);
            UInt256 uInt256 = new();
            void Act()
            {
                MemoryReader reader = new(stream.ToArray());
                ((ISerializable)uInt256).Deserialize(ref reader);
            }
            Assert.ThrowsExactly<FormatException>(Act);
        }

        [TestMethod]
        public void TestEquals()
        {
            var temp = new byte[32];
            temp[31] = 0x01;

            var result = new UInt256(temp);
            Assert.IsTrue(UInt256.Zero.Equals(UInt256.Zero));
            Assert.IsFalse(UInt256.Zero.Equals(result));
            Assert.IsFalse(result.Equals(null));
        }

        [TestMethod]
        public void TestEquals1()
        {
            var temp1 = new UInt256();
            var temp2 = new UInt256();
            var temp3 = new UInt160();
            Assert.IsFalse(temp1.Equals(null));
            Assert.IsTrue(temp1.Equals(temp1));
            Assert.IsTrue(temp1.Equals(temp2));
            Assert.IsFalse(temp1.Equals(temp3));
        }

        [TestMethod]
        public void TestEquals2()
        {
            UInt256 temp1 = new();
            object temp2 = null;
            object temp3 = new();
            Assert.IsFalse(temp1.Equals(temp2));
            Assert.IsFalse(temp1.Equals(temp3));
        }

        [TestMethod]
        public void TestParse()
        {
            Action action = () => UInt256.Parse(null);
            Assert.ThrowsExactly<FormatException>(() => action());
            UInt256 result = UInt256.Parse("0x0000000000000000000000000000000000000000000000000000000000000000");
            Assert.AreEqual(UInt256.Zero, result);
            Action action1 = () => UInt256.Parse("000000000000000000000000000000000000000000000000000000000000000");
            Assert.ThrowsExactly<FormatException>(() => action1());
            UInt256 result1 = UInt256.Parse("0000000000000000000000000000000000000000000000000000000000000000");
            Assert.AreEqual(UInt256.Zero, result1);
        }

        [TestMethod]
        public void TestTryParse()
        {
            Assert.IsFalse(UInt256.TryParse(null, out _));
            Assert.IsTrue(UInt256.TryParse("0x0000000000000000000000000000000000000000000000000000000000000000", out var temp));
            Assert.AreEqual(UInt256.Zero, temp);
            Assert.IsTrue(UInt256.TryParse("0x1230000000000000000000000000000000000000000000000000000000000000", out temp));
            Assert.AreEqual("0x1230000000000000000000000000000000000000000000000000000000000000", temp.ToString());
            Assert.IsFalse(UInt256.TryParse("000000000000000000000000000000000000000000000000000000000000000", out _));
            Assert.IsFalse(UInt256.TryParse("0xKK00000000000000000000000000000000000000000000000000000000000000", out _));
        }

        [TestMethod]
        public void TryParseAcceptsMixedCaseAndPreservesByteOrder()
        {
            var hex = "0XAb" + new string('0', UInt256.Length * 2 - 4) + "f1";

            foreach (var input in new[] { hex, hex[2..] })
            {
                Assert.IsTrue(UInt256.TryParse(input, out var parsed));
                Assert.AreEqual(UInt256.Parse(input), parsed);
                Assert.AreEqual((byte)0xf1, parsed.GetSpan()[0]);
                Assert.AreEqual((byte)0xab, parsed.GetSpan()[^1]);
            }

            var value = UInt256.Zero;
            Assert.IsFalse(UInt256.TryParse(hex[..^1] + "g", out value));
            Assert.IsNull(value);
        }

        [TestMethod]
        public void TestOperatorEqual()
        {
            Assert.IsFalse(new UInt256() == null);
            Assert.IsFalse(null == new UInt256());
        }

        [TestMethod]
        public void TestOperatorLarger()
        {
            Assert.IsFalse(UInt256.Zero > UInt256.Zero);
        }

        [TestMethod]
        public void TestOperatorLargerAndEqual()
        {
            Assert.IsTrue(UInt256.Zero >= UInt256.Zero);
        }

        [TestMethod]
        public void TestOperatorSmaller()
        {
            Assert.IsFalse(UInt256.Zero < UInt256.Zero);
        }

        [TestMethod]
        public void TestOperatorSmallerAndEqual()
        {
            Assert.IsTrue(UInt256.Zero <= UInt256.Zero);
        }

        [TestMethod]
        public void TestSpanAndSerialize()
        {
            var data = RandomNumberFactory.NextBytes(UInt256.Length);

            var value = new UInt256(data);
            var span = value.GetSpan();
            Assert.IsTrue(span.SequenceEqual(value.ToArray()));

            data = new byte[UInt256.Length];
            value.Serialize(data.AsSpan());
            Assert.AreSequenceEqual(data, value.ToArray());

            data = new byte[UInt256.Length];
            ((ISerializableSpan)value).Serialize(data.AsSpan());
            Assert.AreSequenceEqual(data, value.ToArray());
        }

        [TestMethod]
        public void TestSpanAndSerializeLittleEndian()
        {
            var data = RandomNumberFactory.NextBytes(UInt256.Length);

            var value = new UInt256(data);
            var spanLittleEndian = value.GetSpanLittleEndian();
            Assert.AreSequenceEqual(data, spanLittleEndian.ToArray());

            // Check that Serialize LittleEndian and Serialize BigEndian are equals
            var dataLittleEndian = new byte[UInt256.Length];
            value.SafeSerialize(dataLittleEndian.AsSpan());
            Assert.AreSequenceEqual(value.ToArray(), dataLittleEndian);

            // Check that Serialize LittleEndian and Serialize BigEndian are equals
            var dataSerialized = new byte[UInt256.Length];
            value.Serialize(dataSerialized.AsSpan());
            Assert.AreSequenceEqual(value.ToArray(), dataSerialized);

            var shortBuffer = new byte[UInt256.Length - 1];
            Assert.ThrowsExactly<ArgumentException>(() => value.Serialize(shortBuffer.AsSpan()));
            Assert.ThrowsExactly<ArgumentException>(() => value.SafeSerialize(shortBuffer.AsSpan()));
        }

        [TestMethod]
        public void SpanConstructorMatchesWireDeserialization()
        {
            byte[] data = Convert.FromHexString("00899AABBCCDDEEF00112233445566778899AABBCCDDEEFF102132435465768798");
            MemoryReader reader = new(data.AsMemory(1));
            var expected = new UInt256();
            expected.Deserialize(ref reader);
            var actual = new UInt256(data.AsSpan(1));

            Assert.AreEqual(expected, actual);
            Assert.AreSequenceEqual(data[1..], actual.GetSpan().ToArray());
        }
    }
}
