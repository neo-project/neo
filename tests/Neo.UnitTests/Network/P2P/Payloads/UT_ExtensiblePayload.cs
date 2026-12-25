// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ExtensiblePayload.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Neo.UnitTests.Network.P2P.Payloads
{
    [TestClass]
    public class UT_ExtensiblePayload
    {
        [TestMethod]
        public void Size_Get()
        {
            var test = new ExtensiblePayload()
            {
                Sender = Array.Empty<byte>().ToScriptHash(),
                Category = "123",
                Data = new byte[] { 1, 2, 3 },
                Witness = new()
                {
                    InvocationScript = new byte[] { 3, 5, 6 },
                    VerificationScript = ReadOnlyMemory<byte>.Empty
                }
            };
            Assert.AreEqual(42, test.Size);
        }

        [TestMethod]
        public void CalculateHash_LargePayload_KnownVector()
        {
            var data = new byte[128 * 1024];
            for (int i = 0; i < data.Length; i++)
                data[i] = (byte)i;

            var payload = new ExtensiblePayload
            {
                Category = "hash-test",
                ValidBlockStart = 1,
                ValidBlockEnd = 2,
                Sender = UInt160.Zero,
                Data = data,
                Witness = new()
            };

            var expected = new UInt256(Convert.FromHexString("95d6eaba11dbb2d7b8819de7304f1950ba70da5b7f8512e93300ab373b21731e"));
            Assert.AreEqual(expected, payload.CalculateHash());
        }

        [TestMethod]
        public void CheckExtensiblePayload()
        {
            var dataLength = 0x1000000; // 16 MB
            var data = new byte[dataLength];
            var witness = new Witness
            {
                InvocationScript = Array.Empty<byte>(),
                VerificationScript = Array.Empty<byte>(),
            };

            ExtensiblePayload MakePayload(int i)
            {
                data[0] = (byte)i; data[1] = (byte)(i >> 8); data[2] = (byte)(i >> 16); data[3] = (byte)(i >> 24);
                return new ExtensiblePayload
                {
                    Category = "",
                    ValidBlockStart = 0,
                    ValidBlockEnd = uint.MaxValue,
                    Sender = witness.ScriptHash, // un-whitelisted
                    Data = data,
                    Witness = witness,
                };
            }

            var msgBuffer = Message.Create(MessageCommand.Extensible, MakePayload(0)).ToArray(true);
            Message.TryDeserialize(Akka.IO.ByteString.FromBytes(msgBuffer), out var msg);
            Assert.IsNotNull(msg);

            var ext = msg.Payload as ExtensiblePayload;
            Assert.IsTrue(ext.TryGetHash(out _));
        }

        [TestMethod]
        public void DeserializeAndSerialize()
        {
            var test = new ExtensiblePayload()
            {
                Category = "123",
                ValidBlockStart = 456,
                ValidBlockEnd = 789,
                Sender = Array.Empty<byte>().ToScriptHash(),
                Data = new byte[] { 1, 2, 3 },
                Witness = new()
                {
                    InvocationScript = new byte[] { (byte)OpCode.PUSH1, (byte)OpCode.PUSH2, (byte)OpCode.PUSH3 },
                    VerificationScript = ReadOnlyMemory<byte>.Empty
                }
            };
            var clone = test.ToArray().AsSerializable<ExtensiblePayload>();

            Assert.AreEqual(test.Sender, clone.Witness.ScriptHash);
            Assert.AreEqual(test.Hash, clone.Hash);
            Assert.AreEqual(test.ValidBlockStart, clone.ValidBlockStart);
            Assert.AreEqual(test.ValidBlockEnd, clone.ValidBlockEnd);
            Assert.AreEqual(test.Category, clone.Category);
        }

        [TestMethod]
        public void Witness()
        {
            IVerifiable item = (ExtensiblePayload)RuntimeHelpers.GetUninitializedObject(typeof(ExtensiblePayload));
            Action actual = () => item.Witnesses = null;
            Assert.ThrowsExactly<ArgumentNullException>(actual);

            item.Witnesses = [new()];
            Assert.HasCount(1, item.Witnesses);
        }

        [TestMethod]
        public void Verify_WitnessOverTheLegacyLimits_IsRejectedBeforeIara()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var verificationScript = new[] { (byte)OpCode.PUSH1 };
            var sender = verificationScript.ToScriptHash();
            var whitelist = new HashSet<UInt160> { sender };
            uint height = NativeContract.Ledger.CurrentIndex(snapshot);

            ExtensiblePayload MakePayload(byte[] invocation) => new()
            {
                Category = "test",
                ValidBlockStart = 0,
                ValidBlockEnd = uint.MaxValue,
                Sender = sender,
                Data = new byte[] { 1 },
                Witness = new Witness
                {
                    InvocationScript = invocation,
                    VerificationScript = verificationScript
                }
            };

            // The verification script returns true, so a witness within the legacy limits verifies.
            Assert.IsTrue(MakePayload(Array.Empty<byte>()).Verify(settings, snapshot, whitelist));

            // A witness whose invocation is over the legacy limits still verifies cryptographically, but
            // before Iara it is rejected: an unupgraded node could not even have deserialized it.
            using var large = new ScriptBuilder();
            large.EmitPush(new byte[Neo.Network.P2P.Payloads.Witness.MaxLegacyInvocationScript + 1]);
            large.Emit(OpCode.DROP);
            var overLegacy = MakePayload(large.ToArray());
            Assert.IsFalse(overLegacy.Verify(settings, snapshot, whitelist));

            // From Iara the wider limits apply, so the same witness is accepted.
            snapshot.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(height));
            Assert.IsTrue(overLegacy.Verify(settings, snapshot, whitelist));

            // Past the wider limits the payload is rejected even after Iara.
            using var tooLarge = new ScriptBuilder();
            tooLarge.EmitPush(new byte[Neo.Network.P2P.Payloads.Witness.MaxInvocationScript + 1]);
            tooLarge.Emit(OpCode.DROP);
            Assert.IsFalse(MakePayload(tooLarge.ToArray()).Verify(settings, snapshot, whitelist));
        }

        [TestMethod]
        public void Verify_WitnessOverTheLegacyLimits_IsAcceptedWhenIaraActivatesAtTheNextHeight()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var verificationScript = new[] { (byte)OpCode.PUSH1 };
            var sender = verificationScript.ToScriptHash();
            var whitelist = new HashSet<UInt160> { sender };
            uint height = NativeContract.Ledger.CurrentIndex(snapshot);

            using var large = new ScriptBuilder();
            large.EmitPush(new byte[Neo.Network.P2P.Payloads.Witness.MaxLegacyInvocationScript + 1]);
            large.Emit(OpCode.DROP);
            var overLegacy = new ExtensiblePayload
            {
                Category = "test",
                ValidBlockStart = 0,
                ValidBlockEnd = uint.MaxValue,
                Sender = sender,
                Data = new byte[] { 1 },
                Witness = new Witness
                {
                    InvocationScript = large.ToArray(),
                    VerificationScript = verificationScript
                }
            };

            // The witness is verified at the height of the block being produced, height + 1, so Iara
            // activating at that height already applies to this payload.
            Assert.IsFalse(overLegacy.Verify(settings, snapshot, whitelist));
            snapshot.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(height + 1));
            Assert.IsTrue(overLegacy.Verify(settings, snapshot, whitelist));
        }
    }
}
