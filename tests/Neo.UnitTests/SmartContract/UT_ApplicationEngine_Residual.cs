// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine_Residual.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using Neo.Wallets;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_ApplicationEngine_Residual
    {
        private static readonly byte[] Nop = [(byte)OpCode.NOP];
        private static readonly byte[] Ret = [(byte)OpCode.RET];
        private static readonly byte[] Push1Ret = [(byte)OpCode.PUSH1, (byte)OpCode.RET];

        private DataCache _snapshot;

        [TestInitialize]
        public void Setup()
        {
            _snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
        }

        [TestMethod]
        public void Convert_ReadOnlyMemoryArray_ReusesByteStringAndBufferStorage()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            byte[] bytes = [1, 2, 3];
            var byteString = new ByteString(bytes);
            var buffer = new Neo.VM.Types.Buffer(new byte[] { 4, 5, 6 });
            var items = new Neo.VM.Types.Array { byteString, buffer };

            var descriptor = new InteropParameterDescriptor(typeof(ReadOnlyMemory<byte>[]));
            var converted = (ReadOnlyMemory<byte>[])engine.Convert(items, descriptor)!;

            Assert.AreEqual(2, converted.Length);
            Assert.IsTrue(MemoryMarshal.TryGetArray(converted[0], out var byteStringStorage));
            Assert.AreSame(bytes, byteStringStorage.Array);
            Assert.IsTrue(MemoryMarshal.TryGetArray(converted[1], out var bufferStorage));
            Assert.IsTrue(MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)buffer.InnerBuffer, out var originalBufferStorage));
            Assert.AreSame(originalBufferStorage.Array, bufferStorage.Array);
        }

        [TestMethod]
        public void Convert_ReadOnlyMemory_RejectsNullAndOtherStackItemTypes()
        {
            var descriptor = new InteropParameterDescriptor(typeof(ReadOnlyMemory<byte>));
            Assert.ThrowsExactly<InvalidCastException>(() => descriptor.Converter(new Neo.VM.Types.Array()));
            Assert.ThrowsExactly<NullReferenceException>(() => descriptor.Converter(StackItem.Null));
            Assert.ThrowsExactly<NullReferenceException>(() => descriptor.Converter(null!));
        }

        [TestMethod]
        public void Convert_ReadOnlyMemory_EmptyPrimitiveMemoryRemainsEmpty()
        {
            var memory = new InteropParameterDescriptor(typeof(ReadOnlyMemory<byte>));
            var bytes = new InteropParameterDescriptor(typeof(byte[]));

            foreach (PrimitiveType primitive in new PrimitiveType[]
            {
                new ByteString(System.Array.Empty<byte>()),
                (Integer)0
            })
            {
                Assert.IsTrue(((ReadOnlyMemory<byte>)memory.Converter(primitive)!).IsEmpty);
                Assert.HasCount(0, (byte[])bytes.Converter(primitive)!);
            }
        }

        [TestMethod]
        public void Convert_ReadOnlyMemory_RejectsNullForAffectedSyscalls()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            (InteropDescriptor Service, int MemoryParameters)[] services =
            [
                (ApplicationEngine.System_Crypto_CheckSig, 2),
                (ApplicationEngine.System_Crypto_CheckMultisig, 2),
                (ApplicationEngine.System_Contract_CreateStandardAccount, 1),
                (ApplicationEngine.System_Contract_CreateMultisigAccount, 1)
            ];

            foreach (var (service, expectedMemoryParameters) in services)
            {
                int memoryParameters = 0;
                foreach (var parameter in service.Parameters)
                {
                    if (parameter.Type != typeof(ReadOnlyMemory<byte>) &&
                        parameter.Type != typeof(ReadOnlyMemory<byte>[]))
                        continue;

                    memoryParameters++;
                    Assert.IsFalse(parameter.IsNullable, $"{service.Name}: {parameter.Name}");
                    Assert.ThrowsExactly<InvalidOperationException>(() => engine.Convert(StackItem.Null, parameter));

                    if (parameter.IsArray)
                    {
                        Assert.IsFalse(parameter.IsElementNullable, $"{service.Name}: {parameter.Name}");
                        var items = new Neo.VM.Types.Array { StackItem.Null };
                        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Convert(items, parameter));
                    }
                }

                Assert.AreEqual(expectedMemoryParameters, memoryParameters, service.Name);
            }

            // These converters returned null before the syscall nullability check.
            foreach (var type in new[] { typeof(byte[]), typeof(ECPoint) })
            {
                var legacy = new InteropParameterDescriptor(type);
                Assert.IsNull(legacy.Converter(StackItem.Null));
                Assert.ThrowsExactly<InvalidOperationException>(() => engine.Convert(StackItem.Null, legacy));
            }
        }

        [TestMethod]
        public void CheckSignatures_BeforeGorgon_UsesReadOnlyMemoryParameters()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks
                    .SetItem(Hardfork.HF_Gorgon, uint.MaxValue)
                    .SetItem(Hardfork.HF_Huyao, uint.MaxValue)
            };
            var transaction = TestEngineRunner.EmptyTx(UInt160.Zero);
            using var engine = TestEngineRunner.Create(_snapshot, transaction, settings: settings);
            engine.LoadScript(Nop);

            byte[] privateKey1 = new byte[32];
            privateKey1[0] = 1;
            byte[] privateKey2 = new byte[32];
            privateKey2[0] = 2;
            var key1 = new KeyPair(privateKey1);
            var key2 = new KeyPair(privateKey2);
            var message = transaction.GetSignData(settings.Network);
            ReadOnlyMemory<byte> signature1 = Crypto.Sign(message, key1);
            ReadOnlyMemory<byte> signature2 = Crypto.Sign(message, key2);
            ReadOnlyMemory<byte> publicKey1 = key1.PublicKey.EncodePoint(true);
            ReadOnlyMemory<byte> publicKey2 = key2.PublicKey.EncodePoint(true);

            Assert.IsTrue(engine.CheckSig(publicKey1, signature1));
            Assert.IsFalse(engine.CheckSig(publicKey2, signature1));
            Assert.IsTrue(engine.CheckMultisig([publicKey1, publicKey2], [signature1, signature2]));
            Assert.IsFalse(engine.CheckMultisig([publicKey2, publicKey1], [signature1, signature2]));
        }

        [TestMethod]
        public void AddFee_Negative_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFee(-1, false));
        }

        [TestMethod]
        public void AddFee_WithoutFactor_IncreasesFeeConsumed()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop, gas: 100_0000_0000);
            var before = engine.FeeConsumed;
            engine.AddFee(1000, applyFactor: false);
            Assert.IsTrue(engine.FeeConsumed > before);
        }

        [TestMethod]
        public void AddFee_ExceedsLimit_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop, gas: 10);
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.AddFee(1_00000000, applyFactor: true));
        }

        [TestMethod]
        public void Throw_SetsFaultException()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            engine.Throw(new InvalidOperationException("boom"));
            Assert.IsNotNull(engine.FaultException);
            Assert.IsInstanceOfType<InvalidOperationException>(engine.FaultException);
        }

        [TestMethod]
        public void GasLeft_TracksFees()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop, gas: 1_00000000);
            Assert.IsTrue(engine.GasLeft > 0);
            var leftBefore = engine.GasLeft;
            engine.AddFee(1000, false);
            Assert.IsTrue(engine.GasLeft < leftBefore);
            Assert.IsTrue(engine.FeeConsumed > 0);
        }

        [TestMethod]
        public void GetState_SetState_RoundTrip()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            Assert.IsNull(engine.GetState<string>());
            engine.SetState("hello");
            Assert.AreEqual("hello", engine.GetState<string>());

            var bag = new List<int> { 42 };
            engine.SetState(bag);
            Assert.AreSame(bag, engine.GetState<List<int>>());
        }

        [TestMethod]
        public void Notifications_StartsEmpty()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            Assert.IsEmpty(engine.Notifications);
        }

        [TestMethod]
        public void SnapshotCache_IsAvailable()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            Assert.IsNotNull(engine.SnapshotCache);
        }

        [TestMethod]
        public void CurrentScriptHash_MatchesLoadedScript()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Ret);
            Assert.IsNotNull(engine.CurrentScriptHash);
            Assert.IsNotNull(engine.EntryScriptHash);
            Assert.AreEqual(engine.EntryScriptHash, engine.CurrentScriptHash);
        }

        [TestMethod]
        public void IsHardforkEnabled_MatchesCombinedHardforkRules()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            var index = NativeContract.Ledger.CurrentIndex(_snapshot);
            foreach (Hardfork hf in Enum.GetValues<Hardfork>())
            {
                // Engine uses PolicyContract combined rules (config-managed + on-chain Policy).
                Assert.AreEqual(
                    PolicyContract.IsHardforkEnabled(TestProtocolSettings.Default, _snapshot, hf, index),
                    engine.IsHardforkEnabled(hf));
            }
        }

        [TestMethod]
        public void ComposeJumpTables_AreNonNull()
        {
            Assert.IsNotNull(ApplicationEngine.ComposeNotGorgonJumpTable());
        }

        [TestMethod]
        public void Run_ExecutesSimpleScript()
        {
            using var engine = ApplicationEngine.Run(Push1Ret, _snapshot,
                settings: TestProtocolSettings.Default, gas: 100_0000_0000);
            Assert.AreEqual(VMState.HALT, engine.State);
            Assert.AreEqual(1, engine.ResultStack.Count);
            Assert.AreEqual(1, (int)engine.ResultStack.Peek().GetInteger());
        }

        [TestMethod]
        public void LoadContract_NativeSymbol_Succeeds()
        {
            using var engine = TestEngineRunner.Create(_snapshot, gas: 100_0000_0000);
            var contract = NativeContract.ContractManagement.GetContract(_snapshot, NativeContract.NEO.Hash);
            Assert.IsNotNull(contract);
            var method = contract.Manifest.Abi.GetMethod("symbol", 0);
            Assert.IsNotNull(method);
            var context = engine.LoadContract(contract, method, CallFlags.ReadOnly);
            Assert.AreEqual(ExecutionContextCallType.NativeContract, context.GetState<ExecutionContextState>().CallType);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.AreEqual("NEO", engine.ResultStack.Pop().GetString());
        }

        [TestMethod]
        public void Convert_PrimitiveTypes_ToStackItems()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            Assert.AreEqual(StackItem.Null, engine.Convert(null));
            Assert.IsTrue(engine.Convert(true).GetBoolean());
            Assert.AreEqual(5, (int)engine.Convert((byte)5).GetInteger());
            Assert.AreEqual(7, (int)engine.Convert(7).GetInteger());
            Assert.AreEqual(new BigInteger(9), engine.Convert(9L).GetInteger());
            Assert.AreEqual("hi", engine.Convert("hi").GetString());
            Assert.AreEqual(UInt160.Zero, new UInt160(engine.Convert(UInt160.Zero).GetSpan()));
        }

        [TestMethod]
        public void ValidateCallFlags_MissingFlag_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            engine.LoadScript(new Script(Nop), configureState: s => s.CallFlags = CallFlags.ReadOnly);
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                engine.ValidateCallFlags(CallFlags.WriteStates));
        }

        [TestMethod]
        public void Create_WithPersistingBlock_PreservesBlockAndTrigger()
        {
            var block = new Block
            {
                Header = new Header
                {
                    Index = 0,
                    Timestamp = 0,
                    Nonce = 0,
                    NextConsensus = UInt160.Zero,
                    PrevHash = UInt256.Zero,
                    MerkleRoot = UInt256.Zero,
                    Witness = Witness.Empty
                },
                Transactions = []
            };

            using var engine = ApplicationEngine.Create(
                TriggerType.Application,
                null,
                _snapshot,
                persistingBlock: block,
                settings: TestProtocolSettings.Default,
                gas: 100_0000_0000);

            Assert.AreSame(block, engine.PersistingBlock);
            Assert.AreEqual(TriggerType.Application, engine.Trigger);
        }

        [TestMethod]
        public void Services_Dictionary_IsPopulated()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, Nop);
            Assert.IsTrue(ApplicationEngine.Services.Count > 0);
        }
    }
}
