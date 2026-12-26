// Copyright (C) 2015-2026 The Neo Project.
//
// UT_BigDecimal_Parse.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Globalization;
using System.Numerics;

namespace Neo.UnitTests
{
    /// <summary>
    /// Tests exact parsing and formatting of fixed-point amounts.
    /// </summary>
    [TestClass]
    public class UT_BigDecimal_Parse
    {
        [TestMethod]
        public void Parse_SimpleAndDecimal()
        {
            var a = BigDecimal.Parse("123", 0);
            Assert.AreEqual(new BigInteger(123), a.Value);
            Assert.AreEqual(0, a.Decimals);

            var b = BigDecimal.Parse("12.34", 2);
            Assert.AreEqual(new BigInteger(1234), b.Value);
            Assert.AreEqual(2, b.Decimals);
        }

        [TestMethod]
        public void Parse_ScientificNotation()
        {
            var a = BigDecimal.Parse("1.5e2", 0);
            Assert.AreEqual(new BigInteger(150), a.Value);

            var b = BigDecimal.Parse("1e-1", 2);
            Assert.AreEqual(new BigInteger(10), b.Value); // 0.1 with 2 decimals => 10
        }

        [TestMethod]
        [DataRow("", ".")]
        [DataRow("en-US", ".")]
        [DataRow("de-DE", ",")]
        [DataRow("fr-FR", ",")]
        public void ParseAndFormat_UseDecimalSeparatorWithoutGrouping(string name, string separator)
        {
            var culture = CultureInfo.GetCultureInfo(name);
            var amount = new BigDecimal(new BigInteger(-123450000000), 8);
            string text = $"-1234{separator}5";
            Assert.AreEqual(text, amount.ToString(culture));
            Assert.AreEqual(amount, BigDecimal.Parse(text, 8, culture));
            Assert.AreEqual(amount, BigDecimal.Parse($" \t-1{separator}2345E+3\r\n", 8, culture));

            string group = culture.NumberFormat.NumberGroupSeparator;
            Assert.IsFalse(BigDecimal.TryParse($"1{group}5", 8, culture, out _));
            Assert.IsFalse(BigDecimal.TryParse($"1{group}234{separator}5", 8, culture, out _));
        }

        [TestMethod]
        public void ParseAndFormat_CustomSignsAndSeparator()
        {
            var info = new NumberFormatInfo
            {
                NumberDecimalSeparator = "::",
                NegativeSign = "neg",
                PositiveSign = "plus"
            };
            var amount = new BigDecimal(new BigInteger(-120), 3);
            Assert.AreEqual("neg0::12", amount.ToString(info));
            Assert.AreEqual(amount, BigDecimal.Parse("neg0::1200", 3, info));
            Assert.AreEqual(amount, BigDecimal.Parse("neg1::2Eneg1", 3, info));
            Assert.AreEqual("12", BigDecimal.Parse("plus1::2eplus1", 0, info).ToString(info));
            Assert.AreEqual("neg12", BigDecimal.Parse("neg12", 0, info).ToString(info));
            Assert.AreEqual("neg12", new BigDecimal(new BigInteger(-12000), 3).ToString(info));
            Assert.IsFalse(BigDecimal.TryParse("-1", 3, info, out _));
            Assert.IsFalse(BigDecimal.TryParse("1e-1", 3, info, out _));
            Assert.IsFalse(BigDecimal.TryParse("1:2", 3, info, out _));
            Assert.IsFalse(BigDecimal.TryParse("1::2::3", 3, info, out _));
            Assert.IsFalse(BigDecimal.TryParse("::", 3, info, out _));
        }

        [TestMethod]
        public void ParseAndFormat_UnicodeMinusAndHyphen()
        {
            var info = (NumberFormatInfo)CultureInfo.GetCultureInfo("sv-SE").NumberFormat.Clone();
            info.NegativeSign = "\u2212";
            var amount = new BigDecimal(new BigInteger(-15), 2);
            Assert.AreEqual("\u22120,15", amount.ToString(info));
            foreach (var sign in new[] { "-", "\u2212" })
            {
                Assert.AreEqual(amount, BigDecimal.Parse($"{sign}0,15", 2, info));
                Assert.AreEqual(amount, BigDecimal.Parse($"{sign}1,5e{sign}1", 2, info));
                Assert.IsFalse(BigDecimal.TryParse($"{sign}0,15", 2, NumberStyles.AllowDecimalPoint, info, out _));
            }
        }

        [TestMethod]
        [DataRow("~~", "~")]
        [DataRow("~", "~~")]
        public void Parse_OverlappingSignsMatchInMantissaAndExponent(string positive, string negative)
        {
            var info = new NumberFormatInfo { PositiveSign = positive, NegativeSign = negative };
            Assert.AreEqual(new BigInteger(10), BigDecimal.Parse($"{positive}1e{positive}1", 0, info).Value);
            var amount = BigDecimal.Parse($"{negative}10e{negative}1", 0, info);
            Assert.AreEqual(BigInteger.MinusOne, amount.Value);
            Assert.AreEqual(amount, BigDecimal.Parse(amount.ToString(info), 0, info));
        }

