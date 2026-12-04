using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.IO;
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Linq;
using System.Numerics;
using Array = Neo.VM.Types.Array;

namespace Neo.UnitTests.SmartContract.Native
{
    /// <summary>
    /// The account rekey registry (docs/account-rekey-registry.zh-CN.md): registration lifecycle, the witness gate, the
    /// transaction shortcut it must close, and the SmartAccount alias rules.
    /// </summary>
    [TestClass]
    public class UT_AccountRekey
    {
        private static readonly ProtocolSettings RekeySettings = TestProtocolSettings.Default with
        {
            Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_AccountRekey, 0u)
        };
        private static readonly ProtocolSettings BothSettings = RekeySettings with
        {
            Hardforks = RekeySettings.Hardforks.SetItem(Hardfork.HF_SmartAccountV1, 0u)
        };
        private static readonly ProtocolSettings NoRekeySettings = TestProtocolSettings.Default;

        private static readonly Neo.Wallets.KeyPair OwnerKey = new(Enumerable.Repeat((byte)0x22, 32).ToArray());
        private static readonly UInt160 Owner = Contract.CreateSignatureRedeemScript(OwnerKey.PublicKey).ToScriptHash();
        private static readonly UInt160 Stranger = UInt160.Parse("0x0505050505050505050505050505050505050505");
        private static readonly UInt160 Unrelated = UInt160.Parse("0x0707070707070707070707070707070707070707");

        private const uint RegistrationBlock = 100;
        private static uint EffectiveBlock => RegistrationBlock + ContractManagement.RekeyDelayBlocks;

        private static DataCache Snapshot(ProtocolSettings settings = null, bool smartAccount = false, uint stateHeight = 1)
        {
            settings ??= RekeySettings;
            DataCache snapshot = TestBlockchain.GetTestSnapshotCache();
            // The persisted native state must be the one the engine's hardfork table produces at that height: a native
            // contract gains its hardfork-gated methods in the block the hardfork activates, and not before.
            snapshot.AddContract(NativeContract.ContractManagement.Hash,
                NativeContract.ContractManagement.GetContractState(settings, stateHeight));
            if (smartAccount)
                snapshot.AddContract(NativeContract.SmartAccount.Hash,
                    NativeContract.SmartAccount.GetContractState(settings, 1));
            return snapshot;
        }

        /// <summary>
        /// The index of the block a transaction would be included in. The chain's current header is stored too: the
        /// SmartAccount admission reads its timestamp, exactly as a node does when it verifies a transaction for a block.
        /// </summary>
        private static void SetNextBlock(DataCache snapshot, uint nextBlockIndex)
        {
            Block block = Block(nextBlockIndex - 1);
            void Put(StorageKey key, ReadOnlyMemory<byte> value)
            {
                StorageItem item = snapshot.GetAndChange(key);
                if (item is null) snapshot.Add(key, new StorageItem(value.ToArray()));
                else item.Value = value;
            }
            Put(new KeyBuilder(NativeContract.Ledger.Id, 12),
                new StorageItem(new HashIndexState { Index = block.Index, Hash = block.Hash }).Value);
            Put(new KeyBuilder(NativeContract.Ledger.Id, 9).AddBigEndian(block.Index), block.Hash.ToArray());
            Put(new KeyBuilder(NativeContract.Ledger.Id, 5).Add(block.Hash), TrimmedBlock.Create(block).ToArray());
            Assert.AreEqual(nextBlockIndex - 1, NativeContract.Ledger.CurrentIndex(snapshot));
        }

        private static Block Block(uint index) => new()
        {
            Header = new Header
            {
                Index = index,
                Timestamp = 1000,
                PrevHash = UInt256.Zero,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = new Witness()
            },
            Transactions = []
        };

        /// <summary>Pushes a plain value the way a client builds an argument array: elements in order, then their count and PACK.</summary>
        private static void Push(ScriptBuilder builder, object value)
        {
            if (value is object[] items)
            {
                foreach (object item in items.Reverse()) Push(builder, item);
                if (items.Length == 0) builder.Emit(OpCode.NEWARRAY0);
                else builder.EmitPush(items.Length).Emit(OpCode.PACK);
                return;
            }
            if (value == null) builder.Emit(OpCode.PUSHNULL);
            else builder.EmitPush(value);
        }

        private static byte[] CallScript(UInt160 target, string method, object[] args)
        {
            using ScriptBuilder builder = new();
            Push(builder, args);
            builder.EmitPush((int)CallFlags.All).EmitPush(method).EmitPush(target.ToArray())
                .EmitSysCall(ApplicationEngine.System_Contract_Call);
            return builder.ToArray();
        }

        /// <summary>A transaction whose signers all have Global scope. Its sender is the first signer, as the platform defines it.</summary>
        private static Transaction Tx(UInt160[] signers, byte[] script = null, uint validUntilBlock = uint.MaxValue - 1) => new()
    {
        Version = 0,
        Script = script ?? [],
        ValidUntilBlock = validUntilBlock,
            SystemFee = 0,
            NetworkFee = 0,
            Signers = signers.Select(a => new Signer { Account = a, Scopes = WitnessScope.Global }).ToArray(),
            Attributes = [],
            Witnesses = []
        };

        private static ApplicationEngine Invoke(DataCache snapshot, Transaction tx, ProtocolSettings settings, uint blockIndex,
            TriggerType trigger = TriggerType.Application, long gas = 10_000_000_000)
        {
            ApplicationEngine engine = ApplicationEngine.Create(trigger, tx, snapshot, Block(blockIndex), settings, gas: gas);
            engine.LoadScript(tx.Script);
            engine.Execute();
            return engine;
        }

