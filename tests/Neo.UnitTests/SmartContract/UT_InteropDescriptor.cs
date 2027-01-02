// Copyright (C) 2015-2027 The Neo Project.
//
// UT_InteropDescriptor.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.SmartContract;
using System.Buffers.Binary;
using System.Reflection;
using System.Text;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_InteropDescriptor
    {
        public static void SampleHandler(int value) { }

        [TestMethod]
        public void StatelessServicesRequireExplicitOptIn()
        {
            Assert.IsFalse(ApplicationEngine.System_Runtime_GasLeft.IsStateless);
            Assert.IsFalse(ApplicationEngine.System_Storage_Put.IsStateless);
            Assert.IsTrue(ApplicationEngine.System_Runtime_GetTrigger.IsStateless);
            Assert.IsTrue(ApplicationEngine.System_Crypto_CheckSig.IsStateless);
        }

        [TestMethod]
        public void StatelessMultisigKeepsDynamicPricing()
        {
            var descriptor = ApplicationEngine.System_Crypto_CheckMultisig;
            Assert.IsTrue(descriptor.IsStateless);
            Assert.IsFalse(descriptor.Handler.IsDefined(typeof(InteropPriceAttribute), inherit: false));
            Assert.HasCount(1, descriptor.Prices);
            Assert.IsNull(descriptor.Prices[0].Key);
            Assert.AreEqual(0L, descriptor.Prices[0].Value);
        }

        [TestMethod]
        public void Hash_IsSha256PrefixOfName()
        {
            var method = typeof(UT_InteropDescriptor).GetMethod(nameof(SampleHandler), BindingFlags.Public | BindingFlags.Static)!;
            var descriptor = new InteropDescriptor
            {
                Name = "System.Runtime.Log",
                Handler = method,
                Prices = [new(null, (1 << 15) * ApplicationEngine.OpcodePriceMultiplier)],
                RequiredCallFlags = CallFlags.AllowNotify
            };

            var expected = BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(descriptor.Name).Sha256());
            Assert.AreEqual(expected, descriptor.Hash);
            Assert.AreEqual(expected, (uint)descriptor);
            Assert.AreEqual(expected, descriptor.Hash); // cached
        }

        [TestMethod]
        public void Parameters_ReflectHandler()
        {
            var method = typeof(UT_InteropDescriptor).GetMethod(nameof(SampleHandler), BindingFlags.Public | BindingFlags.Static)!;
            var descriptor = new InteropDescriptor
            {
                Name = "Test.Method",
                Handler = method,
                Prices = [new(null, 0)],
                RequiredCallFlags = CallFlags.None,
                Hardfork = Hardfork.HF_Aspidochelone
            };

            Assert.HasCount(1, descriptor.Parameters);
            Assert.AreEqual(typeof(int), descriptor.Parameters[0].Type);
            Assert.AreEqual(0, descriptor.Prices[^1].Value);
            Assert.AreEqual(CallFlags.None, descriptor.RequiredCallFlags);
            Assert.AreEqual(Hardfork.HF_Aspidochelone, descriptor.Hardfork);
            Assert.AreSame(method, descriptor.Handler);
        }

        [TestMethod]
        [DataRow(0u, 0u, 3L)]
        [DataRow(0u, 1u, 2L)]
        [DataRow(1u, 1u, 1L)]
        public void GetPrice_EngineAndCallbackSelectSamePrice(uint faun, uint huyao, long expected)
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks
                    .SetItem(Hardfork.HF_Faun, faun)
                    .SetItem(Hardfork.HF_Huyao, huyao)
            };
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, null, settings: settings);
            var descriptor = ApplicationEngine.System_Runtime_GetTrigger with
            {
                Prices = [new(Hardfork.HF_Huyao, 3), new(Hardfork.HF_Faun, 2), new(null, 1)]
            };

            Assert.AreEqual(expected, descriptor.GetPrice(engine));
            Assert.AreEqual(expected, descriptor.GetPrice(engine.IsHardforkEnabled));
        }

        [TestMethod]
        public void GetPrice_SelectsLatestEnabledHardfork()
        {
            var method = typeof(UT_InteropDescriptor).GetMethod(nameof(SampleHandler), BindingFlags.Public | BindingFlags.Static)!;
            var descriptor = new InteropDescriptor
            {
                Name = "Test.Method",
                Handler = method,
                Prices = [new(Hardfork.HF_Huyao, 3), new(Hardfork.HF_Faun, 2), new(null, 1)],
                RequiredCallFlags = CallFlags.None
            };

            Assert.AreEqual(1, descriptor.GetPrice(_ => false));
            Assert.AreEqual(2, descriptor.GetPrice(hardfork => hardfork == Hardfork.HF_Faun));
            Assert.AreEqual(3, descriptor.GetPrice(_ => true));
        }
    }
}