        [TestMethod]
        [DataRow("-")]
        [DataRow("~~")]
        public void Parse_RejectsIdenticalSignsOnlyWhenPresent(string sign)
        {
            var info = new NumberFormatInfo { PositiveSign = sign, NegativeSign = sign };
            var amount = new BigDecimal(new BigInteger(-125), 2);
            foreach (var text in new[] { amount.ToString(info), $"1e{sign}2" })
            {
                Assert.IsFalse(BigDecimal.TryParse(text, 2, info, out var result), text);
                Assert.AreEqual(default(BigDecimal), result);
                Assert.ThrowsExactly<FormatException>(() => BigDecimal.Parse(text, 2, info));
            }

            Assert.AreEqual(new BigInteger(125), BigDecimal.Parse("1.25", 2, info).Value);
            Assert.AreEqual(new BigInteger(100), BigDecimal.Parse("1e2", 0, info).Value);
        }

        [TestMethod]
        [DataRow((byte)0)]
        [DataRow((byte)1)]
        [DataRow((byte)8)]
        [DataRow((byte)18)]
        [DataRow((byte)28)]
        [DataRow((byte)60)]
        [DataRow(byte.MaxValue)]
        public void ParseAndFormat_RoundTripAtScale(byte decimals)
        {
            const string Digits = "1234567890123456789012345678901234567890";
            var large = BigInteger.Parse(Digits, CultureInfo.InvariantCulture) * BigInteger.Pow(10, decimals);
            foreach (var name in new[] { "", "en-US", "de-DE", "fr-FR" })
            {
                var culture = CultureInfo.GetCultureInfo(name);
                string smallest = decimals == 0
                    ? "1"
                    : "0" + culture.NumberFormat.NumberDecimalSeparator + new string('0', decimals - 1) + "1";
                Assert.AreEqual("-" + smallest, new BigDecimal(BigInteger.MinusOne, decimals).ToString(culture));
                Assert.AreEqual(new BigDecimal(large, decimals), BigDecimal.Parse(Digits, decimals, culture));

                foreach (var value in new[] { BigInteger.Zero, BigInteger.One, BigInteger.MinusOne, large, -large - 1 })
                {
                    var amount = new BigDecimal(value, decimals);
                    Assert.IsTrue(BigDecimal.TryParse(amount.ToString(culture), decimals, culture, out var parsed));
                    Assert.AreEqual(amount, parsed);
                }
            }
        }

