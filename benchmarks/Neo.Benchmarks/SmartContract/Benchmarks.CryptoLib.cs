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
using Neo.Wallets;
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

        public sealed record BenchmarkInput(string Operation, int Size)
        {
            public override string ToString() => Operation switch
            {
                "recoverSecp256K1" or "bls12381Deserialize" or "bls12381Mul" => Operation,
                _ => $"{Operation.Replace("verifyWith", "")}/{Size}"
            };
        }

        [ParamsSource(nameof(Cases))]
        public BenchmarkInput Input { get; set; } = null!;

        public static IEnumerable<BenchmarkInput> Cases()
        {
            foreach (var method in new[] { "sha256", "ripemd160", "keccak256", "murmur32", "verifyWithECDsa", "verifyWithEd25519" })
                foreach (int size in new[] { 32, 4096, 131070 })
                    yield return new(method, size);

            yield return new("recoverSecp256K1", 32);
            yield return new("bls12381Deserialize", 48);
            yield return new("bls12381Mul", 32);
        }

        [GlobalSetup]
        public void Setup()
        {
            var settings = ProtocolSettings.Load(Path.Combine(AppContext.BaseDirectory, "config.json")) with
            {
                Hardforks = Enum.GetValues<Hardfork>().ToImmutableDictionary(hf => hf, _ => 0u)
            };
            _system = new NeoSystem(settings, (string)null);
            _snapshot = _system.GetSnapshotCache();

            var (operation, size) = Input;
            var data = new byte[size];
            new Random(42).NextBytes(data);
            using var builder = new ScriptBuilder();
            var hash = NativeContract.CryptoLib.Hash;
            switch (operation)
            {
                case "murmur32":
                    builder.EmitDynamicCall(hash, operation, data, 42);
                    break;
                case "verifyWithECDsa":
                    var key = new KeyPair(Enumerable.Repeat((byte)1, 32).ToArray());
                    builder.EmitDynamicCall(hash, operation, data, key.PublicKey.EncodePoint(true),
                        Crypto.Sign(data, key), (int)NamedCurveHash.secp256r1SHA256);
                    break;
                case "verifyWithEd25519":
                    var seed = new byte[32];
                    builder.EmitDynamicCall(hash, operation, data, Ed25519.GetPublicKey(seed), Ed25519.Sign(seed, data));
                    break;
                case "recoverSecp256K1":
                    builder.EmitDynamicCall(hash, operation,
                        "5ae8317d34d1e595e3fa7247db80c0af4320cce1116de187f8f7e2e099c0d8d0".HexToBytes(),
                        ("45c0b7f8c09a9e1f1cea0c25785594427b6bf8f9f878a8af0b1abbb48e16d092" +
                         "0d8becd0c220f67c51217eecfd7184ef0732481c843857e6bc7fc095c4f6b78801").HexToBytes());
                    break;
                case "bls12381Deserialize":
                case "bls12381Mul":
                    if (operation == "bls12381Mul")
                    {
                        data[^1] = 0; // Keep the little-endian scalar in range.
                        builder.EmitPush(false);
                        builder.EmitPush(data);
                    }
                    builder.EmitDynamicCall(hash, "bls12381Deserialize",
                        "97f1d3a73197d7942695638c4fa9ac0fc3688c4f9774b905a14e3a3f171bac586c55e83ff97a1aeffb3af00adb22c6bb".HexToBytes());
                    if (operation == "bls12381Mul")
                    {
                        builder.EmitPush(3);
                        builder.Emit(OpCode.PACK);
                        builder.EmitPush(CallFlags.All);
                        builder.EmitPush(operation);
                        builder.EmitPush(hash);
                        builder.EmitSysCall(ApplicationEngine.System_Contract_Call);
                    }
                    break;
                default:
                    builder.EmitDynamicCall(hash, operation, data);
                    break;
            }
            _script = builder.ToArray();
            var result = Invoke();
            if (result.IsNull || (operation is "verifyWithECDsa" or "verifyWithEd25519" && !result.GetBoolean()))
                throw new InvalidOperationException(operation);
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
                throw new InvalidOperationException(Input.Operation, engine.FaultException);
            return engine.ResultStack.Pop();
        }
    }
}
