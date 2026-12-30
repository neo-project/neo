// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine_Storage_Coverage.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Linq;
using System.Text;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_ApplicationEngine_Storage_Coverage
    {
        private DataCache _snapshot;

        [TestInitialize]
        public void Setup()
        {
            _snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
        }

        [TestMethod]
        public void GetStorageContext_WithoutDeployedContract_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP });
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.GetStorageContext());
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.GetReadOnlyContext());
        }

        [TestMethod]
        public void StorageContexts_ReadIdWithoutLoadingContractState()
        {
            var contract = TestUtils.GetContract();
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, contract.Script);
            var key = NativeContract.ContractManagement.CreateStorageKey(8, contract.Hash);
            var item = new StorageItem(BinarySerializer.Serialize(contract.ToStackItem(), ExecutionEngineLimits.Default));
            engine.SnapshotCache.Add(key, item);

            Assert.AreEqual(contract.Id, engine.GetStorageContext().Id);
            Assert.AreEqual(contract.Id, engine.GetReadOnlyContext().Id);
            Assert.IsNull(item.GetCachedInteroperable<ContractState>());
        }

        [TestMethod]
        public void AsReadOnly_MarksContextReadOnly()
        {
            var ctx = new StorageContext { Id = 1, IsReadOnly = false };
            var ro = ApplicationEngine.AsReadOnly(ctx);
            Assert.IsTrue(ro.IsReadOnly);
            Assert.AreEqual(1, ro.Id);

            var already = new StorageContext { Id = 2, IsReadOnly = true };
            Assert.IsTrue(ApplicationEngine.AsReadOnly(already).IsReadOnly);
        }

        [TestMethod]
        public void Put_ReadOnlyContext_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP }, gas: 100_0000_0000);
            var ctx = new StorageContext { Id = -1, IsReadOnly = true };
            Assert.ThrowsExactly<ArgumentException>(() => engine.Put(ctx, [1], [2]));
        }

        [TestMethod]
        public void Put_KeyOrValueTooLarge_Throws()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP }, gas: 100_0000_0000);
            var ctx = new StorageContext { Id = -1, IsReadOnly = false };
            var bigKey = new byte[ApplicationEngine.MaxStorageKeySize + 1];
            Assert.ThrowsExactly<ArgumentException>(() => engine.Put(ctx, bigKey, [1]));

            var bigValue = new byte[ApplicationEngine.MaxStorageValueSize + 1];
            Assert.ThrowsExactly<ArgumentException>(() => engine.Put(ctx, [1], bigValue));
        }

        [TestMethod]
        public void Put_ValueSizeLimit_FollowsIara()
        {
            // Before Iara a value may not exceed MaxStorageValueSize.
            using (var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP }, gas: 1000_0000_0000))
            {
                var ctx = new StorageContext { Id = -1, IsReadOnly = false };
                Assert.ThrowsExactly<ArgumentException>(() =>
                    engine.Put(ctx, [1], new byte[ApplicationEngine.MaxStorageValueSize + 1]));
            }

            // From Iara a value may be as large as MaxStorageValueSizeFromIara, and one byte more is rejected.
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            snapshot.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(0u));
            using (var engine = TestEngineRunner.Create(snapshot, gas: 1000_0000_0000))
            {
                var ctx = new StorageContext { Id = -1, IsReadOnly = false };
                Assert.IsTrue(engine.IsHardforkEnabled(Hardfork.HF_Iara));
                engine.Put(ctx, [1], new byte[ApplicationEngine.MaxStorageValueSizeFromIara]);
                Assert.ThrowsExactly<ArgumentException>(() =>
                    engine.Put(ctx, [2], new byte[ApplicationEngine.MaxStorageValueSizeFromIara + 1]));
            }
        }

        [TestMethod]
        public void Put_Get_Delete_RoundTrip()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP }, gas: 100_0000_0000);
            var ctx = new StorageContext { Id = -1, IsReadOnly = false };
            engine.Put(ctx, [0xAB], [1, 2, 3]);
            var value = engine.Get(ctx, [0xAB]);
            Assert.IsTrue(value.HasValue);
            Assert.IsTrue(new byte[] { 1, 2, 3 }.AsSpan().SequenceEqual(value.Value.Span));

            engine.Delete(ctx, [0xAB]);
            Assert.IsFalse(engine.Get(ctx, [0xAB]).HasValue);
        }

        [TestMethod]
        public void Find_InvalidOptions_Throw()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP });
            var ctx = new StorageContext { Id = -1, IsReadOnly = true };

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                engine.Find(ctx, [], (FindOptions)0xFF));

            Assert.ThrowsExactly<ArgumentException>(() =>
                engine.Find(ctx, [], FindOptions.KeysOnly | FindOptions.ValuesOnly));

            Assert.ThrowsExactly<ArgumentException>(() =>
                engine.Find(ctx, [], FindOptions.ValuesOnly | FindOptions.RemovePrefix));

            Assert.ThrowsExactly<ArgumentException>(() =>
                engine.Find(ctx, [], FindOptions.PickField0 | FindOptions.PickField1));

            Assert.ThrowsExactly<ArgumentException>(() =>
                engine.Find(ctx, [], FindOptions.PickField0));
        }

        [TestMethod]
        public void Find_ChargesNewSeekSnapshotAtCreationFromIara()
        {
            _snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8), new StorageItem(0u));
            var context = new StorageContext { Id = 123 };
            _snapshot.Add(new StorageKey { Id = context.Id, Key = new byte[] { 1 } }, new StorageItem(new byte[] { 2 }));
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshot,
                settings: TestProtocolSettings.Default, gas: 10_00000000);
            Assert.IsTrue(engine.IsHardforkEnabled(Hardfork.HF_Iara));

            var before = engine.FeeConsumed;
            using var first = engine.Find(context, [], FindOptions.None);
            Assert.IsGreaterThan(before, engine.FeeConsumed);
            before = engine.FeeConsumed;
            Assert.IsTrue(first.Next());
            Assert.AreEqual(before, engine.FeeConsumed);

            using var second = engine.Find(context, [], FindOptions.None);
            before = engine.FeeConsumed;
            Assert.IsTrue(second.Next());
            Assert.AreEqual(before, engine.FeeConsumed);
        }

        [TestMethod]
        [DataRow(FindOptions.PickField0, false)]
        [DataRow(FindOptions.PickField0, true)]
        [DataRow(FindOptions.PickField1, false)]
        [DataRow(FindOptions.PickField1, true)]
        public void Find_PickFieldStopsBeforeInvalidTailFromIara(FindOptions field, bool iaraEnabled)
        {
            if (iaraEnabled)
                _snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshot, settings: TestProtocolSettings.Default);
            var context = new StorageContext { Id = 123 };
            var value = BinarySerializer.Serialize(new Struct { 10, 20, StackItem.Null }, ExecutionEngineLimits.Default);
            value[^1] = 0xff;
            engine.Put(context, [1], value);
            using var iterator = engine.Find(context, [1], FindOptions.DeserializeValues | FindOptions.ValuesOnly | field);
            Assert.IsTrue(iterator.Next());
            if (iaraEnabled)
            {
                Assert.AreEqual(field == FindOptions.PickField0 ? 10 : 20, (int)iterator.Value(out var bytes).GetInteger());
                Assert.AreEqual(field == FindOptions.PickField0 ? 5 : 8, bytes);
            }
            else
                Assert.ThrowsExactly<FormatException>(() => iterator.Value(out _));

            using var full = engine.Find(context, [1], FindOptions.DeserializeValues);
            Assert.IsTrue(full.Next());
            Assert.ThrowsExactly<FormatException>(() => full.Value(out _));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Find_PickField1RejectsNullMapKeyInFirstField(bool iaraEnabled)
        {
            if (iaraEnabled)
                _snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshot, settings: TestProtocolSettings.Default);
            var context = new StorageContext { Id = 123 };
            byte[] value =
            [
                (byte)StackItemType.Struct, 2,
                (byte)StackItemType.Map, 1, (byte)StackItemType.Any, (byte)StackItemType.Any,
                (byte)StackItemType.Integer, 1, 42
            ];
            engine.Put(context, [1], value);
            using var iterator = engine.Find(context, [1], FindOptions.DeserializeValues | FindOptions.PickField1);
            Assert.IsTrue(iterator.Next());
            Assert.ThrowsExactly<InvalidCastException>(() => iterator.Value(out _));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void FindWithStart_PickFieldCountsSkippedAndSelectedBytesFromIara(bool iaraEnabled)
        {
            if (iaraEnabled)
                _snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshot, settings: TestProtocolSettings.Default);
            var context = new StorageContext { Id = 123 };
            var first = new Map { [1] = new VM.Types.Array { new byte[7], true, StackItem.Null } };
            var second = new Struct { new VM.Types.Buffer(new byte[3]), new byte[2] };
            var value = new VM.Types.Array { first, second, new byte[11] };
            engine.Put(context, [1, 2], BinarySerializer.Serialize(value, ExecutionEngineLimits.Default));
            const FindOptions options = FindOptions.DeserializeValues | FindOptions.PickField1 | FindOptions.RemovePrefix;
            using var iterator = engine.FindWithStart(context, [1], [2], options);
            Assert.IsTrue(iterator.Next());
            var pair = (Struct)iterator.Value(out var bytes);
            Assert.AreSequenceEqual(new byte[] { 2 }, pair[0].GetSpan().ToArray());
            Assert.AreSequenceEqual(BinarySerializer.Serialize(second, ExecutionEngineLimits.Default),
                BinarySerializer.Serialize(pair[1], ExecutionEngineLimits.Default));
            // Iara reads the header (2), map (19) and struct (11). Earlier versions count all payloads.
            Assert.AreEqual(iaraEnabled ? 32 : 23, bytes);
        }

        [TestMethod]
        [DataRow(0, 0, 7)]
        [DataRow(1000, 0, 1009)]
        [DataRow(0, 1000, 7)]
        public void IteratorValue_PickField1ChargesForEncodedPrefixFromIara(int firstSize, int lastSize, int expectedBytes)
        {
            _snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshot, settings: TestProtocolSettings.Default);
            engine.LoadScript(new byte[] { (byte)OpCode.RET });
            var context = new StorageContext { Id = 123 };
            const FindOptions options = FindOptions.DeserializeValues | FindOptions.ValuesOnly | FindOptions.PickField1;

            var value = new Struct { new byte[firstSize], 42, new byte[lastSize] };
            engine.Put(context, [1], BinarySerializer.Serialize(value, ExecutionEngineLimits.Default));
            using var iterator = engine.Find(context, [1], options);
            Assert.IsTrue(iterator.Next());
            var before = engine.FeeConsumed;
            engine.IteratorValue(iterator);
            Assert.AreEqual(42, (int)engine.Pop().GetInteger());
            // One stack reference plus every byte consumed through the integer.
            var expectedFee = (long)Math.Ceiling((727 + 8 * expectedBytes) * engine.ExecFeeFactor / 1000m);
            Assert.AreEqual(expectedFee, engine.FeeConsumed - before);
        }

        [TestMethod]
        public void Find_ValidOptions_ReturnsIterator()
        {
            using var engine = TestEngineRunner.CreateWithScript(_snapshot, new byte[] { (byte)OpCode.NOP }, gas: 100_0000_0000);
            var write = new StorageContext { Id = -1, IsReadOnly = false };
            engine.Put(write, [0x01], [0x11]);
            engine.Put(write, [0x02], [0x22]);

            var read = new StorageContext { Id = -1, IsReadOnly = true };
            using var it = engine.Find(read, [], FindOptions.None);
            Assert.IsNotNull(it);
            Assert.IsTrue(it.Next());
        }

        [TestMethod]
        [DataRow(9u, false)]
        [DataRow(10u, true)]
        [DataRow(11u, true)]
        public void GetDelete_KeyLengthLimitStartsAtIara(uint height, bool active)
        {
            _snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(10u));
            var block = TestUtils.MakeBlock(_snapshot, NativeContract.Ledger.CurrentHash(_snapshot), 0);
            block.Header.Index = height;
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshot, block, TestProtocolSettings.Default);
            Assert.AreEqual(active, engine.IsHardforkEnabled(Hardfork.HF_Iara));
            var context = new StorageContext { Id = 1 };
            var read = ApplicationEngine.AsReadOnly(context);
            const int max = ApplicationEngine.MaxStorageKeySize;
            foreach (int length in new[] { 0, max - 1, max, max + 1, 4096 })
            {
                var key = new byte[length];
                var storageKey = new StorageKey { Id = context.Id, Key = key };
                _snapshot.Add(storageKey, new StorageItem(new byte[] { 42 }));
                Assert.AreEqual("context", Assert.ThrowsExactly<ArgumentException>(() => engine.Delete(read, key)).ParamName);
                if (active && length > max)
                {
                    Assert.AreEqual("key", Assert.ThrowsExactly<ArgumentException>(() => engine.Get(read, key)).ParamName);
                    Assert.AreEqual("key", Assert.ThrowsExactly<ArgumentException>(() => engine.Delete(context, key)).ParamName);
                    Assert.AreEqual((byte)42, _snapshot[storageKey].Value.Span[0]);
                }
                else
                {
                    Assert.AreEqual((byte)42, engine.Get(read, key).Value.Span[0]);
                    engine.Delete(context, key);
                    Assert.IsNull(engine.Get(read, key));
                    engine.Delete(context, key);
                }
            }
        }

        [TestMethod]
        [DataRow(false, VMState.HALT)]
        [DataRow(true, VMState.FAULT)]
        public void GetDelete_OversizedMissingKeySyscalls(bool active, VMState expected)
        {
            if (active)
                _snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));

            foreach (var syscall in new[] { ApplicationEngine.System_Storage_Get, ApplicationEngine.System_Storage_Delete,
                ApplicationEngine.System_Storage_Local_Get, ApplicationEngine.System_Storage_Local_Delete })
            {
                using var script = new ScriptBuilder();
                if (syscall == ApplicationEngine.System_Storage_Get || syscall == ApplicationEngine.System_Storage_Delete)
                    script.EmitSysCall(ApplicationEngine.System_Storage_GetContext);
                script.EmitSysCall(syscall);
                using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshot, settings: TestProtocolSettings.Default);
                engine.LoadScript(script.ToArray(), configureState: state => state.CallFlags = CallFlags.All);
                _snapshot.AddContract(engine.CurrentScriptHash, TestUtils.GetContract());
                engine.Push(new byte[ApplicationEngine.MaxStorageKeySize + 1]);

                Assert.AreEqual(expected, engine.Execute(), syscall.Name);
                if (active)
                    Assert.AreEqual("key", ((ArgumentException)engine.FaultException.GetBaseException()).ParamName);
                else if (syscall == ApplicationEngine.System_Storage_Get || syscall == ApplicationEngine.System_Storage_Local_Get)
                    Assert.IsTrue(engine.ResultStack.Pop().IsNull);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Find_KeyLengthLimitStartsAtIara(bool iaraEnabled)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            if (iaraEnabled)
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            Assert.AreEqual(iaraEnabled, engine.IsHardforkEnabled(Hardfork.HF_Iara));
            var context = new StorageContext { Id = -1, IsReadOnly = true };

            using var maxPrefix = engine.Find(context, new byte[ApplicationEngine.MaxStorageKeySize], FindOptions.None);
            using var maxCombined = engine.FindWithStart(context, new byte[ApplicationEngine.MaxStorageKeySize - 1], new byte[1], FindOptions.None);

            if (iaraEnabled)
            {
                const string prefixError = "Prefix length 65 exceeds maximum allowed size of 64 bytes. (Parameter 'prefix')";
                const string startError = "Combined prefix and start length 65 exceeds maximum allowed size of 64 bytes. (Parameter 'start')";
                Assert.AreEqual(prefixError, Assert.ThrowsExactly<ArgumentException>(() => engine.Find(context, new byte[ApplicationEngine.MaxStorageKeySize + 1], FindOptions.None)).Message);
                Assert.AreEqual(prefixError, Assert.ThrowsExactly<ArgumentException>(() => engine.FindWithStart(context, new byte[ApplicationEngine.MaxStorageKeySize + 1], [], FindOptions.None)).Message);
                Assert.AreEqual(startError, Assert.ThrowsExactly<ArgumentException>(() => engine.FindWithStart(context, new byte[ApplicationEngine.MaxStorageKeySize], [1], FindOptions.None)).Message);
                Assert.AreEqual(startError, Assert.ThrowsExactly<ArgumentException>(() => engine.FindWithStart(context, [], new byte[ApplicationEngine.MaxStorageKeySize + 1], FindOptions.None)).Message);
            }
            else
            {
                using var longPrefix = engine.Find(context, new byte[ApplicationEngine.MaxStorageKeySize + 1], FindOptions.None);
                using var longCombined = engine.FindWithStart(context, new byte[ApplicationEngine.MaxStorageKeySize], [1], FindOptions.None);
            }
        }
    }
}
