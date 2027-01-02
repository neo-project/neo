// Copyright (C) 2015-2026 The Neo Project.
//
// UT_JNumber.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Numerics;
using System.Text;

namespace Neo.Json.UnitTests
{
    enum Woo
    {
        Tom,
        Jerry,
        James
    }

    [TestClass]
    public class UT_JNumber
    {
        private JNumber maxInt;
        private JNumber minInt;
        private JNumber zero;

        [TestInitialize]
        public void SetUp()
        {
            maxInt = new JNumber(JNumber.MAX_SAFE_INTEGER);
            minInt = new JNumber(JNumber.MIN_SAFE_INTEGER);
            zero = new JNumber();
        }

        [TestMethod]
        public void TestAsBoolean()
        {
            Assert.IsTrue(maxInt.AsBoolean());
            Assert.IsFalse(zero.AsBoolean());
        }

        [TestMethod]
        public void TestAsString()
        {
            Action action1 = () => new JNumber(double.PositiveInfinity).AsString();
            Assert.ThrowsExactly<FormatException>(action1);

            Action action2 = () => new JNumber(double.NegativeInfinity).AsString();
            Assert.ThrowsExactly<FormatException>(action2);

            Action action3 = () => new JNumber(double.NaN).AsString();
            Assert.ThrowsExactly<FormatException>(action3);
        }

        [TestMethod]
        public void TestGetEnum()
        {
            Assert.AreEqual(Woo.Tom, zero.GetEnum<Woo>());
            Assert.AreEqual(Woo.Jerry, new JNumber(1).GetEnum<Woo>());
            Assert.AreEqual(Woo.James, new JNumber(2).GetEnum<Woo>());
            Assert.AreEqual(Woo.Tom, new JNumber(3).AsEnum<Woo>());
            Action action = () => new JNumber(3).GetEnum<Woo>();
            Assert.ThrowsExactly<InvalidCastException>(action);
        }

        [TestMethod]
        public void TestEqual()
        {
            Assert.IsTrue(maxInt.Equals(JNumber.MAX_SAFE_INTEGER));
            Assert.IsTrue(maxInt == JNumber.MAX_SAFE_INTEGER);
            Assert.IsTrue(minInt.Equals(JNumber.MIN_SAFE_INTEGER));
            Assert.IsTrue(minInt == JNumber.MIN_SAFE_INTEGER);
            Assert.IsTrue(zero == new JNumber());
            Assert.IsFalse(zero != new JNumber());
            Assert.AreEqual(zero.GetNumber(), zero.AsNumber());
            Assert.IsFalse(zero == null);
            Assert.IsTrue(zero != null);
            Assert.IsFalse(null == zero);
            Assert.IsTrue(null != zero);
            JNumber nullJNumber = null;
            Assert.IsTrue(nullJNumber == null);
            Assert.IsFalse(nullJNumber != null);

            var jnum = new JNumber(1);
            Assert.IsTrue(jnum.Equals(new JNumber(1)));
            Assert.IsTrue(jnum.Equals((uint)1));
            Assert.IsTrue(jnum.Equals((int)1));
            Assert.IsTrue(jnum.Equals((ulong)1));
            Assert.IsTrue(jnum.Equals((long)1));
            Assert.IsTrue(jnum.Equals((byte)1));
            Assert.IsTrue(jnum.Equals((sbyte)1));
            Assert.IsTrue(jnum.Equals((short)1));
            Assert.IsTrue(jnum.Equals((ushort)1));
            Assert.IsTrue(jnum.Equals((decimal)1));
            Assert.IsTrue(jnum.Equals((float)1));
            Assert.IsTrue(jnum.Equals((double)1));
            Assert.IsFalse(jnum.Equals(null));
            var x = jnum;
            Assert.IsTrue(jnum.Equals(x));
            Assert.IsTrue(jnum.Equals(BigInteger.One));
        }

        [TestMethod]
        public void TestEqualsNonNumericObjects()
        {
            Assert.IsFalse(zero.Equals(new JString("0")));
            Assert.IsFalse(zero.Equals(new JBoolean(false)));
            Assert.IsFalse(zero.Equals("0"));
            Assert.IsFalse(zero.Equals(new object()));
        }

