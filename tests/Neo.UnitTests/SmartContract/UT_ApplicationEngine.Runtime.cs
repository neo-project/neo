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
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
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

        private static ContractState CreateNotificationContract(ContractParameterType type) =>
            new()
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
                                        Type = type
                                    }
                                }
                            }
                        }
                    },
                    Permissions = [],
                    Trusts = WildcardContainer<ContractPermissionDescriptor>.CreateWildcard()
                }
            };

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void NotificationSizeIncludesTypeAndLengthPrefixes(bool legacy)
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Basilisk, legacy ? 1u : 0u)
            };
            // Array type and count, ByteString type and a three-byte length prefix.
            const int payloadSize = ApplicationEngine.MaxNotificationSize - 6;
            foreach (int size in new[] { payloadSize, payloadSize + 1 })
            {
                using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshotCache.CloneCache(),
                    _system.GenesisBlock, settings);
                using var script = new ScriptBuilder();
                script.EmitPush(new byte[size]).Emit(OpCode.PUSH1).Emit(OpCode.PACK);
                script.EmitPush("e1").EmitSysCall(ApplicationEngine.System_Runtime_Notify);
                engine.LoadScript(script.ToArray()).GetState<ExecutionContextState>().Contract =
                    CreateNotificationContract(ContractParameterType.ByteArray);
                Assert.AreEqual(!legacy, engine.IsHardforkEnabled(Hardfork.HF_Basilisk));
                Assert.AreEqual(size == payloadSize ? VMState.HALT : VMState.FAULT, engine.Execute());
                if (size == payloadSize)
                    Assert.HasCount(1, engine.Notifications);
                else
                    Assert.IsInstanceOfType<InvalidOperationException>(engine.FaultException.GetBaseException());
            }
        }

        [TestMethod]
        public void TestNotSupportedNotification()
        {
            var snapshot = _snapshotCache.CloneCache();
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, _system.GenesisBlock, settings: TestProtocolSettings.Default, gas: 1100_00000000);
            engine.LoadScript(Array.Empty<byte>());
            engine.CurrentContext.GetState<ExecutionContextState>().Contract = CreateNotificationContract(ContractParameterType.Array);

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
        [DataRow(false)]
        [DataRow(true)]
        public void RuntimeLogAcceptsUtf8WithOrWithoutSubscriber(bool subscribe)
        {
            const string text = "Neo \u20ac \U0001F680";
            using var script = new ScriptBuilder();
            script.EmitPush(text).EmitSysCall(ApplicationEngine.System_Runtime_Log);
            using var engine = TestEngineRunner.CreateWithScript(_snapshotCache, script.ToArray());
            string message = null;
            if (subscribe)
                engine.Log += (_, args) => message = args.Message;

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.AreEqual(subscribe ? text : null, message);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void RuntimeLogRejectsTruncatedUtf8(bool subscribe)
        {
            using var script = new ScriptBuilder();
            script.EmitPush(new byte[] { 0xe2, 0x82 }).EmitSysCall(ApplicationEngine.System_Runtime_Log);
            using var engine = TestEngineRunner.CreateWithScript(_snapshotCache, script.ToArray());
            bool delivered = false;
            if (subscribe)
                engine.Log += (_, _) => delivered = true;

            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.IsFalse(delivered);
            Assert.Contains("Invalid UTF-8 sequence", engine.FaultException.GetBaseException().Message);
        }

        [TestMethod]
        public void RuntimeLogWithoutSubscriberAcceptsMaximumSize()
        {
            using var script = new ScriptBuilder();
            script.EmitPush(new byte[ApplicationEngine.MaxNotificationSize]).EmitSysCall(ApplicationEngine.System_Runtime_Log);
            using var engine = TestEngineRunner.CreateWithScript(_snapshotCache, script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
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
            var fee = ((BigInteger)long.MaxValue + 1) * ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier;
            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(fee, false));
            Assert.AreEqual("Insufficient GAS.", exception.Message);

            Assert.AreEqual(ApplicationEngine.MaxGas + 1, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);

            var executed = new Blockchain.ApplicationExecuted(engine);
            Assert.AreEqual(ApplicationEngine.MaxGas + 1, executed.GasConsumed);

            // Repeated charges after saturation keep throwing without overflow.
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(1, false));
            Assert.AreEqual(ApplicationEngine.MaxGas + 1, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);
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

            Assert.AreEqual(gas + 1, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);

            // The excess was exactly one picoGAS. Complete the datoshi, then cross the rounding boundary.
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFee(ApplicationEngine.FeeFactor - 1, false));
            Assert.AreEqual(gas + 1, engine.FeeConsumed);
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(1, false));
            Assert.AreEqual(gas + 2, engine.FeeConsumed);
        }

        private ApplicationEngine CreateFeeEngine(bool huyao, long gas)
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, huyao ? 0u : uint.MaxValue)
            };
            // Use a pre-Iara snapshot so legacy budgets can exceed MaxGas.
            return ApplicationEngine.Create(TriggerType.Application, null, _snapshotCache.CloneCache(), _system.GenesisBlock, settings, gas);
        }

        [TestMethod]
        public void Iara_CapsGasBudgetWithoutSnapshot()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, null, gas: ApplicationEngine.MaxGas + 1);
            Assert.AreEqual(ApplicationEngine.MaxGas, engine.GasLeft);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void InstructionFees_MaxGasBudgetExactAndExcess(bool huyao)
        {
            using var engine = CreateFeeEngine(huyao, ApplicationEngine.MaxGas);
            var unit = ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier;
            // NOP costs one execution fee factor on both sides of Huyao.
            var nopCost = engine.ExecFeePicoFactor * ApplicationEngine.OpcodePriceMultiplier;
            engine.AddFemtoGas((BigInteger)ApplicationEngine.MaxGas * unit - nopCost, false);

            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(ApplicationEngine.MaxGas, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);

            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(1, false));
            Assert.AreEqual("Insufficient GAS.", exception.Message);
            Assert.AreEqual(ApplicationEngine.MaxGas + 1, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);
        }

        [TestMethod]
        public void AddFemtoGas_SaturatesOnUInt64OverflowAndWideBigInteger()
        {
            var unit = ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier;

            using (var engine = CreateFeeEngine(true, ApplicationEngine.MaxGas))
            {
                engine.AddFemtoGas((BigInteger)ApplicationEngine.MaxGas * unit, false);
                Assert.AreEqual(ApplicationEngine.MaxGas, engine.FeeConsumed);
                Assert.AreEqual(0L, engine.GasLeft);

                var exception = Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(ulong.MaxValue, false));
                Assert.AreEqual("Insufficient GAS.", exception.Message);
                Assert.AreEqual(ApplicationEngine.MaxGas + 1, engine.FeeConsumed);
                Assert.AreEqual(0L, engine.GasLeft);

                Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(ulong.MaxValue, false));
                Assert.AreEqual(ApplicationEngine.MaxGas + 1, engine.FeeConsumed);
                Assert.AreEqual(0L, engine.GasLeft);
            }

            using (var engine = CreateFeeEngine(true, 100))
            {
                var exception = Assert.ThrowsExactly<InvalidOperationException>(
                    () => engine.AddFemtoGas((BigInteger)ulong.MaxValue + 1, false));
                Assert.AreEqual("Insufficient GAS.", exception.Message);
                Assert.AreEqual(ApplicationEngine.MaxGas + 1, engine.FeeConsumed);
                Assert.AreEqual(0L, engine.GasLeft);
            }
        }

        [TestMethod]
        public void AddFemtoGas_ZeroBudgetAllowsZeroChargeAndRejectsPositive()
        {
            using var engine = CreateFeeEngine(true, 0);
            Assert.AreEqual(0L, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);

            engine.AddFemtoGas(0, false);
            Assert.AreEqual(0L, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);

            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(1, false));
            Assert.AreEqual("Insufficient GAS.", exception.Message);
            Assert.AreEqual(1L, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);
        }

        [TestMethod]
        [DataRow(-1L)]
        [DataRow(long.MinValue)]
        public void AddFemtoGas_NegativeBudgetAlwaysFaults(long gas)
        {
            using var engine = CreateFeeEngine(true, gas);
            Assert.AreEqual(0L, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);

            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(0, false));
            Assert.AreEqual("Insufficient GAS.", exception.Message);
            Assert.AreEqual(0L, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);

            exception = Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(1, false));
            Assert.AreEqual("Insufficient GAS.", exception.Message);
            Assert.AreEqual(1L, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public void InstructionFees_RespectExactBudget(bool huyao, bool excess)
        {
            const long gas = 31;
            using var engine = CreateFeeEngine(huyao, gas);
            engine.AddFee(1, true);
            if (excess) engine.AddFemtoGas(1, false);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            Assert.AreEqual(excess ? VMState.FAULT : VMState.HALT, engine.Execute());
            Assert.AreEqual(excess ? gas + 1 : gas, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);
        }

        [TestMethod]
        [DoNotParallelize]
        [DataRow((long)uint.MaxValue)]
        [DataRow((long)uint.MaxValue + 1)]
        [DataRow(1L << 35)]
        public void InstructionFees_LargeOpCodePriceIsChargedExactly(long price)
        {
            // uint.MaxValue is the largest price the ulong product accepts; larger prices fall back to AddFee.
            const byte nop = (byte)OpCode.NOP;
            long original = ApplicationEngine.OpCodePriceTable[nop];
            using var engine = CreateFeeEngine(false, ApplicationEngine.MaxGas);
            // The price is read when the instruction executes, not when the engine is created.
            ApplicationEngine.OpCodePriceTable[nop] = price;
            try
            {
                engine.LoadScript(new byte[] { (byte)OpCode.NOP });
                Assert.AreEqual(VMState.HALT, engine.Execute());
            }
            finally
            {
                ApplicationEngine.OpCodePriceTable[nop] = original;
            }

            var unit = ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier;
            var total = (BigInteger)price * engine.ExecFeePicoFactor * ApplicationEngine.OpcodePriceMultiplier;
            var expected = (long)((total + unit - 1) / unit);
            Assert.AreEqual(expected, engine.FeeConsumed);
            Assert.AreEqual(ApplicationEngine.MaxGas - expected, engine.GasLeft);
        }

        [TestMethod]
        [DoNotParallelize]
        public void InstructionFees_NegativeOpCodePriceStillFaults()
        {
            const byte nop = (byte)OpCode.NOP;
            long original = ApplicationEngine.OpCodePriceTable[nop];
            using var engine = CreateFeeEngine(false, 100);
            ApplicationEngine.OpCodePriceTable[nop] = -1;
            try
            {
                engine.LoadScript(new byte[] { (byte)OpCode.NOP });
                Assert.AreEqual(VMState.FAULT, engine.Execute());
            }
            finally
            {
                ApplicationEngine.OpCodePriceTable[nop] = original;
            }

            Assert.AreEqual("AddFemtoGas can't be negative.", engine.FaultException.Message);
            Assert.AreEqual(0L, engine.FeeConsumed);
            Assert.AreEqual(100L, engine.GasLeft);
        }

        [TestMethod]
        [DataRow(0, VMState.HALT)]
        [DataRow(-1, VMState.FAULT)]
        public void InstructionFees_NonPositiveExecFeeFactorSkipsFastPath(int storedFactor, VMState expected)
        {
            // Policy rejects a non-positive execution fee factor, so write it to storage directly.
            var snapshot = _snapshotCache.CloneCache();
            snapshot.GetAndChange(StorageKey.Create(NativeContract.Policy.Id, 18))!.Set(storedFactor);
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, uint.MaxValue)
            };

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: settings, gas: 100);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP, (byte)OpCode.NOP });
            Assert.AreEqual(expected, engine.Execute());
            if (expected == VMState.FAULT)
                Assert.AreEqual("AddFemtoGas can't be negative.", engine.FaultException!.Message);
            else
                Assert.IsNull(engine.FaultException);
            Assert.AreEqual(0L, engine.FeeConsumed);
            Assert.AreEqual(100L, engine.GasLeft);
        }

        [TestMethod]
        public void InstructionFees_NegativeDynamicPriceStillFaults()
        {
            var snapshot = _snapshotCache.CloneCache();
            var prices = new DynamicPriceTable(new Dictionary<OpCode, DynamicPriceTable.PriceFunc>
            {
                [OpCode.NOP] = _ => -1
            });
            using var engine = new CustomPriceEngine(snapshot, prices);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.IsInstanceOfType<InvalidOperationException>(engine.FaultException);
            Assert.AreEqual("AddFemtoGas can't be negative.", engine.FaultException.Message);
            Assert.AreEqual(0L, engine.FeeConsumed);
            Assert.AreEqual(ApplicationEngine.TestModeGas, engine.GasLeft);
        }

        [TestMethod]
        [DataRow(null, true)]
        [DataRow(2u, false)]
        [DataRow(1u, true)]
        [DataRow(0u, true)]
        public void GasBudgetAcrossIaraAndWithoutSnapshot(uint? activationOffset, bool capped)
        {
            var snapshot = activationOffset.HasValue ? _snapshotCache.CloneCache() : null;
            if (snapshot is not null)
            {
                var activation = NativeContract.Ledger.CurrentIndex(snapshot) + activationOffset.Value;
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(activation));
            }

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                settings: TestProtocolSettings.Default, gas: ApplicationEngine.MaxGas + 1000);
            Assert.AreEqual(capped ? ApplicationEngine.MaxGas : ApplicationEngine.MaxGas + 1000, engine.GasLeft);

            var unit = ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier;
            engine.AddFemtoGas((BigInteger)ApplicationEngine.MaxGas * unit, false);
            Assert.AreEqual(ApplicationEngine.MaxGas, engine.FeeConsumed);
            Assert.AreEqual(capped ? 0L : 1000L, engine.GasLeft);

            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            Assert.AreEqual(capped ? VMState.FAULT : VMState.HALT, engine.Execute());
            if (capped) Assert.AreEqual("Insufficient GAS.", engine.FaultException.Message);
            // A NOP costs 30 datoshi. Only the capped engine saturates on this charge.
            Assert.AreEqual(ApplicationEngine.MaxGas + (capped ? 1 : 30), engine.FeeConsumed);
            Assert.AreEqual(capped ? 0L : 970L, engine.GasLeft);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void LegacyBudgetPreservesChargesBeyondUInt64(bool huyao)
        {
            const long gas = ApplicationEngine.MaxGas + 1000;
            using var engine = CreateFeeEngine(huyao, gas);
            var unit = ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier;
            engine.AddFemtoGas(ulong.MaxValue, false);
            Assert.AreEqual(ApplicationEngine.MaxGas + 1, engine.FeeConsumed);
            Assert.AreEqual(999L, engine.GasLeft);

            var nopCost = engine.ExecFeePicoFactor * ApplicationEngine.OpcodePriceMultiplier;
            engine.AddFemtoGas(gas * unit - ulong.MaxValue - nopCost, false);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual(gas, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(1, false));
            Assert.AreEqual(gas + 1, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);
        }

        [TestMethod]
        public void LegacyBudgetAcceptsSingleWideCharge()
        {
            using var engine = CreateFeeEngine(true, long.MaxValue);
            engine.AddFee(long.MaxValue, true);
            Assert.AreEqual(long.MaxValue, engine.FeeConsumed);
            Assert.AreEqual(0L, engine.GasLeft);
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFemtoGas(1, false));
            Assert.AreEqual(long.MaxValue, engine.FeeConsumed);
        }

        [TestMethod]
        public void OpcodeV1PriceChecksOperandsAndUnsignedProduct()
        {
            var prices = new DynamicPriceTable(new Dictionary<OpCode, DynamicPriceTable.PriceFunc>
            {
                [OpCode.NOP] = _ => -1,
                [OpCode.PUSH0] = _ => 0,
                [OpCode.PUSH1] = _ => 2,
                [OpCode.PUSH2] = _ => 4
            });
            using var engine = new CustomPriceEngine(_snapshotCache.CloneCache(), prices);
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.GetOpcodeV1Price(-1, OpCode.PUSH0, default));
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.GetOpcodeV1Price(0, OpCode.NOP, default));
            Assert.AreEqual(1UL << 63, engine.GetOpcodeV1Price(1L << 62, OpCode.PUSH1, default));
            Assert.ThrowsExactly<OverflowException>(() => engine.OpcodeV1(1L << 62, OpCode.PUSH1, default));
            // A signed multiplication would wrap 2^64 + 4 to a positive price.
            Assert.ThrowsExactly<OverflowException>(() => engine.GetOpcodeV1Price((1L << 62) + 1, OpCode.PUSH2, default));
        }

        [TestMethod]
        public void GetRandom_MixesBlockNonceInLittleEndian()
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            var block = new Block
            {
                Header = new Header
                {
                    PrevHash = UInt256.Zero,
                    MerkleRoot = tx.Hash,
                    Nonce = 0x0102030405060708UL,
                    NextConsensus = UInt160.Zero,
                    Witness = Witness.Empty
                },
                Transactions = [tx]
            };

            byte[] expectedNonce = tx.Hash.GetSpan()[..16].ToArray();
            ReadOnlySpan<byte> nonceBytes = [8, 7, 6, 5, 4, 3, 2, 1];
            for (int i = 0; i < nonceBytes.Length; i++)
                expectedNonce[i] ^= nonceBytes[i];
            var expected = new BigInteger(Neo.Cryptography.Helper.Murmur128(expectedNonce, TestProtocolSettings.Default.Network), isUnsigned: true);

            using var engine = ApplicationEngine.Create(TriggerType.Application, tx, _snapshotCache.CloneCache(),
                block, settings: TestProtocolSettings.Default);
            Assert.AreEqual(expected, engine.GetRandom());
        }
    }
}
