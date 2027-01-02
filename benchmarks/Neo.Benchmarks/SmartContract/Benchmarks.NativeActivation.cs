// Copyright (C) 2015-2027 The Neo Project.
//
// Benchmarks.NativeActivation.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.Persistence.Providers;
using Neo.SmartContract;
using Neo.VM;
using System.Collections.Immutable;

namespace Neo.Benchmarks
{
    [Config(typeof(Network.DisableOptimizeCheckConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_NativeActivation
    {
        private ProtocolSettings _settings;
        private MemoryStore _store;
        private StoreCache _snapshot;
        private Block _block;
        private Script _onPersist;
        private Script _postPersist;

        [Params(false, true)]
        public bool Huyao { get; set; }

        [GlobalSetup]
        public void Setup()
        {
            var hardforks = Enum.GetValues<Hardfork>()
                .Where(hf => hf <= Hardfork.HF_Huyao)
                .ToImmutableDictionary(hf => hf, hf => hf == Hardfork.HF_Huyao && !Huyao ? 100u : 0u);
            _settings = ProtocolSettings.Load(Path.Combine(AppContext.BaseDirectory, "config.json")) with { Hardforks = hardforks };
            _store = new MemoryStore();
            _snapshot = new StoreCache(_store.GetSnapshot());
            _onPersist = CreateScript(ApplicationEngine.System_Contract_NativeOnPersist);
            _postPersist = CreateScript(ApplicationEngine.System_Contract_NativePostPersist);

            var genesis = NeoSystem.CreateGenesisBlock(_settings);
            Execute(_snapshot, genesis, TriggerType.OnPersist, _onPersist);
            Execute(_snapshot, genesis, TriggerType.PostPersist, _postPersist);
            _snapshot.Commit();
            _block = new Block
            {
                Header = new Header
                {
                    Index = 1,
                    PrevHash = genesis.Hash,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = genesis.NextConsensus,
                    Timestamp = genesis.Timestamp + _settings.MillisecondsPerBlock,
                    Witness = Witness.Empty
                },
                Transactions = []
            };
        }

        [GlobalCleanup]
        public void Cleanup()
        {
            _snapshot.Dispose();
            _store.Dispose();
        }

        [Benchmark]
        public void PersistEmptyBlock()
        {
            // Discard the writes after both scripts so every iteration starts at genesis.
            var snapshot = _snapshot.CloneCache();
            Execute(snapshot, _block, TriggerType.OnPersist, _onPersist);
            Execute(snapshot, _block, TriggerType.PostPersist, _postPersist);
        }

        private static Script CreateScript(InteropDescriptor syscall)
        {
            using var builder = new ScriptBuilder();
            builder.EmitSysCall(syscall);
            return builder.ToArray();
        }

        private void Execute(DataCache snapshot, Block block, TriggerType trigger, Script script)
        {
            using var engine = ApplicationEngine.Create(trigger, null, snapshot, block, _settings, 0);
            engine.LoadScript(script);
            if (engine.Execute() != VMState.HALT)
                throw new InvalidOperationException($"{trigger} failed.", engine.FaultException);
        }
    }
}
