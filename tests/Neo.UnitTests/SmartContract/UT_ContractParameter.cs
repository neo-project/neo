// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ContractParameter.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.Extensions.Factories;
using Neo.Json;
using Neo.SmartContract;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_ContractParameter
    {
        [TestMethod]
        public void TestGenerator1()
        {
            ContractParameter contractParameter = new();
            Assert.IsNotNull(contractParameter);
        }

        [TestMethod]
        public void TestGenerator2()
        {
            ContractParameter contractParameter1 = new(ContractParameterType.Signature);
            byte[] expectedArray1 = new byte[64];
            Assert.IsNotNull(contractParameter1);
            Assert.AreEqual(Encoding.Default.GetString(expectedArray1), Encoding.Default.GetString((byte[])contractParameter1.Value));

            ContractParameter contractParameter2 = new(ContractParameterType.Boolean);
            Assert.IsNotNull(contractParameter2);
            Assert.IsFalse((bool?)contractParameter2.Value);

            ContractParameter contractParameter3 = new(ContractParameterType.Integer);
            Assert.IsNotNull(contractParameter3);
            Assert.AreEqual(0, contractParameter3.Value);

            ContractParameter contractParameter4 = new(ContractParameterType.Hash160);
            Assert.IsNotNull(contractParameter4);
            Assert.AreEqual(new UInt160(), contractParameter4.Value);

            ContractParameter contractParameter5 = new(ContractParameterType.Hash256);
            Assert.IsNotNull(contractParameter5);
            Assert.AreEqual(new UInt256(), contractParameter5.Value);

            ContractParameter contractParameter6 = new(ContractParameterType.ByteArray);
            byte[] expectedArray6 = Array.Empty<byte>();
            Assert.IsNotNull(contractParameter6);
            Assert.AreEqual(Encoding.Default.GetString(expectedArray6), Encoding.Default.GetString((byte[])contractParameter6.Value));

            ContractParameter contractParameter7 = new(ContractParameterType.PublicKey);
            Assert.IsNotNull(contractParameter7);
            Assert.AreEqual(ECCurve.Secp256r1.G, contractParameter7.Value);

            ContractParameter contractParameter8 = new(ContractParameterType.String);
            Assert.IsNotNull(contractParameter8);
            Assert.AreEqual("", contractParameter8.Value);

            ContractParameter contractParameter9 = new(ContractParameterType.Array);
            Assert.IsNotNull(contractParameter9);
            Assert.IsEmpty((List<ContractParameter>)contractParameter9.Value);

            ContractParameter contractParameter10 = new(ContractParameterType.Map);
            Assert.IsNotNull(contractParameter10);
            Assert.IsEmpty((List<KeyValuePair<ContractParameter, ContractParameter>>)contractParameter10.Value);

            Assert.ThrowsExactly<ArgumentException>(() => _ = new ContractParameter(ContractParameterType.Void));
        }

        [TestMethod]
        public void TestFromAndToJson()
        {
            ContractParameter contractParameter1 = new(ContractParameterType.Signature);
            JObject jobject1 = contractParameter1.ToJson();
            Assert.AreEqual(jobject1.ToString(), ContractParameter.FromJson(jobject1).ToJson().ToString());

            ContractParameter contractParameter2 = new(ContractParameterType.Boolean);
            JObject jobject2 = contractParameter2.ToJson();
            Assert.AreEqual(jobject2.ToString(), ContractParameter.FromJson(jobject2).ToJson().ToString());

            ContractParameter contractParameter3 = new(ContractParameterType.Integer);
            JObject jobject3 = contractParameter3.ToJson();
            Assert.AreEqual(jobject3.ToString(), ContractParameter.FromJson(jobject3).ToJson().ToString());

            ContractParameter contractParameter4 = new(ContractParameterType.Hash160);
            JObject jobject4 = contractParameter4.ToJson();
            Assert.AreEqual(jobject4.ToString(), ContractParameter.FromJson(jobject4).ToJson().ToString());

            ContractParameter contractParameter5 = new(ContractParameterType.Hash256);
            JObject jobject5 = contractParameter5.ToJson();
            Assert.AreEqual(jobject5.ToString(), ContractParameter.FromJson(jobject5).ToJson().ToString());

            ContractParameter contractParameter6 = new(ContractParameterType.ByteArray);
            JObject jobject6 = contractParameter6.ToJson();
            Assert.AreEqual(jobject6.ToString(), ContractParameter.FromJson(jobject6).ToJson().ToString());

            ContractParameter contractParameter7 = new(ContractParameterType.PublicKey);
            JObject jobject7 = contractParameter7.ToJson();
            Assert.AreEqual(jobject7.ToString(), ContractParameter.FromJson(jobject7).ToJson().ToString());

            ContractParameter contractParameter8 = new(ContractParameterType.String);
            JObject jobject8 = contractParameter8.ToJson();
            Assert.AreEqual(jobject8.ToString(), ContractParameter.FromJson(jobject8).ToJson().ToString());

            ContractParameter contractParameter9 = new(ContractParameterType.Array);
            JObject jobject9 = contractParameter9.ToJson();
            Assert.AreEqual(jobject9.ToString(), ContractParameter.FromJson(jobject9).ToJson().ToString());

            ContractParameter contractParameter10 = new(ContractParameterType.Map);
            JObject jobject10 = contractParameter10.ToJson();
            Assert.AreEqual(jobject10.ToString(), ContractParameter.FromJson(jobject10).ToJson().ToString());

            ContractParameter contractParameter11 = new(ContractParameterType.String);
            JObject jobject11 = contractParameter11.ToJson();
            jobject11["type"] = "Void";
            Assert.ThrowsExactly<ArgumentException>(() => _ = ContractParameter.FromJson(jobject11));
        }

        [TestMethod]
        public void TestContractParameterCyclicReference()
        {
            var map = new ContractParameter
            {
                Type = ContractParameterType.Map,
                Value = new List<KeyValuePair<ContractParameter, ContractParameter>>
                {
                    new(
                        new ContractParameter { Type = ContractParameterType.Integer, Value = 1 },
                        new ContractParameter { Type = ContractParameterType.Integer, Value = 2 }
                    )
                }
            };

            var value = new List<ContractParameter> { map, map };
            var item = new ContractParameter { Type = ContractParameterType.Array, Value = value };

            // just check there is no exception
            var json = item.ToJson();
            Assert.AreEqual(json.ToString(), ContractParameter.FromJson(json).ToJson().ToString());

            // check cyclic reference
            value.Add(item);
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = item.ToJson());
        }

        [TestMethod]
        public void TestSetValue()
        {
            ContractParameter contractParameter1 = new(ContractParameterType.Signature);
            byte[] expectedArray1 = new byte[64];
            contractParameter1.SetValue(new byte[64].ToHexString());
            Assert.AreEqual(Encoding.Default.GetString(expectedArray1), Encoding.Default.GetString((byte[])contractParameter1.Value));
            Assert.ThrowsExactly<FormatException>(() => contractParameter1.SetValue(new byte[50].ToHexString()));

            ContractParameter contractParameter2 = new(ContractParameterType.Boolean);
            contractParameter2.SetValue("true");
            Assert.IsTrue((bool?)contractParameter2.Value);

            ContractParameter contractParameter3 = new(ContractParameterType.Integer);
            contractParameter3.SetValue("11");
            Assert.AreEqual(new BigInteger(11), contractParameter3.Value);

            ContractParameter contractParameter4 = new(ContractParameterType.Hash160);
            contractParameter4.SetValue("0x0000000000000000000000000000000000000001");
            Assert.AreEqual(UInt160.Parse("0x0000000000000000000000000000000000000001"), contractParameter4.Value);

            ContractParameter contractParameter5 = new(ContractParameterType.Hash256);
            contractParameter5.SetValue("0x0000000000000000000000000000000000000000000000000000000000000000");
            Assert.AreEqual(UInt256.Parse("0x0000000000000000000000000000000000000000000000000000000000000000"), contractParameter5.Value);

            ContractParameter contractParameter6 = new(ContractParameterType.ByteArray);
            contractParameter6.SetValue("2222");
            byte[] expectedArray6 = new byte[2];
            expectedArray6[0] = 0x22;
            expectedArray6[1] = 0x22;
            Assert.AreEqual(Encoding.Default.GetString(expectedArray6), Encoding.Default.GetString((byte[])contractParameter6.Value));

            ContractParameter contractParameter7 = new(ContractParameterType.PublicKey);
            byte[] privateKey7 = new byte[32];
            for (int j = 0; j < privateKey7.Length; j++)
                privateKey7[j] = RandomNumberFactory.NextByte();
            ECPoint publicKey7 = ECCurve.Secp256r1.G * privateKey7;
            contractParameter7.SetValue(publicKey7.ToString());
            Assert.IsTrue(publicKey7.Equals(contractParameter7.Value));

            ContractParameter contractParameter8 = new(ContractParameterType.String);
            contractParameter8.SetValue("AAA");
            Assert.AreEqual("AAA", contractParameter8.Value);

            ContractParameter contractParameter9 = new(ContractParameterType.Array);
            Assert.ThrowsExactly<ArgumentException>(() => contractParameter9.SetValue("AAA"));
        }

        [TestMethod]
        public void TestToString()
        {
            ContractParameter contractParameter1 = new();
            Assert.AreEqual("(null)", contractParameter1.ToString());

            ContractParameter contractParameter2 = new(ContractParameterType.ByteArray)
            {
                Value = new byte[1]
            };
            Assert.AreEqual("00", contractParameter2.ToString());

            ContractParameter contractParameter3 = new(ContractParameterType.Array);
            Assert.AreEqual("[]", contractParameter3.ToString());
            ContractParameter internalContractParameter3 = new(ContractParameterType.Boolean);
            ((IList<ContractParameter>)contractParameter3.Value).Add(internalContractParameter3);
            Assert.AreEqual("[False]", contractParameter3.ToString());

            ContractParameter contractParameter4 = new(ContractParameterType.Map);
            Assert.AreEqual("[]", contractParameter4.ToString());
            ContractParameter internalContractParameter4 = new(ContractParameterType.Boolean);
            ((IList<KeyValuePair<ContractParameter, ContractParameter>>)contractParameter4.Value).Add(new KeyValuePair<ContractParameter, ContractParameter>(
                internalContractParameter4, internalContractParameter4
                ));
            Assert.AreEqual("[{False,False}]", contractParameter4.ToString());

            ContractParameter contractParameter5 = new(ContractParameterType.String);
            Assert.AreEqual("", contractParameter5.ToString());
        }

        [TestMethod]
        [DataRow("\u2212")]
        [DataRow("\u061c-")]
        [DataRow("\u200e-")]
        [DataRow("\u200e-\u200e")]
        [DataRow("\u200e\u2212")]
        [DataRow("\u200f-")]
        public void TestSetValueLocalizedNegativeInteger(string minus)
        {
            var parameter = new ContractParameter(ContractParameterType.Integer);
            parameter.SetValue(minus + "12345");

            Assert.AreEqual(new BigInteger(-12345), parameter.Value);
            Assert.AreEqual("-12345", parameter.ToString());
            Assert.AreEqual("-12345", parameter.ToJson()["value"]!.GetString());

            string input = $" \t{minus}42\t ";
            parameter.SetValue(input);
            Assert.AreEqual(new BigInteger(-42), parameter.Value);
            var json = new JObject { ["type"] = "Integer", ["value"] = input };
            Assert.ThrowsExactly<FormatException>(() => ContractParameter.FromJson(json));
        }

        [TestMethod]
        public void TestSetValuePreservesIntegerOnFailure()
        {
            var parameter = new ContractParameter(ContractParameterType.Integer);
            parameter.SetValue(" +12345 ");

            Assert.ThrowsExactly<ArgumentNullException>(() => parameter.SetValue(null!));
            Assert.ThrowsExactly<FormatException>(() => parameter.SetValue(""));
            Assert.AreEqual(new BigInteger(12345), parameter.Value);
        }

        [TestMethod]
        public void TestLegacyNegativeIntegerBoundaries()
        {
            var json = new JObject { ["type"] = "Integer", ["value"] = "\u22120" };
            Assert.AreEqual("0", ContractParameter.FromJson(json).ToJson()["value"]!.GetString());

            var magnitude = BigInteger.One << 255;
            json["value"] = "\u200e\u2212" + magnitude.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.AreEqual(-magnitude, ContractParameter.FromJson(json).Value);
        }

        [TestMethod]
        [DataRow("\u2212")]
        [DataRow("\u2212-1")]
        [DataRow("\u061c-+1")]
        [DataRow("\u200e-\u22121")]
        [DataRow("\u200e- 1")]
        [DataRow("\u22121\u00a0")]
        [DataRow("\u200f-1\0")]
        [DataRow("\u200e1")]
        [DataRow("1\u22122")]
        public void TestRejectMalformedLegacyInteger(string value)
        {
            var json = new JObject { ["type"] = "Integer", ["value"] = value };
            Assert.ThrowsExactly<FormatException>(() => ContractParameter.FromJson(json));
            var parameter = new ContractParameter(ContractParameterType.Integer) { Value = BigInteger.One };
            Assert.ThrowsExactly<FormatException>(() => parameter.SetValue(value));
            Assert.AreEqual(BigInteger.One, parameter.Value);
        }

        [TestMethod]
        [DoNotParallelize]
        public void TestIntegerInvariantAcrossCultures()
        {
            var original = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                foreach (var cultureName in new[] { "ar-SA", "sv-SE", "fa-IR", "he-IL" })
                {
                    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(cultureName);

                    var json = (JObject)JToken.Parse("{\"type\":\"Integer\",\"value\":\"-12345\"}")!;
                    var fromJson = ContractParameter.FromJson(json);
                    Assert.AreEqual(new BigInteger(-12345), fromJson.Value, $"FromJson mismatch under {cultureName}");
                    Assert.AreEqual("{\"type\":\"Integer\",\"value\":\"-12345\"}", fromJson.ToJson().ToString(), $"ToJson mismatch under {cultureName}");
                    Assert.AreEqual("-12345", fromJson.ToString(), $"ToString mismatch under {cultureName}");

                    var param = new ContractParameter(ContractParameterType.Integer);
                    Assert.AreEqual("{\"type\":\"Integer\",\"value\":\"0\"}", param.ToJson().ToString(), $"Default ToJson mismatch under {cultureName}");
                    param.SetValue("-12345");
                    Assert.AreEqual(new BigInteger(-12345), param.Value, $"SetValue mismatch under {cultureName}");

                    param.Value = -12345;
                    Assert.AreEqual("{\"type\":\"Integer\",\"value\":\"-12345\"}", param.ToJson().ToString(), $"Int ToJson mismatch under {cultureName}");
                    Assert.AreEqual("-12345", param.ToString(), $"Int ToString mismatch under {cultureName}");
                }
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = original;
            }
        }
    }
}
