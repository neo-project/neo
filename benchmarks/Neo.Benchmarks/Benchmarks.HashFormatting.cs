// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.HashFormatting.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;

namespace Neo.Benchmarks
{
    [Config(typeof(Network.DisableOptimizeCheckConfig))]
    [MemoryDiagnoser]
    public class Benchmarks_HashFormatting
    {
        private readonly UInt160 _hash160 = UInt160.Parse("0x0123456789abcdef0123456789abcdef01234567");
        private readonly UInt256 _hash256 = UInt256.Parse("0x0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

        [Benchmark]
        public string FormatUInt160() => _hash160.ToString();

        [Benchmark]
        public string FormatUInt256() => _hash256.ToString();
    }
}
