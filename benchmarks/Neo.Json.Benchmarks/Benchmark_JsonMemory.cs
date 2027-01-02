// Copyright (C) 2015-2027 The Neo Project.
//
// Benchmark_JsonMemory.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;

namespace Neo.Json.Benchmarks
{
    [MemoryDiagnoser]
    [CsvMeasurementsExporter]
    [MarkdownExporter]
    public class Benchmark_JsonMemory
    {
        private JArray _array = new();
        private JObject _object = new();
        private JString _largeString = new("");
        private JString _smallString = new("");

        [GlobalSetup]
        public void Setup()
        {
            _array = new JArray();
            _object = new JObject();

            for (int i = 0; i < 2048; i++)
                _array.Add(new JNumber(i));

            for (int i = 0; i < 256; i++)
                _object[$"key{i}"] = new JArray(new JNumber(i), new JNumber(i + 1));

            _largeString = new JString(new string('x', 100_000));
            _smallString = new JString("x");
        }

        [Benchmark]
        public JToken CloneArray2048() => _array.Clone();

        [Benchmark]
        public byte[] EncodeArray2048() => _array.ToByteArray(false);

        [Benchmark]
        public byte[] EncodeObject256() => _object.ToByteArray(false);

        [Benchmark]
        public byte[] EncodeLargeString() => _largeString.ToByteArray(false);

        [Benchmark]
        public byte[] EncodeSmallString() => _smallString.ToByteArray(false);
    }
}
