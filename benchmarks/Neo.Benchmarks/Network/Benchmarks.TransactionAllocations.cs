// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.TransactionAllocations.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.Json;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;

namespace Neo.Benchmarks.Network
{
    [Config(typeof(DisableOptimizeCheckConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_TransactionAllocations
    {
        private readonly Transaction _transaction = new()
        {
            Signers = [new Signer { Account = UInt160.Zero }],
            Witnesses = [Witness.Empty],
            Attributes = [],
            Script = new byte[] { 0x40 }
        };

        private readonly Transaction _multiple = new()
        {
            Signers = Enumerable.Range(1, 4)
                .Select(i => new Signer { Account = new UInt160(Enumerable.Repeat((byte)i, UInt160.Length).ToArray()) })
                .ToArray(),
            Witnesses = [Witness.Empty, Witness.Empty, Witness.Empty, Witness.Empty],
            Attributes = [new HighPriorityAttribute()],
            Script = new byte[] { 0x40 }
        };

        [GlobalSetup]
        public void Setup()
        {
            _ = _transaction.Hash;
            _ = _multiple.Hash;
        }

        [Benchmark]
        public DynamicPriceTable CreateEngineWithTransaction()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, _transaction, null, settings: ProtocolSettings.Default);
            return engine.DynamicPriceTable;
        }

        [Benchmark]
        public bool FirstEmptyAttributeLookup()
        {
            _transaction.Attributes = [];
            return _transaction.GetAttributes<Conflicts>().Any();
        }

        [Benchmark]
        public UInt160[] SignerAccounts() => _transaction.GetScriptHashesForVerifying(null);

        [Benchmark]
        public JObject TransactionJson() => _transaction.ToJson(ProtocolSettings.Default);

        [Benchmark]
        public JObject TransactionJsonFourSigners() => _multiple.ToJson(ProtocolSettings.Default);
    }
}
