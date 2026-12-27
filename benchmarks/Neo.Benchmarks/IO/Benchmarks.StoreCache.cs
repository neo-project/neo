// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.StoreCache.cs file belongs to the neo project and is free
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
    public class Benchmarks_StoreCache
    {
        private readonly StorageKey _key = StorageKey.Create(1, 2);
        private MemoryStore _store;
        private StoreCache _cache;
        private byte[] _value;

        [Params(32, 4096)]
        public int ValueSize { get; set; }

        [GlobalSetup]
        public void Setup()
        {
            _value = new byte[ValueSize];
            _store = new MemoryStore();
            _cache = new StoreCache(_store.GetSnapshot());
            _cache.Add(_key, new StorageItem(_value));
            _cache.Commit();
        }

        [Benchmark]
        public void CommitUpdate()
        {
            _cache.GetAndChange(_key).Value = _value;
            _cache.Commit();
        }

        [GlobalCleanup]
        public void Cleanup()
        {
            _cache.Dispose();
            _store.Dispose();
        }
    }
}
