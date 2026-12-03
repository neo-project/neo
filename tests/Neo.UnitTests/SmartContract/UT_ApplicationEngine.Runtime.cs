// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine.Runtime.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text;
using Array = System.Array;
using Buffer = Neo.VM.Types.Buffer;

namespace Neo.UnitTests.SmartContract
{
    public partial class UT_ApplicationEngine
    {
        [TestMethod]
        public void TestGetNetworkAndAddressVersion()
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            using var engine = ApplicationEngine.Create(TriggerType.Application, tx, null, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);

            Assert.AreEqual(TestProtocolSettings.Default.Network, engine.GetNetwork());
            Assert.AreEqual(TestProtocolSettings.Default.AddressVersion, engine.GetAddressVersion());
        }

        [TestMethod]
        public void TestNotSupportedNotification()
        {
            var snapshot = _snapshotCache.CloneCache();
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            engine.LoadScript(Array.Empty<byte>());
            engine.CurrentContext.GetState<ExecutionContextState>().Contract = new()
            {
                Hash = UInt160.Zero,
                Nef = null!,
                Manifest = new()
                {
                    Name = "",
                    Groups = [],
                    SupportedStandards = [],
                    Abi = new()
                    {
                        Methods = [],
                        Events = new[]
                        {
                            new ContractEventDescriptor
                            {
                                Name = "e1",
                                Parameters = new[]
                                {
                                    new ContractParameterDefinition
                                    {
                                        Name = "p1",
                                        Type = ContractParameterType.Array
                                    }
                                }
                            }
                        }
                    },
                    Permissions = [],
                    Trusts = WildcardContainer<ContractPermissionDescriptor>.CreateWildcard()
                }
            };

            // circular

            VM.Types.Array array = new();
            array.Add(array);

            Assert.ThrowsExactly<NotSupportedException>(() => engine.RuntimeNotify(Encoding.ASCII.GetBytes("e1"), array));

            // Buffer

            array.Clear();
            array.Add(new Buffer(1));
            engine.CurrentContext.GetState<ExecutionContextState>().Contract.Manifest.Abi.Events[0].Parameters[0].Type = ContractParameterType.ByteArray;

            engine.RuntimeNotify(Encoding.ASCII.GetBytes("e1"), array);
            Assert.AreEqual(StackItemType.ByteString, engine.Notifications[0].State[0].Type);

            // Pointer

            array.Clear();
            array.Add(new Pointer(Array.Empty<byte>(), 1));

            Assert.ThrowsExactly<InvalidOperationException>(() => engine.RuntimeNotify(Encoding.ASCII.GetBytes("e1"), array));

            // InteropInterface

            array.Clear();
            array.Add(new InteropInterface(new object()));
            engine.CurrentContext.GetState<ExecutionContextState>().Contract.Manifest.Abi.Events[0].Parameters[0].Type = ContractParameterType.InteropInterface;

            Assert.ThrowsExactly<NotSupportedException>(() => engine.RuntimeNotify(Encoding.ASCII.GetBytes("e1"), array));
        }

