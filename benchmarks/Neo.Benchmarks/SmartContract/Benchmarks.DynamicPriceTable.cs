// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.DynamicPriceTable.cs file belongs to the neo project and is free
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
using Neo.VM;
using System.Collections.Immutable;

namespace Neo.Benchmark.SmartContract
{
    [Config(typeof(BenchmarkConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_DynamicPriceTable
    {
        private const int WorkerCount = 8;
        private const int EnginesPerWorker = 256;
        private const int ConcurrentBatchSize = WorkerCount * EnginesPerWorker;

        private static readonly ParallelOptions ParallelOpts = new() { MaxDegreeOfParallelism = WorkerCount };
        private static readonly DynamicPriceTable.PriceFunc Price = _ => 42;

        private DynamicPriceTable _table = null!;
        private ProtocolSettings _settings = null!;
        private NeoSystem _system = null!;
        private StoreCache[] _snapshots = null!;

        [GlobalSetup]
        public void Setup()
        {
            _table = new DynamicPriceTable();
            _table[OpCode.PUSH1] = Price;

            var hardforks = Enum.GetValues<Hardfork>().ToImmutableDictionary(hf => hf, _ => 0u);
            var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
            _settings = ProtocolSettings.Load(configPath) with { Hardforks = hardforks };
            _system = new NeoSystem(_settings, (string)null);
            _snapshots = new StoreCache[WorkerCount];
            for (int i = 0; i < WorkerCount; i++)
            {
                _snapshots[i] = _system.GetSnapshotCache();
                using var warmup = ApplicationEngine.Create(TriggerType.Application, null, _snapshots[i], settings: _settings);
            }
        }

        [GlobalCleanup]
        public void Cleanup()
        {
            foreach (var snapshot in _snapshots)
                snapshot.Dispose();
            _system.Dispose();
        }

        [Benchmark]
        public DynamicPriceTable Clone() => _table.Clone();

        [Benchmark]
        public DynamicPriceTable.PriceFunc ReadPrice() => _table[OpCode.PUSH1];

        [Benchmark]
        public void WritePrice() => _table[OpCode.PUSH1] = Price;

        [Benchmark]
        public DynamicPriceTable CloneThenWrite()
        {
            var clone = _table.Clone();
            clone[OpCode.PUSH1] = null;
            return clone;
        }

        [Benchmark]
        public void EngineCreate()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshots[0], settings: _settings);
        }

        [Benchmark(OperationsPerInvoke = ConcurrentBatchSize)]
        public void ConcurrentEngineCreate()
        {
            Parallel.For(0, WorkerCount, ParallelOpts, worker =>
            {
                var snapshot = _snapshots[worker];
                for (int i = 0; i < EnginesPerWorker; i++)
                {
                    using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: _settings);
                }
            });
        }
    }
}
