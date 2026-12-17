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
using Neo.Cryptography.PostQuantum;
using Neo.Extensions;
using Neo.Json;
using Neo.SmartContract.Native;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Pqc.Crypto.Falcon;
using Org.BouncyCastle.Security;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Arm = System.Runtime.Intrinsics.Arm;
using X86 = System.Runtime.Intrinsics.X86;

namespace Neo.UnitTests.Cryptography
{
    // Median per-verification times behind the fee schedule. Like the exhaustive sweeps it only runs
    // when the .NET workflow is dispatched manually, so it never slows down the regular CI jobs.
    [TestClass]
    [TestCategory("PostQuantum")]
    public class UT_PostQuantumBenchmark
    {
        private sealed record Vector(byte[] Message, byte[] PublicKey, byte[] Signature);
        private sealed record Corpus(Vector[] KnownAnswers);

        private static readonly JToken s_vectors = JToken.Parse(File.ReadAllBytes(
            Path.Combine("SmartContract", "Native", "TestFile", "post-quantum.json")));

        private static readonly Corpus s_sqisign = JsonSerializer.Deserialize<Corpus>(File.ReadAllBytes(
            Path.Combine("SmartContract", "Native", "TestFile", "sqisign-p324-3.json")));

        private static (byte[] Message, byte[] Key, byte[] Signature) ReadVector(string method)
        {
            var vector = s_vectors[method];
            return (vector["message"].AsString().HexToBytes(), vector["pubkey"].AsString().HexToBytes(),
                vector["signature"].AsString().HexToBytes());
        }

        [TestMethod]
        public void VerificationTimings()
        {
            var (uovMessage, uovKey, uovSignature) = ReadVector("verifyWithUovIsPkc");
            var (sqiMessage, sqiKey, sqiSignature) = ReadVector("verifyWithSQIsignI");
            var (falMessage, falKey, falSignature) = ReadVector("verifyWithFalconPadded1024");

            // The reference corpus supplies the shortest and the longest available SQIsign messages.
            var (sqiShortMessage, sqiShortKey, sqiShortSignature) = s_sqisign.KnownAnswers[0];
            var (sqiLongMessage, sqiLongKey, sqiLongSignature) = s_sqisign.KnownAnswers[^1];

            // Falcon signs in-process, so it can be measured at the exact message sizes of interest.
            var random = SecureRandom.GetInstance("SHA256PRNG", false);
            random.SetSeed("Neo Falcon-1024 benchmark"u8.ToArray());
            var generator = new FalconKeyPairGenerator();
            generator.Init(new FalconKeyGenerationParameters(random, FalconParameters.falcon_1024));
            var pair = generator.GenerateKeyPair();
            byte[] falconKey = [0x0a, .. ((FalconPublicKeyParameters)pair.Public).GetEncoded()];
            var falcon36 = new byte[36];
            var falcon4K = new byte[CryptoLib.MaxPostQuantumMessageBytes];

            byte[] SignFalcon(byte[] input)
            {
                var signer = new FalconSigner();
                signer.Init(true, new ParametersWithRandom(pair.Private, random));
                var padded = new byte[1280];
                signer.GenerateSignature(input).CopyTo(padded, 0);
                return padded;
            }

            var falcon36Signature = SignFalcon(falcon36);
            var falcon4KSignature = SignFalcon(falcon4K);

            // Use a fixed uncompressed key and let CryptoLib handle decoding and its usual ECDSA cache.
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var point = ecdsa.ExportParameters(false).Q;
            byte[] pubkey = [0x04, .. point.X!, .. point.Y!];
            var message = new byte[32];
            var signature = ecdsa.SignData(message, HashAlgorithmName.SHA256);

            Measurement[] cases =
            [
                new("ECDSA P-256", 128, () => CryptoLib.VerifyWithECDsaV2(message, pubkey, signature, NamedCurveHash.secp256r1SHA256)),
                new("UOV-Is-pkc (default)", 128, () => CryptoLib.VerifyWithUovIsPkc(uovMessage, uovKey, uovSignature)),
                new("UOV-Is-pkc (managed AES)", 128, () => UovIsPkc.VerifyManaged(uovMessage, uovKey, uovSignature)),
                new("UOV-Is-pkc (reference)", 16, () => UovIsPkc.VerifyPortable(uovMessage, uovKey, uovSignature)),
                new("Falcon-padded-1024", 128, () => CryptoLib.VerifyWithFalconPadded1024(falMessage, falKey, falSignature)),
                new("Falcon-padded-1024 (36 B message)", 128, () => CryptoLib.VerifyWithFalconPadded1024(falcon36, falconKey, falcon36Signature)),
                new("Falcon-padded-1024 (4 KiB message)", 128, () => CryptoLib.VerifyWithFalconPadded1024(falcon4K, falconKey, falcon4KSignature)),
                new("SQIsign-I", 8, () => CryptoLib.VerifyWithSQIsignI(sqiMessage, sqiKey, sqiSignature)),
                new("SQIsign-I (33 B message)", 8, () => CryptoLib.VerifyWithSQIsignI(sqiShortMessage, sqiShortKey, sqiShortSignature)),
                new("SQIsign-I (3,300 B message)", 8, () => CryptoLib.VerifyWithSQIsignI(sqiLongMessage, sqiLongKey, sqiLongSignature))
            ];

            // Rotate the starting case and warm up all paths before collecting any samples.
            for (int round = 0; round < Warmup + Samples; round++)
                for (int i = 0; i < cases.Length; i++)
                    cases[(round + i) % cases.Length].RunBatch(round - Warmup);

            foreach (var item in cases)
                item.SortSamples();

            Console.WriteLine($"{RuntimeInformation.OSDescription}, OS={RuntimeInformation.OSArchitecture}, " +
                $"process={RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}");
            Console.WriteLine($"x86 AES={X86.Aes.IsSupported}, AVX2={X86.Avx2.IsSupported}, GFNI={X86.Gfni.V256.IsSupported}, " +
                $"ARM AES={Arm.Aes.IsSupported}, AdvSimd.Arm64={Arm.AdvSimd.Arm64.IsSupported}");
            Console.WriteLine($"Fixed keys, {Warmup} warm-up batches and {Samples} measured batches, per verification");
            Console.WriteLine("| Algorithm | Batch size | Median (µs) | P10–P90 (µs) | Allocated (B) | Relative to ECDSA |");
            Console.WriteLine("| --- | ---: | ---: | ---: | ---: | ---: |");
            foreach (var item in cases)
                item.Print(cases[0].Median);
        }

        private const int Warmup = 10;
        private const int Samples = 21;

        private sealed class Measurement(string name, int batchSize, Func<bool> verify)
        {
            private readonly double[] _times = new double[Samples];
            private readonly long[] _allocations = new long[Samples];

            public double Median => _times[Samples / 2];

            public void RunBatch(int sample)
            {
                bool valid = true;
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < batchSize; i++)
                    valid &= verify();
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

                Assert.IsTrue(valid, name);
                if (sample < 0) return;
                _times[sample] = elapsed / batchSize;
                _allocations[sample] = allocated / batchSize;
            }

            public void SortSamples()
            {
                Array.Sort(_times);
                Array.Sort(_allocations);
            }

            public void Print(double baseline)
            {
                Console.WriteLine($"| {name} | {batchSize} | {Median:F2} | {_times[Samples / 10]:F2}–{_times[Samples - 1 - Samples / 10]:F2} | " +
                    $"{_allocations[Samples / 2]} | {Median / baseline:F2}× |");
            }
        }
    }
}
