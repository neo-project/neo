// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.MemoryPool.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using System.Reflection;

namespace Neo.Benchmarks.Network
{
    [Config(typeof(DisableOptimizeCheckConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_MemoryPool
    {
        private NeoSystem _system;
        private MemoryPool _pool;
        private Func<UInt256[]> _getHashes;

        private sealed class PoolTransaction : Transaction
        {
            public override VerifyResult VerifyStateDependent(ProtocolSettings settings, DataCache snapshot,
                TransactionVerificationContext context, IEnumerable<Transaction> conflictsList) => VerifyResult.Succeed;
        }

        [GlobalSetup]
        public void Setup()
        {
            var settings = ProtocolSettings.Load(Path.Combine(AppContext.BaseDirectory, "config.json"));
            _system = new NeoSystem(settings);
            _pool = new MemoryPool(_system);
            using var snapshot = _system.GetSnapshotCache();

            // Bind internal methods once so the same benchmark can run on both revisions.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var add = typeof(MemoryPool).GetMethod("TryAdd", flags)
                .CreateDelegate<Func<Transaction, DataCache, VerifyResult>>(_pool);
            for (uint i = 0; i < 10_000; i++)
            {
                var tx = new PoolTransaction
                {
                    Nonce = i,
                    NetworkFee = i,
                    Signers = [new Signer { Account = UInt160.Zero }],
                    Attributes = [],
                    Witnesses = [Witness.Empty],
                    Script = new byte[] { 0x40 }
                };
                if (add(tx, snapshot) != VerifyResult.Succeed)
                    throw new InvalidOperationException("Failed to populate the memory pool.");
            }

            _getHashes = typeof(MemoryPool).GetMethod("GetVerifiedTransactionHashes", flags)
                ?.CreateDelegate<Func<UInt256[]>>(_pool) ?? OriginalHashes;
            if (!_getHashes().SequenceEqual(OriginalHashes()))
                throw new InvalidOperationException("Unexpected inventory order.");
        }

        private UInt256[] OriginalHashes() => _pool.GetVerifiedTransactions().Select(tx => tx.Hash).ToArray();

        [Benchmark]
        public UInt256[] InventoryHashes() => _getHashes();

        [Benchmark]
        public Transaction[] Top512() => _pool.GetSortedVerifiedTransactions(512);

        [Benchmark]
        public Transaction[] AllSorted() => _pool.GetSortedVerifiedTransactions();

        [GlobalCleanup]
        public void Cleanup() => _system.Dispose();
    }
}
