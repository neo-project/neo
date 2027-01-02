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
using Neo.Network.P2P.Payloads.Conditions;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Numerics;
using System.Text;
using Array = System.Array;
using Buffer = Neo.VM.Types.Buffer;

namespace Neo.UnitTests.SmartContract
{
    public partial class UT_ApplicationEngine
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void GroupConditions_ReuseCachedContractState(bool checkCaller)
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshotCache.CloneCache(),
                _system.GenesisBlock, TestProtocolSettings.Default);
            var contract = TestUtils.GetContract([(byte)OpCode.RET]);
            var context = engine.LoadScript(contract.Script);
            if (checkCaller)
                engine.LoadScript(new byte[] { (byte)OpCode.NOP }, configureState: state => state.CallingContext = context);

            var point = NativeContract.NEO.GetCommittee(engine.SnapshotCache)[0];
            WitnessCondition condition = checkCaller
                ? new CalledByGroupCondition { Group = point }
                : new GroupCondition { Group = point };
            var original = new StorageItem(contract).Value;
            contract.Manifest.Groups = [new ContractGroup { PubKey = point, Signature = new byte[64] }];
            var key = NativeContract.ContractManagement.CreateStorageKey(8, contract.Hash);
            var item = new StorageItem { Value = new StorageItem(contract).Value };
            engine.SnapshotCache.Add(key, item);

            Assert.IsTrue(condition.Match(engine));
            var cached = item.GetCachedInteroperable<ContractState>();
            Assert.IsNotNull(cached);
            Assert.IsTrue(condition.Match(engine));
            Assert.AreSame(cached, item.GetCachedInteroperable<ContractState>());

            item.Value = original;
            Assert.IsFalse(condition.Match(engine));
        }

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

        [TestMethod]
        public void Iara_CapsGasBudgetWithoutSnapshot()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, null, gas: ApplicationEngine.MaxGas + 1);
            Assert.AreEqual(ApplicationEngine.MaxGas, engine.GasLeft);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Iara_CapsGasBudgetAndFaultsOnExcess(bool iara)
        {
            var snapshot = _snapshotCache.CloneCache();
            if (iara)
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                settings: TestProtocolSettings.Default, gas: ApplicationEngine.MaxGas + 1000);
            Assert.AreEqual(iara ? ApplicationEngine.MaxGas : ApplicationEngine.MaxGas + 1000, engine.GasLeft);

            var unit = ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier;
            engine.AddFemtoGas((BigInteger)ApplicationEngine.MaxGas * unit, false);
            engine.LoadScript(new byte[] { (byte)OpCode.NOP });
            Assert.AreEqual(iara ? VMState.FAULT : VMState.HALT, engine.Execute());
            if (iara) Assert.AreEqual("Insufficient GAS.", engine.FaultException.Message);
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
