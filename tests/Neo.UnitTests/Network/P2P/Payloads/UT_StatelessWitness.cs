// Copyright (C) 2015-2027 The Neo Project.
//
// UT_StatelessWitness.cs file belongs to the neo project and is free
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
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using Neo.Wallets;

namespace Neo.UnitTests.Network.P2P.Payloads
{
    [TestClass]
    [DoNotParallelize]
    public class UT_StatelessWitness
    {
        private readonly ProtocolSettings _settings = TestProtocolSettings.Default;
        private readonly DataCache _snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();

        private static Transaction CreateTransaction(byte[] verification, byte[] invocation = null) => new()
        {
            Attributes = [],
            NetworkFee = 100_000_000,
            Script = new byte[] { (byte)OpCode.PUSH1 },
            Signers = [new Signer { Account = verification.ToScriptHash() }],
            ValidUntilBlock = 100,
            Witnesses = [new Witness { VerificationScript = verification, InvocationScript = invocation ?? [] }]
        };

        private sealed class VerificationCounter : System.IDisposable
        {
            private readonly Transaction _tx;
            public int Count { get; private set; }

            public VerificationCounter(Transaction tx)
            {
                _tx = tx;
                ApplicationEngine.InstanceHandler += OnCreated;
            }

            private void OnCreated(ApplicationEngine engine)
            {
                if (engine.Trigger == TriggerType.Verification && ReferenceEquals(engine.ScriptContainer, _tx))
                    Count++;
            }

            public void Dispose() => ApplicationEngine.InstanceHandler -= OnCreated;
        }

        [TestMethod]
        public void VerifyWitnessReturnsStatelessEntryForExtensiblePayloadWhenRequested()
        {
            var witness = new Witness { VerificationScript = new byte[] { (byte)OpCode.PUSH1 } };
            var payload = new ExtensiblePayload { Category = "dBFT", Sender = witness.ScriptHash, Witness = witness };

            Assert.IsTrue(payload.VerifyWitness(_settings, _snapshot, payload.Sender, witness,
                ApplicationEngine.TestModeGas, out var fee, out var verified));
            Assert.IsNotNull(verified);
            Assert.IsTrue(payload.VerifyWitness(_settings, _snapshot, payload.Sender, witness,
                ApplicationEngine.TestModeGas, out var uncachedFee, out var uncached, cache: false));
            Assert.IsNull(uncached);
            Assert.AreEqual(fee, uncachedFee);
        }

        [TestMethod]
        public void ReusesNonstandardSignatureAcrossBlocks()
        {
            var privateKey = new byte[32];
            privateKey[^1] = 1;
            var key = new KeyPair(privateKey);
            byte[] script = [.. Contract.CreateSignatureRedeemScript(key.PublicKey), (byte)OpCode.RET];
            var tx = CreateTransaction(script);
            using var invocation = new ScriptBuilder();
            invocation.EmitPush(tx.Sign(key, _settings.Network));
            var bytes = invocation.ToArray();
            tx.Witnesses = [new Witness { VerificationScript = script, InvocationScript = bytes }];
            using var counter = new VerificationCounter(tx);

            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            _snapshot.GetAndChange(StorageKey.Create(NativeContract.Ledger.Id, 12))
                .GetInteroperable<HashIndexState>().Index++;
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(1, counter.Count);

            var otherNetwork = _settings with { Network = _settings.Network + 1 };
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(otherNetwork, _snapshot, null, []));

            bytes[^1] ^= 1;
            tx.InvalidateCaches();
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.AreEqual(3, counter.Count);

