// Copyright (C) 2015-2026 The Neo Project.
//
// UT_PostQuantumBenchmark.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Cryptography.PostQuantum;
using Neo.Extensions;
using Neo.Json;
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace Neo.UnitTests.Cryptography
{
    // Median per-verification times behind the fee schedule. Like the exhaustive sweeps it only runs
    // when the .NET workflow is dispatched manually, so it never slows down the regular CI jobs.
    [TestClass]
    [TestCategory("PostQuantum")]
    public class UT_PostQuantumBenchmark
    {
        private static readonly JToken s_vectors = JToken.Parse(File.ReadAllBytes(
            Path.Combine("SmartContract", "Native", "TestFile", "post-quantum.json")));

        private static (byte[] Digest, byte[] Key, byte[] Signature) ReadVector(string method)
        {
            var vector = s_vectors[method];
            return (vector["digest"].AsString().HexToBytes(), vector["pubkey"].AsString().HexToBytes(),
                vector["signature"].AsString().HexToBytes());
        }

        [TestMethod]
        public void VerificationTimings()
        {
            var (uovDigest, uovKey, uovSignature) = ReadVector("verifyWithUovIsPkc");
            var (sqiDigest, sqiKey, sqiSignature) = ReadVector("verifyWithSQIsignI");
            var (falDigest, falKey, falSignature) = ReadVector("verifyWithFalconPadded1024");
            Assert.IsTrue(UovIsPkc.Verify(uovDigest, uovKey, uovSignature));
            Assert.IsTrue(UovIsPkc.VerifyManaged(uovDigest, uovKey, uovSignature));
            Assert.IsTrue(UovIsPkc.VerifyPortable(uovDigest, uovKey, uovSignature));
            Assert.IsTrue(SqiSignI.Verify(sqiDigest, sqiKey, sqiSignature));
            Assert.IsTrue(LatticeSignatures.VerifyFalconPadded1024(falDigest, falKey, falSignature));

            // CryptoLib decodes the public key and creates the ECDSA instance on every call, so the
            // baseline has to go through the same path instead of a reused instance.
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var parameters = ecdsa.ExportParameters(false);
            var pubkey = new byte[65];
            pubkey[0] = 0x04;
            parameters.Q.X!.CopyTo(pubkey, 1);
            parameters.Q.Y!.CopyTo(pubkey, 33);
            var message = new byte[32];
            var ecdsaSignature = ecdsa.SignData(message, HashAlgorithmName.SHA256);
            Assert.IsTrue(Crypto.VerifySignature(message, ecdsaSignature, pubkey,
                Neo.Cryptography.ECC.ECCurve.Secp256r1));

            // Three warm-up runs, then the median of eleven measured batches of five.
            static double Microseconds(Action action)
            {
                for (var i = 0; i < 3; i++) action();
                var samples = new double[11];
                for (var batch = 0; batch < samples.Length; batch++)
                {
                    const int BatchSize = 5;
                    var watch = Stopwatch.StartNew();
                    for (var i = 0; i < BatchSize; i++) action();
                    watch.Stop();
                    samples[batch] = watch.Elapsed.TotalMilliseconds * 1000 / BatchSize;
                }
                Array.Sort(samples);
                return samples[samples.Length / 2];
            }

            var baseline = Microseconds(() => Crypto.VerifySignature(message, ecdsaSignature, pubkey,
                Neo.Cryptography.ECC.ECCurve.Secp256r1));
            var uov = Microseconds(() => UovIsPkc.Verify(uovDigest, uovKey, uovSignature));
            var uovManaged = Microseconds(() => UovIsPkc.VerifyManaged(uovDigest, uovKey, uovSignature));
            var uovPortable = Microseconds(() => UovIsPkc.VerifyPortable(uovDigest, uovKey, uovSignature));
            var falcon = Microseconds(() => LatticeSignatures.VerifyFalconPadded1024(falDigest, falKey, falSignature));
            var sqisign = Microseconds(() => SqiSignI.Verify(sqiDigest, sqiKey, sqiSignature));
            Console.WriteLine($"| Algorithm | Verification time | Relative to verifyWithECDsa |");
            Console.WriteLine($"| ECDSA P-256 | {baseline:F1} µs | 1.00× |");
            Console.WriteLine($"| UOV-Is-pkc (default path) | {uov:F1} µs | {uov / baseline:F2}× |");
            Console.WriteLine($"| UOV-Is-pkc (managed AES) | {uovManaged:F1} µs | {uovManaged / baseline:F2}× |");
            Console.WriteLine($"| UOV-Is-pkc (reference) | {uovPortable:F1} µs | {uovPortable / baseline:F2}× |");
            Console.WriteLine($"| Falcon-padded-1024 | {falcon:F1} µs | {falcon / baseline:F2}× |");
            Console.WriteLine($"| SQIsign-I | {sqisign:F1} µs | {sqisign / baseline:F2}× |");
        }
    }
}
