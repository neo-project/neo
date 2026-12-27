// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Helper.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.IO.Caching;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Neo.UnitTests
{
    [TestClass]
    public class UT_Helper
    {
        [TestMethod]
        public void GetSignData()
        {
            TestVerifiable verifiable = new();
            var res = verifiable.GetSignData(TestProtocolSettings.Default.Network);

            Assert.AreEqual("4e454f3350b51da6bb366be3ea50140cda45ba7df575287c0371000b2037ed3898ff8bf5", res.ToHexString());

            res = verifiable.CalculateHash().GetSignData(TestProtocolSettings.Default.Network);
            Assert.AreEqual("4e454f3350b51da6bb366be3ea50140cda45ba7df575287c0371000b2037ed3898ff8bf5", res.ToHexString());
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(1024)]
        public void CalculateHash_UsesOnlyUnsignedBytes(int scriptLength)
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            tx.Script = TestUtils.GetByteArray(scriptLength, 0x42);
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            ((IVerifiable)tx).SerializeUnsigned(writer);
            writer.Flush();

            Assert.AreEqual(new UInt256(SHA256.HashData(stream.ToArray())), tx.CalculateHash());
        }

        [TestMethod]
        public void TestTryGetHash()
        {
            var tx = (Transaction)RuntimeHelpers.GetUninitializedObject(typeof(Transaction));
            Assert.IsFalse(tx.TryGetHash(out _));
        }

        [TestMethod]
        public void Sign()
        {
            TestVerifiable verifiable = new();
            byte[] res = verifiable.Sign(new KeyPair(TestUtils.GetByteArray(32, 0x42)), TestProtocolSettings.Default.Network);
            Assert.HasCount(64, res);
        }

        [TestMethod]
        public void ToScriptHash()
        {
            byte[] testByteArray = TestUtils.GetByteArray(64, 0x42);
            UInt160 res = testByteArray.ToScriptHash();
            Assert.AreEqual(UInt160.Parse("2d3b96ae1bcc5a585e075e3b81920210dec16302"), res);
        }

        [TestMethod]
        public void ScriptHashMatchesToScriptHash()
        {
            byte[][] scripts = [[], [(byte)OpCode.PUSH1, (byte)OpCode.RET]];
            foreach (byte[] bytes in scripts)
            {
                Script script = new(bytes);
                Assert.AreEqual(bytes.ToScriptHash(), new UInt160(script.ScriptHash.Span));
                Assert.AreEqual(bytes.ToScriptHash(), script.ToScriptHash());
            }
        }

        [TestMethod]
        public void TestRemoveHashsetHashSetCache()
        {
            var a = new HashSet<int> { 1, 2, 3 };
            var b = new HashSetCache<int>(10);
            b.TryAdd(2);

            a.Remove(b);
            Assert.AreSequenceEqual(new int[] { 1, 3 }, a.ToArray());

            b.TryAdd(4);
            b.TryAdd(5);
            b.TryAdd(1);
            a.Remove(b);

            Assert.AreSequenceEqual(new int[] { 3 }, a.ToArray());
        }

        [TestMethod]
        public void TestToHexString()
        {
            byte[] nullStr = null;
            Assert.ThrowsExactly<ArgumentNullException>(() => _ = nullStr.ToHexString());
            byte[] empty = Array.Empty<byte>();
            Assert.AreEqual("", empty.ToHexString());
            Assert.AreEqual("", empty.ToHexString(false));
            Assert.AreEqual("", empty.ToHexString(true));

            byte[] str1 = [(byte)'n', (byte)'e', (byte)'o'];
            Assert.AreEqual("6e656f", str1.ToHexString());
            Assert.AreEqual("6e656f", str1.ToHexString(false));
            Assert.AreEqual("6f656e", str1.ToHexString(true));
        }

        [TestMethod]
        public void TestGetVersion()
        {
            // assembly without version

            var asm = AppDomain.CurrentDomain.GetAssemblies()
                .Where(u => u.FullName == "Anonymously Hosted DynamicMethods Assembly, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null")
                .FirstOrDefault();
            string version = asm?.GetVersion() ?? "";
            Assert.AreEqual("0.0.0", version);
        }

        [TestMethod]
        public void TestToByteArrayStandard()
        {
            BigInteger number = BigInteger.Zero;
            Assert.AreEqual("", number.ToByteArrayStandard().ToHexString());

            number = BigInteger.One;
            Assert.AreEqual("01", number.ToByteArrayStandard().ToHexString());
        }

        [TestMethod]
        public void TestUnmapForIPAddress()
        {
            var addr = new IPAddress([127, 0, 0, 1]);
            Assert.AreEqual(addr, addr.UnMap());

            var addr2 = addr.MapToIPv6();
            Assert.AreEqual(addr, addr2.UnMap());
        }

        [TestMethod]
        public void TestUnmapForIPEndPoin()
        {
            var addr = new IPAddress([127, 0, 0, 1]);
            var endPoint = new IPEndPoint(addr, 8888);
            Assert.AreEqual(endPoint, endPoint.UnMap());

            var addr2 = addr.MapToIPv6();
            var endPoint2 = new IPEndPoint(addr2, 8888);
            Assert.AreEqual(endPoint, endPoint2.UnMap());
        }
    }
}
