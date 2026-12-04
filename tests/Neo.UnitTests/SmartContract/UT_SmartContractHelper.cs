// Copyright (C) 2015-2026 The Neo Project.
//
// UT_SmartContractHelper.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using Neo.Wallets;
using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using ECPoint = Neo.Cryptography.ECC.ECPoint;
using Helper = Neo.SmartContract.Helper;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_SmartContractHelper
    {

        [TestMethod]
        public void TestIsMultiSigContract()
        {
            ECPoint[] publicKeys1 = new ECPoint[20];
            for (int i = 0; i < 20; i++)
            {
                byte[] privateKey1 = new byte[32];
                RandomNumberGenerator rng1 = RandomNumberGenerator.Create();
                rng1.GetBytes(privateKey1);
                KeyPair key1 = new(privateKey1);
                publicKeys1[i] = key1.PublicKey;
            }
            byte[] script1 = Contract.CreateMultiSigRedeemScript(20, publicKeys1);
            Assert.IsTrue(Helper.IsMultiSigContract(script1, out _, out ECPoint[] p1));
            Assert.AreSequenceEqual(publicKeys1.OrderBy(p => p).ToArray(), p1);

            ECPoint[] publicKeys2 = new ECPoint[256];
            for (int i = 0; i < 256; i++)
            {
                byte[] privateKey2 = new byte[32];
                RandomNumberGenerator rng2 = RandomNumberGenerator.Create();
                rng2.GetBytes(privateKey2);
                KeyPair key2 = new(privateKey2);
                publicKeys2[i] = key2.PublicKey;
            }
            byte[] script2 = Contract.CreateMultiSigRedeemScript(256, publicKeys2);
            Assert.IsTrue(Helper.IsMultiSigContract(script2, out _, out ECPoint[] p2));
            Assert.AreSequenceEqual(publicKeys2.OrderBy(p => p).ToArray(), p2);

            ECPoint[] publicKeys3 = new ECPoint[3];
            for (int i = 0; i < 3; i++)
            {
                byte[] privateKey3 = new byte[32];
                RandomNumberGenerator rng3 = RandomNumberGenerator.Create();
                rng3.GetBytes(privateKey3);
                KeyPair key3 = new(privateKey3);
                publicKeys3[i] = key3.PublicKey;
            }
            byte[] script3 = Contract.CreateMultiSigRedeemScript(3, publicKeys3);
            Assert.IsTrue(Helper.IsMultiSigContract(script3, out _, out ECPoint[] p3));
            Assert.AreSequenceEqual(publicKeys3.OrderBy(p => p).ToArray(), p3);

            ECPoint[] publicKeys4 = new ECPoint[3];
            for (int i = 0; i < 3; i++)
            {
                byte[] privateKey4 = new byte[32];
                RandomNumberGenerator rng4 = RandomNumberGenerator.Create();
                rng4.GetBytes(privateKey4);
                KeyPair key4 = new(privateKey4);
                publicKeys4[i] = key4.PublicKey;
            }
            byte[] script4 = Contract.CreateMultiSigRedeemScript(3, publicKeys4);
            script4[^1] = 0x00;
            Assert.IsFalse(Helper.IsMultiSigContract(script4, out _, out ECPoint[] p4));
            Assert.IsNull(p4);
        }

        [TestMethod]
        public void TestIsSignatureContract()
        {
            byte[] privateKey = new byte[32];
            RandomNumberGenerator rng = RandomNumberGenerator.Create();
            rng.GetBytes(privateKey);
            KeyPair key = new(privateKey);
            byte[] script = Contract.CreateSignatureRedeemScript(key.PublicKey);
            Assert.IsTrue(Helper.IsSignatureContract(script));
            script[0] = 0x22;
            Assert.IsFalse(Helper.IsSignatureContract(script));
        }

        [TestMethod]
        public void TestIsStandardContract()
        {
            byte[] privateKey1 = new byte[32];
            RandomNumberGenerator rng1 = RandomNumberGenerator.Create();
            rng1.GetBytes(privateKey1);
            KeyPair key1 = new(privateKey1);
            byte[] script1 = Contract.CreateSignatureRedeemScript(key1.PublicKey);
            Assert.IsTrue(Helper.IsStandardContract(script1));

            ECPoint[] publicKeys2 = new ECPoint[3];
            for (int i = 0; i < 3; i++)
            {
                byte[] privateKey2 = new byte[32];
                RandomNumberGenerator rng2 = RandomNumberGenerator.Create();
                rng2.GetBytes(privateKey2);
                KeyPair key2 = new(privateKey2);
                publicKeys2[i] = key2.PublicKey;
            }
            byte[] script2 = Contract.CreateMultiSigRedeemScript(3, publicKeys2);
            Assert.IsTrue(Helper.IsStandardContract(script2));
        }

        [TestMethod]
        public void TestVerifyWitnesses()
        {
            var snapshotCache1 = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var index1 = UInt256.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff01");
            TestUtils.BlocksAdd(snapshotCache1, index1, new TrimmedBlock()
            {
                Header = new Header
                {
                    Timestamp = 1,
                    PrevHash = UInt256.Zero,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    Witness = Witness.Empty
                },
                Hashes = [UInt256.Zero],
            });
            TestUtils.BlocksDelete(snapshotCache1, index1);
            Assert.IsFalse(Helper.VerifyWitnesses(new Header()
            {
                PrevHash = index1,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = null!
            }, TestProtocolSettings.Default, snapshotCache1, 100));

            var snapshotCache2 = TestBlockchain.GetTestSnapshotCache();
            var index2 = UInt256.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff01");
            TrimmedBlock block2 = new()
            {
                Header = new Header
                {
                    Timestamp = 2,
                    PrevHash = UInt256.Zero,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    Witness = Witness.Empty
                },
                Hashes = [UInt256.Zero],
            };
            TestUtils.BlocksAdd(snapshotCache2, index2, block2);
            Header header2 = new()
            {
                PrevHash = index2,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = Witness.Empty
            };

            snapshotCache2.AddContract(UInt160.Zero, (ContractState)RuntimeHelpers.GetUninitializedObject(typeof(ContractState)));
            snapshotCache2.DeleteContract(UInt160.Zero);
            Assert.IsFalse(Helper.VerifyWitnesses(header2, TestProtocolSettings.Default, snapshotCache2, 100));

            var snapshotCache3 = TestBlockchain.GetTestSnapshotCache();
            var index3 = UInt256.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff01");
            TrimmedBlock block3 = new()
            {
                Header = new Header
                {
                    Timestamp = 3,
                    PrevHash = UInt256.Zero,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    Witness = Witness.Empty
                },
                Hashes = [UInt256.Zero],
            };
            TestUtils.BlocksAdd(snapshotCache3, index3, block3);
            Header header3 = new()
            {
                PrevHash = index3,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = Witness.Empty
            };
            snapshotCache3.AddContract(UInt160.Zero, new ContractState()
            {
                Nef = (NefFile)RuntimeHelpers.GetUninitializedObject(typeof(NefFile)),
                Hash = Array.Empty<byte>().ToScriptHash(),
                Manifest = TestUtils.CreateManifest("verify", ContractParameterType.Boolean, ContractParameterType.Signature),
            });
            Assert.IsFalse(Helper.VerifyWitnesses(header3, TestProtocolSettings.Default, snapshotCache3, 100));

            // Smart contract verification

            var contract = new ContractState()
            {
                Nef = new NefFile
                {
                    Compiler = "",
                    Source = "",
                    Tokens = [],
                    Script = "11".HexToBytes()
                }, // 17 PUSH1
                Hash = "11".HexToBytes().ToScriptHash(),
                Manifest = TestUtils.CreateManifest("verify", ContractParameterType.Boolean, ContractParameterType.Signature), // Offset = 0
            };
            snapshotCache3.AddContract(contract.Hash, contract);
            var tx = new Nep17NativeContractExtensions.ManualWitness(contract.Hash)
            {
                Witnesses = [Witness.Empty]
            };

            Assert.IsTrue(Helper.VerifyWitnesses(tx, TestProtocolSettings.Default, snapshotCache3, 1000));
        }

        // A single-validator chain whose only committee member is a key we control, so that the
        // committee cache written at genesis is exactly the key we can sign with.
        private static ProtocolSettings SingleValidatorSettings(KeyPair key)
            => TestProtocolSettings.SoleNode with { StandbyCommittee = [key.PublicKey] };

        private static KeyPair CreateKey()
            => new(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

        // Mirrors PolicyContract.CreateHardforkKey: Prefix_Hardfork (25) + the raw hardfork name.
        private static void ActivateIara(DataCache snapshot, uint height)
            => snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray()),
                new StorageItem((BigInteger)height));

        private static Header CreateHeader(Header prev, uint index)
            => new()
            {
                PrevHash = prev.Hash,
                MerkleRoot = UInt256.Zero,
                Timestamp = prev.Timestamp + 1,
                Index = index,
                NextConsensus = prev.NextConsensus,
                Witness = Witness.Empty,
            };

        private static void AddValidatorHistory(DataCache snapshot, Header block, params ECPoint[] validators)
            => snapshot.Add(StorageKey.Create(NativeContract.NEO.Id, 34 /* Prefix_BlockValidators */, block.Hash),
                new StorageItem(new NeoToken.CachedCommittee(validators.Select(p => (p, BigInteger.Zero)))));

        // Unlike TestUtils.BlocksAdd, do not advance Ledger's current block or write the height index.
        private static void AddTrimmedBlock(DataCache snapshot, TrimmedBlock block)
            => snapshot.Add(StorageKey.Create(NativeContract.Ledger.Id, 5 /* Prefix_Block */, block.Hash),
                new StorageItem(block.ToArray()));

        private static Witness CreateWitnessWithoutVerificationScript(Header header, KeyPair key, uint network)
        {
            using ScriptBuilder sb = new();
            sb.EmitPush(header.Sign(key, network));
            return new Witness
            {
                InvocationScript = sb.ToArray(),
                VerificationScript = ReadOnlyMemory<byte>.Empty,
            };
        }

        [TestMethod]
        public void VerifyWitnesses_BlockWithoutVerificationScript_AfterIara()
        {
            var key = CreateKey();
            var settings = SingleValidatorSettings(key);
            using var system = new TestBlockchain.TestNeoSystem(settings);
            var snapshot = system.GetSnapshotCache();
            ActivateIara(snapshot, 1);

            var header = CreateHeader(system.GenesisBlock.Header, 1);
            header.Witness = CreateWitnessWithoutVerificationScript(header, key, settings.Network);

            // The multi-signature script is synthesized from the cached committee, so both the Header
            // and its Block wrapper verify without a verification script.
            Assert.IsTrue(Helper.VerifyWitnesses(header, settings, snapshot, 3_00000000L, capGas: false));
            var block = new Block { Header = header, Transactions = [] };
            Assert.IsTrue(Helper.VerifyWitnesses(block, settings, snapshot, 3_00000000L, capGas: false));
        }

        [TestMethod]
        public void VerifyWitnesses_BlockWithoutVerificationScript_AfterIara_StillRequiresSignatures()
        {
            var key = CreateKey();
            var settings = SingleValidatorSettings(key);
            using var system = new TestBlockchain.TestNeoSystem(settings);
            var snapshot = system.GetSnapshotCache();
            ActivateIara(snapshot, 1);

            var header = CreateHeader(system.GenesisBlock.Header, 1);
            header.Witness = new Witness
            {
                InvocationScript = ReadOnlyMemory<byte>.Empty,
                VerificationScript = ReadOnlyMemory<byte>.Empty,
            };

            Assert.IsFalse(Helper.VerifyWitnesses(header, settings, snapshot, 3_00000000L, capGas: false));
        }

        [TestMethod]
        public void VerifyWitnesses_BlockWithoutVerificationScript_BeforeIara()
        {
            var key = CreateKey();
            var settings = SingleValidatorSettings(key);
            using var system = new TestBlockchain.TestNeoSystem(settings);
            var snapshot = system.GetSnapshotCache();
            // No Policy activation record: the behavior must be the pre-Iara one.

            var header = CreateHeader(system.GenesisBlock.Header, 1);
            header.Witness = CreateWitnessWithoutVerificationScript(header, key, settings.Network);

            Assert.IsFalse(Helper.VerifyWitnesses(header, settings, snapshot, 3_00000000L, capGas: false));
        }

        [TestMethod]
        public void VerifyWitnesses_BlockWithoutVerificationScript_UsesHistoricalParentState()
        {
            var key = CreateKey();
            var settings = SingleValidatorSettings(key);
            using var system = new TestBlockchain.TestNeoSystem(settings);
            var snapshot = system.GetSnapshotCache();
            ActivateIara(snapshot, 1);

            var prev = CreateHeader(system.GenesisBlock.Header, 1);
            AddTrimmedBlock(snapshot, new TrimmedBlock { Header = prev, Hashes = [UInt256.Zero] });
            // Leave the record on the grandparent to exercise bounded parent-hash traversal. The current
            // committee cache and current block hash cannot be used because the snapshot is still at index 0.
            AddValidatorHistory(snapshot, system.GenesisBlock.Header, key.PublicKey);

            var header = CreateHeader(prev, 2);
            header.Witness = CreateWitnessWithoutVerificationScript(header, key, settings.Network);

            Assert.IsTrue(Helper.VerifyWitnesses(header, settings, snapshot, 3_00000000L, capGas: false));
        }

        [TestMethod]
        public void VerifyWitnesses_BlockWithoutVerificationScript_RequiresHistoricalRecord()
        {
            var key = CreateKey();
            var settings = SingleValidatorSettings(key);
            using var system = new TestBlockchain.TestNeoSystem(settings);
            var snapshot = system.GetSnapshotCache();
            ActivateIara(snapshot, 1);

            var prev = CreateHeader(system.GenesisBlock.Header, 1);
            AddTrimmedBlock(snapshot, new TrimmedBlock { Header = prev, Hashes = [UInt256.Zero] });
            var header = CreateHeader(prev, 2);
            header.Witness = CreateWitnessWithoutVerificationScript(header, key, settings.Network);

            // Without either an exact current-parent match or a historical record, verification cannot
            // be completed yet. Header synchronization will download the missing blocks and retry.
            Assert.IsFalse(Helper.VerifyWitnesses(header, settings, snapshot, 3_00000000L, capGas: false));
        }

        [TestMethod]
        public void VerifyWitnesses_BlockWithoutVerificationScript_DoesNotUseAnotherParentAtSameHeight()
        {
            var key = CreateKey();
            var settings = SingleValidatorSettings(key);
            using var system = new TestBlockchain.TestNeoSystem(settings);
            var snapshot = system.GetSnapshotCache();
            ActivateIara(snapshot, 1);

            var prev = CreateHeader(system.GenesisBlock.Header, 1);
            var otherParent = CreateHeader(system.GenesisBlock.Header, 1);
            otherParent.Nonce = 1; // Same height and NextConsensus, different block hash.
            AddTrimmedBlock(snapshot, new TrimmedBlock { Header = prev, Hashes = [UInt256.Zero] });
            AddTrimmedBlock(snapshot, new TrimmedBlock { Header = otherParent, Hashes = [UInt256.Zero] });
            AddValidatorHistory(snapshot, otherParent, key.PublicKey);

            var header = CreateHeader(prev, 2);
            header.Witness = CreateWitnessWithoutVerificationScript(header, key, settings.Network);

            Assert.IsFalse(Helper.VerifyWitnesses(header, settings, snapshot, 3_00000000L, capGas: false));
        }

        [TestMethod]
        public void VerifyWitnesses_BlockWithoutVerificationScript_NextConsensusMismatch()
        {
            var key = CreateKey();
            var settings = SingleValidatorSettings(key);
            using var system = new TestBlockchain.TestNeoSystem(settings);
            var snapshot = system.GetSnapshotCache();
            ActivateIara(snapshot, 1);

            // A parent block that declares a NextConsensus other than the BFT address of the cached
            // validators: the synthesized script does not match, so the witness is rejected.
            var prev = new Header
            {
                PrevHash = system.GenesisBlock.Hash,
                MerkleRoot = UInt256.Zero,
                Timestamp = system.GenesisBlock.Timestamp + 1,
                Index = 1,
                NextConsensus = UInt160.Zero,
                Witness = Witness.Empty,
            };
            AddTrimmedBlock(snapshot, new TrimmedBlock { Header = prev, Hashes = [UInt256.Zero] });
            AddValidatorHistory(snapshot, prev, key.PublicKey);

            var header = CreateHeader(prev, 2);
            header.Witness = CreateWitnessWithoutVerificationScript(header, key, settings.Network);

            Assert.IsFalse(Helper.VerifyWitnesses(header, settings, snapshot, 3_00000000L, capGas: false));
        }

        [TestMethod]
        public void SynthesizedBlockScript_MatchesGetBFTAddress()
        {
            var key = CreateKey();
            var settings = SingleValidatorSettings(key);
            using var system = new TestBlockchain.TestNeoSystem(settings);
            var snapshot = system.GetSnapshotCache();

            // Pins the construction used by Helper.VerifyWitness to Contract.GetBFTAddress.
            var validators = NativeContract.NEO.GetNextBlockValidators(snapshot, settings.ValidatorsCount);
            var script = Contract.CreateMultiSigRedeemScript(validators.Length - (validators.Length - 1) / 3, validators);

            Assert.AreEqual(Contract.GetBFTAddress(validators), script.ToScriptHash());
            Assert.AreEqual(system.GenesisBlock.NextConsensus, script.ToScriptHash());
        }
    }
}
