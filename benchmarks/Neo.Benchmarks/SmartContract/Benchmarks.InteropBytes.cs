// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.InteropBytes.cs file belongs to the neo project and is free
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
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.VM;
using System.Collections.Immutable;
using System.Text;

namespace Neo.Benchmark.SmartContract
{
    [Config(typeof(BenchmarkConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_InteropBytes
    {
        private NeoSystem _system;
        private StoreCache _snapshot;
        private Script _script;
        private ContractState _caller;
        private Block _block;
        private readonly Transaction _tx = new()
        {
            Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.Global }],
            Script = new byte[] { (byte)OpCode.RET },
            Attributes = [],
            Witnesses = []
        };

        [ParamsSource(nameof(Cases))]
        public string Case { get; set; }

        public static IEnumerable<string> Cases =>
        [
            "checkWitness", "log", "notify", "deploy/2", "deploy/3",
            "getBlock", "getTransactionFromBlock", "jsonDeserialize", "base64Encode",
            "base58Encode", "base58CheckEncode", "hexEncode", "memoryCompare",
            "memorySearch/2", "memorySearch/3", "memorySearch/4", "put", "get/1", "get/2",
            "getExpiration/1", "getExpiration/2", "delete", "find/2", "find/3", "renew"
        ];

        [GlobalSetup]
        public void Setup()
        {
            var settings = ProtocolSettings.Load(Path.Combine(AppContext.BaseDirectory, "config.json")) with
            {
                Hardforks = Enum.GetValues<Hardfork>().ToImmutableDictionary(hf => hf, _ => 0u)
            };
            _system = new NeoSystem(settings, (string)null);
            _snapshot = _system.GetSnapshotCache();
            _block = new Block
            {
                Header = new Header
                {
                    Index = 1,
                    Timestamp = 1,
                    PrevHash = NativeContract.Ledger.CurrentHash(_snapshot),
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    Witness = Witness.Empty
                },
                Transactions = []
            };

            var nef = new NefFile { Compiler = "", Source = "", Tokens = [], Script = _tx.Script };
            nef.CheckSum = NefFile.ComputeChecksum(nef);
            var manifest = """
                {"name":"Benchmark","groups":[],"features":{},"supportedstandards":[],
                 "abi":{"methods":[{"name":"main","parameters":[],"returntype":"Void","offset":0,"safe":true}],
                        "events":[{"name":"BenchEvent","parameters":[]}]},
                 "permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}
                """.PadRight(1024);
            _caller = new ContractState { Hash = NativeContract.GAS.Hash, Manifest = ContractManifest.Parse(manifest), Nef = nef };
            var key = new byte[32];
            var data = Enumerable.Repeat((byte)'a', 1024).ToArray();
            var needle = Enumerable.Repeat((byte)'b', 32).ToArray();
            var storage = NativeContract.TemporaryStorage.Hash;
            var put = new object[] { key, data, 1000 };
            var method = Case.Split('/')[0];
            if (method is "get" or "getExpiration" or "delete" or "find" or "renew")
            {
                using var seed = new ScriptBuilder();
                seed.EmitDynamicCall(storage, "put", put);
                Execute(_snapshot, seed.ToArray());
            }

            using var builder = new ScriptBuilder();
            var std = NativeContract.StdLib.Hash;
            switch (Case)
            {
                case "checkWitness":
                    builder.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness, UInt160.Zero);
                    break;
                case "log":
                    builder.EmitSysCall(ApplicationEngine.System_Runtime_Log, data);
                    break;
                case "notify":
                    builder.Emit(OpCode.NEWARRAY0).EmitPush("BenchEvent").EmitSysCall(ApplicationEngine.System_Runtime_Notify);
                    break;
                case "deploy/2":
                case "deploy/3":
                    var bytes = Encoding.UTF8.GetBytes(manifest);
                    object[] args = Case == "deploy/2" ? [nef.ToArray(), bytes] : [nef.ToArray(), bytes, 42];
                    builder.EmitDynamicCall(NativeContract.ContractManagement.Hash, method, args);
                    break;
                case "getBlock":
                    builder.EmitDynamicCall(NativeContract.Ledger.Hash, method, _block.PrevHash);
                    break;
                case "getTransactionFromBlock":
                    builder.EmitDynamicCall(NativeContract.Ledger.Hash, method, UInt256.Zero, 0);
                    break;
                case "jsonDeserialize":
                    data[0] = data[^1] = (byte)'"';
                    builder.EmitDynamicCall(std, method, data);
                    break;
                case "base64Encode":
                case "hexEncode":
                    builder.EmitDynamicCall(std, method, data);
                    break;
                case "base58Encode":
                case "base58CheckEncode":
                    builder.EmitDynamicCall(std, method, data[..64]);
                    break;
                case "memoryCompare":
                    builder.EmitDynamicCall(std, method, data, data);
                    break;
                case "memorySearch/2":
                    builder.EmitDynamicCall(std, method, data, needle);
                    break;
                case "memorySearch/3":
                    builder.EmitDynamicCall(std, method, data, needle, 1);
                    break;
                case "memorySearch/4":
                    builder.EmitDynamicCall(std, method, data, needle, data.Length, true);
                    break;
                case "put":
                    builder.EmitDynamicCall(storage, method, put);
                    break;
                case "get/1":
                case "getExpiration/1":
                case "delete":
                    builder.EmitDynamicCall(storage, method, key);
                    break;
                case "get/2":
                case "getExpiration/2":
                    builder.EmitDynamicCall(storage, method, _caller.Hash, key);
                    break;
                case "find/2":
                    builder.EmitDynamicCall(storage, method, key, FindOptions.None);
                    break;
                case "find/3":
                    builder.EmitDynamicCall(storage, method, _caller.Hash, key, FindOptions.None);
                    break;
                case "renew":
                    builder.EmitDynamicCall(storage, method, key, 2000);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(Case));
            }
            _script = builder.ToArray();
        }

        [GlobalCleanup]
        public void Cleanup()
        {
            _snapshot.Dispose();
            _system.Dispose();
        }

        // Isolate writes and deployments while keeping the same initial state for each call.
        [Benchmark]
        public void Run() => Execute(_snapshot.CloneCache(), _script);

        private void Execute(DataCache snapshot, Script script)
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, _tx, snapshot, _block, _system.Settings, 200_00000000);
            var state = engine.LoadScript(script).GetState<ExecutionContextState>();
            state.ScriptHash = _caller.Hash;
            if (Case == "notify") state.Contract = _caller;
            if (engine.Execute() != VMState.HALT)
                throw new InvalidOperationException($"Execution failed for {Case}.", engine.FaultException);
        }
    }
}
