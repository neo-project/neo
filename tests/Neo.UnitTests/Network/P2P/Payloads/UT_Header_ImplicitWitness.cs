// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Header_ImplicitWitness.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.IO;
using Neo.Ledger;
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
using System.Security.Cryptography;
using ECPoint = Neo.Cryptography.ECC.ECPoint;

namespace Neo.UnitTests.Network.P2P.Payloads
{
    /// <summary>
    /// Covers the rule that <see cref="Hardfork.HF_Iara"/> introduces: a block header whose witness
    /// carries no verification script is verified with the script derived from the validator set held
    /// by the NEO native contract. The port of UT_Header_ImplicitWitness of the reference
    /// implementation (neo-native-core), with the activation height read from the Policy storage
    /// instead of the configuration.
    /// </summary>
    [TestClass]
    public class UT_Header_ImplicitWitness
    {
        private const uint ActivationHeight = 1;

        /// <summary>The validators of the chain: they are the standby committee.</summary>
        private static readonly KeyPair[] s_currentKeys = Enumerable.Range(1, 7)
            .Select(i => new KeyPair(SHA256.HashData([(byte)i])))
            .ToArray();

        /// <summary>Another validator set, unknown to the state of the chain.</summary>
        private static readonly KeyPair[] s_otherKeys = Enumerable.Range(11, 7)
            .Select(i => new KeyPair(SHA256.HashData([(byte)i])))
            .ToArray();

        private static readonly Lazy<Fixture> s_fixture = new(() => new Fixture());

        private sealed class Fixture
        {
            public readonly TestBlockchain.TestNeoSystem System;
            public readonly ProtocolSettings Settings;

            /// <summary>The state right after genesis. HF_Iara is not activated in it.</summary>
            public readonly DataCache Snapshot;
            public readonly Block Genesis;
            public readonly byte[] VerificationScript;
            public readonly int M;

            public Fixture()
            {
                Settings = TestProtocolSettings.Default with
                {
                    StandbyCommittee = s_currentKeys.Select(k => k.PublicKey).ToArray()
                };
                System = new(Settings);
                Snapshot = System.GetTestSnapshotCache();
                Genesis = NativeContract.Ledger.GetBlock(Snapshot, 0);
                ECPoint[] validators = NativeContract.NEO.GetNextBlockValidators(Snapshot, Settings.ValidatorsCount);
                M = validators.Length - (validators.Length - 1) / 3;
                VerificationScript = Contract.CreateMultiSigRedeemScript(M, validators);
            }
        }

        /// <summary>
        /// Schedules HF_Iara in <paramref name="snapshot"/> the way the committee does on chain: a
        /// record in the Policy storage naming the height the rule starts at.
        /// </summary>
        private static void Activate(DataCache snapshot, uint height)
        {
            Assert.IsFalse(NativeContract.Policy.TryGetActivationHeightFromStorage(snapshot, Hardfork.HF_Iara, out _),
                "the fixture must start without an activation record");
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Iara"u8.ToArray()),
                new StorageItem(height));
        }

        /// <summary>
        /// A copy of the state right after genesis in which HF_Iara starts at <paramref name="height"/>.
        /// </summary>
        private static DataCache ActivatedAt(Fixture f, uint height)
        {
            DataCache snapshot = f.Snapshot.CloneCache();
            Activate(snapshot, height);
            return snapshot;
        }

        /// <summary>A copy of the state right after genesis with HF_Iara active from <see cref="ActivationHeight"/>.</summary>
        private static DataCache Activated(Fixture f) => ActivatedAt(f, ActivationHeight);

        /// <summary>
        /// Builds a header signed by the first <paramref name="signatures"/> keys of
        /// <paramref name="signers"/>. The witness embeds <paramref name="verificationScript"/>,
        /// or carries no verification script at all when it is empty.
        /// </summary>
        private static Header MakeHeader(
            uint index, UInt256 prevHash, ulong prevTimestamp, UInt160 nextConsensus,
            KeyPair[] signers, int signatures, byte[] verificationScript, uint network)
        {
            Header header = new()
            {
                PrevHash = prevHash,
                MerkleRoot = UInt256.Zero,
                Timestamp = prevTimestamp + 15_000,
                Index = index,
                PrimaryIndex = 0,
                NextConsensus = nextConsensus,
                Witness = null!
            };

            using ScriptBuilder sb = new();
            // CHECKMULTISIG consumes the signatures in the order of the public keys in the script.
            foreach (KeyPair key in signers.OrderBy(k => k.PublicKey).ThenBy(k => k.PrivateKey.ToArray().ToHexString()).Take(signatures))
                sb.EmitPush(header.Sign(key, network));
            header.Witness = new Witness
            {
                InvocationScript = sb.ToArray(),
                VerificationScript = verificationScript
            };
            return header;
        }

