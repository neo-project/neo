// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ApplicationEngine.cs file belongs to the neo project and is free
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
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Array = Neo.VM.Types.Array;
using Boolean = Neo.VM.Types.Boolean;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public partial class UT_ApplicationEngine
    {
        private string eventName = null;

        private sealed class CountingCache(DataCache inner) : ClonedCache(inner)
        {
            public int Reads { get; private set; }

            protected override StorageItem TryGetInternal(StorageKey key)
            {
                Reads++;
                return base.TryGetInternal(key);
            }
        }

        [TestMethod]
        public void HuyaoUsesOpcodeSettingsEvenWhenPolicyEntryIsMissing()
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            snapshot.Delete(StorageKey.Create(NativeContract.Policy.Id, 25, "Huyao"u8));
            var settings = TestProtocolSettings.Default;
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: settings);
            var index = engine.GetPersistingIndex();
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Huyao, index));
            Assert.IsFalse(PolicyContract.IsHardforkEnabled(settings, snapshot, Hardfork.HF_Huyao, index));
            Assert.IsTrue(engine.IsHardforkEnabled(Hardfork.HF_Huyao));
        }

        [TestMethod]
        public void ReusesMissingHardforkAcrossContexts()
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            var cache = new CountingCache(snapshot);
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, cache, settings: TestProtocolSettings.Default);
            var reads = cache.Reads;
            Assert.IsFalse(engine.IsHardforkEnabled(Hardfork.HF_Iara));
            Assert.AreEqual(reads, cache.Reads);

            var contract = TestUtils.GetContract([(byte)OpCode.RET]);
            engine.LoadScript(contract.Script, configureState: state => state.Contract = contract);
            Assert.IsFalse(engine.IsStateless);
            reads = cache.Reads;
            Assert.IsFalse(engine.IsHardforkEnabled(Hardfork.HF_Iara));
            Assert.AreEqual(reads, cache.Reads);
        }

        [TestMethod]
        public void HardforkChecksCanRecordHighestDefinedHardforkWithoutOverflow()
        {
            var latest = Enum.GetValues<Hardfork>()[^1];
            var settings = TestProtocolSettings.Default;
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            var index = NativeContract.Ledger.CurrentIndex(snapshot) + 1;
            var enabled = PolicyContract.IsHardforkEnabled(settings, snapshot, latest, index);
            var checks = new HardforkChecks();
            var opposite = checks;

            checks.Record(latest, enabled);
            opposite.Record(latest, !enabled);
            var current = new HardforkChecks();
            Assert.IsTrue(checks.Matches(settings, snapshot, index, ref current), $"HardforkChecks cannot represent {latest} ({(int)latest}).");
            Assert.IsFalse(opposite.Matches(settings, snapshot, index, ref current), $"HardforkChecks ignored {latest}.");
        }

        [TestMethod]
        public void HardforkChecksRejectOverflowWithoutWrapping()
        {
            var checks = new HardforkChecks();
            checks.Record((Hardfork)byte.MaxValue, true);
            checks.Record(Hardfork.HF_Huyao, true);
            Assert.IsFalse(checks.IsValid);
        }

        [TestMethod]
        [DataRow(TriggerType.Application)]
        [DataRow(TriggerType.Verification)]
        public void IsStatelessDoesNotRequireATransaction(TriggerType trigger)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            using var engine = ApplicationEngine.Create(trigger, null, snapshot, settings: TestProtocolSettings.Default);
            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetNetwork);
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsTrue(engine.IsStateless);
        }

        [TestMethod]
        public void IsStatelessTracksContractsConfiguredByLoadScript()
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var engine = ApplicationEngine.Create(TriggerType.Verification, null, snapshot, settings: TestProtocolSettings.Default);
            var contract = TestUtils.GetContract([(byte)OpCode.PUSH1]);

            engine.LoadScript(contract.Script, configureState: state => state.Contract = contract);
            Assert.IsFalse(engine.IsStateless);
            Assert.AreEqual(VMState.HALT, engine.Execute());
        }

        [TestMethod]
        public void IsStatelessTracksStorageAccessAcrossContexts()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            using var read = new ScriptBuilder();
            read.EmitSysCall(ApplicationEngine.System_Storage_GetReadOnlyContext);
            read.Emit(OpCode.DROP);
            var contract = TestUtils.GetContract(read.ToArray());
            snapshot.AddContract(contract.Hash, contract);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetNetwork);
            engine.LoadScript(script.ToArray());
            engine.LoadScript(read.ToArray());
            Assert.IsTrue(engine.IsStateless);
            Assert.AreEqual(VMState.HALT, engine.Execute());
            Assert.IsFalse(engine.IsStateless);
        }

        [TestMethod]
        public void StatefulSyscallsAreNeverClassifiedAsStateless()
        {
            foreach (var service in ApplicationEngine.Services.Values)
                if ((service.RequiredCallFlags & CallFlags.States) != 0)
                    Assert.IsFalse(service.IsStateless, service.Name);
            Assert.IsFalse(ApplicationEngine.System_Runtime_CheckWitness.IsStateless);
            Assert.IsFalse(ApplicationEngine.System_Contract_CallNative.IsStateless);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void TestInvocationStackLimitFromIara(bool iaraEnabled)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            if (iaraEnabled)
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, Encoding.UTF8.GetBytes("Iara")), new StorageItem(0u));

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            Assert.AreEqual(iaraEnabled, engine.IsHardforkEnabled(Hardfork.HF_Iara));
            Assert.AreEqual(iaraEnabled ? ExceptionMessageFormat.Release : ExceptionMessageFormat.Debug,
                engine.Limits.ExceptionMessageFormat);
            uint limit = iaraEnabled ? 128u : 1024u;
            Assert.AreEqual(limit, engine.Limits.MaxInvocationStackSize);
            var context = engine.LoadScript(new byte[] { (byte)OpCode.RET });
            for (int i = 1; i < limit; i++)
                engine.LoadContext(context.Clone());

            Assert.AreEqual((int)limit, engine.InvocationStack.Count);
            Assert.ThrowsExactly<InvalidOperationException>(() => engine.LoadContext(context.Clone()));
            Assert.AreEqual((int)limit, engine.InvocationStack.Count);
        }

        [TestMethod]
        public void TestInvocationStackLimitWithoutSnapshot()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, null!, settings: TestProtocolSettings.Default);
            Assert.AreSame(ExecutionEngineLimits.Default, engine.Limits);
        }

        [TestMethod]
        public void TestExecFeePicoFactorAroundFaun()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = Enum.GetValues<Hardfork>().ToImmutableDictionary(hf => hf,
                    hf => hf < Hardfork.HF_Faun ? 0u : hf == Hardfork.HF_Faun ? 10u : 20u)
            };
            using var system = new TestBlockchain.TestNeoSystem(settings);
            using var snapshot = system.GetSnapshotCache();
            var expected = PolicyContract.DefaultExecFeeFactor * ApplicationEngine.FeeFactor;

            Block CreateBlock(uint height) => new()
            {
                Header = new Header
                {
                    PrevHash = NativeContract.Ledger.CurrentHash(snapshot),
                    MerkleRoot = UInt256.Zero,
                    Timestamp = system.GenesisBlock.Timestamp + height * settings.MillisecondsPerBlock,
                    Index = height,
                    NextConsensus = system.GenesisBlock.NextConsensus,
                    Witness = Witness.Empty
                },
                Transactions = []
            };

            using var feeScript = new ScriptBuilder();
            feeScript.Emit(OpCode.PUSH1);
            var oneOpcodeScript = feeScript.ToArray();
            var expectedFemtoGas = expected * ApplicationEngine.OpCodePriceTable[(byte)OpCode.PUSH1] * ApplicationEngine.OpcodePriceMultiplier;
            var expectedFee = (long)expectedFemtoGas.DivideCeiling(ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier);

            void AssertOneOpcodeFee(TriggerType trigger, Block block)
            {
                using var engine = ApplicationEngine.Create(trigger, null, snapshot, block, settings);
                Assert.AreEqual(expected, engine.ExecFeePicoFactor);
                engine.LoadScript(oneOpcodeScript);
                Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
                Assert.AreEqual(expectedFee, engine.FeeConsumed);
            }

            AssertOneOpcodeFee(TriggerType.OnPersist, CreateBlock(9));

            var activationBlock = CreateBlock(10);
            AssertOneOpcodeFee(TriggerType.OnPersist, activationBlock);
            using (var activation = ApplicationEngine.Create(TriggerType.OnPersist, null, snapshot, activationBlock, settings, 0))
            {
                Assert.AreEqual(expected, activation.ExecFeePicoFactor);
                using var persistScript = new ScriptBuilder();
                persistScript.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
                activation.LoadScript(persistScript.ToArray());
                Assert.AreEqual(VMState.HALT, activation.Execute(), activation.FaultException?.ToString());
            }

            AssertOneOpcodeFee(TriggerType.Application, activationBlock);
            AssertOneOpcodeFee(TriggerType.OnPersist, CreateBlock(11));
        }

        [TestMethod]
        [DataRow(Hardfork.HF_Echidna, true)]
        [DataRow(Hardfork.HF_Echidna, false)]
        [DataRow(Hardfork.HF_Faun, true)]
        [DataRow(Hardfork.HF_Faun, false)]
        [DataRow(Hardfork.HF_Huyao, true)]
        [DataRow(Hardfork.HF_Huyao, false)]
        public void TestCallNativeContractAtActivationBlock(Hardfork activation, bool usePersistingBlock)
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = Enum.GetValues<Hardfork>().ToImmutableDictionary(hf => hf, hf => hf < activation ? 0u : 1u)
            };
            using var system = new TestBlockchain.TestNeoSystem(settings);
            using var snapshot = system.GetSnapshotCache();
            NativeContract contract = activation switch
            {
                Hardfork.HF_Echidna => NativeContract.Notary,
                Hardfork.HF_Faun => NativeContract.Treasury,
                _ => NativeContract.TemporaryStorage
            };
            using var script = new ScriptBuilder();
            switch (activation)
            {
                case Hardfork.HF_Echidna:
                    script.EmitDynamicCall(contract.Hash, "balanceOf", UInt160.Zero);
                    break;
                case Hardfork.HF_Faun:
                    script.EmitDynamicCall(contract.Hash, "onNEP17Payment", UInt160.Zero, 0, null);
                    break;
                default:
                    script.EmitDynamicCall(contract.Hash, "get", NativeContract.GAS.Hash, new byte[] { 1 });
                    break;
            }

            Assert.AreEqual(0u, NativeContract.Ledger.CurrentIndex(snapshot));
            Assert.IsFalse(NativeContract.ContractManagement.IsContract(snapshot, contract.Hash));
            using (var beforeActivation = ApplicationEngine.Create(TriggerType.Application, null, snapshot, system.GenesisBlock, settings))
            {
                beforeActivation.LoadScript(script.ToArray());
                Assert.AreEqual(VMState.FAULT, beforeActivation.Execute());
            }

            // Exercise both the activation block and the following block with the ledger still at H - 1.
            for (uint height = 1; height <= 2; height++)
            {
                var block = new Block
                {
                    Header = new Header
                    {
                        PrevHash = NativeContract.Ledger.CurrentHash(snapshot),
                        MerkleRoot = UInt256.Zero,
                        Timestamp = system.GenesisBlock.Timestamp + height * settings.MillisecondsPerBlock,
                        Index = height,
                        NextConsensus = system.GenesisBlock.NextConsensus,
                        Witness = Witness.Empty
                    },
                    Transactions = []
                };
                using (var onPersist = ApplicationEngine.Create(TriggerType.OnPersist, null, snapshot, block, settings, 0))
                {
                    using var persistScript = new ScriptBuilder();
                    persistScript.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
                    onPersist.LoadScript(persistScript.ToArray());
                    Assert.AreEqual(VMState.HALT, onPersist.Execute(), onPersist.FaultException?.ToString());
                }

                Assert.AreEqual(height - 1, NativeContract.Ledger.CurrentIndex(snapshot));
                Assert.IsTrue(NativeContract.ContractManagement.IsContract(snapshot, contract.Hash));
                using (var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, usePersistingBlock ? block : null, settings))
                {
                    Assert.AreEqual(height, engine.GetPersistingIndex());
                    engine.LoadScript(script.ToArray());
                    Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
                    if (activation == Hardfork.HF_Echidna)
                        Assert.AreEqual(System.Numerics.BigInteger.Zero, engine.ResultStack.Pop().GetInteger());
                    else if (activation == Hardfork.HF_Huyao)
                        Assert.IsTrue(engine.ResultStack.Pop().IsNull);
                }

                using var postPersist = ApplicationEngine.Create(TriggerType.PostPersist, null, snapshot, block, settings, 0);
                using var postPersistScript = new ScriptBuilder();
                postPersistScript.EmitSysCall(ApplicationEngine.System_Contract_NativePostPersist);
                postPersist.LoadScript(postPersistScript.ToArray());
                Assert.AreEqual(VMState.HALT, postPersist.Execute(), postPersist.FaultException?.ToString());
                Assert.AreEqual(height, NativeContract.Ledger.CurrentIndex(snapshot));
            }
        }

        [TestMethod]
        public void TestNotify()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);
            engine.LoadScript(System.Array.Empty<byte>());
            engine.Notify += Test_Notify1;
            const string notifyEvent = "TestEvent";

            engine.SendNotification(UInt160.Zero, notifyEvent, new Array());
            Assert.AreEqual(notifyEvent, eventName);

            engine.Notify += Test_Notify2;
            engine.SendNotification(UInt160.Zero, notifyEvent, new Array());
            Assert.IsNull(eventName);

            eventName = notifyEvent;
            engine.Notify -= Test_Notify1;
            engine.SendNotification(UInt160.Zero, notifyEvent, new Array());
            Assert.IsNull(eventName);

            engine.Notify -= Test_Notify2;
            engine.SendNotification(UInt160.Zero, notifyEvent, new Array());
            Assert.IsNull(eventName);
        }

        private void Test_Notify1(object sender, NotifyEventArgs e)
        {
            eventName = e.EventName;
        }

        private void Test_Notify2(object sender, NotifyEventArgs e)
        {
            eventName = null;
        }

        [TestMethod]
        public void TestCreateDummyBlock()
        {
            var system = TestBlockchain.GetSystem();
            var snapshotCache = system.GetTestSnapshotCache();
            byte[] SyscallSystemRuntimeCheckWitnessHash = [0x68, 0xf8, 0x27, 0xec, 0x8c];
            ApplicationEngine engine = ApplicationEngine.Run(SyscallSystemRuntimeCheckWitnessHash, snapshotCache, settings: TestProtocolSettings.Default);
            Assert.AreEqual(0u, engine.PersistingBlock.Version);
            Assert.AreEqual(system.GenesisBlock.Hash, engine.PersistingBlock.PrevHash);
            Assert.AreEqual(new UInt256(), engine.PersistingBlock.MerkleRoot);
        }

        [TestMethod]
        public void TestGetPersistingIndex()
        {
            // With persisting block.
            var persistingBlock = new Block
            {
                Header = new Header
                {
                    PrevHash = UInt256.Zero,
                    MerkleRoot = null!,
                    Index = 10,
                    NextConsensus = null!,
                    Witness = null!
                },
                Transactions = null!
            };
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, persistingBlock, settings: TestProtocolSettings.Default);
            Assert.AreEqual(10u, engine.GetPersistingIndex());

            // With snapshot.
            var storageKey = new KeyBuilder(NativeContract.Ledger.Id, 12); // mock current block in the Ledger contract.
            snapshotCache.Add(storageKey, new(new HashIndexState { Hash = UInt256.Zero, Index = 10 }));
            engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, null, settings: TestProtocolSettings.Default);
            Assert.AreEqual(11u, engine.GetPersistingIndex());
        }

        [TestMethod]
        public void TestCheckingHardfork()
        {
            var allHardforks = Enum.GetValues(typeof(Hardfork)).Cast<Hardfork>().ToList();

            var builder = ImmutableDictionary.CreateBuilder<Hardfork, uint>();
            builder.Add(Hardfork.HF_Aspidochelone, 0);
            builder.Add(Hardfork.HF_Basilisk, 1);

            var setting = builder.ToImmutable();

            // Check for continuity in configured hardforks
            var sortedHardforks = setting.Keys
                .OrderBy(h => allHardforks.IndexOf(h))
                .ToList();

            for (int i = 0; i < sortedHardforks.Count - 1; i++)
            {
                int currentIndex = allHardforks.IndexOf(sortedHardforks[i]);
                int nextIndex = allHardforks.IndexOf(sortedHardforks[i + 1]);

                // If they aren't consecutive, return false.
                var inc = nextIndex - currentIndex;
                Assert.AreEqual(1, inc);
            }

            // Check that block numbers are not higher in earlier hardforks than in later ones
            for (int i = 0; i < sortedHardforks.Count - 1; i++)
            {
                Assert.IsLessThanOrEqualTo(setting[sortedHardforks[i + 1]], setting[sortedHardforks[i]]);
            }
        }

        [TestMethod]
        public void TestSystem_Contract_Call_Permissions()
        {
            UInt160 scriptHash;
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            // Setup: put a simple contract to the storage.
            using (var script = new ScriptBuilder())
            {
                // Push True on stack and return.
                script.EmitPush(true);
                script.Emit(OpCode.RET);

                // Mock contract and put it to the Managemant's storage.
                scriptHash = script.ToArray().ToScriptHash();

                snapshotCache.DeleteContract(scriptHash);
                var contract = TestUtils.GetContract(script.ToArray(), TestUtils.CreateManifest("test", ContractParameterType.Any));
                contract.Manifest.Abi.Methods = [
                    new ContractMethodDescriptor { Name = "disallowed", Parameters = [] },
                    new ContractMethodDescriptor { Name = "test", Parameters = [] }
                ];
                snapshotCache.AddContract(scriptHash, contract);
            }

            // Disallowed method call.
            using (var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, null, ProtocolSettings.Default))
            using (var script = new ScriptBuilder())
            {
                // Build call script calling disallowed method.
                script.EmitDynamicCall(scriptHash, "disallowed");

                // Mock executing state to be a contract-based.
                engine.LoadScript(script.ToArray());
                engine.CurrentContext.GetState<ExecutionContextState>().Contract = new()
                {
                    Hash = UInt160.Zero,
                    Nef = null!,
                    Manifest = new()
                    {
                        Name = "",
                        Groups = [],
                        SupportedStandards = [],
                        Abi = new()
                        {
                            Methods = [],
                            Events = []
                        },
                        Permissions = [
                            new ContractPermission
                            {
                                Contract = ContractPermissionDescriptor.Create(scriptHash),
                                Methods = WildcardContainer<string>.Create(["test"]) // allowed to call only "test" method of the target contract.
                            }
                        ],
                        Trusts = WildcardContainer<ContractPermissionDescriptor>.CreateWildcard()
                    }
                };
                var currentScriptHash = engine.EntryScriptHash;

                Assert.AreEqual("", engine.GetEngineStackInfoOnFault());
                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.Contains($"Cannot Call Method disallowed Of Contract {scriptHash.ToString()}", engine.FaultException.ToString());
                string traceback = engine.GetEngineStackInfoOnFault();
                Assert.Contains($"Cannot Call Method disallowed Of Contract {scriptHash.ToString()}", traceback);
                Assert.Contains("CurrentScriptHash", traceback);
                Assert.Contains("EntryScriptHash", traceback);
                Assert.Contains("InstructionPointer", traceback);
                Assert.Contains("OpCode SYSCALL, Script Length=", traceback);
            }

            // Allowed method call.
            using (var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, null, ProtocolSettings.Default))
            using (var script = new ScriptBuilder())
            {
                // Build call script.
                script.EmitDynamicCall(scriptHash, "test");

                // Mock executing state to be a contract-based.
                engine.LoadScript(script.ToArray());
                engine.CurrentContext.GetState<ExecutionContextState>().Contract = new()
                {
                    Hash = UInt160.Zero,
                    Nef = null!,
                    Manifest = new()
                    {
                        Name = "",
                        Groups = [],
                        SupportedStandards = [],
                        Abi = new()
                        {
                            Methods = [],
                            Events = []
                        },
                        Permissions = [
                            new ContractPermission
                            {
                                Contract = ContractPermissionDescriptor.Create(scriptHash),
                                Methods = WildcardContainer<string>.Create(["test"]) // allowed to call only "test" method of the target contract.
                            }
                        ],
                        Trusts = WildcardContainer<ContractPermissionDescriptor>.CreateWildcard()
                    }
                };
                var currentScriptHash = engine.EntryScriptHash;

                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);
                Assert.IsInstanceOfType(engine.ResultStack.Peek(), typeof(Boolean));
                var res = (Boolean)engine.ResultStack.Pop();
                Assert.IsTrue(res.GetBoolean());
            }
        }

        private static ApplicationEngine CreateHuyaoGatingEngine(bool huyaoEnabled, byte[] script)
        {
            var persistingBlock = new Block
            {
                Header = new Header
                {
                    PrevHash = UInt256.Zero,
                    MerkleRoot = null!,
                    Index = 10,
                    NextConsensus = null!,
                    Witness = null!
                },
                Transactions = null!
            };

            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(
                    Hardfork.HF_Huyao, huyaoEnabled ? 0u : uint.MaxValue)
            };

            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, persistingBlock, settings: settings);
            engine.LoadScript(script);
            return engine;
        }

        [TestMethod]
        public void TestHuyaoGating_Disabled_UsesLegacyStaticPricing()
        {
            using var script = new ScriptBuilder();
            script.Emit(OpCode.PUSH1);

            using var engine = CreateHuyaoGatingEngine(huyaoEnabled: false, script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute());

            var expectedFemtoGas = engine.ExecFeePicoFactor * ApplicationEngine.OpCodePriceTable[(byte)OpCode.PUSH1] * ApplicationEngine.OpcodePriceMultiplier;
            var expectedFee = (long)expectedFemtoGas.DivideCeiling(ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier);
            Assert.AreEqual(expectedFee, engine.FeeConsumed);
        }

        [TestMethod]
        public void TestHuyaoGating_Enabled_UsesV1DynamicPricing()
        {
            using var script = new ScriptBuilder();
            script.Emit(OpCode.PUSH1);

            using var engine = CreateHuyaoGatingEngine(huyaoEnabled: true, script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute());

            // Dynamic (V1) path: AddFemtoGas(OpcodeV1(execFeeFactor, opcode, stats)) directly, no extra multiplier.
            var expectedFemtoGas = engine.OpcodeV1((long)engine.ExecFeePicoFactor, OpCode.PUSH1, new RunStats());
            var expectedFee = (long)((System.Numerics.BigInteger)expectedFemtoGas).DivideCeiling(ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier);
            Assert.AreEqual(expectedFee, engine.FeeConsumed);
        }

        [TestMethod]
        public void TestHuyaoGating_Enabled_SyntheticRetIsFree()
        {
            using var scriptWithoutRet = new ScriptBuilder();
            scriptWithoutRet.Emit(OpCode.PUSH1);

            using var scriptWithRet = new ScriptBuilder();
            scriptWithRet.Emit(OpCode.PUSH1);
            scriptWithRet.Emit(OpCode.RET);

            using var engineWithoutRet = CreateHuyaoGatingEngine(huyaoEnabled: true, scriptWithoutRet.ToArray());
            Assert.AreEqual(VMState.HALT, engineWithoutRet.Execute());

            using var engineWithRet = CreateHuyaoGatingEngine(huyaoEnabled: true, scriptWithRet.ToArray());
            Assert.AreEqual(VMState.HALT, engineWithRet.Execute());

            // The synthetic RET the VM inserts at script end must not be charged, unlike an explicit RET.
            Assert.IsLessThan(engineWithRet.FeeConsumed, engineWithoutRet.FeeConsumed);
        }

        [TestMethod]
        public void TestNativeScriptArrayResultDoesNotConsumeCallerStack()
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null,
                TestBlockchain.GetTestSnapshotCache(), settings: TestProtocolSettings.Default);
            var caller = engine.LoadScript(new byte[] { (byte)OpCode.RET });
            caller.EvaluationStack.Push(42);
            _ = engine.LoadScriptFromNativeContractAsync<int[]>(NativeContract.SmartAccount.Hash,
                new Script(new byte[] { (byte)OpCode.PUSH1 }, true));

            Assert.AreEqual(VMState.FAULT, engine.Execute());
            Assert.IsInstanceOfType<InvalidCastException>(engine.FaultException);
            Assert.AreEqual(1, caller.EvaluationStack.Count);
            Assert.AreEqual(42, (int)caller.EvaluationStack.Peek(0).GetInteger());
        }

        [TestMethod]
        [DataRow(CallFlags.All, CallFlags.ReadOnly)]
        [DataRow(CallFlags.ReadStates, CallFlags.ReadStates)]
        public void TestNativeScriptArrayAndByteStringResults(CallFlags callerFlags, CallFlags expectedFlags)
        {
            T Run<T>(VM.Types.StackItem result)
            {
                using var engine = ApplicationEngine.Create(TriggerType.Application, null,
                    TestBlockchain.GetTestSnapshotCache(), settings: TestProtocolSettings.Default);
                engine.LoadScript(new byte[] { (byte)OpCode.RET }, configureState: p => p.CallFlags = callerFlags);
                var task = engine.LoadScriptFromNativeContractAsync<T>(NativeContract.SmartAccount.Hash,
                    new Script(new byte[] { (byte)OpCode.RET }, true), result);
                Assert.AreEqual(0L, engine.FeeConsumed);
                Assert.AreEqual(expectedFlags, engine.CurrentContext!.GetState<ExecutionContextState>().CallFlags);
                Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
                return task.GetAwaiter().GetResult()!;
            }

            Assert.AreSequenceEqual(new[] { 1, 2 }, Run<int[]>(new Array { 1, 2 }));
            Assert.AreSequenceEqual(new byte[] { 3, 4 }, Run<byte[]>(new byte[] { 3, 4 }));
        }

        [TestMethod]
        public void TestGetStateFactoryPreservesExistingDifferentTypeAndStoresByGenericType()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshotCache, settings: TestProtocolSettings.Default);

            var existing = new StringBuilder("existing");
            engine.SetState(existing);

            int factoryCalls = 0;
            var created = new System.Collections.Generic.List<int> { 1, 2, 3 };
            var first = engine.GetState(() =>
            {
                factoryCalls++;
                return created;
            });

            Assert.AreEqual(1, factoryCalls);
            Assert.AreSame(created, first);
            Assert.AreSame(created, engine.GetState<System.Collections.Generic.List<int>>());
            Assert.AreSame(existing, engine.GetState<StringBuilder>());
            Assert.IsNull(engine.GetState<object>());

            var second = engine.GetState(() =>
            {
                factoryCalls++;
                return new System.Collections.Generic.List<int>();
            });

            Assert.AreEqual(1, factoryCalls);
            Assert.AreSame(created, second);
        }
    }
}
