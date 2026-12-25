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
        [DataRow(FindOptions.PickField0, 1)]
        [DataRow(FindOptions.PickField1, 1)]
        public void ChecksIaraOnceOnlyWhenPickingAField(FindOptions field, int expectedCalls)
        {
            var calls = 0;
            var value = new StorageItem(BinarySerializer.Serialize(new Struct { 10, 20 }, ExecutionEngineLimits.Default));
            List<(StorageKey, StorageItem)> entries = [(new StorageKey { Key = new byte[1] }, value)];
            using var iterator = new StorageIterator(entries.GetEnumerator(), 0, FindOptions.DeserializeValues | field, hardfork =>
            {
                Assert.AreEqual(Hardfork.HF_Iara, hardfork);
                calls++;
                return true;
            });

            Assert.AreEqual(expectedCalls, calls);
            Assert.IsTrue(iterator.Next());
            iterator.Value(out _);
            iterator.Value(out _);
            Assert.AreEqual(expectedCalls, calls);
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