        /// <summary>Calls a contract method and commits; the result is what the chain would keep.</summary>
        private static StackItem Land(DataCache snapshot, UInt160 target, string method, object[] args, UInt160[] signers,
            uint blockIndex, ProtocolSettings settings = null)
        {
            using ApplicationEngine engine = Invoke(snapshot, Tx(signers, script: CallScript(target, method, args)),
                settings ?? RekeySettings, blockIndex);
            Assert.IsTrue(engine.State == VMState.HALT, engine.FaultException?.ToString());
            StackItem result = engine.ResultStack.Count == 0 ? StackItem.Null : engine.ResultStack.Pop();
            engine.SnapshotCache.Commit();
            return result;
        }

        /// <summary>The state of a call that is expected to fail; <see cref="LastFault"/> says why it did.</summary>
        private static string LastFault { get; set; }

        private static VMState Try(DataCache snapshot, UInt160 target, string method, object[] args, UInt160[] signers,
            uint blockIndex, ProtocolSettings settings = null)
        {
            using ApplicationEngine engine = Invoke(snapshot, Tx(signers, script: CallScript(target, method, args)),
                settings ?? RekeySettings, blockIndex);
            LastFault = engine.FaultException?.ToString();
            return engine.State;
        }

        private static readonly UInt160 Management = NativeContract.ContractManagement.Hash;
        private static StackItem Register(DataCache snapshot, UInt160 account, UInt160 target, UInt160[] signers = null,
            uint blockIndex = RegistrationBlock, ProtocolSettings settings = null) =>
            Land(snapshot, Management, "registerRekey", [account, target], signers ?? [account], blockIndex, settings);
        private static void Cancel(DataCache snapshot, UInt160 account, UInt160[] signers = null, uint blockIndex = RegistrationBlock + 1) =>
            Land(snapshot, Management, "cancelRekey", [account], signers ?? [account], blockIndex);
        private static Array Rekey(DataCache snapshot, UInt160 account, ProtocolSettings settings = null) =>
            Land(snapshot, Management, "getRekey", [account], [Stranger], RegistrationBlock, settings) as Array;

        /// <summary>A contract whose single method passes only when its calling script hash is <paramref name="expected"/>.</summary>
        private static UInt160 DeployCallerCheck(DataCache snapshot, UInt160 expected, string method = "verify")
        {
            using ScriptBuilder builder = new();
            builder.EmitSysCall(ApplicationEngine.System_Runtime_GetCallingScriptHash).EmitPush(expected.ToArray())
                .Emit(OpCode.EQUAL).Emit(OpCode.RET);
            ContractState contract = TestUtils.GetContract(builder.ToArray(),
                TestUtils.CreateManifest(method, ContractParameterType.Boolean));
            if (NativeContract.ContractManagement.GetContract(snapshot, contract.Hash) is null) snapshot.AddContract(contract.Hash, contract);
            return contract.Hash;
        }

