// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.StorageIterator.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Iterators;
using Neo.VM;
using Neo.VM.Types;

namespace Neo.Benchmarks
{
    [Config(typeof(Network.DisableOptimizeCheckConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_StorageIterator
    {
        private NeoSystem _system;
        private StoreCache _snapshot;
        private IteratorEngine _engine;
        private IIterator _keys;
        private IIterator _values;

        [GlobalSetup]
        public void Setup()
        {
            var settings = ProtocolSettings.Load(Path.Combine(AppContext.BaseDirectory, "config.json"));
            _system = new NeoSystem(settings);
            _snapshot = _system.GetSnapshotCache();
            var value = BinarySerializer.Serialize(new ByteString(new byte[64]), ExecutionEngineLimits.Default);
            _snapshot.Add(StorageKey.Create(1, 2, (byte)3), new StorageItem(value));
            _engine = new IteratorEngine(_snapshot, settings);
            _keys = _engine.Open(FindOptions.KeysOnly | FindOptions.RemovePrefix);
            _values = _engine.Open(FindOptions.ValuesOnly | FindOptions.DeserializeValues);
        }

        [Benchmark]
        public StackItem KeysOnly() => _keys.Value(out _);

        [Benchmark]
        public StackItem DeserializeValues() => _values.Value(out _);

        [GlobalCleanup]
        public void Cleanup()
        {
            _keys.Dispose();
            _values.Dispose();
            _engine.Dispose();
            _snapshot.Dispose();
            _system.Dispose();
        }

        private sealed class IteratorEngine(DataCache snapshot, ProtocolSettings settings)
            : ApplicationEngine(TriggerType.Application, null, snapshot, null, settings, TestModeGas)
        {
            public IIterator Open(FindOptions options)
            {
                var iterator = Find(new StorageContext { Id = 1 }, [2], options);
                if (!iterator.Next()) throw new InvalidOperationException("Missing storage entry.");
                return iterator;
            }
        }
    }
}
