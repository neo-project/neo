// Copyright (C) 2015-2026 The Neo Project.
//
// UT_StoreCache.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Neo.Extensions;
using Neo.Persistence;
using Neo.Persistence.Providers;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.UnitTests.Persistence
{
    [TestClass]
    public class UT_StoreCache
    {
        private static byte[] MakeKey(int id, params byte[] suffix)
        {
            var key = new byte[sizeof(int) + suffix.Length];
            BitConverter.TryWriteBytes(key.AsSpan(0, sizeof(int)), id);
            suffix.CopyTo(key.AsSpan(sizeof(int)));
            return key;
        }

        [TestMethod]
        public void AddAndUpdateMatchOriginalSerialization()
        {
            StorageItem[] items =
            [
                new StorageItem(),
                new StorageItem { Value = new byte[] { 0, 1, 2, 3 }.AsMemory(1, 2) },
                new StorageItem(new byte[4096]),
                new StorageItem(new BigInteger(128)),
                new StorageItem(new BigInteger(-129)),
                new StorageItem(new AccountState { Balance = 12345 })
            ];

            foreach (var item in items)
            {
                var key = StorageKey.Create(1, 2);
                var snapshot = new Mock<IStoreSnapshot>();
                var writes = new List<byte[]>();
                snapshot.Setup(s => s.Put(It.IsAny<byte[]>(), It.IsAny<byte[]>()))
                    .Callback<byte[], byte[]>((k, v) =>
                    {
                        Assert.AreSequenceEqual(key.ToArray(), k);
                        writes.Add(v);
                    });

                using var cache = new StoreCache(snapshot.Object);
                cache.Add(key, item);
                cache.Commit();
                var expected = item.ToArray();
                Assert.HasCount(1, writes);
                Assert.AreSequenceEqual(expected, writes[0]);

                // Replacing a deleted entry commits through UpdateInternal.
                cache.Delete(key);
                cache.Add(key, item);
                Assert.AreEqual(TrackState.Changed, cache.GetChangeSet().Single().Value.State);
                cache.Commit();
                Assert.HasCount(2, writes);
                Assert.AreSequenceEqual(expected, writes[1]);
            }
        }

        [TestMethod]
        public void SnapshotOwnsTheBytesForBothWrites()
        {
            var key = StorageKey.Create(1, 2);
            var snapshot = new Mock<IStoreSnapshot>();
            var writes = new List<byte[]>();
            snapshot.Setup(s => s.Put(It.IsAny<byte[]>(), It.IsAny<byte[]>()))
                .Callback<byte[], byte[]>((_, bytes) => writes.Add(bytes));

            byte[] data = [0, 1, 2, 3];
            using var cache = new StoreCache(snapshot.Object);
            cache.Add(key, new StorageItem { Value = data.AsMemory(1, 2) });
            cache.Commit();
            data[1] = 4;
            cache.GetAndChange(key).Value = data.AsMemory(1, 2);
            cache.Commit();
            data.AsSpan().Clear();
            Assert.HasCount(2, writes);
            Assert.AreSequenceEqual(new byte[] { 1, 2 }, writes[0]);
            Assert.AreSequenceEqual(new byte[] { 4, 2 }, writes[1]);
        }

        [TestMethod]
        public void CommitCopiesOnlyTheValueSliceForAddsAndUpdates()
        {
            using var store = new MemoryStore();
            var key = StorageKey.Create(1, 2);
            byte[] data = [0, 1, 2, 3];
            using (var cache = new StoreCache(store.GetSnapshot()))
            {
                cache.Add(key, new StorageItem { Value = data.AsMemory(1, 2) });
                cache.Commit();
            }
            data.AsSpan().Clear();
            Assert.IsTrue(store.TryGet(key.ToArray(), out var added));
            Assert.AreSequenceEqual(new byte[] { 1, 2 }, added);

            using (var cache = new StoreCache(store.GetSnapshot()))
            {
                cache.GetAndChange(key).Set(128);
                cache.Commit();
            }
            Assert.IsTrue(store.TryGet(key.ToArray(), out var updated));
            Assert.AreSequenceEqual(new byte[] { 0x80, 0 }, updated);
        }

        [TestMethod]
        public void ReadOnly_Store_TryGet_And_Contains()
        {
            using var store = new MemoryStore();
            var keyBytes = MakeKey(0, 1, 2, 3);
            var valueBytes = new byte[] { 9, 8 };
            store.Put(keyBytes, valueBytes);

            using var cache = new StoreCache(store, readOnly: true);
            StorageKey key = keyBytes;
            Assert.IsTrue(cache.Contains(key));
            Assert.IsTrue(cache.TryGet(key, out var item));
            Assert.IsTrue(valueBytes.AsSpan().SequenceEqual(item.Value.Span));
            Assert.IsTrue(valueBytes.AsSpan().SequenceEqual(cache[key].Value.Span));
        }

        [TestMethod]
        public void Get_MissingKey_Throws()
        {
            using var store = new MemoryStore();
            using var cache = new StoreCache(store);
            StorageKey missing = MakeKey(0, 0xAB);
            Assert.ThrowsExactly<KeyNotFoundException>(() => _ = cache[missing]);
        }

        [TestMethod]
        public void Find_ReturnsMatchingEntries()
        {
            using var store = new MemoryStore();
            store.Put(MakeKey(1, 0), [1]);
            store.Put(MakeKey(1, 1), [2]);
            store.Put(MakeKey(2, 0), [3]);

            using var cache = new StoreCache(store);
            var prefix = MakeKey(1);
            var found = cache.Find(prefix, SeekDirection.Forward).ToArray();
            Assert.HasCount(2, found);
        }

        [TestMethod]
        public void Dispose_IsSafeForStoreConstructor()
        {
            using var store = new MemoryStore();
            var cache = new StoreCache(store);
            cache.Dispose();
        }
    }
}