        [TestMethod]
        public void TestGetRandomSameBlock()
        {
            var snapshot = _snapshotCache.CloneCache();
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            // Even if persisting the same block, in different ApplicationEngine instance, the random number should be different
            using var engine_1 = ApplicationEngine.Create(TriggerType.Application, tx, snapshot, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            using var engine_2 = ApplicationEngine.Create(TriggerType.Application, tx, snapshot, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);

            engine_1.LoadScript(new byte[] { 0x01 });
            engine_2.LoadScript(new byte[] { 0x01 });

            var rand_1 = engine_1.GetRandom();
            var rand_2 = engine_1.GetRandom();
            var rand_3 = engine_1.GetRandom();
            var rand_4 = engine_1.GetRandom();
            var rand_5 = engine_1.GetRandom();

            var rand_6 = engine_2.GetRandom();
            var rand_7 = engine_2.GetRandom();
            var rand_8 = engine_2.GetRandom();
            var rand_9 = engine_2.GetRandom();
            var rand_10 = engine_2.GetRandom();

            Assert.AreEqual(BigInteger.Parse("271339657438512451304577787170704246350"), rand_1);
            Assert.AreEqual(BigInteger.Parse("98548189559099075644778613728143131367"), rand_2);
            Assert.AreEqual(BigInteger.Parse("247654688993873392544380234598471205121"), rand_3);
            Assert.AreEqual(BigInteger.Parse("291082758879475329976578097236212073607"), rand_4);
            Assert.AreEqual(BigInteger.Parse("247152297361212656635216876565962360375"), rand_5);

            Assert.AreEqual(rand_6, rand_1);
            Assert.AreEqual(rand_7, rand_2);
            Assert.AreEqual(rand_8, rand_3);
            Assert.AreEqual(rand_9, rand_4);
            Assert.AreEqual(rand_10, rand_5);
        }

        [TestMethod]
        public void TestGetRandomDifferentBlock()
        {
            var snapshot = _snapshotCache.CloneCache();
            var tx_1 = TestUtils.GetTransaction(UInt160.Zero);

            var tx_2 = new Transaction
            {
                Version = 0,
                Nonce = 2083236893,
                ValidUntilBlock = 0,
                Signers = Array.Empty<Signer>(),
                Attributes = Array.Empty<TransactionAttribute>(),
                Script = Array.Empty<byte>(),
                SystemFee = 0,
                NetworkFee = 0,
                Witnesses = Array.Empty<Witness>()
            };

            using var engine_1 = ApplicationEngine.Create(TriggerType.Application, tx_1, snapshot, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            // The next_nonce shuld be reinitialized when a new block is persisting
            using var engine_2 = ApplicationEngine.Create(TriggerType.Application, tx_2, snapshot, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);

            var rand_1 = engine_1.GetRandom();
            var rand_2 = engine_1.GetRandom();
            var rand_3 = engine_1.GetRandom();
            var rand_4 = engine_1.GetRandom();
            var rand_5 = engine_1.GetRandom();

            var rand_6 = engine_2.GetRandom();
            var rand_7 = engine_2.GetRandom();
            var rand_8 = engine_2.GetRandom();
            var rand_9 = engine_2.GetRandom();
            var rand_10 = engine_2.GetRandom();

            Assert.AreEqual(BigInteger.Parse("271339657438512451304577787170704246350"), rand_1);
            Assert.AreEqual(BigInteger.Parse("98548189559099075644778613728143131367"), rand_2);
            Assert.AreEqual(BigInteger.Parse("247654688993873392544380234598471205121"), rand_3);
            Assert.AreEqual(BigInteger.Parse("291082758879475329976578097236212073607"), rand_4);
            Assert.AreEqual(BigInteger.Parse("247152297361212656635216876565962360375"), rand_5);

            Assert.AreNotEqual(rand_6, rand_1);
            Assert.AreNotEqual(rand_7, rand_2);
            Assert.AreNotEqual(rand_8, rand_3);
            Assert.AreNotEqual(rand_9, rand_4);
            Assert.AreNotEqual(rand_10, rand_5);
        }

        [TestMethod]
        public void TestGetRandom_WithInjectedBeacon_UsesPrf()
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            var beacon = new byte[32];
            beacon[0] = 0x42;

            using var engine = ApplicationEngine.Create(TriggerType.Application, tx, null, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            engine.SetBlockBeacon(beacon);

            var first = engine.GetRandom();
            var second = engine.GetRandom();
            Assert.AreNotEqual(first, second);
            var max32 = (BigInteger.One << 255) - 1;
            Assert.IsTrue(first >= 0 && first <= max32);
            Assert.IsTrue(second >= 0 && second <= max32);
            Assert.IsLessThanOrEqualTo(32, first.GetByteCount());
            Assert.IsLessThanOrEqualTo(32, second.GetByteCount());
            Assert.AreEqual(first, new BigInteger(RandomBeacon.Derive(beacon, TestProtocolSettings.Default.Network, tx.Hash.ToArray(), 0), isUnsigned: true));
            Assert.AreEqual(second, new BigInteger(RandomBeacon.Derive(beacon, TestProtocolSettings.Default.Network, tx.Hash.ToArray(), 1), isUnsigned: true));
            Assert.AreEqual(Convert.ToHexString(beacon), Convert.ToHexString(engine.GetBlockBeacon()));
            var copy = engine.GetBlockBeacon();
            copy[0] ^= 0xff;
            Assert.AreEqual(Convert.ToHexString(beacon), Convert.ToHexString(engine.GetBlockBeacon()));
            Assert.AreEqual(new BigInteger(RandomBeacon.Derive(beacon, TestProtocolSettings.Default.Network, tx.Hash.ToArray(), 2), isUnsigned: true), engine.GetRandom());
            Assert.ThrowsExactly<ArgumentException>(() => engine.SetBlockBeacon(new byte[31]));
        }

        [TestMethod]
        public void TestGetRandom_BeaconSet_HardforkOff_StaysOnMurmur()
        {
            var hardforks = Enum.GetValues<Hardfork>()
                .Where(hf => hf < Hardfork.HF_Huyao)
                .ToDictionary(hf => hf, _ => 0u);
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = hardforks.ToImmutableDictionary()
            };

            var tx = TestUtils.GetTransaction(UInt160.Zero);
            var beacon = new byte[32];
            beacon[0] = 0x42;

            using var engine = ApplicationEngine.Create(TriggerType.Application, tx, null, _system.GenesisBlock, settings: settings, gas: 1100_00000000);
            engine.SetBlockBeacon(beacon);

            Assert.AreEqual(BigInteger.Parse("271339657438512451304577787170704246350"), engine.GetRandom());
            Assert.AreEqual(BigInteger.Parse("98548189559099075644778613728143131367"), engine.GetRandom());
        }

        [TestMethod]
        public void TestGetRandom_Beacon_NonTransaction_UsesZeroHash()
        {
            var beacon = new byte[32];
            beacon[0] = 0x11;
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, null, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            engine.SetBlockBeacon(beacon);

            var actual = engine.GetRandom();
            var expected = new BigInteger(RandomBeacon.Derive(beacon, TestProtocolSettings.Default.Network, new byte[UInt256.Length], 0), isUnsigned: true);
            Assert.AreEqual(expected, actual);
        }

        [TestMethod]
        public void TestGetRandom_WithoutBeacon_UnchangedMurmur()
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            using var engine = ApplicationEngine.Create(TriggerType.Application, tx, null, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            Assert.AreEqual(BigInteger.Parse("271339657438512451304577787170704246350"), engine.GetRandom());
            Assert.IsEmpty(engine.GetBlockBeacon());
        }

        [TestMethod]
        public void TestGetRandom_Beacon_DifferentTxHash()
        {
            var beacon = new byte[32];
            beacon[^1] = 9;
            var tx1 = TestUtils.GetTransaction(UInt160.Zero);
            var tx2 = new Transaction
            {
                Version = 0,
                Nonce = 1,
                ValidUntilBlock = 0,
                Signers = Array.Empty<Signer>(),
                Attributes = Array.Empty<TransactionAttribute>(),
                Script = Array.Empty<byte>(),
                SystemFee = 0,
                NetworkFee = 0,
                Witnesses = Array.Empty<Witness>()
            };

            using var engine1 = ApplicationEngine.Create(TriggerType.Application, tx1, null, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            using var engine2 = ApplicationEngine.Create(TriggerType.Application, tx2, null, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            engine1.SetBlockBeacon(beacon);
            engine2.SetBlockBeacon(beacon);
            var a = engine1.GetRandom();
            var b = engine2.GetRandom();
            Assert.AreNotEqual(a, b);
            var max32 = (BigInteger.One << 255) - 1;
            Assert.IsTrue(a >= 0 && a <= max32);
            Assert.IsTrue(b >= 0 && b <= max32);
            Assert.IsLessThanOrEqualTo(32, a.GetByteCount());
            Assert.IsLessThanOrEqualTo(32, b.GetByteCount());
        }

        [TestMethod]
        public void TestInvalidUtf8LogMessage()
        {
            var tx_1 = TestUtils.GetTransaction(UInt160.Zero);
            using var engine = ApplicationEngine.Create(TriggerType.Application, tx_1, null, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            var msg = new byte[]
            {
                68, 216, 160, 6, 89, 102, 86, 72, 37, 15, 132, 45, 76, 221, 170, 21, 128, 51, 34, 168, 205, 56, 10, 228, 51, 114, 4, 218, 245, 155, 172, 132
            };
            Assert.ThrowsExactly<ArgumentException>(() => engine.RuntimeLog(msg));
        }

        [TestMethod]
        public void FeeConsumed_ExcessiveFee_DoesNotOverflow()
        {
            var snapshot = _snapshotCache.CloneCache();
            const long gas = 100_000_000;

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, gas: gas);
            var feeConsumedField = typeof(ApplicationEngine).GetField("_feeConsumed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            feeConsumedField.SetValue(engine, BigInteger.Parse("92233720368547758080000000000000"));

            Assert.AreEqual(gas, engine.FeeConsumed);

            var executed = new Blockchain.ApplicationExecuted(engine);
            Assert.AreEqual(gas, executed.GasConsumed);
        }

        [TestMethod]
        public void GasLeft_AfterInsufficientGas_ReturnsZero()
        {
            var snapshot = _snapshotCache.CloneCache();
            const long gas = 100_000;

            using var script = new ScriptBuilder();
            script.EmitPush(gas + 1);
            script.EmitSysCall(ApplicationEngine.System_Runtime_BurnGas);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, gas: gas);
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.FAULT, engine.Execute());

            Assert.AreEqual(0L, engine.GasLeft);
        }

        [TestMethod]
        public void FeeConsumed_InsufficientGas_DoesNotCapInternalFee()
        {
            var snapshot = _snapshotCache.CloneCache();
            const long gas = 10_000;

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, gas: gas);
            var excessFee = (BigInteger)gas * ApplicationEngine.FeeFactor + 1;
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFee(excessFee, false));
            Assert.AreEqual("Insufficient GAS.", exception.Message);

            var feeConsumedField = typeof(ApplicationEngine).GetField("_feeConsumed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Assert.AreEqual(excessFee * ApplicationEngine.OpcodePriceMultiplier, (BigInteger)feeConsumedField.GetValue(engine)!);
            Assert.AreEqual(gas + 1, engine.FeeConsumed);
        }
    }
}
