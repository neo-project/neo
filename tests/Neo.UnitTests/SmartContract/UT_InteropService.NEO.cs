// Copyright (C) 2015-2026 The Neo Project.
//
// UT_InteropService.NEO.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Buffers.Binary;
using System.Linq;

namespace Neo.UnitTests.SmartContract
{
    public partial class UT_InteropService
    {
        [TestMethod]
        public void TestCheckSig()
        {
            var engine = GetEngine(true);
            var iv = engine.ScriptContainer;
            var message = iv.GetSignData(TestProtocolSettings.Default.Network);
            var privateKey = Enumerable.Repeat((byte)0x01, 32).ToArray();
            var keyPair = new KeyPair(privateKey);
            var pubkey = keyPair.PublicKey;
            var signature = Crypto.Sign(message, keyPair);
            Assert.IsTrue(engine.CheckSig(pubkey.EncodePoint(false), signature));
            Action action = () => engine.CheckSig(new byte[70], signature);
            Assert.ThrowsExactly<FormatException>(action);
        }

        [TestMethod]
        public void TestCrypto_CheckMultiSig()
        {
            var engine = GetEngine(true);
            var iv = engine.ScriptContainer;
            var message = iv.GetSignData(TestProtocolSettings.Default.Network);

            var privkey1 = Enumerable.Repeat((byte)0x01, 32).ToArray();
            var key1 = new KeyPair(privkey1);
            var pubkey1 = key1.PublicKey;
            var signature1 = Crypto.Sign(message, key1);

            var privkey2 = Enumerable.Repeat((byte)0x01, 32).ToArray();
            var key2 = new KeyPair(privkey2);
            var pubkey2 = key2.PublicKey;
            var signature2 = Crypto.Sign(message, key2);

            ReadOnlyMemory<byte>[] pubkeys = [pubkey1.EncodePoint(false), pubkey2.EncodePoint(false)];
            ReadOnlyMemory<byte>[] signatures = [signature1, signature2];
            Assert.IsTrue(engine.CheckMultisig(pubkeys, signatures));

            pubkeys = [];
            Assert.ThrowsExactly<ArgumentException>(() => _ = engine.CheckMultisig(pubkeys, signatures));

            pubkeys = [pubkey1.EncodePoint(false), pubkey2.EncodePoint(false)];
            signatures = [];
            Assert.ThrowsExactly<ArgumentException>(() => _ = engine.CheckMultisig(pubkeys, signatures));

            pubkeys = [pubkey1.EncodePoint(false), pubkey2.EncodePoint(false)];
            signatures = [signature1, new byte[64]];
            Assert.IsFalse(engine.CheckMultisig(pubkeys, signatures));

            pubkeys = [pubkey1.EncodePoint(false), new byte[70]];
            signatures = [signature1, signature2];
            Assert.ThrowsExactly<FormatException>(() => _ = engine.CheckMultisig(pubkeys, signatures));
        }

        [TestMethod]
        public void TestCrypto_CheckMultiSig_ValidatesAllKeysFromIara()
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            var message = tx.GetSignData(TestProtocolSettings.Default.Network);
            var key1 = new KeyPair(Enumerable.Repeat((byte)0x01, 32).ToArray());
            var key2 = new KeyPair(Enumerable.Repeat((byte)0x02, 32).ToArray());
            var pubkey1 = key1.PublicKey.EncodePoint(true);
            var pubkey2 = key2.PublicKey.EncodePoint(true);
            var invalidPubkey = new byte[] { 0xff, 0x00, 0x11 };
            var offCurvePubkey = new byte[65];
            offCurvePubkey[0] = 0x04;
            var signature1 = Crypto.Sign(message, key1);
            var signature2 = Crypto.Sign(message, key2);

            using var oldEngine = ApplicationEngine.Create(TriggerType.Application, tx, _snapshotCache.CloneCache(), settings: TestProtocolSettings.Default);
            Assert.IsFalse(oldEngine.IsHardforkEnabled(Hardfork.HF_Iara));
            Assert.IsTrue(oldEngine.CheckMultisig([pubkey1, pubkey2, invalidPubkey], [signature1, signature2]));
            Assert.IsFalse(oldEngine.CheckMultisig([pubkey1, pubkey2, invalidPubkey], [new byte[64], new byte[64]]));