        private static Header MakeHeader(Fixture f, int signatures, bool implicitScript)
        {
            return MakeHeader(1, f.Genesis.Hash, f.Genesis.Header.Timestamp, UInt160.Zero,
                s_currentKeys, signatures, implicitScript ? [] : f.VerificationScript, f.Settings.Network);
        }

        /// <summary>
        /// Adds a block 1 on top of genesis whose <see cref="Header.NextConsensus"/> names
        /// <paramref name="nextConsensus"/>, in a copy of the state right after genesis with
        /// HF_Iara active from <see cref="ActivationHeight"/>.
        /// </summary>
        private static (DataCache Snapshot, TrimmedBlock Prev) AddBlock1(Fixture f, UInt160 nextConsensus)
        {
            return AddParentBlock(f, Activated(f), 1, nextConsensus);
        }

        /// <summary>
        /// Adds to <paramref name="snapshot"/> a block header at <paramref name="index"/> on top of
        /// genesis whose <see cref="Header.NextConsensus"/> names <paramref name="nextConsensus"/>.
        /// </summary>
        private static (DataCache Snapshot, TrimmedBlock Prev) AddParentBlock(
            Fixture f, DataCache snapshot, uint index, UInt160 nextConsensus)
        {
            Header header = new()
            {
                PrevHash = f.Genesis.Hash,
                MerkleRoot = UInt256.Zero,
                Timestamp = f.Genesis.Header.Timestamp + 15_000,
                Index = index,
                PrimaryIndex = 0,
                NextConsensus = nextConsensus,
                Witness = f.Genesis.Header.Witness
            };
            TrimmedBlock prev = new() { Header = header, Hashes = [] };
            TestUtils.BlocksAdd(snapshot, prev.Hash, prev);
            return (snapshot, prev);
        }

        /// <summary>
        /// Registers <paramref name="publicKeys"/> as candidates and raises the voter turnout
        /// above the effective turnout, so that an election held now would return them
        /// instead of the standby committee. The cached committee is left untouched: it only
        /// changes when a block whose index is a multiple of the committee size is persisted.
        /// </summary>
        private static void ElectCandidates(DataCache snapshot, ECPoint[] publicKeys)
        {
            foreach (ECPoint publicKey in publicKeys)
            {
                // NeoToken.Prefix_Candidate
                StorageKey key = NativeContract.NEO.CreateStorageKey(33, publicKey);
                snapshot.Delete(key);
                snapshot.Add(key, new StorageItem(new NeoToken.CandidateState { Registered = true, Votes = BigInteger.One }));
            }
            // NeoToken.Prefix_VotersCount: 21% of the supply takes part in the election.
            StorageKey voters = NativeContract.NEO.CreateStorageKey(1);
            snapshot.Delete(voters);
            snapshot.Add(voters, new StorageItem(NativeContract.NEO.TotalAmount * 21 / 100));
        }

        /// <summary>
        /// Overwrites the cached committee of the NEO native contract in <paramref name="snapshot"/>.
        /// </summary>
        private static void ReplaceCommittee(DataCache snapshot, ECPoint[] publicKeys)
        {
            NeoToken.CachedCommittee committee = new();
            committee.AddRange(publicKeys.Select(k => (k, BigInteger.Zero)));
            // NeoToken.Prefix_Committee
            StorageKey key = NativeContract.NEO.CreateStorageKey(14);
            snapshot.Delete(key);
            snapshot.Add(key, new StorageItem(committee));
        }

        [TestMethod]
        public void DerivedScript_MatchesGenesisNextConsensus()
        {
            Fixture f = s_fixture.Value;

            byte[] script = NativeContract.NEO.GetNextBlockVerificationScript(f.Snapshot, f.Settings.ValidatorsCount);

            Assert.AreSequenceEqual(f.VerificationScript, script);
            Assert.AreEqual(f.Genesis.Header.NextConsensus, script.ToScriptHash());
            Assert.AreEqual(Contract.GetBFTAddress(f.Settings.StandbyValidators), script.ToScriptHash());
            Assert.AreEqual(5, f.M);
        }