        [TestMethod]
        public void TestEqualsNonFiniteNumbers()
        {
            Assert.IsFalse(zero.Equals(double.NaN));
            Assert.IsFalse(zero.Equals(double.PositiveInfinity));
            Assert.IsFalse(zero.Equals(float.NegativeInfinity));
        }

        [TestMethod]
        public void TestBigIntegerConversion()
        {
            Assert.AreEqual(JNumber.MAX_SAFE_INTEGER, ((JNumber)new BigInteger(JNumber.MAX_SAFE_INTEGER)).GetNumber());
            Assert.AreEqual(JNumber.MIN_SAFE_INTEGER, ((JNumber)new BigInteger(JNumber.MIN_SAFE_INTEGER)).GetNumber());
            JToken token = new BigInteger(42);
            Assert.AreEqual(42, token.GetNumber());
            Assert.IsTrue(((JNumber)new BigInteger(42)).Equals(new JNumber(42)));
            Assert.AreEqual(((JNumber)long.MaxValue).Value, ((JNumber)(BigInteger)long.MaxValue).Value);
            Assert.AreEqual(((JToken)long.MinValue).GetNumber(), ((JToken)(BigInteger)long.MinValue).GetNumber());
            Assert.AreEqual((double)ulong.MaxValue, new JNumber((BigInteger)ulong.MaxValue).Value);
            Assert.AreEqual(9.05e28, new JNumber(905 * BigInteger.Pow(10, 26)).Value);
            Assert.ThrowsExactly<FormatException>(() => _ = (JNumber)(BigInteger.One << 1024));
            Assert.IsFalse(zero.Equals(BigInteger.One << 1024));
        }

        [TestMethod]
        public void TestDefaultNumberParsing()
        {
            const string json = "{\"id\":1234567890123456789,\"wei\":1e18,\"small\":1e-400}";
            var token = JToken.Parse(json);
            Assert.AreEqual(1234567890123456789d, token["id"].GetNumber());
            Assert.AreEqual(1e18, token["wei"].GetNumber());
            Assert.AreEqual(0, token["small"].GetNumber());
            Assert.AreEqual(token.ToString(), JToken.Parse(Encoding.UTF8.GetBytes(json)).ToString());
        }

        [TestMethod]
        [DataRow("9007199254740992")]
        [DataRow("-9007199254740992")]
        [DataRow("9007199254740991.1")]
        [DataRow("-9007199254740991.1")]
        [DataRow("9007199254740991.4999999999999999")]
        [DataRow("-0.0090071992547409911E+018")]
        [DataRow("9007199254740991.0000000000000000000000001")]
        [DataRow("9.0071992547409911e15")]
        [DataRow("0.90071992547409911e16")]
        [DataRow("90071992547409911e-1")]
        [DataRow("[0,{\"value\":9007199254740992}]")]
        [DataRow("[0,{\"value\":9007199254740991.1}]")]
        public void TestParseSafeIntegerRange(string json)
        {
            Assert.ThrowsExactly<FormatException>(() => JToken.Parse(json, 64, JsonNumberChecks.SafeIntegerRange));
            Assert.IsNotNull(JToken.Parse(json));
            Assert.IsNotNull(JToken.Parse(json, 64, JsonNumberChecks.RejectUnderflow));
        }

        [TestMethod]
        [DataRow("9007199254740991")]
        [DataRow("-9007199254740991")]
        public void TestParseSafeIntegerBoundaries(string json)
        {
            Assert.AreEqual(json, JToken.Parse(json, 64, JsonNumberChecks.SafeIntegerRange)!.ToString());
        }

        [TestMethod]
        [DataRow("9007199254740991.0000000000000000000000000")]
        [DataRow("9.007199254740991e15")]
        [DataRow("0.9007199254740991e16")]
        [DataRow("9e15")]
        [DataRow("90071992547409910e-1")]
        [DataRow("9007199254740990.9")]
        public void TestParseSafeIntegerRangeEquivalentValues(string json)
        {
            Assert.IsNotNull(JToken.Parse(json, 64, JsonNumberChecks.SafeIntegerRange));
        }

