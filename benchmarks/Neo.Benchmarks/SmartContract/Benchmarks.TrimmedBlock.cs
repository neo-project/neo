// Copyright (C) 2015-2027 The Neo Project.
//
// Benchmarks.TrimmedBlock.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using System.Reflection;

namespace Neo.Benchmarks
{
    [Config(typeof(Network.DisableOptimizeCheckConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_TrimmedBlock
    {
        private Block _block;
        private Func<Block, ReadOnlyMemory<byte>> _serialize;

        [Params(0, 10, 100, 512)]
        public int TransactionCount { get; set; }

        [GlobalSetup]
        public void Setup()
        {
            _block = new Block
            {
                Header = new Header
                {
                    PrevHash = UInt256.Zero,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    Witness = new Witness
                    {
                        InvocationScript = new byte[330],
                        VerificationScript = new byte[247]
                    }
                },
                Transactions = new Transaction[TransactionCount]
            };
            for (int i = 0; i < TransactionCount; i++)
            {
                _block.Transactions[i] = new Transaction
                {
                    Nonce = (uint)i,
                    Signers = [new Signer { Account = UInt160.Zero }],
                    Attributes = [],
                    Script = new byte[] { 0x40 },
                    Witnesses = [Witness.Empty]
                };
            }

            // Resolve the internal writer once and warm the transaction hashes for both paths.
            _serialize = typeof(TrimmedBlock).GetMethod(nameof(TrimmedBlock.Serialize), BindingFlags.Static | BindingFlags.NonPublic)
                .CreateDelegate<Func<Block, ReadOnlyMemory<byte>>>();
            if (!CreateThenSerialize().AsSpan().SequenceEqual(SerializeDirectly().Span))
                throw new InvalidOperationException("The trimmed block encodings differ.");
        }

        [Benchmark(Baseline = true)]
        public byte[] CreateThenSerialize() => TrimmedBlock.Create(_block).ToArray();

        [Benchmark]
        public ReadOnlyMemory<byte> SerializeDirectly() => _serialize(_block);
    }
}
