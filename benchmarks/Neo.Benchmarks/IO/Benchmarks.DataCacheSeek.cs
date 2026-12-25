// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.DataCacheSeek.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.Persistence;
using Neo.Persistence.Providers;
using Neo.SmartContract;

namespace Neo.Benchmarks
{
    [Config(typeof(Network.DisableOptimizeCheckConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_DataCacheSeek
    {
        private readonly MemoryStore _store = new();
        private StoreCache _cache;
        private byte[] _tail;

        [Params(100, 10_000)]
        public int Count { get; set; }

        [GlobalSetup]
        public void Setup()
        {
            _cache = new StoreCache(_store, false);
            var random = new Random(42);
            var indices = Enumerable.Range(0, Count).ToArray();
            random.Shuffle(indices);
            foreach (int i in indices)
                _cache.Add(StorageKey.Create(1, 2, i), new StorageItem(new byte[32]));
            _tail = StorageKey.Create(1, 2, Count - 2).ToArray();
            if (SeekTail() != 2 || SeekAll() != Count)
                throw new InvalidOperationException("Unexpected seek result count.");
        }

        [Benchmark]
        public int SeekTail() => _cache.Seek(_tail).Count();

        [Benchmark]
        public int SeekAll() => _cache.Seek().Count();

        [GlobalCleanup]
        public void Cleanup()
        {
            _cache.Dispose();
            _store.Dispose();
        }
    }
}