        [TestMethod]
        public void CurrentCulture_OnlyAffectsExplicitNullProvider()
        {
            var previous = CultureInfo.CurrentCulture;
            try
            {
                var culture = new CultureInfo("de-DE");
                culture.NumberFormat.NegativeSign = "~";
                CultureInfo.CurrentCulture = culture;

                var amount = new BigDecimal(new BigInteger(-150000000), 8);
                Assert.AreEqual("-1.5", amount.ToString());
                Assert.AreEqual("-1.5", $"{amount}");
                Assert.AreEqual(amount, BigDecimal.Parse("-1.5", 8));
                Assert.AreEqual(amount, BigDecimal.Parse("-1.5", 8, CultureInfo.InvariantCulture));
                Assert.IsTrue(BigDecimal.TryParse("-15e-1", 8, out var parsed));
                Assert.AreEqual(amount, parsed);
                Assert.IsFalse(BigDecimal.TryParse("1,5", 8, out _));

                Assert.AreEqual("~1,5", amount.ToString(null));
                Assert.AreEqual(amount, BigDecimal.Parse("~1,5", 8, null));
                Assert.IsTrue(BigDecimal.TryParse("~1,5", 8, null, out parsed));
                Assert.AreEqual(amount, parsed);
                Assert.IsFalse(BigDecimal.TryParse("1.5", 8, null, out _));
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        [TestMethod]
        public void AllowDecimalPoint_OnlyAllowsDigitsAndLocalSeparator()
        {
            var culture = CultureInfo.GetCultureInfo("de-DE");
            const NumberStyles Style = NumberStyles.AllowDecimalPoint;
            Assert.IsTrue(BigDecimal.TryParse("1,5", 8, Style, culture, out var amount));
            Assert.AreEqual(new BigDecimal(new BigInteger(150000000), 8), amount);
            Assert.AreEqual(BigDecimal.Parse("0.5", 1), BigDecimal.Parse(",5", 1, Style, culture));
            Assert.AreEqual(BigDecimal.Parse("1", 0), BigDecimal.Parse("1,", 0, Style, culture));

            foreach (var text in new[] { "+1", "-1", "1e2", "1.5", "1.000,5", " 1", "1 ", "1\t", ",", "1,,5", "1\0" })
                Assert.IsFalse(BigDecimal.TryParse(text, 8, Style, culture, out _), text);
        }

        [TestMethod]
        [DataRow(NumberStyles.None, "12", "1.2")]
        [DataRow(NumberStyles.AllowLeadingWhite, "\t12", "12 ")]
        [DataRow(NumberStyles.AllowTrailingWhite, "12\n", " 12")]
        [DataRow(NumberStyles.AllowLeadingSign, "+12", "12-")]
        [DataRow(NumberStyles.AllowExponent, "120e-1", "-120e-1")]
        public void Parse_RespectsIndividualStyles(NumberStyles style, string valid, string invalid)
        {
            var culture = CultureInfo.InvariantCulture;
            Assert.AreEqual(new BigInteger(120), BigDecimal.Parse(valid, 1, style, culture).Value);
            Assert.IsFalse(BigDecimal.TryParse(invalid, 1, style, culture, out _));
        }

        [TestMethod]
        [DataRow(NumberStyles.AllowThousands)]
        [DataRow(NumberStyles.Number)]
        [DataRow(NumberStyles.HexNumber)]
        [DataRow((NumberStyles)int.MinValue)]
        public void Parse_RejectsUnsupportedStyles(NumberStyles style)
        {
            Assert.ThrowsExactly<ArgumentException>(() => BigDecimal.Parse("1", 8, style, null));
            Assert.ThrowsExactly<ArgumentException>(() => BigDecimal.TryParse("1", 8, style, null, out _));
        }

        [TestMethod]
        [DataRow("1.23000", (byte)2, 123)]
        [DataRow("1.23000e2", (byte)0, 123)]
        [DataRow("100e-2", (byte)0, 1)]
        [DataRow("-1200.00e-3", (byte)1, -12)]
        [DataRow("-0.000e-128", (byte)0, 0)]
        [DataRow("1e-128", (byte)128, 1)]
        public void Parse_ExactAfterScaling(string text, byte decimals, int value)
        {
            Assert.AreEqual(new BigDecimal(new BigInteger(value), decimals), BigDecimal.Parse(text, decimals));
        }

        [TestMethod]
        [DataRow("-1.23001", (byte)2)]
        [DataRow("1.20e-2", (byte)2)]
        [DataRow("100.1e-2", (byte)0)]
        [DataRow("101e-2", (byte)0)]
        [DataRow("0.1", (byte)0)]
        public void Parse_RejectsLossOfPrecision(string text, byte decimals)
        {
            Assert.IsFalse(BigDecimal.TryParse(text, decimals, out var result));
            Assert.AreEqual(default(BigDecimal), result);
            Assert.ThrowsExactly<FormatException>(() => BigDecimal.Parse(text, decimals));
        }

        [TestMethod]
        public void TryParse_LongInputs()
        {
            string zeros = new('0', 100_000);
            Assert.IsTrue(BigDecimal.TryParse(zeros + "1.5" + zeros, 1, out var result));
            Assert.AreEqual(new BigInteger(15), result.Value);
            Assert.IsFalse(BigDecimal.TryParse("0." + zeros + "1", byte.MaxValue, out _));
            Assert.IsFalse(BigDecimal.TryParse("1" + zeros + ".1", 0, out _));
        }

        [TestMethod]
        public void Parse_NullInput()
        {
            Assert.IsFalse(BigDecimal.TryParse(null, 8, out var result));
            Assert.AreEqual(default(BigDecimal), result);
            Assert.ThrowsExactly<ArgumentNullException>(() => BigDecimal.Parse(null, 8));
        }

        [TestMethod]
        [DataRow("")]
        [DataRow(" \t\n")]
        [DataRow(".")]
        [DataRow("+")]
        [DataRow("-")]
        [DataRow("-.")]
        [DataRow("e2")]
        [DataRow(".e2")]
        [DataRow("+e2")]
        [DataRow("1e")]
        [DataRow("1e+")]
        [DataRow("1e-")]
        [DataRow("1e--1")]
        [DataRow("1e+-1")]
        [DataRow("1e 2")]
        [DataRow("1 e2")]
        [DataRow("1e2e3")]
        [DataRow("1.2.3")]
        [DataRow("1..")]
        [DataRow("1. 2")]
        [DataRow("1\0")]
        [DataRow("1e2\0")]
        [DataRow("1e2\u00003")]
        [DataRow("not-a-number")]
        public void TryParse_Invalid_ReturnsFalse(string text)
        {
            Assert.IsFalse(BigDecimal.TryParse(text, 8, out var result));
            Assert.AreEqual(default(BigDecimal), result);
        }

        [TestMethod]
        public void TryParse_ExponentBounds()
        {
            Assert.AreEqual(BigInteger.Pow(10, 382), BigDecimal.Parse("1e127", byte.MaxValue).Value);
            Assert.IsFalse(BigDecimal.TryParse("1e128", 0, out _));
            Assert.IsFalse(BigDecimal.TryParse("1e-129", byte.MaxValue, out _));
            Assert.IsFalse(BigDecimal.TryParse("1e999", 0, out _));
            Assert.IsFalse(BigDecimal.TryParse("1e2147483647", 8, out _));
            Assert.IsFalse(BigDecimal.TryParse("1e-2147483648", 8, out _));
            Assert.IsFalse(BigDecimal.TryParse("1e" + new string('9', 100_000), 8, out _));
        }

        [TestMethod]
        public void Parse_Invalid_Throws()
        {
            Assert.ThrowsExactly<FormatException>(() => BigDecimal.Parse("abc", 0));
        }
    }
}