        [TestMethod]
        [DataRow("9007199254740990.9")]
        [DataRow("-9007199254740990.9")]
        [DataRow("9007199254740990.5000000000000001")]
        [DataRow("-0.0090071992547409909E+018")]
        [DataRow("-900719925474099100E-02")]
        public void TestParseRoundedValueWithinSafeIntegerRange(string json)
        {
            Assert.AreEqual(JNumber.MAX_SAFE_INTEGER, Math.Abs(JToken.Parse(json, 64, JsonNumberChecks.SafeIntegerRange)!.GetNumber()));
        }

        [TestMethod]
        [DataRow("9007199254740990.9999999999999999", false)]
        [DataRow("-9007199254740990.9", false)]
        [DataRow("9007199254740991", false)]
        [DataRow("-9007199254740991.0000", false)]
        [DataRow("9.007199254740991e15", false)]
        [DataRow("-0.009007199254740991E+018", false)]
        [DataRow("900719925474099100e-2", false)]
        [DataRow("9007199254740991.0000000000000001", true)]
        [DataRow("-9007199254740991.4999999999999999", true)]
        [DataRow("9.0071992547409911e15", true)]
        [DataRow("-0.0090071992547409911E+018", true)]
        [DataRow("900719925474099101e-2", true)]
        public void TestExceedsSafeIntegerBoundary(string json, bool expected)
        {
            byte[] number = Encoding.UTF8.GetBytes(json);
            Assert.AreEqual(JNumber.MAX_SAFE_INTEGER, Math.Abs(JToken.Parse(number)!.GetNumber()));
            Assert.AreEqual(expected, JToken.ExceedsSafeIntegerBoundary(number));
        }

        [TestMethod]
        [DataRow("9007199254740991.")]
        [DataRow("-9007199254740991e+")]
        [DataRow("09007199254740991")]
        public void TestParseRejectsMalformedBoundaryNumbers(string json)
        {
            Assert.ThrowsExactly<FormatException>(() => JToken.Parse(json, 64, JsonNumberChecks.SafeIntegerRange));
        }

        [TestMethod]
        [DataRow("9007199254740991")]
        [DataRow("-9007199254740991")]
        public void TestSafeIntegerRangeBeyondDoublePrecision(string boundary)
        {
            string exact = boundary + "." + new string('0', 1024);
            string outside = exact + "1";
            double expected = JToken.Parse(boundary)!.GetNumber();

            // Both literals round to the same double. Only the last digit puts the second one out of range.
            Assert.AreEqual(expected, JToken.Parse(outside)!.GetNumber());
            Assert.AreEqual(expected, JToken.Parse(exact, 64, JsonNumberChecks.SafeIntegerRange)!.GetNumber());
            Assert.ThrowsExactly<FormatException>(() => JToken.Parse(outside, 64, JsonNumberChecks.SafeIntegerRange));
        }

        [TestMethod]
        [DataRow("[{\"n\":1e-400}]")]
        [DataRow("[{\"n\":9007199254740991.1}]")]
        public void TestCombinedNumberChecks(string json)
        {
            const JsonNumberChecks checks = JsonNumberChecks.RejectUnderflow | JsonNumberChecks.SafeIntegerRange;
            Assert.ThrowsExactly<FormatException>(() => JToken.Parse(json, 64, checks));
        }

        [TestMethod]
        public void TestRangeCheckAllowsUnderflow()
        {
            Assert.AreEqual(0, JToken.Parse("1e-400", 64, JsonNumberChecks.SafeIntegerRange)!.GetNumber());
        }

        [TestMethod]
        [DataRow("1e-400")]
        [DataRow("-1e-400")]
        [DataRow("1e-100000")]
        [DataRow("[1e-400]")]
        [DataRow("{\"value\":1e-400}")]
        public void TestParseRejectsNonzeroUnderflow(string json)
        {
            Assert.ThrowsExactly<FormatException>(() => JToken.Parse(json, 64, JsonNumberChecks.RejectUnderflow));
        }

        [TestMethod]
        [DataRow("0e-400")]
        [DataRow("-0e-400")]
        [DataRow("0.000e-400")]
        [DataRow("-0.00E+400")]
        public void TestParseAcceptsZeroLiterals(string json)
        {
            Assert.AreEqual(0, JToken.Parse(json, 64, JsonNumberChecks.RejectUnderflow)!.GetNumber());
        }
    }
}