        [TestMethod]
        public void DerivedScript_IsStableAcrossCalls()
        {
            Fixture f = s_fixture.Value;

            // Every node derives the script on its own, so it has to be byte for byte identical.
            byte[] first = NativeContract.NEO.GetNextBlockVerificationScript(f.Snapshot, f.Settings.ValidatorsCount);
            byte[] second = NativeContract.NEO.GetNextBlockVerificationScript(f.Snapshot.CloneCache(), f.Settings.ValidatorsCount);

            Assert.IsTrue(first.AsSpan().SequenceEqual(second));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_AfterActivation_Succeeds()
        {
            Fixture f = s_fixture.Value;
            Header header = MakeHeader(f, f.M, implicitScript: true);

            Assert.AreEqual(0, header.Witness.VerificationScript.Length);
            Assert.IsTrue(header.Verify(f.Settings, Activated(f)));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_AfterActivation_SucceedsWithHeaderCache()
        {
            Fixture f = s_fixture.Value;
            Header header = MakeHeader(f, f.M, implicitScript: true);

            using HeaderCache cache = new();
            Assert.IsTrue(cache.Add(f.Genesis.Header));
            Assert.IsTrue(header.Verify(f.Settings, Activated(f), cache));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_AfterActivation_SurvivesWireRoundTrip()
        {
            Fixture f = s_fixture.Value;
            Header header = MakeHeader(f, f.M, implicitScript: true);

            Header received = header.ToArray().AsSerializable<Header>();

            Assert.AreEqual(0, received.Witness.VerificationScript.Length);
            Assert.AreEqual(header.Hash, received.Hash);
            Assert.IsTrue(received.Verify(f.Settings, Activated(f)));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_BeforeActivation_Fails()
        {
            Fixture f = s_fixture.Value;
            Header header = MakeHeader(f, f.M, implicitScript: true);

            // Before the fork an empty script still means "call verify on the deployed contract",
            // and the consensus address is not a deployed contract.
            Assert.IsFalse(header.Verify(f.Settings, ActivatedAt(f, ActivationHeight + 1)));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_NotConfigured_Fails()
        {
            Fixture f = s_fixture.Value;
            Header header = MakeHeader(f, f.M, implicitScript: true);

            // HF_Iara is never activated in this state: the record is simply absent.
            Assert.IsFalse(NativeContract.Policy.TryGetActivationHeightFromStorage(f.Snapshot, Hardfork.HF_Iara, out _));
            Assert.IsFalse(header.Verify(f.Settings, f.Snapshot));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_InsufficientSignatures_Fails()
        {
            Fixture f = s_fixture.Value;

            Assert.IsFalse(MakeHeader(f, f.M - 1, implicitScript: true).Verify(f.Settings, Activated(f)));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_EmptyInvocation_Fails()
        {
            Fixture f = s_fixture.Value;
            Header header = new()
            {
                PrevHash = f.Genesis.Hash,
                MerkleRoot = UInt256.Zero,
                Timestamp = f.Genesis.Header.Timestamp + 15_000,
                Index = 1,
                PrimaryIndex = 0,
                NextConsensus = UInt160.Zero,
                Witness = Witness.Empty
            };

            Assert.IsFalse(header.Verify(f.Settings, Activated(f)));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_UnknownSigner_Fails()
        {
            Fixture f = s_fixture.Value;
            KeyPair[] signers = [.. s_currentKeys.Take(f.M - 1), s_otherKeys[0]];

            Header header = MakeHeader(1, f.Genesis.Hash, f.Genesis.Header.Timestamp, UInt160.Zero,
                signers, signers.Length, null, f.Settings.Network);

            Assert.IsFalse(header.Verify(f.Settings, Activated(f)));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_SignedByAnotherValidatorSet_Fails()
        {
            Fixture f = s_fixture.Value;
            // The signatures come from a set that is not the one named by the previous header.
            UInt160 otherAddress = Contract.GetBFTAddress(s_otherKeys.Select(k => k.PublicKey).ToArray());
            Assert.AreNotEqual(f.Genesis.Header.NextConsensus, otherAddress);

            Header header = MakeHeader(1, f.Genesis.Hash, f.Genesis.Header.Timestamp, otherAddress,
                s_otherKeys, f.M, [], f.Settings.Network);

            Assert.IsFalse(header.Verify(f.Settings, Activated(f)));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_ValidatorSetUnknownToState_CanNotBeDecided()
        {
            Fixture f = s_fixture.Value;
            // Block 1 hands consensus to another validator set. Block 2 is honestly signed by that
            // set, but the state only reached genesis and still holds the previous set.
            UInt160 otherAddress = Contract.GetBFTAddress(s_otherKeys.Select(k => k.PublicKey).ToArray());
            (DataCache snapshot, TrimmedBlock prev) = AddBlock1(f, otherAddress);

            Header header = MakeHeader(2, prev.Hash, prev.Header.Timestamp, otherAddress,
                s_otherKeys, f.M, [], f.Settings.Network);

            // A false result here means "not with this state", not "invalid": the caller has to
            // wait for the state of the parent block instead of rejecting the header.
            Assert.IsTrue(header.RequiresParentState(snapshot));
            Assert.IsFalse(header.Verify(f.Settings, snapshot));

            // The same signatures are accepted as soon as the state knows the validator set.
            ReplaceCommittee(snapshot, s_otherKeys.Select(k => k.PublicKey).ToArray());
            Assert.IsTrue(header.Verify(f.Settings, snapshot));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_ActivationRecordUnknownToState_CanNotBeDecided()
        {
            Fixture f = s_fixture.Value;
            // A node that syncs by headers first reaches the activation height with a block state that
            // still predates the transaction that scheduled HF_Iara, and the parent block of the header
            // with it. From that state the rule can not even be told to apply: the header is "not yet
            // decidable", and the caller has to wait for the state of the parent block.
            TrimmedBlock prev = new()
            {
                Header = new Header
                {
                    PrevHash = f.Genesis.Hash,
                    MerkleRoot = UInt256.Zero,
                    Timestamp = f.Genesis.Header.Timestamp + 15_000,
                    Index = 1,
                    PrimaryIndex = 0,
                    NextConsensus = f.Genesis.Header.NextConsensus,
                    Witness = f.Genesis.Header.Witness
                },
                Hashes = []
            };
            Header header = MakeHeader(2, prev.Hash, prev.Header.Timestamp, UInt160.Zero,
                s_currentKeys, f.M, [], f.Settings.Network);
            DataCache snapshot = f.Snapshot.CloneCache();

            Assert.IsTrue(header.RequiresParentState(snapshot));
            Assert.IsFalse(header.Verify(f.Settings, snapshot));

            // Once the parent block is part of the state, the header is decided by the record that
            // state holds. Without one the rule is not active at the height of the header: nothing had
            // scheduled HF_Iara by then, and a later block can only schedule it for a height above its own.
            TestUtils.BlocksAdd(snapshot, prev.Hash, prev);
            Assert.IsFalse(header.RequiresParentState(snapshot));
            Assert.IsFalse(header.Verify(f.Settings, snapshot));

            // With a record that starts at or below the header, the same signatures are valid.
            DataCache activated = Activated(f);
            TestUtils.BlocksAdd(activated, prev.Hash, prev);
            Assert.IsTrue(header.Verify(f.Settings, activated));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_NextConsensusNotMatchingState_FallsBackToContractVerify()
        {
            Fixture f = s_fixture.Value;
            // A header without a verification script used to be verified by the verify method of
            // the contract recorded as NextConsensus. That form must survive the hardfork: the
            // derived script is only used when it hashes to NextConsensus.
            byte[] verifyScript = [(byte)OpCode.PUSH1];
            ContractState contract = TestUtils.GetContract(verifyScript, TestUtils.CreateManifest("verify", ContractParameterType.Boolean));

            // Block 1 names the contract as NextConsensus, once in a state from before the rule and
            // once in a state from after it.
            Header parent = new()
            {
                PrevHash = f.Genesis.Hash,
                MerkleRoot = UInt256.Zero,
                Timestamp = f.Genesis.Header.Timestamp + 15_000,
                Index = 1,
                PrimaryIndex = 0,
                NextConsensus = contract.Hash,
                Witness = f.Genesis.Header.Witness
            };
            TrimmedBlock prev = new() { Header = parent, Hashes = [] };
            DataCache before = ActivatedAt(f, ActivationHeight + 2);
            DataCache after = Activated(f);
            foreach (DataCache snapshot in new[] { before, after })
            {
                TestUtils.BlocksAdd(snapshot, prev.Hash, prev);
                snapshot.AddContract(contract.Hash, contract);
            }

            Header header = new()
            {
                PrevHash = prev.Hash,
                MerkleRoot = UInt256.Zero,
                Timestamp = prev.Header.Timestamp + 15_000,
                Index = 2,
                PrimaryIndex = 0,
                NextConsensus = UInt160.Zero,
                Witness = Witness.Empty
            };

            Assert.IsTrue(header.Verify(f.Settings, before), "the form valid before the hardfork");
            Assert.IsTrue(header.Verify(f.Settings, after), "stays valid after the hardfork");
        }

        [TestMethod]
        public void Verify_ImplicitWitness_UnreadableValidatorSet_FallsBackWithoutThrowing()
        {
            Fixture f = s_fixture.Value;
            // The state holds no validator set at all. The rule treats that as "not equal" and
            // hands the form to the rule that applied before the hardfork; the node must not fail.
            byte[] verifyScript = [(byte)OpCode.PUSH1];
            ContractState contract = TestUtils.GetContract(verifyScript, TestUtils.CreateManifest("verify", ContractParameterType.Boolean));
            (DataCache snapshot, TrimmedBlock prev) = AddBlock1(f, contract.Hash);
            snapshot.AddContract(contract.Hash, contract);
            snapshot.Delete(NativeContract.NEO.CreateStorageKey(14 /* Prefix_Committee */));

            Header header = new()
            {
                PrevHash = prev.Hash,
                MerkleRoot = UInt256.Zero,
                Timestamp = prev.Header.Timestamp + 15_000,
                Index = 2,
                PrimaryIndex = 0,
                NextConsensus = UInt160.Zero,
                Witness = Witness.Empty
            };

            Assert.IsTrue(header.Verify(f.Settings, snapshot));
        }

        [TestMethod]
        public void Verify_ImplicitWitness_EqualsTheExplicitFormEmbeddingTheCachedCommittee()
        {
            Fixture f = s_fixture.Value;
            ECPoint[] cached = s_currentKeys.Select(k => k.PublicKey).ToArray();
            ECPoint[] elected = s_otherKeys.Select(k => k.PublicKey).ToArray();
            // What the proposer embeds when it produces the explicit form (DBFT ConsensusContext).
            byte[] embeddedScript = Contract.CreateMultiSigRedeemScript(f.M, cached);

            // The rule amounts to removing a redundant copy: a scriptless witness gets exactly the
            // verdict of the explicit witness carrying the committee held by the state, with the
            // same signatures, for every combination of consensus address and signers.
            bool[] implicitVerdicts = [];
            bool[] explicitVerdicts = [];
            foreach (UInt160 nextConsensus in new[] { Contract.GetBFTAddress(cached), Contract.GetBFTAddress(elected) })
                foreach (KeyPair[] signers in new[] { s_currentKeys, s_otherKeys })
                {
                    (DataCache snapshot, TrimmedBlock prev) = AddBlock1(f, nextConsensus);
                    Header implicitHeader = MakeHeader(2, prev.Hash, prev.Header.Timestamp, UInt160.Zero,
                        signers, f.M, [], f.Settings.Network);
                    Header explicitHeader = MakeHeader(2, prev.Hash, prev.Header.Timestamp, UInt160.Zero,
                        signers, f.M, embeddedScript, f.Settings.Network);

                    implicitVerdicts = [.. implicitVerdicts, implicitHeader.Verify(f.Settings, snapshot)];
                    explicitVerdicts = [.. explicitVerdicts, explicitHeader.Verify(f.Settings, snapshot)];
                }

            Assert.AreSequenceEqual(explicitVerdicts, implicitVerdicts);
            Assert.AreSequenceEqual(new[] { true, false, false, false }, implicitVerdicts);
        }

        [TestMethod]
        public void Verify_ImplicitWitness_FirstBlockOfAnEpoch_UsesTheCachedCommittee()
        {
            Fixture f = s_fixture.Value;
            int committeeSize = f.Settings.CommitteeMembersCount;
            ECPoint[] elected = s_otherKeys.Select(k => k.PublicKey).ToArray();
            DataCache snapshot = Activated(f);
            ElectCandidates(snapshot, elected);

            // A new committee has been elected, but the cached committee still names the
            // previous one: it is only replaced when a block whose index is a multiple of the
            // committee size is persisted.
            Assert.IsFalse(NativeContract.NEO.ComputeNextBlockValidators(snapshot, f.Settings)
                .SequenceEqual(NativeContract.NEO.GetNextBlockValidators(snapshot, f.Settings.ValidatorsCount)));

            // The last block of the epoch hands consensus to the committee in the cache, and
            // the first block of the new epoch is produced on that committee.
            (DataCache state, TrimmedBlock prev) = AddParentBlock(f, snapshot, (uint)(committeeSize - 1), f.Genesis.Header.NextConsensus);

            Header onCachedCommittee = MakeHeader(prev.Index + 1, prev.Hash, prev.Header.Timestamp, UInt160.Zero,
                s_currentKeys, f.M, [], f.Settings.Network);
            Header onElectedCommittee = MakeHeader(prev.Index + 1, prev.Hash, prev.Header.Timestamp, UInt160.Zero,
                s_otherKeys, f.M, [], f.Settings.Network);

            Assert.AreEqual(0u, onCachedCommittee.Index % committeeSize);
            Assert.IsTrue(onCachedCommittee.RequiresParentState(state));
            Assert.IsTrue(onCachedCommittee.Verify(f.Settings, state));
            Assert.IsFalse(onElectedCommittee.Verify(f.Settings, state));
        }

        [TestMethod]
        public void RequiresParentState_OnlyForScriptlessWitnessAfterActivation()
        {
            Fixture f = s_fixture.Value;
            Header implicitHeader = MakeHeader(f, f.M, implicitScript: true);
            Header explicitHeader = MakeHeader(f, f.M, implicitScript: false);

            Assert.IsTrue(implicitHeader.RequiresParentState(Activated(f)));
            Assert.IsFalse(implicitHeader.RequiresParentState(ActivatedAt(f, ActivationHeight + 1)));
            Assert.IsFalse(explicitHeader.RequiresParentState(Activated(f)));
            Assert.IsFalse(explicitHeader.RequiresParentState(ActivatedAt(f, ActivationHeight + 1)));
        }

        [TestMethod]
        public void RequiresParentState_NoActivationRecord_IsDecidedByTheParentState()
        {
            Fixture f = s_fixture.Value;
            Header implicitHeader = MakeHeader(f, f.M, implicitScript: true);
            Header explicitHeader = MakeHeader(f, f.M, implicitScript: false);
            Assert.IsFalse(NativeContract.Policy.TryGetActivationHeightFromStorage(f.Snapshot, Hardfork.HF_Iara, out _));

            // The snapshot holds the state of the parent block, genesis, and no activation record:
            // nothing had scheduled HF_Iara by then, and a later block can only schedule it for a
            // height above its own. The rule is not active at the height of the header. That is a
            // verdict, not a lack of information: the scriptless witness is not valid there.
            Assert.IsFalse(implicitHeader.RequiresParentState(f.Snapshot));
            Assert.IsFalse(implicitHeader.Verify(f.Settings, f.Snapshot));
            Assert.IsFalse(explicitHeader.RequiresParentState(f.Snapshot));

            // Only a snapshot older than the parent block can not tell: it may predate the block that
            // scheduled HF_Iara. There the header is kept undecided.
            Header parent = new()
            {
                PrevHash = f.Genesis.Hash,
                MerkleRoot = UInt256.Zero,
                Timestamp = f.Genesis.Header.Timestamp + 15_000,
                Index = 1,
                PrimaryIndex = 0,
                NextConsensus = UInt160.Zero,
                Witness = f.Genesis.Header.Witness
            };
            Header onMissingParent = MakeHeader(2, parent.Hash, parent.Timestamp, UInt160.Zero,
                s_currentKeys, f.M, [], f.Settings.Network);

            Assert.IsTrue(onMissingParent.RequiresParentState(f.Snapshot));
        }

        [TestMethod]
        public void RequiresParentState_StaleActivationRecord_IsKeptUndecided()
        {
            Fixture f = s_fixture.Value;
            // The committee may reschedule a hardfork that is scheduled but not active yet. The snapshot
            // here is from before that block and still names a later height, while the parent block moved
            // the rule forward to cover this header: read from this snapshot, the record is misleading.
            Header parent = new()
            {
                PrevHash = f.Genesis.Hash,
                MerkleRoot = UInt256.Zero,
                Timestamp = f.Genesis.Header.Timestamp + 15_000,
                Index = 1,
                PrimaryIndex = 0,
                NextConsensus = UInt160.Zero,
                Witness = f.Genesis.Header.Witness
            };
            Header implicitHeader = MakeHeader(2, parent.Hash, parent.Timestamp, UInt160.Zero,
                s_currentKeys, f.M, [], f.Settings.Network);
            DataCache snapshot = ActivatedAt(f, 3);

            // The state of the parent (block 1) is missing, so the record can not place the header
            // before the rule: it has to wait rather than be called invalid.
            Assert.IsTrue(implicitHeader.RequiresParentState(snapshot));
            Assert.IsFalse(implicitHeader.Verify(f.Settings, snapshot));

            // Once the parent is part of the state the same record is conclusive.
            TestUtils.BlocksAdd(snapshot, parent.Hash, new TrimmedBlock { Header = parent, Hashes = [] });
            Assert.IsFalse(implicitHeader.RequiresParentState(snapshot));
        }

        [TestMethod]
        public void Verify_ExplicitWitness_IsUnchangedByActivation()
        {
            Fixture f = s_fixture.Value;
            Header header = MakeHeader(f, f.M, implicitScript: false);

            Assert.AreSequenceEqual(f.VerificationScript, header.Witness.VerificationScript.ToArray());
            Assert.IsTrue(header.Verify(f.Settings, ActivatedAt(f, ActivationHeight + 1)));
            Assert.IsTrue(header.Verify(f.Settings, Activated(f)));
        }

        [TestMethod]
        public void Verify_ExplicitWitness_NeedsNoState()
        {
            Fixture f = s_fixture.Value;
            // The same situation as Verify_ImplicitWitness_ValidatorSetUnknownToState: the state
            // does not know the new validator set. A header that carries its script is verified
            // regardless, which is why only the scriptless form can be deferred.
            UInt160 otherAddress = Contract.GetBFTAddress(s_otherKeys.Select(k => k.PublicKey).ToArray());
            (DataCache snapshot, TrimmedBlock prev) = AddBlock1(f, otherAddress);
            byte[] otherScript = Contract.CreateMultiSigRedeemScript(f.M, s_otherKeys.Select(k => k.PublicKey).ToArray());
            Header header = MakeHeader(2, prev.Hash, prev.Header.Timestamp, otherAddress,
                s_otherKeys, f.M, otherScript, f.Settings.Network);

            Assert.IsFalse(header.RequiresParentState(snapshot));
            Assert.IsTrue(header.Verify(f.Settings, snapshot));
        }

        [TestMethod]
        public void Verify_ExplicitWitness_InsufficientSignatures_Fails()
        {
            Fixture f = s_fixture.Value;

            Assert.IsFalse(MakeHeader(f, f.M - 1, implicitScript: false).Verify(f.Settings, Activated(f)));
        }

        [TestMethod]
        public void Size_ImplicitWitness_OmitsScriptBytes()
        {
            Fixture f = s_fixture.Value;
            Header explicitHeader = MakeHeader(f, f.M, implicitScript: false);
            // Reuse the same invocation script: signatures are not deterministic byte for byte.
            Header implicitHeader = new()
            {
                PrevHash = explicitHeader.PrevHash,
                MerkleRoot = explicitHeader.MerkleRoot,
                Timestamp = explicitHeader.Timestamp,
                Index = explicitHeader.Index,
                PrimaryIndex = explicitHeader.PrimaryIndex,
                NextConsensus = explicitHeader.NextConsensus,
                Witness = new Witness
                {
                    InvocationScript = explicitHeader.Witness.InvocationScript,
                    VerificationScript = ReadOnlyMemory<byte>.Empty
                }
            };

            // Only the verification script is gone; an empty script still costs one length byte.
            Assert.AreEqual(explicitHeader.Size - explicitHeader.Witness.VerificationScript.GetVarSize() + 1, implicitHeader.Size);
        }
    }
}
