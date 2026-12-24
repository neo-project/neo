// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.RuntimeNotify.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using VMArray = Neo.VM.Types.Array;

namespace Neo.Benchmarks
{
    [Config(typeof(Network.DisableOptimizeCheckConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_RuntimeNotify
    {
        private const int BatchSize = 128;
        private static readonly byte[] s_name = "Event"u8.ToArray();
        private VMArray _state;

        [Params(32, 1018)]
        public int PayloadSize { get; set; }

        [GlobalSetup]
        public void Setup() => _state = new VMArray { new byte[PayloadSize] };

        [Benchmark(OperationsPerInvoke = BatchSize)]
        public int Notify()
        {
            using var engine = new NotifyEngine();
            for (int i = 0; i < BatchSize; i++)
                engine.Emit(_state);
            return engine.Notifications.Count;
        }

        private sealed class NotifyEngine : ApplicationEngine
        {
            public NotifyEngine() : base(TriggerType.Application, null, null, null, ProtocolSettings.Default, TestModeGas)
            {
                LoadScript(Array.Empty<byte>());
                CurrentContext.GetState<ExecutionContextState>().Contract = new ContractState
                {
                    Hash = UInt160.Zero,
                    Nef = null,
                    Manifest = new ContractManifest
                    {
                        Name = "Benchmark",
                        Groups = [],
                        SupportedStandards = [],
                        Abi = new ContractAbi
                        {
                            Methods = [],
                            Events = [new ContractEventDescriptor
                            {
                                Name = "Event",
                                Parameters = [new ContractParameterDefinition { Name = "data", Type = ContractParameterType.ByteArray }]
                            }]
                        },
                        Permissions = [],
                        Trusts = WildcardContainer<ContractPermissionDescriptor>.CreateWildcard()
                    }
                };
            }

            public void Emit(VMArray state) => RuntimeNotify(s_name, state);
        }
    }
}
