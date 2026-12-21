// Copyright (C) 2015-2026 The Neo Project.
//
// UT_SqiSignI.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.PostQuantum;
using Neo.SmartContract.Native;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Neo.UnitTests.Cryptography
{
    // Exhaustive SQIsign reference vectors. The self-contained field arithmetic lives in
    // UT_PostQuantumGeneral so it runs in the regular CI jobs; these JSON-driven sweeps stay
    // in the PostQuantum category for manual dispatch.
    [TestClass]
    [TestCategory("PostQuantum")]
    public class UT_SqiSignI
    {
        private sealed record Vector(byte[] Message, byte[] PublicKey, byte[] Signature);
        private sealed record Corpus(Vector[] KnownAnswers, Vector[] ReferenceDigests, Vector[] RustDigests);

        // Only public data from the reference KAT, reference signer and sqisign-rs 0.7.0.
        private static readonly Corpus s_vectors = JsonSerializer.Deserialize<Corpus>(
            File.ReadAllBytes(Path.Combine("SmartContract", "Native", "TestFile", "sqisign-p324-3.json")));

        [TestMethod]
        public void ReferenceMessagesVerifyThroughCryptoLib()
        {
            Assert.HasCount(100, s_vectors.KnownAnswers);
            for (var i = 0; i < s_vectors.KnownAnswers.Length; i++)
            {
                var (message, key, signature) = s_vectors.KnownAnswers[i];
                Assert.HasCount(33 * (i + 1), message);
                Assert.IsTrue(SqiSignI.Verify(message, key, signature), $"KAT {i}");
                Assert.IsTrue(CryptoLib.VerifyWithSQIsignI(message, key, signature), $"KAT {i}");
            }
            // The longest reference message stays inside the CryptoLib cap.
            Assert.IsTrue(s_vectors.KnownAnswers[^1].Message.Length <= CryptoLib.MaxPostQuantumMessageBytes);
        }

        [TestMethod]
        public void ReferenceAndRustSignaturesBindTheDigestAndChallenge()
        {
            // Five other digest vectors are already exercised through CryptoLib.
            Assert.HasCount(44, s_vectors.ReferenceDigests);
            Assert.HasCount(16, s_vectors.RustDigests);
            var index = 0;
            foreach (var (message, key, signature) in s_vectors.ReferenceDigests.Concat(s_vectors.RustDigests))
            {
                Assert.HasCount(32, message);
                Assert.IsTrue(SqiSignI.Verify(message, key, signature), $"Vector {index}");
                var changedMessage = message.ToArray();
                changedMessage[0] ^= 1;
                Assert.IsFalse(SqiSignI.Verify(changedMessage, key, signature), $"Digest {index}");
                var changedSignature = signature.ToArray();
                changedSignature[182] ^= 1;
                Assert.IsFalse(SqiSignI.Verify(message, key, changedSignature), $"Challenge {index}");
                index++;
            }
        }
    }
}
