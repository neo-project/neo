// Copyright (C) 2015-2026 The Neo Project.
//
// UT_CryptoLib_PostQuantum.cs file belongs to the neo project and is free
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
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Neo.UnitTests.SmartContract.Native
{
    [TestClass]
    [TestCategory("PostQuantum")]
    public class UT_CryptoLib_PostQuantum
    {
        private static readonly JToken s_vectors = JToken.Parse(File.ReadAllBytes(
            Path.Combine("SmartContract", "Native", "TestFile", "post-quantum.json")));

        // Valid signatures over a 4,096-byte and a 4,097-byte message, produced by uov-is-pkc 0.1.3
        // and sqisign-rs 0.7.0. The messages are message[i] = i, so only the keys and signatures
        // are stored.
        private static readonly JToken s_boundary = JToken.Parse(File.ReadAllBytes(
            Path.Combine("SmartContract", "Native", "TestFile", "post-quantum-boundary.json")));

        private static (byte[] Message, byte[] Key, byte[] Signature) ReadVector(string method)
        {
            var vector = s_vectors[method];
            return (vector["message"].AsString().HexToBytes(), vector["pubkey"].AsString().HexToBytes(),
                vector["signature"].AsString().HexToBytes());
        }

        private delegate bool VerifySignature(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> pubkey,
            ReadOnlyMemory<byte> signature);

        private delegate bool VerifyLibrary(ReadOnlySpan<byte> message, ReadOnlySpan<byte> pubkey,
            ReadOnlySpan<byte> signature);

        [TestMethod]
        public void VerifyWithFalconPadded1024() =>
            VerifyDetachedSignature("verifyWithFalconPadded1024", CryptoLib.VerifyWithFalconPadded1024, 1793, 1280);

        [TestMethod]
        public void VerifyWithSQIsignI() =>
            VerifyDetachedSignature("verifyWithSQIsignI", CryptoLib.VerifyWithSQIsignI, 83, 200);

        [TestMethod]
        public void VerifyWithUovIsPkc() =>
            VerifyDetachedSignature("verifyWithUovIsPkc", CryptoLib.VerifyWithUovIsPkc, 66576, 96);

        private static void VerifyDetachedSignature(string method, VerifySignature verify, int keySize, int signatureSize)
        {
            static ReadOnlyMemory<byte> Slice(byte[] value)
            {
                byte[] buffer = [0xff, .. value, 0xff];
                return buffer.AsMemory(1, value.Length);
            }

            var (message, key, signature) = ReadVector(method);
            Assert.HasCount(32, message);
            Assert.HasCount(keySize, key);
            Assert.HasCount(signatureSize, signature);
            Assert.IsTrue(verify(message, key, signature));
            Assert.IsTrue(verify(Slice(message), Slice(key), Slice(signature)));

            byte[][] args = [message, key, signature];
            for (int i = 0; i < args.Length; i++)
            {
                var original = args[i];
                foreach (byte[] invalid in new byte[][] { null, [], original[..^1], [.. original, 0] })
                {
                    args[i] = invalid;
                    Assert.IsFalse(verify(args[0], args[1], args[2]));
                }
                args[i] = original;
                original[0] ^= 1;
                Assert.IsFalse(verify(message, key, signature));
                original[0] ^= 1;
            }
            Assert.IsTrue(verify(message, key, signature));
        }

        [TestMethod]
        public void RejectUnrelatedSignaturesOfTheExpectedLengths()
        {
            var random = new Random(4927);
            Check("verifyWithFalconPadded1024", CryptoLib.VerifyWithFalconPadded1024);
            Check("verifyWithSQIsignI", CryptoLib.VerifyWithSQIsignI);
            Check("verifyWithUovIsPkc", CryptoLib.VerifyWithUovIsPkc);

            void Check(string method, VerifySignature verify)
            {
                var (message, key, signature) = ReadVector(method);
                // Keep a valid key and the encoding prefix so length and header checks alone cannot pass the test.
                for (var i = 0; i < 1000; i++)
                {
                    random.NextBytes(signature.AsSpan(1));
                    Assert.IsFalse(verify(message, key, signature), $"{method}, sample {i}");
                }
            }
        }

        [TestMethod]
        public void MessagesAboveTheCapAreRejected()
        {
            var over = new byte[CryptoLib.MaxPostQuantumMessageBytes + 1];
            Check("verifyWithFalconPadded1024", CryptoLib.VerifyWithFalconPadded1024);
            Check("verifyWithSQIsignI", CryptoLib.VerifyWithSQIsignI);
            Check("verifyWithUovIsPkc", CryptoLib.VerifyWithUovIsPkc);

            void Check(string method, VerifySignature verify)
            {
                var (_, key, signature) = ReadVector(method);
                Assert.IsFalse(verify(over, key, signature), method);
            }
        }

        [TestMethod]
        public void BoundarySignaturesProveTheCap()
        {
            // A signature over a 32-byte message cannot show that the cap is what rejects a longer
            // one. These vectors are valid over 4,096 and 4,097 bytes, so the verifiers accept both
            // lengths and only CryptoLib rejects the longer message.
            Check("uov", UovIsPkc.Verify, CryptoLib.VerifyWithUovIsPkc);
            Check("sqisign", SqiSignI.Verify, CryptoLib.VerifyWithSQIsignI);

            void Check(string name, VerifyLibrary library, VerifySignature verify)
            {
                var vector = s_boundary[name];
                var key = vector["pubkey"].AsString().HexToBytes();
                foreach (var (length, field) in new[]
                {
                    (CryptoLib.MaxPostQuantumMessageBytes, "signatureAtCap"),
                    (CryptoLib.MaxPostQuantumMessageBytes + 1, "signatureAboveCap")
                })
                {
                    var message = new byte[length];
                    for (var i = 0; i < message.Length; i++)
                        message[i] = (byte)i;
                    var signature = vector[field].AsString().HexToBytes();

                    Assert.IsTrue(library(message, key, signature), $"{name}, library, {length} bytes");
                    Assert.AreEqual(length <= CryptoLib.MaxPostQuantumMessageBytes,
                        verify(message, key, signature), $"{name}, CryptoLib, {length} bytes");
                }
            }
        }

        [TestMethod]
        public void UovPortableMatchesDefault()
        {
            var (message, key, signature) = ReadVector("verifyWithUovIsPkc");
            Assert.IsTrue(UovIsPkc.VerifyPortable(message, key, signature));
            foreach (var (input, index) in new[] { (key, 15), (key, 16), (key, key.Length - 1),
                (signature, 79), (signature, 80), (message, 31) })
            {
                input[index] ^= 1;
                Assert.IsFalse(UovIsPkc.VerifyPortable(message, key, signature));
                Assert.IsFalse(UovIsPkc.Verify(message, key, signature));
                input[index] ^= 1;
            }
        }

        [TestMethod]
        public void SQIsignFieldMatchesBigInteger()
        {
            var p = (new BigInteger(3) << 324) - 1;
            var values = new List<BigInteger> { 0, 1, 2, p / 2, p - 2, p - 1 };
            for (var bit = 55; bit < 324; bit += 55)
            {
                var limb = BigInteger.One << bit;
                values.AddRange([limb - 1, limb, limb + 1, p - limb]);
            }
            foreach (var a in values)
            {
                var x = SqiSignI.Fp.FromInteger(a);
                Assert.AreEqual(a, x.Value);
                foreach (var b in values)
                {
                    var y = SqiSignI.Fp.FromInteger(b);
                    Assert.AreEqual(Math.Sign(a.CompareTo(b)), Math.Sign(x.CompareValue(y)));
                    Assert.AreEqual((a + b) % p, (x + y).Value);
                    Assert.AreEqual((a - b + p) % p, (x - y).Value);
                    Assert.AreEqual((a * b) % p, (x * y).Value);
                }
            }
        }

        [TestMethod]
        public void SQIsignBasisChanges()
        {
            // Both square classes of A and different parities of the two scalar pairs.
            for (int i = 1; i <= 4; i++)
            {
                var (message, key, signature) = ReadVector($"sqisignBasis{i}");
                Assert.IsTrue(SqiSignI.Verify(message, key, signature));
                signature[182] ^= 1;
                Assert.IsFalse(SqiSignI.Verify(message, key, signature));
            }
        }

        [TestMethod]
        public void SQIsignRejectsInvalidBasis()
        {
            var (message, key, signature) = ReadVector("verifyWithSQIsignI");
            var wrongHint = key.ToArray();
            wrongHint[^1] ^= 1;
            Assert.IsFalse(SqiSignI.Verify(message, wrongHint, signature));
            foreach (int offset in new[] { 82, 107, 132, 157 })
            {
                var invalid = signature.ToArray();
                invalid.AsSpan(offset, 25).Clear();
                invalid[offset + 24] = 0x40; // 2^198
                Assert.IsFalse(SqiSignI.Verify(message, key, invalid));
            }
            signature.AsSpan(82, 100).Clear();
            Assert.IsFalse(SqiSignI.Verify(message, key, signature));
            signature[106] = 0x20;
            signature[131] = 0x20;
            signature[156] = 0x20;
            signature[181] = 0x20;
            Assert.IsFalse(SqiSignI.Verify(message, key, signature));
            signature[82] = 1; // first nonzero entry above the normalization midpoint
            Assert.IsFalse(SqiSignI.Verify(message, key, signature));
        }

        [TestMethod]
        public void SQIsignRejectsEquivalentNegativeMatrix()
        {
            var (message, key, signature) = ReadVector("verifyWithSQIsignI");
            var order = BigInteger.One << 198;
            for (var offset = 82; offset < 182; offset += 25)
            {
                var bytes = signature.AsSpan(offset, 25);
                var entry = new BigInteger(bytes, isUnsigned: true);
                bytes.Clear();
                Assert.IsTrue(((order - entry) % order).TryWriteBytes(bytes, out _, isUnsigned: true));
            }
            Assert.IsFalse(SqiSignI.Verify(message, key, signature));
        }

        [TestMethod]
        public void SQIsignRejectsDegenerateCurvesAndKernels()
        {
            var (message, key, signature) = ReadVector("verifyWithSQIsignI");
            var prime = (new BigInteger(3) << 324) - 1;
            foreach (var a in new BigInteger[] { 0, 1, 2, prime - 2, prime - 1 })
            {
                var alteredKey = key.ToArray();
                alteredKey.AsSpan(0, 82).Clear();
                Assert.IsTrue(a.TryWriteBytes(alteredKey, out _, isUnsigned: true));
                alteredKey[^1] |= 1;
                Assert.IsFalse(SqiSignI.Verify(message, alteredKey, signature));

                var alteredSignature = signature.ToArray();
                alteredSignature.AsSpan(0, 82).Clear();
                Assert.IsTrue(a.TryWriteBytes(alteredSignature, out _, isUnsigned: true));
                Assert.IsFalse(SqiSignI.Verify(message, key, alteredSignature));
            }
            // The first column gives [k]P with zero Q coefficient.
            foreach (var k in new byte[] { 0, 1, 2, 3, 6 })
            {
                var altered = signature.ToArray();
                altered.AsSpan(82, 25).Clear();
                altered.AsSpan(132, 25).Clear();
                altered[82] = k;
                Assert.IsFalse(SqiSignI.Verify(message, key, altered));
            }
        }

        [TestMethod]
        public void FalconRequiresCanonicalPadding()
        {
            var (message, key, signature) = ReadVector("verifyWithFalconPadded1024");
            signature[^1] = 1;
            Assert.IsFalse(CryptoLib.VerifyWithFalconPadded1024(message, key, signature));
            signature.AsSpan(41).Clear();
            Assert.IsFalse(CryptoLib.VerifyWithFalconPadded1024(message, key, signature));
        }

        [TestMethod]
        public void SQIsignRequiresDirectHintsAndCanonicalFields()
        {
            var (message, key, signature) = ReadVector("verifyWithSQIsignI");
            foreach (var (input, index) in new[] { (key, 82), (signature, 198), (signature, 199) })
            {
                var original = input[index];
                for (byte hint = 0; hint < 2; hint++)
                {
                    input[index] = hint;
                    Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(message, key, signature));
                }
                input[index] = original;
            }

            foreach (var input in new[] { key, signature })
            {
                foreach (int offset in new[] { 0, 41 })
                {
                    var field = input.AsSpan(offset, 41);
                    var original = field.ToArray();
                    field.Fill(0xff);
                    field[^1] = 0x2f; // p = 3 * 2^324 - 1
                    Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(message, key, signature));
                    field[^1] = 0x30;
                    Assert.IsFalse(CryptoLib.VerifyWithSQIsignI(message, key, signature));
                    original.CopyTo(field);
                }
            }
        }

        [TestMethod]
        public void IaraActivatesVerification()
        {
            const uint height = 77;
            using var system = TestBlockchain.GetSystem();
            using var snapshot = system.GetSnapshotCache();
            var settings = TestProtocolSettings.Default;
            var crypto = NativeContract.CryptoLib;
            var original = crypto.GetContractState(settings, snapshot, height).Manifest.Abi.Methods
                .Select(p => p.ToJson().ToString()).ToArray();
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(height));
            var before = crypto.GetContractState(settings, snapshot, height - 1).Manifest.Abi;
            Assert.AreSequenceEqual(original, before.Methods.Select(p => p.ToJson().ToString()));
            var active = crypto.GetContractState(settings, snapshot, height).Manifest.Abi;
            Assert.AreSequenceEqual(original, active.Methods.Take(original.Length).Select(p => p.ToJson().ToString()));
            Assert.HasCount(original.Length + 3, active.Methods);

            static Block BlockAt(uint index) => new()
            {
                Header = new Header
                {
                    Index = index,
                    PrevHash = UInt256.Zero,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    Witness = Witness.Empty
                },
                Transactions = []
            };

            bool? Invoke(uint index, string method, byte[] message, byte[] key, byte[] signature)
            {
                using var script = new ScriptBuilder();
                script.EmitDynamicCall(crypto.Hash, method, CallFlags.ReadOnly, message, key, signature);
                using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(),
                    BlockAt(index), settings);
                engine.LoadScript(script.ToArray());
                var state = engine.Execute();
                if (state == VMState.FAULT)
                {
                    var failure = engine.FaultException.GetBaseException();
                    Assert.IsInstanceOfType<InvalidOperationException>(failure);
                    Assert.Contains(method, failure.Message);
                    return null;
                }
                Assert.AreEqual(VMState.HALT, state);
                return engine.ResultStack.Pop().GetBoolean();
            }

            // Exercise the committed pre-fork manifest before OnPersist replaces it.
            foreach (var method in active.Methods.Skip(original.Length))
            {
                Assert.IsNull(before.GetMethod(method.Name, 3));
                var (message, key, signature) = ReadVector(method.Name);
                Assert.IsNull(Invoke(height - 1, method.Name, message, key, signature));
            }

            using (var script = new ScriptBuilder())
            using (var engine = ApplicationEngine.Create(TriggerType.OnPersist, null, snapshot, BlockAt(height), settings))
            {
                script.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
                engine.LoadScript(script.ToArray());
                Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());

                var methods = crypto.GetContractMethods(engine).Values
                    .Where(m => m.ActiveIn == Hardfork.HF_Iara).ToDictionary(m => m.Name);
                Assert.AreEqual(1 << 15, methods["verifyWithFalconPadded1024"].CpuFee);
                Assert.AreEqual(1 << 21, methods["verifyWithSQIsignI"].CpuFee);
                Assert.AreEqual(1 << 15, methods["verifyWithUovIsPkc"].CpuFee);
            }

            foreach (var method in active.Methods.Skip(original.Length))
            {
                Assert.IsTrue(method.Safe);
                Assert.AreEqual(ContractParameterType.Boolean, method.ReturnType);
                var (message, key, signature) = ReadVector(method.Name);
                Assert.AreEqual(true, Invoke(height, method.Name, message, key, signature));
                Assert.AreEqual(true, Invoke(height + 1, method.Name, message, key, signature));
                message[0] ^= 1;
                Assert.AreEqual(false, Invoke(height + 1, method.Name, message, key, signature));
            }
        }
    }
}