            var snapshot = _snapshotCache.CloneCache();
            var iaraKey = StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray());
            snapshot.Add(iaraKey, new StorageItem(0u));
            using var engine = ApplicationEngine.Create(TriggerType.Application, tx, snapshot, settings: TestProtocolSettings.Default);
            Assert.IsTrue(engine.IsHardforkEnabled(Hardfork.HF_Iara));
            Assert.IsTrue(engine.CheckMultisig([pubkey1, pubkey2], [signature1, signature2]));
            Assert.IsFalse(engine.CheckMultisig([pubkey1, pubkey2], [signature2, signature1]));
            Assert.ThrowsExactly<FormatException>(() => _ = engine.CheckMultisig([pubkey1, pubkey2, invalidPubkey], [signature1, signature2]));
            Assert.ThrowsExactly<FormatException>(() => _ = engine.CheckMultisig([pubkey1, invalidPubkey, pubkey2], [signature1, signature2]));
            Assert.ThrowsExactly<FormatException>(() => _ = engine.CheckMultisig([pubkey1, pubkey2, offCurvePubkey], [signature1, signature2]));
            Assert.ThrowsExactly<FormatException>(() => _ = engine.CheckMultisig([pubkey1, pubkey2, invalidPubkey], [new byte[64], new byte[64]]));
        }

        [TestMethod]
        public void TestCrypto_CheckMultiSig_ValidatesAllKeysWithoutSnapshot()
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            var key = new KeyPair(Enumerable.Repeat((byte)0x01, 32).ToArray());
            var signature = Crypto.Sign(tx.GetSignData(TestProtocolSettings.Default.Network), key);
            using var engine = ApplicationEngine.Create(TriggerType.Application, tx, null, settings: TestProtocolSettings.Default);

            Assert.ThrowsExactly<FormatException>(() => _ = engine.CheckMultisig(
                [key.PublicKey.EncodePoint(true), new byte[] { 0xff }], [signature]));
        }

        [TestMethod]
        public void TestContract_Create()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var nef = new NefFile()
            {
                Script = Enumerable.Repeat((byte)OpCode.RET, byte.MaxValue).ToArray(),
                Source = string.Empty,
                Compiler = "",
                Tokens = []
            };
            nef.CheckSum = NefFile.ComputeChecksum(nef);
            var nefFile = nef.ToArray();
            var manifest = TestUtils.CreateDefaultManifest();
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = snapshotCache.DeployContract(null, nefFile, manifest.ToJson().ToByteArray(false)));
            Assert.ThrowsExactly<ArgumentException>(() => _ = snapshotCache.DeployContract(UInt160.Zero, nefFile, new byte[ContractManifest.MaxLength + 1]));
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = snapshotCache.DeployContract(UInt160.Zero, nefFile, manifest.ToJson().ToByteArray(true), 10000000));

            var scriptExceedMaxLength = new NefFile()
            {
                Script = new byte[ExecutionEngineLimits.Default.MaxItemSize - 50],
                Source = string.Empty,
                Compiler = "",
                Tokens = [],
            };
            scriptExceedMaxLength.CheckSum = NefFile.ComputeChecksum(scriptExceedMaxLength);

            Assert.ThrowsExactly<FormatException>(() => _ = scriptExceedMaxLength.ToArray().AsSerializable<NefFile>());
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = snapshotCache.DeployContract(UInt160.Zero, scriptExceedMaxLength.ToArray(), manifest.ToJson().ToByteArray(true)));

            var scriptZeroLength = Array.Empty<byte>();
            Assert.ThrowsExactly<ArgumentException>(() => _ = snapshotCache.DeployContract(UInt160.Zero, scriptZeroLength, manifest.ToJson().ToByteArray(true)));

            var manifestZeroLength = Array.Empty<byte>();
            Assert.ThrowsExactly<ArgumentException>(() => _ = snapshotCache.DeployContract(UInt160.Zero, nefFile, manifestZeroLength));

            manifest = TestUtils.CreateDefaultManifest();
            var ret = snapshotCache.DeployContract(UInt160.Zero, nefFile, manifest.ToJson().ToByteArray(false));
            Assert.AreEqual("0x7b37d4bd3d87f53825c3554bd1a617318235a685", ret.Hash.ToString());
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = snapshotCache.DeployContract(UInt160.Zero, nefFile, manifest.ToJson().ToByteArray(false)));

            var state = TestUtils.GetContract();
            snapshotCache.AddContract(state.Hash, state);

            Assert.ThrowsExactly<InvalidOperationException>(() => _ = snapshotCache.DeployContract(UInt160.Zero, nefFile, manifest.ToJson().ToByteArray(false)));
        }

        [TestMethod]
        [DataRow(1u)]
        [DataRow(2u)]
        public void TestContract_Create_CollidingPermissionsBeforeAndAfterHuyao(uint huyaoHeight)
        {
            byte[] firstBytes = new byte[UInt160.Length];
            BinaryPrimitives.WriteUInt64LittleEndian(firstBytes, 0x00000000_00000001UL);
            byte[] secondBytes = new byte[UInt160.Length];
            BinaryPrimitives.WriteUInt64LittleEndian(secondBytes, 0x00000001_00000000UL);

            var manifest = TestUtils.CreateDefaultManifest();
            manifest.Permissions =
            [
                new() { Contract = ContractPermissionDescriptor.Create(new UInt160(firstBytes)), Methods = WildcardContainer<string>.CreateWildcard() },
                new() { Contract = ContractPermissionDescriptor.Create(new UInt160(secondBytes)), Methods = WildcardContainer<string>.CreateWildcard() }
            ];

            var nef = new NefFile { Script = new byte[] { (byte)OpCode.RET }, Source = string.Empty, Compiler = "", Tokens = [] };
            nef.CheckSum = NefFile.ComputeChecksum(nef);

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.ContractManagement.Hash, "deploy", nef.ToArray(), manifest.ToJson().ToByteArray(false), null);
            var tx = new Transaction { Signers = [new() { Account = UInt160.Zero }], Attributes = [], Witnesses = null! };
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, huyaoHeight)
            };
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var engine = ApplicationEngine.Create(TriggerType.Application, tx, snapshot, settings: settings, gas: 200_00000000);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
        }

        [TestMethod]
        public void TestContract_Update()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var nef = new NefFile()
            {
                Script = new[] { (byte)OpCode.RET },
                Source = string.Empty,
                Compiler = "",
                Tokens = [],
            };
            nef.CheckSum = NefFile.ComputeChecksum(nef);
            Assert.ThrowsExactly<InvalidOperationException>(() => snapshotCache.UpdateContract(null, nef.ToArray(), []));

            var manifest = TestUtils.CreateDefaultManifest();
            var privkey = Enumerable.Repeat((byte)0x01, 32).ToArray();
            var key = new KeyPair(privkey);

            var pubkey = key.PublicKey;
            var state = TestUtils.GetContract();
            var signature = Crypto.Sign(state.Hash.ToArray(), key);
            manifest.Groups = [new() { PubKey = pubkey, Signature = signature }];

            var storageItem = new StorageItem
            {
                Value = new byte[] { 0x01 }
            };

            var storageKey = new StorageKey
            {
                Id = state.Id,
                Key = new byte[] { 0x01 }
            };
            snapshotCache.AddContract(state.Hash, state);
            snapshotCache.Add(storageKey, storageItem);
            Assert.AreEqual(0, state.UpdateCounter);
            snapshotCache.UpdateContract(state.Hash, nef.ToArray(), manifest.ToJson().ToByteArray(false));
            var ret = NativeContract.ContractManagement.GetContract(snapshotCache, state.Hash);
            Assert.AreEqual(1, snapshotCache.Find(BitConverter.GetBytes(state.Id)).ToList().Count);
            Assert.AreEqual(1, ret.UpdateCounter);
            Assert.AreEqual(state.Id, ret.Id);
            Assert.AreEqual(manifest.ToJson().ToString(), ret.Manifest.ToJson().ToString());
            Assert.AreEqual(((ReadOnlyMemory<byte>)nef.Script).Span.ToHexString().ToString(), ((ReadOnlyMemory<byte>)ret.Script).Span.ToHexString());
        }

        [TestMethod]
        public void TestContract_Update_Invalid()
        {
            var nefFile = new NefFile()
            {
                Script = new byte[] { 0x01 },
                Source = string.Empty,
                Compiler = "",
                Tokens = []
            };
            nefFile.CheckSum = NefFile.ComputeChecksum(nefFile);

            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            Assert.ThrowsExactly<InvalidOperationException>(() => snapshotCache.UpdateContract(null, null, [0x01]));
            Assert.ThrowsExactly<InvalidOperationException>(() => snapshotCache.UpdateContract(null, nefFile.ToArray(), null));
            Assert.ThrowsExactly<ArgumentException>(() => snapshotCache.UpdateContract(null, null, null));

            nefFile = new NefFile()
            {
                Script = ReadOnlyMemory<byte>.Empty,
                Source = string.Empty,
                Compiler = "",
                Tokens = []
            };
            nefFile.CheckSum = NefFile.ComputeChecksum(nefFile);

            Assert.ThrowsExactly<InvalidOperationException>(() => snapshotCache.UpdateContract(null, nefFile.ToArray(), [0x01]));
            Assert.ThrowsExactly<InvalidOperationException>(() => snapshotCache.UpdateContract(null, nefFile.ToArray(), []));
        }

        [TestMethod]
        public void TestStorage_Find()
        {
            var snapshot = _snapshotCache.CloneCache();
            var state = TestUtils.GetContract();

            var storageItem = new StorageItem
            {
                Value = new byte[] { 0x01, 0x02, 0x03, 0x04 }
            };
            var storageKey = new StorageKey
            {
                Id = state.Id,
                Key = new byte[] { 0x01 }
            };
            snapshot.AddContract(state.Hash, state);
            snapshot.Add(storageKey, storageItem);
            var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot);
            engine.LoadScript(new byte[] { 0x01 });

            var iterator = engine.Find(new StorageContext
            {
                Id = state.Id,
                IsReadOnly = false
            }, [0x01], FindOptions.ValuesOnly);
            iterator.Next();
            var ele = iterator.Value(out _);
            Assert.AreEqual(storageItem.Value.Span.ToHexString(), ele.GetSpan().ToHexString());
        }
    }
}
