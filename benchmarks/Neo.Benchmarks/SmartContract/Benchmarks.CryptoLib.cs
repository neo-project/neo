// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.CryptoLib.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System.Collections.Immutable;

namespace Neo.Benchmark.SmartContract
{
    [Config(typeof(BenchmarkConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_CryptoLib
    {
        private NeoSystem _system = null!;
        private StoreCache _snapshot = null!;
        private byte[] _script = null!;

        [Params("sha256", "murmur32", "verifyWithEd25519")]
        public string Operation { get; set; } = null!;

        // Include the largest item accepted by the VM.
        [Params(32, 4096, 131070)]
        public int Size { get; set; }

        [GlobalSetup]
        public void Setup()
        {
            var settings = ProtocolSettings.Load(Path.Combine(AppContext.BaseDirectory, "config.json")) with
            {
                Hardforks = Enum.GetValues<Hardfork>().ToImmutableDictionary(hf => hf, _ => 0u)
            };
            _system = new NeoSystem(settings, (string)null);
            _snapshot = _system.GetSnapshotCache();

            var data = new byte[Size];
            new Random(42).NextBytes(data);
            var key = new byte[32];
            object[] args = Operation switch
            {
                "murmur32" => [data, 42],
                "verifyWithEd25519" => [data, Ed25519.GetPublicKey(key), Ed25519.Sign(key, data)],
                _ => [data]
            };
            using var builder = new ScriptBuilder();
            builder.EmitDynamicCall(NativeContract.CryptoLib.Hash, Operation, args);
            _script = builder.ToArray();
            if (Operation == "verifyWithEd25519" && !Invoke().GetBoolean())
                throw new InvalidOperationException("Signature verification failed.");
        }

        [GlobalCleanup]
        public void Cleanup()
        {
            _snapshot.Dispose();
            _system.Dispose();
        }

        [Benchmark]
        public VM.Types.StackItem Invoke()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, _snapshot, settings: _system.Settings);
            engine.LoadScript(_script);
            if (engine.Execute() != VMState.HALT)
                throw new InvalidOperationException(Operation, engine.FaultException);
            return engine.ResultStack.Pop();
        }
    }
}
