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
using Neo.SmartContract;
using Neo.SmartContract.Iterators;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System.Collections.Generic;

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
            using var after = new StorageIterator(entries.GetEnumerator(), 0, options, engine);

            Assert.IsTrue(before.Next());
            Assert.IsTrue(after.Next());
            before.Value(out var beforeBytes);
            after.Value(out var afterBytes);
            Assert.AreEqual(0, beforeBytes);
            Assert.AreEqual(expectedBytes, afterBytes);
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
