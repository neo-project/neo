// Copyright (C) 2015-2026 The Neo Project.
//
// Benchmarks.ECPoint.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using BenchmarkDotNet.Attributes;
using Neo.Cryptography.ECC;
using Neo.SmartContract;

namespace Neo.Benchmark
{
    [MemoryDiagnoser]
    public class Benchmarks_ECPoint
    {
        private readonly ECPoint _point = ECCurve.Secp256r1.G;
        private readonly byte[] _encoded = ECCurve.Secp256r1.G.EncodePoint(true);

        [Benchmark(Baseline = true)]
        public UInt160 SignatureScriptHash() => Contract.CreateSignatureRedeemScript(_point).ToScriptHash();

        [Benchmark]
        public UInt160 CachedScriptHash() => _point.ToSignatureRedeemScriptHash();

        [Benchmark]
        public UInt160 DecodeAndHash() =>
            Contract.CreateSignatureRedeemScript(ECPoint.DecodePoint(_encoded, ECCurve.Secp256r1)).ToScriptHash();

        [Benchmark]
        public UInt160 DecodeAndUseCachedHash() => ECPoint.DecodePoint(_encoded, ECCurve.Secp256r1).ToSignatureRedeemScriptHash();
    }
}
