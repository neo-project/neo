// Copyright (C) 2015-2026 The Neo Project.
//
// UT_StorageIterator.cs file belongs to the neo project and is free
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
using Neo.SmartContract.Iterators;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System.Collections.Generic;
using System.Numerics;

namespace Neo.UnitTests.SmartContract.Iterators
{
    [TestClass]
    public class UT_StorageIterator
    {
        [TestMethod]
        public void TestGeneratorAndDispose()
        {
            StorageIterator storageIterator = new(new List<(StorageKey, StorageItem)>().GetEnumerator(), 0, FindOptions.None);
            Assert.IsNotNull(storageIterator);
            storageIterator.Dispose();
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ChargesNewSeekSnapshotsOnlyFromIara(bool iaraEnabled)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            if (iaraEnabled)
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8), new StorageItem(0u));
            snapshot.Add(StorageKey.Create(123, 2, 1), new StorageItem([1]));
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                settings: TestProtocolSettings.Default, gas: 10_00000000);
            Assert.AreEqual(iaraEnabled, engine.IsHardforkEnabled(Hardfork.HF_Iara));

            var pending = snapshot.PendingSeekSnapshotEntries;
            var before = engine.FeeConsumed;
            using (var first = new StorageIterator(snapshot.Seek().GetEnumerator(), 0, FindOptions.None, engine, snapshot))
            {
                Assert.AreEqual(iaraEnabled ? ExpectedSnapshotFee(engine, pending) : 0, engine.FeeConsumed - before);
                before = engine.FeeConsumed;
                Assert.IsTrue(first.Next());
                Assert.AreEqual(before, engine.FeeConsumed);
            }

            before = engine.FeeConsumed;
            using (var shared = new StorageIterator(snapshot.Seek().GetEnumerator(), 0, FindOptions.None, engine, snapshot))
            {
                Assert.AreEqual(before, engine.FeeConsumed);
                Assert.IsTrue(shared.Next());
                Assert.AreEqual(before, engine.FeeConsumed);
            }

            // A mutation after construction makes the first Next build and charge another view.
            using var afterMutation = new StorageIterator(snapshot.Seek().GetEnumerator(), 0, FindOptions.None, engine, snapshot);
            snapshot.Add(StorageKey.Create(123, 2, 2), new StorageItem([2]));
            pending = snapshot.PendingSeekSnapshotEntries;
            var feeBeforeMutation = engine.FeeConsumed;
            Assert.IsTrue(afterMutation.Next());
            Assert.AreEqual(iaraEnabled ? ExpectedSnapshotFee(engine, pending) : 0,
                engine.FeeConsumed - feeBeforeMutation);

            static long ExpectedSnapshotFee(ApplicationEngine engine, long entries)
            {
                BigInteger denominator = ApplicationEngine.FeeFactor * 1000;
                var femtoGas = (BigInteger)entries * ApplicationEngine.SeekSnapshotPricePerEntry * engine.ExecFeePicoFactor;
                return (long)((femtoGas + denominator - 1) / denominator);
            }
        }

        [TestMethod]
        public void IaraSeekSnapshotBudgetCountsNestedLayersBeforeAllocating()
        {
            var inner = TestBlockchain.GetTestSnapshotCache().CloneCache();
            inner.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8), new StorageItem(0u));
            inner.Add(StorageKey.Create(123, 2, 1), new StorageItem([1]));
            var outer = inner.CloneCache();
            outer.Add(StorageKey.Create(123, 2, 2), new StorageItem([2]));
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, outer,
                settings: TestProtocolSettings.Default, gas: 10_00000000);
            Assert.IsTrue(engine.IsHardforkEnabled(Hardfork.HF_Iara));

            var pending = outer.PendingSeekSnapshotEntries;
            Assert.IsGreaterThan(inner.PendingSeekSnapshotEntries, outer.PendingSeekSnapshotEntries);
            using (var iterator = new StorageIterator(outer.Seek().GetEnumerator(), 0, FindOptions.None, engine, outer))
            {
                Assert.AreEqual(0, outer.PendingSeekSnapshotEntries);
                Assert.IsTrue(iterator.Next());
            }
            Assert.IsGreaterThan(0, engine.FeeConsumed);

            var feeBefore = engine.FeeConsumed;
            Assert.ThrowsExactly<System.InvalidOperationException>(() =>
                engine.ChargeSeekSnapshot(ApplicationEngine.MaxSeekSnapshotEntries + 1));
            Assert.AreEqual(feeBefore, engine.FeeConsumed);
            Assert.IsGreaterThan(0, pending);
        }

        [TestMethod]
        [DataRow(FindOptions.None, 0)]
        [DataRow(FindOptions.PickField0, 5)]
        [DataRow(FindOptions.PickField1, 8)]
        public void CapturesFieldSelectionModeAtConstruction(FindOptions field, int expectedBytes)
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            var value = new StorageItem(BinarySerializer.Serialize(new Struct { 10, 20 }, ExecutionEngineLimits.Default));
            List<(StorageKey, StorageItem)> entries = [(new StorageKey { Key = new byte[1] }, value)];
            var options = FindOptions.DeserializeValues | field;
            using var before = new StorageIterator(entries.GetEnumerator(), 0, options, engine);
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(0u));
            using var iaraEngine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            using var after = new StorageIterator(entries.GetEnumerator(), 0, options, iaraEngine);

            Assert.IsTrue(before.Next());
            Assert.IsTrue(after.Next());
            before.Value(out var beforeBytes);
            after.Value(out var afterBytes);
            Assert.AreEqual(0, beforeBytes);
            Assert.AreEqual(expectedBytes, afterBytes);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void KeysOnlyReturnsExpectedKeyWithoutDeserializing(bool removePrefix)
        {
            var key = new StorageKey { Key = new byte[] { 1, 2, 3 } };
            List<(StorageKey, StorageItem)> entries = [(key, new StorageItem(new byte[] { 0xff }))];
            var options = FindOptions.KeysOnly;
            if (removePrefix) options |= FindOptions.RemovePrefix;
            using var iterator = new StorageIterator(entries.GetEnumerator(), 1, options);
            Assert.IsTrue(iterator.Next());
            Assert.AreEqual(new ByteString(removePrefix ? key.Key[1..] : key.Key), iterator.Value(out int bytes));
            Assert.AreEqual(0, bytes);
            Assert.IsFalse(iterator.Next());
        }

        [TestMethod]
        [DataRow(FindOptions.PickField0, 0)]
        [DataRow(FindOptions.PickField1, 1)]
        public void DeserializedFieldsCountAllPayloadBytes(FindOptions field, int index)
        {
            var fields = new Array { new ByteString(new byte[] { 1, 2 }), new ByteString(new byte[] { 3, 4, 5 }) };
            var value = BinarySerializer.Serialize(fields, Neo.VM.ExecutionEngineLimits.Default);
            List<(StorageKey, StorageItem)> entries = [(StorageKey.Create(1, 2), new StorageItem(value))];
            var options = FindOptions.ValuesOnly | FindOptions.DeserializeValues | field;
            using var iterator = new StorageIterator(entries.GetEnumerator(), 0, options);
            Assert.IsTrue(iterator.Next());
            Assert.AreEqual(fields[index], iterator.Value(out int bytes));
            Assert.AreEqual(5, bytes);
        }

        [TestMethod]
        public void DefaultOptionsReturnTheRawKeyAndValue()
        {
            var key = StorageKey.Create(1, 2);
            var value = new StorageItem(new byte[] { 0xff });
            List<(StorageKey, StorageItem)> entries = [(key, value)];
            using var iterator = new StorageIterator(entries.GetEnumerator(), 0, FindOptions.None);
            Assert.IsTrue(iterator.Next());
            var pair = (Struct)iterator.Value(out int bytes);
            Assert.AreEqual(new ByteString(key.Key), pair[0]);
            Assert.AreEqual(new ByteString(value.Value), pair[1]);
            Assert.AreEqual(0, bytes);
        }

        [TestMethod]
        public void TestKeyAndValueAndNext()
        {
            List<(StorageKey, StorageItem)> list = new();
            StorageKey storageKey = new()
            {
                Key = new byte[1]
            };
            StorageItem storageItem = new()
            {
                Value = new byte[1]
            };
            list.Add((storageKey, storageItem));
            StorageIterator storageIterator = new(list.GetEnumerator(), 0, FindOptions.ValuesOnly);
            storageIterator.Next();
            Assert.AreEqual(new ByteString(new byte[1]), storageIterator.Value(out _));
        }
    }
}