            bytes[^1] ^= 1;
            tx.InvalidateCaches();
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            tx.Nonce++;
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(_settings, _snapshot, null, []));
        }

        [TestMethod]
        public void ReexecutesWhenPolicyOrVmRulesChange()
        {
            var tx = CreateTransaction([(byte)OpCode.PUSH1]);
            using var counter = new VerificationCounter(tx);
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.AreEqual(1, counter.Count);

            _snapshot.GetAndChange(NativeContract.Policy.CreateStorageKey(18)).Set(305001);
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.AreEqual(2, counter.Count);

            _snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8), new StorageItem(0));
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.AreEqual(3, counter.Count);

            var legacy = _settings with { Hardforks = _settings.Hardforks.SetItem(Hardfork.HF_Huyao, 10) };
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(legacy, _snapshot, null, []));
            Assert.AreEqual(4, counter.Count);
        }

        [TestMethod]
        public void SkipsCacheWhileHuyaoSettingsAndPolicyDisagree()
        {
            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetNetwork);
            var tx = CreateTransaction(script.ToArray());
            using var counter = new VerificationCounter(tx);
            var key = StorageKey.Create(NativeContract.Policy.Id, 25, "Huyao"u8);
            var legacy = _settings with { Hardforks = _settings.Hardforks.SetItem(Hardfork.HF_Huyao, 10) };

            _snapshot.Delete(key);
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(legacy, _snapshot, null, []));
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(legacy, _snapshot, null, []));
            Assert.AreEqual(1, counter.Count);

            // Witness reuse still requires Policy to agree with the engine's settings.
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(2, counter.Count);
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(3, counter.Count);

            // The previous execution already used Huyao for both opcodes and syscalls.
            _snapshot.Add(key, new StorageItem(0));
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(3, counter.Count);
        }

        [TestMethod]
        public void RechecksMixedWitnessesWhenPolicyChanges()
        {
            var privateKey = new byte[32];
            privateKey[^1] = 1;
            var key = new KeyPair(privateKey);
            var signature = Contract.CreateSignatureRedeemScript(key.PublicKey);
            var tx = CreateTransaction([(byte)OpCode.PUSH1]);
            tx.Signers = [new Signer { Account = signature.ToScriptHash() }, tx.Signers[0]];
            using var invocation = new ScriptBuilder();
            invocation.EmitPush(tx.Sign(key, _settings.Network));
            tx.Witnesses = [new Witness { VerificationScript = signature, InvocationScript = invocation.ToArray() }, tx.Witnesses[0]];
            using var counter = new VerificationCounter(tx);

            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.AreEqual(1, counter.Count);

            _snapshot.GetAndChange(NativeContract.Policy.CreateStorageKey(18)).Set(305001);
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.AreEqual(2, counter.Count);
        }

        [TestMethod]
        public void CachedFeeStillConsumesTheRemainingBudget()
        {
            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetNetwork);
            var tx = CreateTransaction(script.ToArray());
            byte[] second = [(byte)OpCode.PUSH1];
            tx.Signers = [tx.Signers[0], new Signer { Account = second.ToScriptHash() }];
            tx.Witnesses = [tx.Witnesses[0], new Witness { VerificationScript = second }];
            tx.NetworkFee = tx.CalculateNetworkFee(_snapshot, _settings);
            using var counter = new VerificationCounter(tx);
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.AreEqual(2, counter.Count);
            var perByte = NativeContract.Policy.GetFeePerByte(_snapshot);
            _snapshot.GetAndChange(NativeContract.Policy.CreateStorageKey(10)).Set(perByte + 1);
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.AreEqual(2, counter.Count);
            tx.InvalidateCaches();
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(_settings, _snapshot, null, []));
            Assert.IsGreaterThan(2, counter.Count);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void GasLeftInEitherScriptPreventsReuse(bool invocation)
        {
            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Runtime_GasLeft);
            script.Emit(OpCode.DROP);
            byte[] verification = [(byte)OpCode.PUSH1];
            var tx = invocation ? CreateTransaction(verification, script.ToArray())
                : CreateTransaction([.. script.ToArray(), .. verification]);
            using var counter = new VerificationCounter(tx);
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(2, counter.Count);
        }

        [TestMethod]
        public void ContractCallReadsCurrentPolicy()
        {
            using var script = new ScriptBuilder();
            var perByte = NativeContract.Policy.GetFeePerByte(_snapshot);
            script.EmitDynamicCall(NativeContract.Policy.Hash, "getFeePerByte", CallFlags.ReadOnly);
            script.EmitPush(perByte);
            script.Emit(OpCode.NUMEQUAL);
            var tx = CreateTransaction(script.ToArray());
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            _snapshot.GetAndChange(NativeContract.Policy.CreateStorageKey(10)).Set(perByte + 1);
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(_settings, _snapshot, null, []));
        }

        [TestMethod]
        public void UnexecutedStorageAccessDoesNotPreventReuse()
        {
            using var script = new ScriptBuilder();
            script.Emit(OpCode.PUSH1);
            script.Emit(OpCode.RET);
            script.EmitSysCall(ApplicationEngine.System_Storage_Get);
            var tx = CreateTransaction(script.ToArray());
            using var counter = new VerificationCounter(tx);
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            Assert.AreEqual(1, counter.Count);
        }

        [TestMethod]
        public void MissingStorageKeyIsStillARead()
        {
            using var script = new ScriptBuilder();
            script.EmitPush(new byte[] { 1 });
            script.EmitSysCall(ApplicationEngine.System_Storage_GetReadOnlyContext);
            script.EmitSysCall(ApplicationEngine.System_Storage_Get);
            script.Emit(OpCode.ISNULL);
            var contract = TestUtils.GetContract(script.ToArray());
            _snapshot.AddContract(contract.Hash, contract);
            var tx = CreateTransaction(script.ToArray());
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            _snapshot.Add(StorageKey.Create(contract.Id, 1), new StorageItem(1));
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(_settings, _snapshot, null, []));
        }

        [TestMethod]
        public void DeployedVerifierIsAlwaysResolvedAgain()
        {
            byte[] script = [(byte)OpCode.PUSH1, (byte)OpCode.RET];
            var contract = TestUtils.GetContract(script, TestUtils.CreateManifest(ContractBasicMethod.Verify, ContractParameterType.Boolean));
            _snapshot.AddContract(contract.Hash, contract);
            var tx = CreateTransaction(script);
            tx.Witnesses = [Witness.Empty];
            Assert.AreEqual(VerifyResult.Succeed, tx.Verify(_settings, _snapshot, null, []));
            _snapshot.DeleteContract(contract.Hash);
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(_settings, _snapshot, null, []));
        }
    }
}
