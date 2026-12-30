// Copyright (C) 2015-2026 The Neo Project.
//
// UT_DataCache.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.Persistence;
using Neo.Persistence.Providers;
using Neo.SmartContract;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Neo.UnitTests.Persistence
{
    [TestClass]
    public class UT_DataCache
    {
        private readonly MemoryStore _store = new();
        private StoreCache _myDataCache;

        private static readonly StorageKey s_key1 = new() { Id = 0, Key = Encoding.UTF8.GetBytes("key1") };
        private static readonly StorageKey s_key2 = new() { Id = 0, Key = Encoding.UTF8.GetBytes("key2") };
        private static readonly StorageKey s_key3 = new() { Id = 0, Key = Encoding.UTF8.GetBytes("key3") };
        private static readonly StorageKey s_key4 = new() { Id = 0, Key = Encoding.UTF8.GetBytes("key4") };
        private static readonly StorageKey s_key5 = new() { Id = 0, Key = Encoding.UTF8.GetBytes("key5") };

        private static readonly StorageItem s_value1 = new(Encoding.UTF8.GetBytes("value1"));
        private static readonly StorageItem s_value2 = new(Encoding.UTF8.GetBytes("value2"));
        private static readonly StorageItem s_value3 = new(Encoding.UTF8.GetBytes("value3"));
        private static readonly StorageItem s_value4 = new(Encoding.UTF8.GetBytes("value4"));
        private static readonly StorageItem s_value5 = new(Encoding.UTF8.GetBytes("value5"));

        [TestInitialize]
        public void Initialize()
        {
            _myDataCache = new(_store, false);
        }

        [TestMethod]
        public void TestAccessByKey()
        {
            _myDataCache.Add(s_key1, s_value1);
            _myDataCache.Add(s_key2, s_value2);

            Assert.IsTrue(_myDataCache[s_key1].EqualsTo(s_value1));

            // case 2 read from inner
            _store.Put(s_key3.ToArray(), s_value3.ToArray());
            Assert.IsTrue(_myDataCache[s_key3].EqualsTo(s_value3));
        }

        [TestMethod]
        public void TestAccessByNotFoundKey()
        {
            Assert.ThrowsExactly<KeyNotFoundException>(() =>
            {
                _ = _myDataCache[s_key1];
            });
        }

        [TestMethod]
        public void TestAccessByDeletedKey()
        {
            _store.Put(s_key1.ToArray(), s_value1.ToArray());
            _myDataCache.Delete(s_key1);

            Assert.ThrowsExactly<KeyNotFoundException>(() =>
            {
                _ = _myDataCache[s_key1];
            });
        }

        [TestMethod]
        public void TestAdd()
        {
            var read = 0;
            var updated = 0;
            _myDataCache.OnRead += (sender, key, value) => { read++; };
            _myDataCache.OnUpdate += (sender, key, value) => { updated++; };
            _myDataCache.Add(s_key1, s_value1);

            Assert.AreEqual(s_value1, _myDataCache[s_key1]);
            Assert.AreEqual(0, read);
            Assert.AreEqual(0, updated);

            Action action = () => _myDataCache.Add(s_key1, s_value1);
            Assert.ThrowsExactly<ArgumentException>(action);

            _store.Put(s_key2.ToArray(), s_value2.ToArray());
            _myDataCache.Delete(s_key2);
            Assert.AreEqual(TrackState.Deleted, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key2)).Select(u => u.Value.State).FirstOrDefault());
            _myDataCache.Add(s_key2, s_value2);
            Assert.AreEqual(TrackState.Changed, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key2)).Select(u => u.Value.State).FirstOrDefault());

            action = () => _myDataCache.Add(s_key2, s_value2);
            Assert.ThrowsExactly<ArgumentException>(action);
        }

        [TestMethod]
        [DataRow(TrackState.Added, false)]
        [DataRow(TrackState.Changed, false)]
        [DataRow(TrackState.None, false)]
        [DataRow(TrackState.Added, true)]
        [DataRow(TrackState.Changed, true)]
        [DataRow(TrackState.None, true)]
        public void DuplicateAddPreservesItemAndCommittedValue(TrackState state, bool cloned)
        {
            using var store = new MemoryStore();
            byte[] originalValue = [0x11];
            if (state != TrackState.Added)
                store.Put(s_key1.ToArray(), originalValue);
            using var parent = new StoreCache(store.GetSnapshot());
            var cache = cloned ? parent.CloneCache() : parent;
            if (state == TrackState.Added)
                cache.Add(s_key1, new StorageItem(originalValue));
            else if (state == TrackState.Changed)
            {
                originalValue = [0x33];
                cache.GetAndChange(s_key1).Value = originalValue;
            }
            var original = cache[s_key1];
            var changes = cache.GetChangeSet().ToArray();

            Assert.ThrowsExactly<ArgumentException>(() => cache.Add(s_key1, new StorageItem([0x22])));

            Assert.AreSame(original, cache[s_key1]);
            Assert.AreSequenceEqual(originalValue, cache[s_key1].Value.ToArray());
            Assert.AreEqual(changes.Length, cache.GetChangeSet().Count());
            if (state != TrackState.None)
                Assert.AreEqual(state, cache.GetChangeSet().Single().Value.State);
            cache.Commit();
            if (cloned)
            {
                Assert.AreSequenceEqual(originalValue, parent[s_key1].Value.ToArray());
                parent.Commit();
            }
            Assert.AreSequenceEqual(originalValue, store.TryGet(s_key1.ToArray()));
        }

        [TestMethod]
        public void TestCommit()
        {
            using var store = new MemoryStore();
            store.Put(s_key2.ToArray(), s_value2.ToArray());
            store.Put(s_key3.ToArray(), s_value3.ToArray());

            using var snapshot = store.GetSnapshot();
            using var myDataCache = new StoreCache(snapshot);

            var read = 0;
            var updated = 0;
            myDataCache.OnRead += (sender, key, value) => { read++; };
            myDataCache.OnUpdate += (sender, key, value) => { updated++; };

            myDataCache.Add(s_key1, s_value1);
            Assert.AreEqual(TrackState.Added, myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key1)).Select(u => u.Value.State).FirstOrDefault());
            Assert.AreEqual(0, read);
            Assert.AreEqual(0, updated);

            myDataCache.Delete(s_key2);

            Assert.AreEqual(TrackState.Deleted, myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key2)).Select(u => u.Value.State).FirstOrDefault());
            Assert.AreEqual(1, read);
            Assert.AreEqual(0, updated);
            Assert.AreEqual(TrackState.None, myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key3)).Select(u => u.Value.State).FirstOrDefault());

            myDataCache.Delete(s_key3);

            Assert.AreEqual(2, read);
            Assert.AreEqual(0, updated);
            Assert.AreEqual(TrackState.Deleted, myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key3)).Select(u => u.Value.State).FirstOrDefault());

            myDataCache.Add(s_key3, s_value4);
            Assert.AreEqual(TrackState.Changed, myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key3)).Select(u => u.Value.State).FirstOrDefault());
            Assert.AreEqual(2, read);
            Assert.AreEqual(0, updated);

            // If we use myDataCache after it is committed, it will return wrong result.
            myDataCache.Commit();

            Assert.AreEqual(0, myDataCache.GetChangeSet().Count());
            Assert.AreEqual(2, read);
            Assert.AreEqual(1, updated);
            Assert.IsTrue(store.TryGet(s_key1.ToArray()).SequenceEqual(s_value1.ToArray()));
            Assert.IsNull(store.TryGet(s_key2.ToArray()));
            Assert.IsTrue(store.TryGet(s_key3.ToArray()).SequenceEqual(s_value4.ToArray()));

            Assert.IsTrue(myDataCache.TryGet(s_key1).Value.ToArray().SequenceEqual(s_value1.ToArray()));
            // Though value is deleted from the store, the value can still be gotten from the snapshot cache.
            Assert.IsTrue(myDataCache.TryGet(s_key2).Value.ToArray().SequenceEqual(s_value2.ToArray()));
            Assert.IsTrue(myDataCache.TryGet(s_key3).Value.ToArray().SequenceEqual(s_value4.ToArray()));
        }

        [TestMethod]
        public void TestCreateSnapshot()
        {
            Assert.IsNotNull(_myDataCache.CloneCache());
        }

        [TestMethod]
        public void TestDelete()
        {
            using var store = new MemoryStore();
            store.Put(s_key2.ToArray(), s_value2.ToArray());

            using var snapshot = store.GetSnapshot();
            using var myDataCache = new StoreCache(snapshot);

            myDataCache.Add(s_key1, s_value1);
            myDataCache.Delete(s_key1);
            Assert.IsNull(store.TryGet(s_key1.ToArray()));

            myDataCache.Delete(s_key2);
            myDataCache.Commit();
            Assert.IsNull(store.TryGet(s_key2.ToArray()));
        }

        [TestMethod]
        public void TestFind()
        {
            _myDataCache.Add(s_key1, s_value1);
            _myDataCache.Add(s_key2, s_value2);

            _store.Put(s_key3.ToArray(), s_value3.ToArray());
            _store.Put(s_key4.ToArray(), s_value4.ToArray());

            var k1 = s_key1.ToArray();
            var items = _myDataCache.Find(k1);
            Assert.AreEqual(s_key1, items.ElementAt(0).Key);
            Assert.AreEqual(s_value1, items.ElementAt(0).Value);
            Assert.AreEqual(1, items.Count());

            // null and empty with the forward direction -> finds everything.
            items = _myDataCache.Find(null);
            Assert.AreEqual(4, items.Count());
            items = _myDataCache.Find([]);
            Assert.AreEqual(4, items.Count());

            // null and empty with the backwards direction -> miserably fails.
            Action action = () => _myDataCache.Find(null, SeekDirection.Backward);
            Assert.ThrowsExactly<ArgumentNullException>(action);
            action = () => _myDataCache.Find([], SeekDirection.Backward);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(action);

            items = _myDataCache.Find(k1, SeekDirection.Backward);
            Assert.AreEqual(s_key1, items.ElementAt(0).Key);
            Assert.AreEqual(s_value1, items.ElementAt(0).Value);
            Assert.AreEqual(1, items.Count());

            var prefix = k1.Take(k1.Length - 1).ToArray(); // Just the "key" part to match everything.
            items = _myDataCache.Find(prefix);
            Assert.AreEqual(4, items.Count());
            Assert.AreEqual(s_key1, items.ElementAt(0).Key);
            Assert.AreEqual(s_value1, items.ElementAt(0).Value);
            Assert.AreEqual(s_key2, items.ElementAt(1).Key);
            Assert.AreEqual(s_value2, items.ElementAt(1).Value);
            Assert.AreEqual(s_key3, items.ElementAt(2).Key);
            Assert.IsTrue(items.ElementAt(2).Value.EqualsTo(s_value3));
            Assert.AreEqual(s_key4, items.ElementAt(3).Key);
            Assert.IsTrue(items.ElementAt(3).Value.EqualsTo(s_value4));

            items = _myDataCache.Find(prefix, SeekDirection.Backward);
            Assert.AreEqual(4, items.Count());
            Assert.AreEqual(s_key4, items.ElementAt(0).Key);
            Assert.IsTrue(items.ElementAt(0).Value.EqualsTo(s_value4));
            Assert.AreEqual(s_key3, items.ElementAt(1).Key);
            Assert.IsTrue(items.ElementAt(1).Value.EqualsTo(s_value3));
            Assert.AreEqual(s_key2, items.ElementAt(2).Key);
            Assert.AreEqual(s_value2, items.ElementAt(2).Value);
            Assert.AreEqual(s_key1, items.ElementAt(3).Key);
            Assert.AreEqual(s_value1, items.ElementAt(3).Value);

            items = _myDataCache.Find(s_key5);
            Assert.AreEqual(0, items.Count());
        }

        [TestMethod]
        public void TestSeek()
        {
            _myDataCache.Add(s_key1, s_value1);
            _myDataCache.Add(s_key2, s_value2);

            _store.Put(s_key3.ToArray(), s_value3.ToArray());
            _store.Put(s_key4.ToArray(), s_value4.ToArray());

            var items = _myDataCache.Seek(s_key3.ToArray(), SeekDirection.Backward).ToArray();
            Assert.AreEqual(s_key3, items[0].Key);
            Assert.IsTrue(items[0].Value.EqualsTo(s_value3));
            Assert.AreEqual(s_key2, items[1].Key);
            Assert.IsTrue(items[1].Value.EqualsTo(s_value2));
            Assert.HasCount(3, items);

            items = [.. _myDataCache.Seek(s_key5.ToArray(), SeekDirection.Forward)];
            Assert.IsEmpty(items);
        }

        [TestMethod]
        [DataRow(SeekDirection.Forward, false)]
        [DataRow(SeekDirection.Backward, false)]
        [DataRow(SeekDirection.Forward, true)]
        [DataRow(SeekDirection.Backward, true)]
        public void SeekMergesVisibleEntriesBeforeSkipping(SeekDirection direction, bool cloned)
        {
            _store.Put(s_key1.ToArray(), s_value1.ToArray());
            _store.Put(s_key2.ToArray(), s_value2.ToArray());
            _store.Put(s_key3.ToArray(), s_value3.ToArray());
            _store.Put(s_key5.ToArray(), s_value5.ToArray());
            var cache = cloned ? _myDataCache.CloneCache() : _myDataCache;
            cache.Delete(s_key2);
            cache.GetAndChange(s_key3)!.Value = s_value1.Value;
            cache.Add(s_key4, s_value4);

            // The start key is inclusive, even when it exists in both sources.
            (StorageKey Key, StorageItem Value)[] visible =
                [(s_key1, s_value1), (s_key3, s_value1), (s_key4, s_value4), (s_key5, s_value5)];
            if (direction == SeekDirection.Backward) Array.Reverse(visible);

            foreach (var start in new[] { s_key1, s_key2, s_key3, s_key4, s_key5 })
            {
                var range = visible.Where(p => direction == SeekDirection.Forward
                    ? p.Key.Key.Span.SequenceCompareTo(start.Key.Span) >= 0
                    : p.Key.Key.Span.SequenceCompareTo(start.Key.Span) <= 0);
                foreach (var skip in new[] { 0, 1, 2, 3, 4, int.MaxValue })
                {
                    var entries = cache.Seek(start.ToArray(), direction, skip).ToArray();
                    var expected = range.Skip(skip).ToArray();
                    Assert.HasCount(expected.Length, entries);
                    for (int i = 0; i < entries.Length; i++)
                    {
                        Assert.AreEqual(expected[i].Key, entries[i].Key);
                        Assert.IsTrue(expected[i].Value.EqualsTo(entries[i].Value));
                    }
                }
            }
        }

        [TestMethod]
        public void ConcurrentSeeksWithoutPrefixOrderUncachedKeys()
        {
            var keys = Enumerable.Range(0, 256)
                .Select(i => new StorageKey { Id = 1, Key = new byte[] { (byte)i } })
                .ToArray();
            foreach (var key in keys.Reverse())
                _myDataCache.Add(key, new StorageItem());

            Parallel.For(0, 8, _ =>
            {
                Assert.AreSequenceEqual(keys, _myDataCache.Seek().Select(p => p.Key));
            });
        }

        [TestMethod]
        public void SeekOrdersSerializedKeysAcrossContractsAndPrefixes()
        {
            // Contract ids are serialized little-endian. A shorter key sorts before its extensions.
            StorageKey first = new() { Id = 256, Key = new byte[] { 1 } };
            StorageKey second = new() { Id = 256, Key = new byte[] { 1, 0xff } };
            StorageKey third = new() { Id = 1, Key = new byte[] { 0 } };
            _store.Put(second.ToArray(), s_value2.ToArray());
            _myDataCache.Add(third, s_value3);
            _myDataCache.Add(first, s_value1);

            StorageKey[] expected = [first, second, third];
            Assert.AreSequenceEqual(expected, _myDataCache.Seek().Select(p => p.Key));
            Assert.AreSequenceEqual(expected, _myDataCache.Seek([]).Select(p => p.Key));
            Assert.AreSequenceEqual(expected.Reverse(), _myDataCache.Seek([0xff], SeekDirection.Backward).Select(p => p.Key));
            Assert.AreSequenceEqual(expected.Skip(1), _myDataCache.Seek([0, 1, 0, 0, 1, 1]).Select(p => p.Key));
            Assert.IsEmpty(_myDataCache.Seek([0xff]));
            Assert.IsEmpty(_myDataCache.Seek([], SeekDirection.Backward));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _myDataCache.Seek(skip: -1).ToArray());
        }

        private sealed class ProbeCache(MemoryStore store, params (StorageKey, StorageItem)[] rows) : StoreCache(store)
        {
            public int? StoreSkip { get; private set; }
            public bool DisposedIterator { get; private set; }
            public List<StorageKey> Reads { get; } = [];

            protected override IEnumerable<(StorageKey, StorageItem)> SeekInternal(byte[] keyOrPrefix, SeekDirection direction, int skip)
            {
                StoreSkip = skip;
                try
                {
                    foreach (var row in rows.Skip(skip))
                    {
                        Reads.Add(row.Item1);
                        yield return row;
                    }
                }
                finally
                {
                    DisposedIterator = true;
                }
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void SeekRejectsInvalidStoreRowsAndDisposesIterator(bool nullKey)
        {
            using var cache = new ProbeCache(_store, (nullKey ? null! : s_key1, nullKey ? s_value1 : null!));
            Assert.ThrowsExactly<NullReferenceException>(() => cache.Seek().ToArray());
            Assert.IsTrue(cache.DisposedIterator);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void SeekOnlyForwardsSkipWhenCacheIsEmpty(bool tracked)
        {
            using var cache = new ProbeCache(_store, (s_key2, s_value2), (s_key4, s_value4), (s_key5, s_value5));
            if (tracked) cache.Add(s_key3, s_value3);
            var entries = cache.Seek(s_key2.ToArray(), skip: 1);
            Assert.IsNull(cache.StoreSkip);
            Assert.AreEqual(tracked ? s_key3 : s_key4, entries.First().Key);
            Assert.AreEqual(tracked ? 0 : 1, cache.StoreSkip);
            Assert.IsTrue(cache.DisposedIterator);
        }

        [TestMethod]
        [DataRow(SeekDirection.Forward)]
        [DataRow(SeekDirection.Backward)]
        public void ClonedSeekReadsSkippedRowsWhenTrackedKeyIsOutsideRange(SeekDirection direction)
        {
            var (outside, last) = direction == SeekDirection.Forward ? (s_key1, s_key3) : (s_key3, s_key1);
            using var parent = new ProbeCache(_store, (s_key2, s_value2), (last, s_value3));
            var clone = parent.CloneCache();
            clone.Add(outside, s_value1);

            using var iterator = clone.Seek(s_key2.ToArray(), direction, skip: 1).GetEnumerator();
            Assert.IsEmpty(parent.Reads);
            Assert.IsTrue(iterator.MoveNext());
            Assert.AreEqual(last, iterator.Current.Key);
            Assert.IsTrue(iterator.Current.Value.EqualsTo(s_value3));
            Assert.AreEqual(0, parent.StoreSkip);
            Assert.AreSequenceEqual(new[] { s_key2, last }, parent.Reads);
            Assert.IsFalse(iterator.MoveNext());
            Assert.IsTrue(parent.DisposedIterator);
        }

        [TestMethod]
        public void SeekHidesNotFoundEntriesAndSnapshotsTrackedKeys()
        {
            _myDataCache.Add(s_key2, s_value2);
            _myDataCache.Delete(s_key2);
            _store.Put(s_key2.ToArray(), s_value2.ToArray());
            _myDataCache.Add(s_key1, s_value1);
            _myDataCache.Add(s_key3, s_value3);

            using var iterator = _myDataCache.Seek().GetEnumerator();
            Assert.IsTrue(iterator.MoveNext());
            Assert.AreEqual(s_key1, iterator.Current.Key);
            _myDataCache.Delete(s_key3);
            _myDataCache.Add(s_key4, s_value4);
            Assert.IsTrue(iterator.MoveNext());
            Assert.AreEqual(s_key3, iterator.Current.Key);
            Assert.IsFalse(iterator.MoveNext());
        }

        [TestMethod]
        [DataRow(SeekDirection.Forward, 0)]
        [DataRow(SeekDirection.Forward, 1)]
        [DataRow(SeekDirection.Forward, 2)]
        [DataRow(SeekDirection.Backward, 0)]
        [DataRow(SeekDirection.Backward, 1)]
        [DataRow(SeekDirection.Backward, 2)]
        public void SeekReadsPastTrackedStoreRowsBeforeReturningNextEntry(SeekDirection direction, int skip)
        {
            StorageKey[] keys = [s_key1, s_key2, s_key3, s_key4, s_key5];
            if (direction == SeekDirection.Backward) Array.Reverse(keys);
            _store.Put(keys[2].ToArray(), s_value3.ToArray());
            using var cache = new ProbeCache(_store, [.. keys.Select(p => (p, s_value1))]);
            cache.Add(keys[0], s_value1);
            cache.Delete(keys[0]); // NotFound
            cache.Add(keys[1], s_value2);
            cache.Delete(keys[2]); // Deleted

            using var iterator = cache.Seek(direction: direction, skip: skip).GetEnumerator();
            Assert.IsEmpty(cache.Reads);

            (int Key, int Reads)[] expected = [(1, 4), (3, 4), (4, 5)];
            foreach (var (index, reads) in expected.Skip(skip))
            {
                Assert.IsTrue(iterator.MoveNext());
                Assert.AreEqual(keys[index], iterator.Current.Key);
                Assert.AreSequenceEqual(keys.Take(reads), cache.Reads);
            }
            Assert.IsFalse(iterator.MoveNext());
            Assert.AreSequenceEqual(keys, cache.Reads);
            Assert.IsTrue(cache.DisposedIterator);
        }

        [TestMethod]
        [DataRow(false, 1)]
        [DataRow(true, 2)]
        public void SeekStopsReadingAndDisposesIteratorWhenDisposedEarly(bool tracked, int reads)
        {
            using var cache = new ProbeCache(_store, (s_key1, s_value1), (s_key2, s_value2), (s_key3, s_value3));
            if (tracked) cache.Add(s_key1, s_value1);

            using (var iterator = cache.Seek().GetEnumerator())
            {
                Assert.IsTrue(iterator.MoveNext());
                Assert.AreEqual(s_key1, iterator.Current.Key);
                Assert.IsFalse(cache.DisposedIterator);
            }

            Assert.HasCount(reads, cache.Reads);
            Assert.IsTrue(cache.DisposedIterator);
        }

        [TestMethod]
        public void SeekSharesSnapshotAcrossRetainedIterators()
        {
            using var cache = new StoreCache(_store, false);
            for (int i = 0; i < 10_000; i++)
                cache.Add(StorageKey.Create(1, 2, i), new StorageItem([1]));

            // Build the shared snapshot before measuring broad-range cursors.
            using (var first = cache.Seek([]).GetEnumerator())
                Assert.IsTrue(first.MoveNext());

            var iterators = new List<IEnumerator<(StorageKey Key, StorageItem Value)>>();
            byte[][] starts = [[], [1]]; // Both cover every entry in this cache.
            long before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                for (int i = 0; i < 128; i++)
                {
                    var iterator = cache.Seek(starts[i % starts.Length]).GetEnumerator();
                    Assert.IsTrue(iterator.MoveNext());
                    iterators.Add(iterator);
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.IsTrue(allocated < 2_000_000,
                    $"Retained iterators allocated {allocated:N0} bytes.");
            }
            finally
            {
                foreach (var iterator in iterators) iterator.Dispose();
            }
        }

        [TestMethod]
        public void SeekInvalidatesSharedSnapshotAfterDirectTrackableMutation()
        {
            using var cache = new StoreCache(_store, false);
            cache.Add(s_key1, s_value1);
            Assert.AreEqual(s_value1, cache.Seek().Single().Value);

            var tracked = cache.GetChangeSet().Single().Value;
            tracked.State = TrackState.Deleted;
            Assert.IsEmpty(cache.Seek());

            tracked.Item = s_value2;
            tracked.State = TrackState.Added;
            Assert.AreEqual(s_value2, cache.Seek().Single().Value);
        }

        [TestMethod]
        public void SeekRefreshesSharedSnapshotWhenTrackableItemIsReplaced()
        {
            using var cache = new StoreCache(_store, false);
            cache.Add(s_key1, s_value1);
            cache.Add(s_key2, s_value2);

            using var existing = cache.Seek().GetEnumerator();
            Assert.IsTrue(existing.MoveNext());
            Assert.AreEqual(s_key1, existing.Current.Key);

            var tracked = cache.GetChangeSet().Single(p => p.Key.Equals(s_key2)).Value;
            tracked.Item = s_value3;

            Assert.AreSame(s_value3, cache.Seek().Single(p => p.Key.Equals(s_key2)).Value);
            Assert.IsTrue(existing.MoveNext());
            Assert.AreSame(s_value2, existing.Current.Value);
        }

        [TestMethod]
        [DataRow(SeekDirection.Forward)]
        [DataRow(SeekDirection.Backward)]
        public void ClonedSeekCopiesNextEntryBeforeReturningOverlappingEntry(SeekDirection direction)
        {
            var (first, second) = direction == SeekDirection.Forward ? (s_key1, s_key2) : (s_key2, s_key1);
            _myDataCache.Add(first, new StorageItem(s_value1.Value.ToArray()));
            _myDataCache.Add(second, new StorageItem(s_value2.Value.ToArray()));
            var clone = _myDataCache.CloneCache();
            clone.GetAndChange(first)!.Value = s_value3.Value;

            using var iterator = clone.Seek(first.ToArray(), direction).GetEnumerator();
            Assert.IsTrue(iterator.MoveNext());
            Assert.AreEqual(first, iterator.Current.Key);
            Assert.IsTrue(iterator.Current.Value.EqualsTo(s_value3));

            _myDataCache.GetAndChange(second)!.Value = s_value4.Value;
            Assert.IsTrue(iterator.MoveNext());
            Assert.AreEqual(second, iterator.Current.Key);
            Assert.IsTrue(iterator.Current.Value.EqualsTo(s_value2));
            Assert.IsFalse(iterator.MoveNext());
        }

        [TestMethod]
        public void TestFindBackwardRejectsNegativeSkip()
        {
            using var store = new MemoryStore();
            using var cache = new StoreCache(store);
            byte[] prefix = [0x00, 0x00, 0x00, 0x00];
            store.Put([0x00, 0x00, 0x00, 0x00, 0x01], [0x01]);

            // Seek / forward Find throw ArgumentOutOfRangeException; backward Find currently returns all hits.
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                _ = cache.Find(prefix, SeekDirection.Backward, -1).ToList());
        }

        [TestMethod]
        public void TestFindRangeSkipDoesNotCountDeletedOverlayKeys()
        {
            using var store = new MemoryStore();
            using var cache = new StoreCache(store);

            store.Put(s_key1.ToArray(), s_value1.ToArray());
            store.Put(s_key2.ToArray(), s_value2.ToArray());
            store.Put(s_key3.ToArray(), s_value3.ToArray());

            cache.Delete(s_key2);

            // Range [key1, key4) visible: key1, key3. skip=2 must yield nothing.
            // Today: store skip=2 consumes key1+deleted key2 → yields key3.
            var results = cache.FindRange(s_key1.ToArray(), s_key4.ToArray(), SeekDirection.Forward, 2)
                .Select(p => p.Key).ToList();
            Assert.IsEmpty(results);
        }

        [TestMethod]
        public void TestFindSkipDoesNotCountDeletedOverlayKeys()
        {
            using var store = new MemoryStore();
            using var cache = new StoreCache(store);

            store.Put(s_key1.ToArray(), s_value1.ToArray());
            store.Put(s_key2.ToArray(), s_value2.ToArray());
            store.Put(s_key3.ToArray(), s_value3.ToArray());

            cache.Delete(s_key1); // overlay-only; cached.Length == 0, skip is forwarded to the store

            // Visible view: key2, key3. skip=1 must yield key3 only.
            // Today: store skip=1 consumes deleted key1 → yields key2, key3.
            var results = cache.Find(SeekDirection.Forward, 1).Select(p => p.Key).ToList();
            Assert.HasCount(1, results);
            Assert.AreEqual(s_key3, results[0]);
        }

        [TestMethod]
        public void TestFindRange()
        {
            var store = new MemoryStore();
            store.Put(s_key3.ToArray(), s_value3.ToArray());
            store.Put(s_key4.ToArray(), s_value4.ToArray());

            var myDataCache = new StoreCache(store);
            myDataCache.Add(s_key1, s_value1);
            myDataCache.Add(s_key2, s_value2);

            var items = myDataCache.FindRange(s_key3.ToArray(), s_key5.ToArray()).ToArray();
            Assert.AreEqual(s_key3, items[0].Key);
            Assert.IsTrue(items[0].Value.EqualsTo(s_value3));
            Assert.AreEqual(s_key4, items[1].Key);
            Assert.IsTrue(items[1].Value.EqualsTo(s_value4));
            Assert.HasCount(2, items);

            // case 2 Need to sort the cache of myDataCache

            store = new();
            store.Put(s_key4.ToArray(), s_value4.ToArray());
            store.Put(s_key3.ToArray(), s_value3.ToArray());

            myDataCache = new(store);
            myDataCache.Add(s_key1, s_value1);
            myDataCache.Add(s_key2, s_value2);

            items = [.. myDataCache.FindRange(s_key3.ToArray(), s_key5.ToArray())];
            Assert.AreEqual(s_key3, items[0].Key);
            Assert.IsTrue(items[0].Value.EqualsTo(s_value3));
            Assert.AreEqual(s_key4, items[1].Key);
            Assert.IsTrue(items[1].Value.EqualsTo(s_value4));
            Assert.HasCount(2, items);

            // case 3 FindRange by Backward

            store = new();
            store.Put(s_key4.ToArray(), s_value4.ToArray());
            store.Put(s_key3.ToArray(), s_value3.ToArray());
            store.Put(s_key5.ToArray(), s_value5.ToArray());

            myDataCache = new(store);
            myDataCache.Add(s_key1, s_value1);
            myDataCache.Add(s_key2, s_value2);

            items = [.. myDataCache.FindRange(s_key5.ToArray(), s_key3.ToArray(), SeekDirection.Backward)];
            Assert.AreEqual(s_key5, items[0].Key);
            Assert.IsTrue(items[0].Value.EqualsTo(s_value5));
            Assert.AreEqual(s_key4, items[1].Key);
            Assert.IsTrue(items[1].Value.EqualsTo(s_value4));
            Assert.HasCount(2, items);
        }

        [TestMethod]
        public void TestGetChangeSet()
        {
            _myDataCache.Add(s_key1, s_value1);
            Assert.AreEqual(TrackState.Added, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key1)).Select(u => u.Value.State).FirstOrDefault());
            _myDataCache.Add(s_key2, s_value2);
            Assert.AreEqual(TrackState.Added, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key2)).Select(u => u.Value.State).FirstOrDefault());

            _store.Put(s_key3.ToArray(), s_value3.ToArray());
            _store.Put(s_key4.ToArray(), s_value4.ToArray());
            _myDataCache.Delete(s_key3);
            Assert.AreEqual(TrackState.Deleted, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key3)).Select(u => u.Value.State).FirstOrDefault());
            _myDataCache.Delete(s_key4);
            Assert.AreEqual(TrackState.Deleted, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key4)).Select(u => u.Value.State).FirstOrDefault());

            var items = _myDataCache.GetChangeSet();
            var i = 0;
            foreach (var item in items)
            {
                i++;
                StorageKey key = new() { Id = 0, Key = Encoding.UTF8.GetBytes("key" + i) };
                StorageItem value = new(Encoding.UTF8.GetBytes("value" + i));
                Assert.AreEqual(key, item.Key);
                Assert.IsTrue(value.EqualsTo(item.Value.Item));
            }
            Assert.AreEqual(4, i);
        }

        [TestMethod]
        public void TestGetAndChange()
        {
            _myDataCache.Add(s_key1, s_value1);
            Assert.AreEqual(TrackState.Added, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key1)).Select(u => u.Value.State).FirstOrDefault());
            _store.Put(s_key2.ToArray(), s_value2.ToArray());
            _store.Put(s_key3.ToArray(), s_value3.ToArray());
            _myDataCache.Delete(s_key3);
            Assert.AreEqual(TrackState.Deleted, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key3)).Select(u => u.Value.State).FirstOrDefault());

            StorageItem value_bk_1 = new(Encoding.UTF8.GetBytes("value_bk_1"));
            StorageItem value_bk_2 = new(Encoding.UTF8.GetBytes("value_bk_2"));
            StorageItem value_bk_3 = new(Encoding.UTF8.GetBytes("value_bk_3"));
            StorageItem value_bk_4 = new(Encoding.UTF8.GetBytes("value_bk_4"));

            Assert.IsTrue(_myDataCache.GetAndChange(s_key1, () => value_bk_1).EqualsTo(s_value1));
            Assert.IsTrue(_myDataCache.GetAndChange(s_key2, () => value_bk_2).EqualsTo(s_value2));
            Assert.IsTrue(_myDataCache.GetAndChange(s_key3, () => value_bk_3).EqualsTo(value_bk_3));
            Assert.IsTrue(_myDataCache.GetAndChange(s_key4, () => value_bk_4).EqualsTo(value_bk_4));
        }

        [TestMethod]
        public void TestGetOrAdd()
        {
            _myDataCache.Add(s_key1, s_value1);
            Assert.AreEqual(TrackState.Added, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key1)).Select(u => u.Value.State).FirstOrDefault());
            _store.Put(s_key2.ToArray(), s_value2.ToArray());
            _store.Put(s_key3.ToArray(), s_value3.ToArray());
            _myDataCache.Delete(s_key3);
            Assert.AreEqual(TrackState.Deleted, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key3)).Select(u => u.Value.State).FirstOrDefault());

            StorageItem value_bk_1 = new(Encoding.UTF8.GetBytes("value_bk_1"));
            StorageItem value_bk_2 = new(Encoding.UTF8.GetBytes("value_bk_2"));
            StorageItem value_bk_3 = new(Encoding.UTF8.GetBytes("value_bk_3"));
            StorageItem value_bk_4 = new(Encoding.UTF8.GetBytes("value_bk_4"));

            Assert.IsTrue(_myDataCache.GetOrAdd(s_key1, () => value_bk_1).EqualsTo(s_value1));
            Assert.IsTrue(_myDataCache.GetOrAdd(s_key2, () => value_bk_2).EqualsTo(s_value2));
            Assert.IsTrue(_myDataCache.GetOrAdd(s_key3, () => value_bk_3).EqualsTo(value_bk_3));
            Assert.IsTrue(_myDataCache.GetOrAdd(s_key4, () => value_bk_4).EqualsTo(value_bk_4));
        }

        [TestMethod]
        public void TestTryGet()
        {
            _myDataCache.Add(s_key1, s_value1);
            Assert.AreEqual(TrackState.Added, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key1)).Select(u => u.Value.State).FirstOrDefault());
            _store.Put(s_key2.ToArray(), s_value2.ToArray());
            _store.Put(s_key3.ToArray(), s_value3.ToArray());
            _myDataCache.Delete(s_key3);
            Assert.AreEqual(TrackState.Deleted, _myDataCache.GetChangeSet().Where(u => u.Key.Equals(s_key3)).Select(u => u.Value.State).FirstOrDefault());

            Assert.IsTrue(_myDataCache.TryGet(s_key1).EqualsTo(s_value1));
            Assert.IsTrue(_myDataCache.TryGet(s_key2).EqualsTo(s_value2));
            Assert.IsNull(_myDataCache.TryGet(s_key3));
        }

        [TestMethod]
        public void TestFindInvalid()
        {
            using var store = new MemoryStore();
            using var myDataCache = new StoreCache(store);
            myDataCache.Add(s_key1, s_value1);

            store.Put(s_key2.ToArray(), s_value2.ToArray());
            store.Put(s_key3.ToArray(), s_value3.ToArray());
            store.Put(s_key4.ToArray(), s_value3.ToArray());

            var items = myDataCache.Find(SeekDirection.Forward).GetEnumerator();
            Assert.IsTrue(items.MoveNext());
            Assert.AreEqual(s_key1, items.Current.Key);

            myDataCache.TryGet(s_key3); // GETLINE

            Assert.IsTrue(items.MoveNext());
            Assert.AreEqual(s_key2, items.Current.Key);
            Assert.IsTrue(items.MoveNext());
            Assert.AreEqual(s_key3, items.Current.Key);
            Assert.IsTrue(items.MoveNext());
            Assert.AreEqual(s_key4, items.Current.Key);
            Assert.IsFalse(items.MoveNext());
        }

        [TestMethod]
        public void TestFindInvalidWithOffset()
        {
            using var store = new MemoryStore();
            using var myDataCache = new StoreCache(store);
            myDataCache.Add(s_key1, s_value1);

            store.Put(s_key2.ToArray(), s_value2.ToArray());
            store.Put(s_key3.ToArray(), s_value3.ToArray());
            store.Put(s_key4.ToArray(), s_value3.ToArray());

            var items = myDataCache.Find(SeekDirection.Forward, 1).GetEnumerator();
            Assert.IsTrue(items.MoveNext());
            Assert.AreEqual(s_key2, items.Current.Key);

            myDataCache.TryGet(s_key3); // GETLINE

            Assert.IsTrue(items.MoveNext());
            Assert.AreEqual(s_key3, items.Current.Key);
            Assert.IsTrue(items.MoveNext());
            Assert.AreEqual(s_key4, items.Current.Key);
            Assert.IsFalse(items.MoveNext());
        }

        /// <summary>
        /// Verifies that Find(prefix, Backward, start) counts <paramref name="start"/> against
        /// prefix-matching keys only, not against the backward seekPrefix sentinel.
        /// For a backward scan the internal seekPrefix is keyPrefix with its last non-0xFF byte
        /// incremented. If that sentinel key exists in the store it must not consume a start slot.
        /// Exercises the empty-overlay (direct SeekInternal) path.
        /// </summary>
        [TestMethod]
        public void TestFindBackwardWithStartSkipsOnlySentinelKey_EmptyCache()
        {
            using var store = new MemoryStore();
            using var cache = new StoreCache(store);

            // prefix = [0x00, 0x00, 0x00, 0x00]  (4-byte, matches StorageKey layout)
            // backward seekPrefix = [0x00, 0x00, 0x00, 0x01]  (last byte incremented)
            var prefix = new byte[] { 0x00, 0x00, 0x00, 0x00 };
            var key1 = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x01 }; // prefix match, "smaller"
            var key2 = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x02 }; // prefix match, "larger"
            var sentinel = new byte[] { 0x00, 0x00, 0x00, 0x01 };       // exactly the backward seekPrefix

            store.Put(key1, [0x01]);
            store.Put(key2, [0x02]);
            store.Put(sentinel, [0xFF]); // this key must NOT consume the start offset

            // Backward order without start: key2, key1.
            // With start=1 the first prefix match (key2) must be skipped → only key1 returned.
            var results = cache.Find(prefix, SeekDirection.Backward, 1).ToList();

            Assert.HasCount(1, results,
                "start=1 should skip exactly one prefix-matching key (key2); " +
                "the sentinel must not count toward the start offset.");
            Assert.IsTrue(results[0].Key.ToArray().SequenceEqual(key1),
                "The remaining result must be key1, not key2.");
        }

        /// <summary>
        /// Same as <see cref="TestFindBackwardWithStartSkipsOnlySentinelKey_EmptyCache"/> but
        /// with a cached entry in the backward seek range.
        /// </summary>
        [TestMethod]
        public void TestFindBackwardWithStartSkipsOnlySentinelKey_WithOverlay()
        {
            using var store = new MemoryStore();
            using var cache = new StoreCache(store);

            var prefix = new byte[] { 0x00, 0x00, 0x00, 0x00 };
            var key1 = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x01 };
            var key2 = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x02 };
            var sentinel = new byte[] { 0x00, 0x00, 0x00, 0x01 };

            store.Put(key1, [0x01]);
            store.Put(key2, [0x02]);
            store.Put(sentinel, [0xFF]);

            // Override a matching key so the backward seek must merge both sources.
            cache.Add(key2, new StorageItem([0xAA]));

            var results = cache.Find(prefix, SeekDirection.Backward, 1).ToList();

            Assert.HasCount(1, results,
                "start=1 should skip exactly one prefix-matching key (key2) even with a non-empty overlay; " +
                "the sentinel must not count toward the start offset.");
            Assert.IsTrue(results[0].Key.ToArray().SequenceEqual(key1),
                "The remaining result must be key1, not key2.");
        }
    }
}
