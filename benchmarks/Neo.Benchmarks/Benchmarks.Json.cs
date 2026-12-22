// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.Json.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.Json;

namespace Neo.Benchmarks
{
    [Config(typeof(Network.DisableOptimizeCheckConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_Json
    {
        private readonly JObject _json = new() { ["text"] = new string('x', 4096), ["n"] = 1 };
        private readonly JObject[] _rows = Enumerable.Range(0, 100)
            .Select(i => new JObject { ["value"] = i }).ToArray();

        [Benchmark]
        public JArray ProjectToArray() => new(_rows.Select(static row => row["value"]));

        [Benchmark]
        public string JsonText() => _json.ToString(false);

        [Benchmark]
        public byte[] JsonBytes() => _json.ToByteArray(false);
    }
}