        /// <summary>A contract whose single method forwards Runtime.CheckWitness of its argument.</summary>
        private static UInt160 DeployWitnessCheck(DataCache snapshot, string method, params ContractParameterType[] parameters) =>
            Deploy(snapshot, method, ContractParameterType.Boolean, new ScriptBuilder()
                .EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness).Emit(OpCode.RET).ToArray(), parameters);

        /// <summary>A deployed contract with one method and the given NEF script.</summary>
        private static UInt160 Deploy(DataCache snapshot, string method, ContractParameterType returns, byte[] script,
            params ContractParameterType[] parameters)
        {
            ContractState contract = TestUtils.GetContract(script, TestUtils.CreateManifest(method, returns, parameters));
            if (NativeContract.ContractManagement.GetContract(snapshot, contract.Hash) is null) snapshot.AddContract(contract.Hash, contract);
            return contract.Hash;
        }

        /// <summary>A 1-of-2 multisig address and the witness of either key for it.</summary>
        private static (UInt160 Address, Func<IVerifiable, Witness> WitnessOf) Multisig(Neo.Wallets.KeyPair key)
        {
            Neo.Wallets.KeyPair other = new(Enumerable.Repeat((byte)0x07, 32).ToArray());
            byte[] script = Contract.CreateMultiSigRedeemScript(1, new[] { key.PublicKey, other.PublicKey });
            return (script.ToScriptHash(), verifiable =>
            {
                using ScriptBuilder builder = new();
                builder.EmitPush(Crypto.Sign(verifiable.GetSignData(RekeySettings.Network), key));
                return new Witness { InvocationScript = builder.ToArray(), VerificationScript = script };
            });
        }

        private static Witness SignatureWitness(IVerifiable verifiable, Neo.Wallets.KeyPair key)
        {
            using ScriptBuilder builder = new();
            builder.EmitPush(Crypto.Sign(verifiable.GetSignData(RekeySettings.Network), key));
            return new Witness { InvocationScript = builder.ToArray(), VerificationScript = Contract.CreateSignatureRedeemScript(key.PublicKey) };
        }

        private static readonly Witness EmptyWitness = new();

        /// <summary>Runs a script under an Application engine and returns its single Boolean result.</summary>
        private static bool CheckWitness(DataCache snapshot, UInt160 account, UInt160[] signers, uint nextBlockIndex, ProtocolSettings settings)
        {
            SetNextBlock(snapshot, nextBlockIndex);
            using ScriptBuilder builder = new();
            builder.EmitPush(account.ToArray()).EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness).Emit(OpCode.RET);
            using ApplicationEngine engine = Invoke(snapshot, Tx(signers, script: builder.ToArray()), settings, nextBlockIndex);
            Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
            return engine.ResultStack.Pop().GetBoolean();
        }

        // ------------------------------------------------------------------ registration lifecycle

        [TestMethod]
        public void Register_RequiresTheCurrentKeyAndStoresAPendingRecord()
        {
            DataCache snapshot = Snapshot();
            UInt160 verifier = DeployCallerCheck(snapshot, Owner);
            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "registerRekey", [Owner, verifier], [Stranger], RegistrationBlock),
                "a stranger cannot rekey someone else's account");
            Assert.IsNull(Rekey(snapshot, Owner));
            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "registerRekey", [Owner, verifier], [], RegistrationBlock),
                "an account that is not a signer cannot be rekeyed");

            Register(snapshot, Owner, verifier);
            Array stored = Rekey(snapshot, Owner);
            Assert.AreEqual(BigInteger.Zero, stored[0].GetInteger(), "kind: contract");
            Assert.AreEqual(ContractManagement.RekeyDelayBlocks, (uint)stored[1].GetInteger() - RegistrationBlock);
            Assert.AreEqual(verifier, stored[2].GetSpan().ToArray().AsSerializable<UInt160>());
            Assert.AreEqual((uint)ContractManagement.RekeyDelayBlocks,
                (uint)Land(snapshot, Management, "getRekeyDelayBlocks", [], [Owner], RegistrationBlock).GetInteger());
        }

        [TestMethod]
        public void Register_RejectsAccountsAndTargetsItCannotServe()
        {
            DataCache snapshot = Snapshot();
            UInt160 verifier = DeployCallerCheck(snapshot, Owner);
            UInt160 checkOnly = DeployWitnessCheck(snapshot, "check", ContractParameterType.Hash160);
            UInt160 withArguments = DeployWitnessCheck(snapshot, "verify", ContractParameterType.Boolean);
            UInt160 returnsNothing = Deploy(snapshot, "verify", ContractParameterType.Void,
                new ScriptBuilder().Emit(OpCode.RET).ToArray());

            foreach ((string label, UInt160 account, UInt160 target) in new[]
            {
                ("zero account", UInt160.Zero, verifier),
                ("native account", NativeContract.GAS.Hash, verifier),
                ("native target", Owner, NativeContract.GAS.Hash),
                ("self as target", Owner, Owner),
                ("ordinary address as target", Owner, Stranger),
                ("a contract without verify", Owner, checkOnly),
                ("a verify that takes arguments", Owner, withArguments),
                ("a verify that returns nothing", Owner, returnsNothing),
            })
                Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "registerRekey", [account, target], [account], RegistrationBlock), label);
            Assert.IsNull(Rekey(snapshot, Owner));
            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "cancelRekey", [Owner], [Owner], RegistrationBlock + 1), "nothing to cancel");
        }

        [TestMethod]
        public void APendingRegistrationIsReplacedAndItsDelayRestarts()
        {
            DataCache snapshot = Snapshot();
            UInt160 first = DeployCallerCheck(snapshot, Owner);
            UInt160 second = DeployCallerCheck(snapshot, Owner);
            Register(snapshot, Owner, first);
            const uint later = RegistrationBlock + 500;
            Register(snapshot, Owner, second, blockIndex: later);

            Array record = Rekey(snapshot, Owner);
            Assert.AreEqual(later + ContractManagement.RekeyDelayBlocks, (uint)record[1].GetInteger());
            Assert.AreEqual(second, record[2].GetSpan().ToArray().AsSerializable<UInt160>());
        }

        [TestMethod]
        public void Cancel_RemovesAPendingRegistrationOnlyByItsKey()
        {
            DataCache snapshot = Snapshot();
            UInt160 verifier = DeployCallerCheck(snapshot, Owner);
            Register(snapshot, Owner, verifier);
            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "cancelRekey", [Owner], [Stranger], RegistrationBlock + 1),
                "a stranger cannot cancel");
            Cancel(snapshot, Owner);
            Assert.IsNull(Rekey(snapshot, Owner));
        }

        [TestMethod]
        public void AnEffectiveRegistrationIsFinal()
        {
            DataCache snapshot = Snapshot();
            UInt160 verifier = DeployCallerCheck(snapshot, Owner);
            UInt160 other = DeployCallerCheck(snapshot, Owner);
            Register(snapshot, Owner, verifier);

            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "cancelRekey", [Owner], [Owner], EffectiveBlock),
                "effective: it cannot be cancelled");
            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "registerRekey", [Owner, other], [Owner], EffectiveBlock),
                "effective: it cannot be replaced");
            Array record = Rekey(snapshot, Owner);
            Assert.AreEqual(EffectiveBlock, (uint)record[1].GetInteger());
            Assert.AreEqual(verifier, record[2].GetSpan().ToArray().AsSerializable<UInt160>());
            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "registerRekey", [Owner, other], [Owner], EffectiveBlock + 100_000));
        }

        [TestMethod]
        public void AnEffectiveRegistrationIsFinalEvenUnderAPermissiveVerifier()
        {
            // The witness rule alone does not make the record final: a verifier that admits anyone lets anyone sign for
            // the account, so the finality must be the registry's own rule.
            DataCache snapshot = Snapshot();
            using ScriptBuilder builder = new();
            builder.EmitPush(true).Emit(OpCode.RET);
            ContractState anyone = TestUtils.GetContract(builder.ToArray(), TestUtils.CreateManifest("verify", ContractParameterType.Boolean));
            snapshot.AddContract(anyone.Hash, anyone);
            UInt160 other = DeployCallerCheck(snapshot, Owner);
            Register(snapshot, Owner, anyone.Hash);

            Transaction strangerTx = Tx([Owner], CallScript(Management, "registerRekey", [Owner, other]));
            SetNextBlock(snapshot, EffectiveBlock);
            Assert.IsTrue(VerifyTransactionWitness(snapshot, strangerTx, Owner, EmptyWitness, EffectiveBlock), "the permissive verifier admits this transaction");
            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "registerRekey", [Owner, other], [Owner], EffectiveBlock), "yet the record cannot be replaced");
            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "cancelRekey", [Owner], [Owner], EffectiveBlock), "nor cancelled");
            Assert.AreEqual(anyone.Hash, Rekey(snapshot, Owner)[2].GetSpan().ToArray().AsSerializable<UInt160>());
        }

        [TestMethod]
        public void TheLastPendingBlockStillBelongsToTheCurrentKey()
        {
            DataCache snapshot = Snapshot();
            UInt160 verifier = DeployCallerCheck(snapshot, Owner);
            UInt160 other = DeployCallerCheck(snapshot, Owner);
            Register(snapshot, Owner, verifier);

            // One block before the record governs the block being built, the current key still decides everything.
            uint lastPending = EffectiveBlock - 1;
            Register(snapshot, Owner, other, blockIndex: lastPending);
            Assert.AreEqual(lastPending + ContractManagement.RekeyDelayBlocks, (uint)Rekey(snapshot, Owner)[1].GetInteger(),
                "a replacement in the last pending block restarts the delay");
            Cancel(snapshot, Owner, blockIndex: lastPending + 1);
            Assert.IsNull(Rekey(snapshot, Owner));
        }

        [TestMethod]
        public void TheMethodsAreInvisibleBeforeTheHardfork()
        {
            // A chain that never configures the hardfork: the native contract has no such methods at all.
            DataCache before = Snapshot(NoRekeySettings);
            UInt160 verifier = DeployCallerCheck(before, Owner);
            Assert.AreEqual(VMState.FAULT, Try(before, Management, "registerRekey", [Owner, verifier], [Owner], RegistrationBlock, NoRekeySettings));
            Assert.AreEqual(VMState.FAULT, Try(before, Management, "getRekey", [Owner], [Owner], RegistrationBlock, NoRekeySettings));
            Assert.IsFalse(NoRekeySettings.Hardforks.ContainsKey(Hardfork.HF_AccountRekey));

            // A chain that configures it at a height: the methods answer from that block on, and not one block earlier.
            ProtocolSettings late = RekeySettings with { Hardforks = RekeySettings.Hardforks.SetItem(Hardfork.HF_AccountRekey, 1_000u) };
            DataCache atHeight = Snapshot(late, stateHeight: 1_000);
            SetNextBlock(atHeight, 1_000);
            UInt160 target = DeployCallerCheck(atHeight, Owner);
            Assert.AreEqual(VMState.FAULT, Try(atHeight, Management, "registerRekey", [Owner, target], [Owner], 999, late));
            Assert.AreEqual(VMState.HALT, Try(atHeight, Management, "registerRekey", [Owner, target], [Owner], 1_000, late), LastFault);
        }

        // ------------------------------------------------------------------ the witness gate

        private static bool VerifyTransactionWitness(DataCache snapshot, Transaction tx, UInt160 account, Witness witness, uint nextBlockIndex, ProtocolSettings settings = null)
        {
            SetNextBlock(snapshot, nextBlockIndex);
            bool result = tx.VerifyWitness(settings ?? RekeySettings, snapshot, account, witness, 1_00000000, out _);
            // The same run with the engine in hand, so a refusal can say why.
            LastFault = null;
            ContractManagement.RekeyRecord? rekey = ContractManagement.GetEffectiveRekey(snapshot, settings ?? RekeySettings, account, nextBlockIndex);
            if (witness.VerificationScript.IsEmpty && rekey is { Kind: ContractManagement.RekeyKind.SmartAccountProxy } proxy)
            {
                using ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshot.CloneCache(), null, settings ?? RekeySettings, 1_00000000);
                byte[] script = SmartAccountProtocol.CreateVerificationScript(proxy.Target);
                engine.LoadScript(new Script(script), configureState: p => { p.CallFlags = CallFlags.ReadOnly; p.ScriptHash = script.ToScriptHash(); });
                engine.LoadScript(new Script(witness.InvocationScript), configureState: p => p.CallFlags = CallFlags.None);
                engine.Execute();
                LastFault = engine.FaultException?.ToString();
            }
            return result;
        }

        [TestMethod]
        public void TheCurrentKeyDecidesWhilePendingAndIsDeadFromTheEffectiveBlock()
        {
            DataCache snapshot = Snapshot();
            UInt160 verifier = DeployCallerCheck(snapshot, Owner);
            Register(snapshot, Owner, verifier);
            Transaction tx = Tx([Owner]);
            Witness current = SignatureWitness(tx, OwnerKey);

            Assert.IsTrue(VerifyTransactionWitness(snapshot, tx, Owner, current, EffectiveBlock - 1), "last pending block");
            Assert.IsFalse(VerifyTransactionWitness(snapshot, tx, Owner, current, EffectiveBlock), "first effective block");
            Assert.IsFalse(VerifyTransactionWitness(snapshot, tx, Owner, current, EffectiveBlock + 1));
        }

        [TestMethod]
        public void TheCurrentKeyStillDecidesWhenThereIsNoRecord()
        {
            DataCache snapshot = Snapshot();
            Transaction tx = Tx([Owner]);
            Witness current = SignatureWitness(tx, OwnerKey);
            Assert.IsTrue(VerifyTransactionWitness(snapshot, tx, Owner, current, RegistrationBlock));
            Assert.IsTrue(VerifyTransactionWitness(snapshot, tx, Owner, current, EffectiveBlock + 1_000));
        }

        [TestMethod]
        public void FromTheEffectiveBlockNoScriptIsAcceptedForTheAccount()
        {
            DataCache snapshot = Snapshot();
            UInt160 verifier = DeployCallerCheck(snapshot, Owner);
            Register(snapshot, Owner, verifier);
            Transaction tx = Tx([Owner]);
            byte[] oldScript = Contract.CreateSignatureRedeemScript(OwnerKey.PublicKey).ToArray();
            byte[] signed = SignatureWitness(tx, OwnerKey).InvocationScript.ToArray();

            foreach ((string label, Witness witness) in new (string, Witness)[]
            {
                ("the old key", new Witness { VerificationScript = oldScript, InvocationScript = signed }),
                ("any other script", new Witness { VerificationScript = new byte[] { 0x51 }, InvocationScript = System.Array.Empty<byte>() }),
                ("the old script, empty invocation", new Witness { VerificationScript = oldScript, InvocationScript = System.Array.Empty<byte>() }),
            })
                Assert.IsFalse(VerifyTransactionWitness(snapshot, tx, Owner, witness, EffectiveBlock), label);
        }

        [TestMethod]
        public void TheVerifierRunsForTheRekeyedAccountAndIsToldWhichOne()
        {
            DataCache snapshot = Snapshot();
            UInt160 mine = DeployCallerCheck(snapshot, Owner);
            UInt160 theirs = DeployCallerCheck(snapshot, Stranger);
            Register(snapshot, Owner, mine);
            Register(snapshot, Stranger, theirs, blockIndex: RegistrationBlock + 1);
            Transaction tx = Tx([Owner, Stranger]);

            Assert.IsTrue(VerifyTransactionWitness(snapshot, tx, Owner, EmptyWitness, EffectiveBlock),
                "the verifier that expects this account accepts");
            Assert.IsFalse(VerifyTransactionWitness(snapshot, tx, Stranger, EmptyWitness, EffectiveBlock),
                "the other account's verifier only governs from its own effective block");
            Assert.IsFalse(VerifyTransactionWitness(snapshot, tx, Owner, EmptyWitness, EffectiveBlock - 1),
                "before the record is effective an empty script is not a witness at all");
            Assert.IsTrue(VerifyTransactionWitness(snapshot, tx, Stranger, EmptyWitness, EffectiveBlock + 1));

            // An account rekeyed to a verifier that names someone else can never be witnessed again: the choice is final.
            DataCache wrong = Snapshot();
            UInt160 notMine = DeployCallerCheck(wrong, Stranger);
            Register(wrong, Owner, notMine);
            Transaction wrongTx = Tx([Owner]);
            Assert.IsFalse(VerifyTransactionWitness(wrong, wrongTx, Owner, EmptyWitness, EffectiveBlock));
        }

        [TestMethod]
        public void RecordsNeverGovernAnythingButTransactions()
        {
            DataCache snapshot = Snapshot();
            UInt160 verifier = DeployCallerCheck(snapshot, Owner);
            Register(snapshot, Owner, verifier);
            SetNextBlock(snapshot, EffectiveBlock);

            Transaction tx = Tx([Owner]);
            Witness current = SignatureWitness(tx, OwnerKey);
            Assert.IsFalse(tx.VerifyWitness(RekeySettings, snapshot, Owner, current, 1_00000000, out _),
                "the record kills the old key for a transaction");

            // The same hash, the same record, a container that is not a transaction: the ordinary script rule.
            Header header = new()
            {
                PrevHash = UInt256.Zero, MerkleRoot = UInt256.Zero, Timestamp = 1000, Index = EffectiveBlock,
                PrimaryIndex = 0, NextConsensus = UInt160.Zero, Witness = new Witness()
            };
            Witness forHeader = SignatureWitness(header, OwnerKey);
            Assert.IsTrue(header.VerifyWitness(RekeySettings, snapshot, Owner, forHeader, 1_00000000, out _),
                "a block header never consults the registry");

            // And before the hardfork a record that somehow exists is not consulted.
            Assert.IsTrue(tx.VerifyWitness(NoRekeySettings, snapshot, Owner, current, 1_00000000, out _));
        }

        [TestMethod]
        public void TheTransactionShortcutNeverSkipsTheRecord()
        {
            DataCache snapshot = Snapshot();
            UInt160 mine = DeployCallerCheck(snapshot, Owner);
            UInt160 notMine = DeployCallerCheck(snapshot, Unrelated);
            Register(snapshot, Owner, mine);

            Neo.Wallets.KeyPair strangerKey = new(Enumerable.Repeat((byte)0x06, 32).ToArray());
            UInt160 stranger = Contract.CreateSignatureRedeemScript(strangerKey.PublicKey).ToScriptHash();
            Register(snapshot, stranger, notMine, signers: [stranger], blockIndex: RegistrationBlock + 1);

            using (ApplicationEngine mint = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: RekeySettings, gas: long.MaxValue))
            {
                mint.LoadScript(System.Array.Empty<byte>());
                NativeContract.GAS.Mint(mint, Owner, 100, true).GetAwaiter().GetResult();
                NativeContract.GAS.Mint(mint, stranger, 100, true).GetAwaiter().GetResult();
                mint.SnapshotCache.Commit();
            }

            Transaction KeyPaid(UInt160 account, Neo.Wallets.KeyPair key)
            {
                Transaction tx = Tx([account], validUntilBlock: EffectiveBlock + 100);
                tx.NetworkFee = 1_00000000;
                tx.Witnesses = [SignatureWitness(tx, key)];
                return tx;
            }
            Transaction TargetPaid(UInt160 account)
            {
                Transaction tx = Tx([account], validUntilBlock: EffectiveBlock + 100);
                tx.NetworkFee = 1_00000000;
                tx.Witnesses = [new Witness()];
                return tx;
            }

            SetNextBlock(snapshot, EffectiveBlock - 1);
            Assert.AreEqual(VerifyResult.Succeed, KeyPaid(Owner, OwnerKey).Verify(RekeySettings, snapshot, null, null),
                "pending: the current key still pays");

            SetNextBlock(snapshot, EffectiveBlock);
            Assert.AreEqual(VerifyResult.Invalid, KeyPaid(Owner, OwnerKey).Verify(RekeySettings, snapshot, null, null),
                "effective: a signature-shaped witness must not take the unverified shortcut");
            Assert.AreEqual(VerifyResult.Succeed, TargetPaid(Owner).Verify(RekeySettings, snapshot, null, null),
                "the same account, the same fee, witnessed by its verifier");
            Assert.AreEqual(VerifyResult.Invalid, TargetPaid(stranger).Verify(RekeySettings, snapshot, null, null),
                "a verifier that does not answer for the account is refused end to end");

            // The second shortcut, multisig, is closed the same way. (The record lands two blocks after the others.)
            var (shared, witnessOf) = Multisig(OwnerKey);
            uint sharedEffective = EffectiveBlock + 2;
            Register(snapshot, shared, DeployCallerCheck(snapshot, shared), signers: [shared], blockIndex: RegistrationBlock + 2);
            using (ApplicationEngine mint = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: RekeySettings, gas: long.MaxValue))
            {
                mint.LoadScript(System.Array.Empty<byte>());
                NativeContract.GAS.Mint(mint, shared, 100, true).GetAwaiter().GetResult();
                mint.SnapshotCache.Commit();
            }
            Transaction SharedPaid(bool byKey)
            {
                Transaction tx = Tx([shared], validUntilBlock: sharedEffective + 100);
                tx.NetworkFee = 1_00000000;
                tx.Witnesses = [byKey ? witnessOf(tx) : new Witness()];
                return tx;
            }
            SetNextBlock(snapshot, sharedEffective - 1);
            Assert.AreEqual(VerifyResult.Succeed, SharedPaid(byKey: true).Verify(RekeySettings, snapshot, null, null),
                "pending: a multisig witness still pays");
            SetNextBlock(snapshot, sharedEffective);
            Assert.AreEqual(VerifyResult.Invalid, SharedPaid(byKey: true).Verify(RekeySettings, snapshot, null, null),
                "effective: a multisig witness must not take the unverified shortcut");
            Assert.AreEqual(VerifyResult.Succeed, SharedPaid(byKey: false).Verify(RekeySettings, snapshot, null, null),
                "effective: the target pays");
        }

        // ------------------------------------------------------------------ SmartAccount aliases

        private static UInt160 RegisterSmartAccount(DataCache snapshot, UInt160 custody, byte[] salt)
        {
            UInt160 id = SmartAccountProtocol.GetAccountId(custody, salt);
            Land(snapshot, NativeContract.SmartAccount.Hash, "createAccount", [id, custody, salt, new object[0]], [custody], RegistrationBlock, BothSettings);
            return id;
        }

        [TestMethod]
        public void OnlyALiveSmartAccountAddressIsAProxyTarget()
        {
            DataCache snapshot = Snapshot(smartAccount: true);
            UInt160 id = RegisterSmartAccount(snapshot, UT_SmartAccount.Custody, UT_SmartAccount.Salt);
            UInt160 proxy = SmartAccountProtocol.GetAccountAddress(id);

            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "registerRekey", [Owner, Unrelated], [Owner], RegistrationBlock, BothSettings),
                "an address that is neither a verifier nor an account");
            Register(snapshot, Owner, proxy, settings: BothSettings);
            Array record = Rekey(snapshot, Owner, BothSettings);
            Assert.AreEqual(BigInteger.One, record[0].GetInteger(), "kind: SmartAccount proxy");
            Assert.AreEqual(id, record[2].GetSpan().ToArray().AsSerializable<UInt160>());

            Assert.AreEqual(VMState.FAULT, Try(snapshot, Management, "registerRekey", [proxy, proxy], [proxy], RegistrationBlock, BothSettings),
                "a proxy address is decided by its own account and cannot be rekeyed");

            // Inside its own dispatch the proxy address is authorized, which is the one place the request could be signed.
            SetNextBlock(snapshot, EffectiveBlock + 10);
            UInt160 asks = Deploy(snapshot, "check", ContractParameterType.Boolean,
                CallScript(Management, "registerRekey", [proxy, Unrelated]).ToArray(), ContractParameterType.Any);
            object[] operation = Operation(snapshot, id, UT_SmartAccount.Custody, asks, [null]);
            Assert.AreEqual(VMState.FAULT, Try(snapshot, NativeContract.SmartAccount.Hash, "executeUserOp", [id, operation], [UT_SmartAccount.Custody],
                EffectiveBlock + 10, BothSettings), LastFault);
            Assert.Contains("cannot be rekeyed", LastFault, "the refusal is the registry's own rule");
            Assert.IsNull(Rekey(snapshot, proxy, BothSettings), "its dispatch cannot rekey the proxy address");
        }

        /// <summary>The transaction entry script the SDK emits: the operation literal, the account, the dynamic call tail.</summary>
        private static byte[] EntryScript(UInt160 accountId, object[] operation)
        {
            using ScriptBuilder builder = new();
            Push(builder, operation);
            builder.EmitPush(accountId.ToArray()).EmitPush(2).Emit(OpCode.PACK).EmitPush((int)CallFlags.All)
                .EmitPush("executeUserOp").EmitPush(SmartAccountProtocol.ServiceHash.ToArray())
                .EmitSysCall(ApplicationEngine.System_Contract_Call);
            return builder.ToArray();
        }

        [TestMethod]
        public void AnAliasStopsBeingASignerWhenTheRecordTakesEffect()
        {
            DataCache snapshot = Snapshot(smartAccount: true);
            UInt160 id = RegisterSmartAccount(snapshot, Owner, UT_SmartAccount.Salt);
            Register(snapshot, Owner, SmartAccountProtocol.GetAccountAddress(id), settings: BothSettings);

            Assert.IsTrue(CheckWitness(snapshot, Owner, [Owner], EffectiveBlock - 1, BothSettings), "pending: an ordinary signer");
            Assert.IsFalse(CheckWitness(snapshot, Owner, [Owner], EffectiveBlock, BothSettings),
                "effective: a signer scope never authorizes a SmartAccount alias");
            Assert.IsFalse(CheckWitness(snapshot, Owner, [Stranger], EffectiveBlock, BothSettings), "and it is not this transaction's signer at all");

            // The hardfork that creates aliases is what closes the path; the account alone does not.
            Assert.IsTrue(CheckWitness(snapshot, Owner, [Owner], EffectiveBlock, TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_SmartAccountV1, 0u)
            }));
        }

        [TestMethod]
        public void AnAliasIsAuthorizedOnlyInsideItsOwnAccountsDispatch()
        {
            DataCache snapshot = Snapshot(smartAccount: true);
            UInt160 id = RegisterSmartAccount(snapshot, Owner, UT_SmartAccount.Salt);
            UInt160 witnessCheck = DeployWitnessCheck(snapshot, "check", ContractParameterType.Hash160);
            // A second account, rekeyed under a second alias, must not answer for the first one.
            UInt160 otherAlias = UInt160.Parse("0x0909090909090909090909090909090909090909");
            UInt160 otherId = RegisterSmartAccount(snapshot, UT_SmartAccount.Custody, Enumerable.Repeat((byte)0x33, 32).ToArray());
            Register(snapshot, Owner, SmartAccountProtocol.GetAccountAddress(id), settings: BothSettings);
            Register(snapshot, otherAlias, SmartAccountProtocol.GetAccountAddress(otherId), signers: [otherAlias], blockIndex: RegistrationBlock + 1, settings: BothSettings);
            SetNextBlock(snapshot, EffectiveBlock + 10);

            object[] SignedOperation(UInt160 account, UInt160 target, object[] args)
            {
                // The operation is built with the account's own custody key, as a client would.
                UInt160 custody = account == id ? Owner : UT_SmartAccount.Custody;
                return Operation(snapshot, account, custody, target, args);
            }

            bool Execute(UInt160 account, UInt160 asked, UInt160[] signers, ProtocolSettings settings = null) =>
                Land(snapshot, NativeContract.SmartAccount.Hash, "executeUserOp", [account, SignedOperation(account, witnessCheck, [asked])],
                    signers, EffectiveBlock + 10, settings ?? BothSettings).GetBoolean();

            Assert.IsTrue(Execute(id, Owner, [Owner]), "the alias is authorized inside its own account's target");
            Assert.IsFalse(Execute(id, Owner, [Stranger]), "but only when it is a signer of the transaction");
            Assert.IsFalse(Execute(id, otherAlias, [Owner, otherAlias]), "another account's alias is a stranger here");
            Assert.IsFalse(Execute(id, Unrelated, [Owner]));
            Assert.IsFalse(Execute(otherId, Owner, [Owner]), "and the first alias is a stranger in the other account");
            Assert.IsTrue(Execute(id, Owner, [Owner], TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_SmartAccountV1, 0u)
            }), "without the rekey hardfork the record is not consulted and the address is an ordinary signer");
        }

        /// <summary>A built-in-route operation signed by <paramref name="custodyKey"/>.</summary>
        private static object[] Operation(DataCache snapshot, UInt160 id, UInt160 custody, UInt160 target, object[] args)
        {
            Neo.Wallets.KeyPair key = custody == Owner ? OwnerKey : UT_SmartAccount.CustodyKey;
            Array control = (Array)Land(snapshot, NativeContract.SmartAccount.Hash, "getAccount", [id], [custody], RegistrationBlock, BothSettings);
            BigInteger nonce = Land(snapshot, NativeContract.SmartAccount.Hash, "getNonce", [id, 0, new byte[32]], [custody], RegistrationBlock, BothSettings).GetInteger();
            object[] operation =
            [
                (BigInteger)SmartAccountModuleProtocol.ModuleProtocolVersion, target.ToArray(), "check", args,
                nonce, new byte[32], int.MaxValue,
                BigInteger.Zero, BigInteger.One, control[3].GetInteger(), control[4].GetInteger(),
                new byte[] { 0x01 }, new object[0],
            ];
            byte[] digest = Land(snapshot, NativeContract.SmartAccount.Hash, "getOperationDigest", [id, operation], [custody], RegistrationBlock, BothSettings).GetSpan().ToArray();
            // The §8 built-in envelope over the operation digest, signed by the account's custody key.
            operation[SmartAccountModuleProtocol.OpSignature] = BinarySerializer.Serialize(new Array(
            [
                new Integer(SmartAccountModuleProtocol.ModuleProtocolVersion), new Integer(0), new Integer(1),
                new Array([new Array([new ByteString(Contract.CreateSignatureRedeemScript(key.PublicKey).ToArray()),
                    new ByteString(UT_SmartAccount.SignPrehashed(key, digest))])]),
            ]), 8192, 32);
            return operation;
        }

        [TestMethod]
        public void AnAliasWitnessIsTheAccountsAdmissionAndCanNeverPayFees()
        {
            DataCache snapshot = Snapshot(smartAccount: true);
            UInt160 id = RegisterSmartAccount(snapshot, Owner, UT_SmartAccount.Salt);
            UInt160 witnessCheck = DeployWitnessCheck(snapshot, "check", ContractParameterType.Hash160);
            Register(snapshot, Owner, SmartAccountProtocol.GetAccountAddress(id), settings: BothSettings);
            object[] operation = Operation(snapshot, id, Owner, witnessCheck, [Owner]);

            Transaction Sponsored(UInt160 sender, byte[] script) => Tx([sender, Owner], script);

            // The sponsor's own witness is checked with the alias's: only the alias is asserted here.
            Transaction admitted = Sponsored(Stranger, EntryScript(id, operation));
            Assert.IsTrue(VerifyTransactionWitness(snapshot, admitted, Owner, EmptyWitness, EffectiveBlock, BothSettings),
                "the account admits the envelope, so the alias is witnessed: " + LastFault);

            Transaction paying = Tx([Owner], EntryScript(id, operation));
            Assert.IsFalse(VerifyTransactionWitness(snapshot, paying, Owner, EmptyWitness, EffectiveBlock, BothSettings),
                "an admission is not a signature: the alias cannot be the fee payer");

            // Admission reads the script: it is granted only to the account's own entry script, and authorizing the alias is
            // a separate decision the account's dispatch makes. A script that never dispatches the account is neither.
            Transaction outside = Sponsored(Stranger, CallScript(witnessCheck, "check", [Owner]));
            Assert.IsFalse(VerifyTransactionWitness(snapshot, outside, Owner, EmptyWitness, EffectiveBlock, BothSettings),
                "outside the account's own entry script the alias is not admitted");
            using (ApplicationEngine engine = Invoke(snapshot, outside, BothSettings, EffectiveBlock))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsFalse(engine.ResultStack.Pop().GetBoolean(), "nor authorized");
            }

            Transaction withScript = Sponsored(Stranger, EntryScript(id, operation));
            withScript.Witnesses = [];
            Assert.IsFalse(VerifyTransactionWitness(snapshot, withScript, Owner, new Witness { VerificationScript = new byte[] { 0x51 } }, EffectiveBlock, BothSettings),
                "an alias carries no verification script");
            Assert.IsFalse(VerifyTransactionWitness(snapshot, admitted, Owner, EmptyWitness, EffectiveBlock - 1, BothSettings),
                "and before the record is effective the empty script is simply not a witness");
        }

        [TestMethod]
        public void RekeyingAnAddressDoesNotByItselfChangeItsAccountsOwnRoute()
        {
            DataCache snapshot = Snapshot(smartAccount: true);
            UInt160 id = RegisterSmartAccount(snapshot, Owner, UT_SmartAccount.Salt);
            UInt160 witnessCheck = DeployWitnessCheck(snapshot, "check", ContractParameterType.Hash160);
            Register(snapshot, Owner, SmartAccountProtocol.GetAccountAddress(id), settings: BothSettings);
            SetNextBlock(snapshot, EffectiveBlock + 10);

            // The old key is dead for the address everywhere a transaction asks for it...
            Transaction tx = Tx([Owner]);
            Assert.IsFalse(tx.VerifyWitness(BothSettings, snapshot, Owner, SignatureWitness(tx, OwnerKey), 1_00000000, out _));

            // ...but the account was created with that key as custody, so its built-in route still honours it.
            Assert.IsTrue(Land(snapshot, NativeContract.SmartAccount.Hash, "executeUserOp",
                [id, Operation(snapshot, id, Owner, witnessCheck, [Owner])], [Owner], EffectiveBlock + 10, BothSettings).GetBoolean());
            Array control = (Array)Land(snapshot, NativeContract.SmartAccount.Hash, "getAccount", [id], [Owner], EffectiveBlock + 10, BothSettings);
            Assert.AreEqual(Owner, control[2].GetSpan().ToArray().AsSerializable<UInt160>(), "custody is still the rekeyed address");

            // Governance the custody key used to request directly now goes through the account's dispatch only.
            Assert.AreEqual(VMState.FAULT, Try(snapshot, NativeContract.SmartAccount.Hash, "freezeAccount", [id], [Owner], EffectiveBlock + 10, BothSettings));
            Assert.AreEqual((int)SmartAccountStatus.Active,
                (int)((Array)Land(snapshot, NativeContract.SmartAccount.Hash, "getAccount", [id], [Owner], EffectiveBlock + 10, BothSettings))[1].GetInteger());
        }
    }
}
