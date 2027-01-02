// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Transaction.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.IO;
using Neo.Json;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using Neo.Wallets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Array = System.Array;

namespace Neo.UnitTests.Network.P2P.Payloads
{
    [TestClass]
    public class UT_Transaction
    {
        // The fee tests below check the network fee calculated with the pre-Huyao opcode prices.
        private static readonly ProtocolSettings PreHuyaoSettings = TestProtocolSettings.Default with
        {
            Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, uint.MaxValue)
        };

        Transaction _uut;

        [TestInitialize]
        public void TestSetup()
        {
            _uut = (Transaction)RuntimeHelpers.GetUninitializedObject(typeof(Transaction));
        }

        [TestMethod]
        public void Script_Get()
        {
            Assert.AreEqual(0, _uut.Script.Length);
        }

        [TestMethod]
        [DataRow(-1, false)]
        [DataRow(0, false)]
        [DataRow(1, false)]
        [DataRow(-1, true)]
        [DataRow(0, true)]
        [DataRow(1, true)]
        public void Deserialize_TransactionSizeLimit(int offset, bool inBlock)
        {
            var accounts = Enumerable.Range(1, 16)
                .Select(i => new UInt160(new byte[] { (byte)i }.Concat(new byte[19]).ToArray())).ToArray();
            var tx = new Transaction
            {
                Signers = accounts.Select(account => new Signer
                {
                    Account = account,
                    Scopes = WitnessScope.CustomContracts,
                    AllowedContracts = accounts
                }).ToArray(),
                Attributes = [],
                Script = new byte[ushort.MaxValue],
                Witnesses = accounts.Select(_ => new Witness
                {
                    InvocationScript = new byte[Witness.MaxInvocationScript],
                    VerificationScript = new byte[Witness.MaxVerificationScript]
                }).ToArray()
            };
            tx.Script = new byte[tx.Script.Length + Transaction.MaxTransactionSize + offset - tx.Size];
            Assert.AreEqual(Transaction.MaxTransactionSize + offset, tx.Size);

            if (inBlock)
            {
                var block = new Block
                {
                    Header = new Header
                    {
                        PrevHash = UInt256.Zero,
                        MerkleRoot = tx.Hash,
                        NextConsensus = UInt160.Zero,
                        Witness = Witness.Empty
                    },
                    Transactions = [tx]
                };
                var bytes = block.ToArray();
                if (offset > 0)
                    Assert.ThrowsExactly<FormatException>(() => bytes.AsSerializable<Block>());
                else
                    Assert.AreSequenceEqual(bytes, bytes.AsSerializable<Block>().ToArray());
            }
            else
            {
                var bytes = tx.ToArray();
                if (offset > 0)
                    Assert.ThrowsExactly<FormatException>(() => bytes.AsSerializable<Transaction>());
                else
                    Assert.AreSequenceEqual(bytes, bytes.AsSerializable<Transaction>().ToArray());
            }
        }

        [TestMethod]
        public void FromStackItem()
        {
            Assert.ThrowsExactly<NotSupportedException>(() => ((IInteroperable)_uut).FromStackItem(StackItem.Null));
        }

        [TestMethod]
        public void Deserialize_WitnessInvocationScriptLimit()
        {
            var tx = new Transaction
            {
                Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.None }],
                Attributes = [],
                Script = new byte[] { 0x01 },
                Witnesses = [new Witness
                {
                    InvocationScript = new byte[Witness.MaxInvocationScript],
                    VerificationScript = new byte[10]
                }]
            };
            Assert.IsTrue(tx.Size <= Transaction.MaxTransactionSize);

            // A witness may carry an invocation script of up to MaxInvocationScript.
            var bytes = tx.ToArray();
            var copy = bytes.AsSerializable<Transaction>();
            Assert.AreEqual(Witness.MaxInvocationScript, copy.Witnesses[0].InvocationScript.Length);

            // One byte more is rejected.
            tx.Witnesses[0] = new Witness
            {
                InvocationScript = new byte[Witness.MaxInvocationScript + 1],
                VerificationScript = tx.Witnesses[0].VerificationScript
            };
            Assert.ThrowsExactly<FormatException>(() => _ = tx.ToArray().AsSerializable<Transaction>());
        }

        [TestMethod]
        public void TestEquals()
        {
            Assert.IsTrue(_uut.Equals(_uut));
            Assert.IsFalse(_uut.Equals(null));
        }

        [TestMethod]
        public void InventoryType_Get()
        {
            Assert.AreEqual(InventoryType.TX, ((IInventory)_uut).InventoryType);
        }

        [TestMethod]
        public void Script_Set()
        {
            byte[] val = TestUtils.GetByteArray(32, 0x42);
            _uut.Script = val;
            Assert.AreEqual(32, _uut.Script.Length);
            Assert.IsTrue(_uut.Script.SequenceEqual(val));
        }

        [TestMethod]
        public void Script_DeserializesNonStrictAndReusesStrictInstance()
        {
            var original = new Transaction
            {
                Signers = [new() { Account = UInt160.Zero }],
                Attributes = [],
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Witnesses = [Witness.Empty]
            };
            byte[] serialized = original.ToArray();
            var tx = serialized.AsSerializable<Transaction>();
            Assert.IsFalse(tx.Script.IsStrictMode);

            var nonStrictScript = tx.Script;
            var hash = tx.Hash;
            int size = tx.Size;
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.IsTrue(tx.Script.IsStrictMode);
            Assert.AreNotSame(nonStrictScript, tx.Script);
            Assert.AreSame(hash, tx.Hash);
            Assert.AreEqual(size, tx.Size);
            Assert.AreSequenceEqual(serialized, tx.ToArray());

            var strictScript = tx.Script;
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreSame(strictScript, tx.Script);
            using var engine = new ExecutionEngine();
            Assert.AreSame(strictScript, engine.LoadScript(tx.Script).Script);
        }

        [TestMethod]
        public void Script_InvalidStrictValidationKeepsOriginal()
        {
            var tx = new Transaction
            {
                Signers = [new() { Account = UInt160.Zero }],
                Attributes = [],
                Script = new byte[] { (byte)OpCode.PUSHDATA1 },
                Witnesses = [Witness.Empty]
            };
            var script = tx.Script;
            var hash = tx.Hash;

            Assert.AreEqual(VerifyResult.InvalidScript, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreSame(script, tx.Script);
            Assert.IsFalse(tx.Script.IsStrictMode);
            Assert.AreSame(hash, tx.Hash);
        }

        [TestMethod]
        public void Gas_Get()
        {
            Assert.AreEqual(0, _uut.SystemFee);
        }

        [TestMethod]
        public void Gas_Set()
        {
            long val = 4200000000;
            _uut.SystemFee = val;
            Assert.AreEqual(val, _uut.SystemFee);
        }

        [TestMethod]
        public void Size_Get()
        {
            _uut.Script = TestUtils.GetByteArray(32, 0x42);
            _uut.Signers = [];
            _uut.Attributes = [];
            _uut.Witnesses = [Witness.Empty];

            Assert.AreEqual(0, _uut.Version);
            Assert.AreEqual(32, _uut.Script.Length);
            Assert.AreEqual(33, _uut.Script.GetVarSize());
            Assert.AreEqual(63, _uut.Size);
        }

        [TestMethod]
        public void CheckNoItems()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            byte[] script = [(byte)OpCode.PUSH0, (byte)OpCode.DROP];
            var tx = new Transaction
            {
                NetworkFee = 1000000,
                SystemFee = 1000000,
                Script = ReadOnlyMemory<byte>.Empty,
                Signers = [new() { Account = script.ToScriptHash() }],
                Attributes = [],
                Witnesses =
                [
                    new()
                    {
                        InvocationScript = ReadOnlyMemory<byte>.Empty,
                        VerificationScript = script
                    }
                ]
            };
            Assert.IsFalse(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshotCache, tx.NetworkFee));
        }

        [TestMethod]
        public void FeeIsMultiSigContract()
        {
            var walletA = TestUtils.GenerateTestWallet("123", PreHuyaoSettings);
            var walletB = TestUtils.GenerateTestWallet("123", PreHuyaoSettings);
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            var a = walletA.CreateAccount();
            var b = walletB.CreateAccount();

            var multiSignContract = Contract.CreateMultiSigContract(2,
            [
                a.GetKey().PublicKey,
                b.GetKey().PublicKey
            ]);

            walletA.CreateAccount(multiSignContract, a.GetKey());
            var acc = walletB.CreateAccount(multiSignContract, b.GetKey());

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);
            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            snapshotCache.Commit();

            // Make transaction

            var tx = walletA.MakeTransaction(snapshotCache, [
                new TransferOutput
                {
                    AssetId = NativeContract.GAS.Hash,
                    ScriptHash = acc.ScriptHash,
                    Value = new BigDecimal(BigInteger.One, 8)
                }
            ], acc.ScriptHash);

            Assert.IsNotNull(tx);

            // Sign

            var wrongData = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network + 1);
            Assert.IsFalse(walletA.Sign(wrongData));

            var data = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            Assert.IsTrue(walletA.Sign(data));
            Assert.IsTrue(walletB.Sign(data));
            Assert.IsTrue(data.Completed);

            tx.Witnesses = data.GetWitnesses();

            // Fast check

            Assert.IsTrue(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshotCache, tx.NetworkFee));

            // Check

            long feePerByte = 0;
            long verificationGas = 0;

            foreach (var witness in tx.Witnesses)
            {
                var settings = TestProtocolSettings.Default with
                {
                    Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Gorgon, 1).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
                };
                using ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshotCache,
                    settings: settings, gas: tx.NetworkFee);
                engine.LoadScript(witness.VerificationScript);
                engine.LoadScript(witness.InvocationScript);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
                verificationGas += engine.FeeConsumed;
                feePerByte = NativeContract.Policy.GetFeePerByte(snapshotCache);
            }

            var sizeGas = tx.Size * feePerByte;
            Assert.AreEqual(1967100, verificationGas);
            Assert.AreEqual(348000, sizeGas);
            Assert.AreEqual(2315100, tx.NetworkFee);
        }

        [TestMethod]
        public void FeeIsSignatureContractDetailed()
        {
            var wallet = TestUtils.GenerateTestWallet("123", PreHuyaoSettings);
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var acc = wallet.CreateAccount();

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);

            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            snapshotCache.Commit();

            // Make transaction

            // self-transfer of 1e-8 GAS
            var tx = wallet.MakeTransaction(snapshotCache, [
                new TransferOutput
                {
                    AssetId = NativeContract.GAS.Hash,
                    ScriptHash = acc.ScriptHash,
                    Value = new BigDecimal(BigInteger.One, 8)
                }
            ], acc.ScriptHash);

            Assert.IsNotNull(tx);

            // check pre-computed network fee (already guessing signature sizes)
            Assert.AreEqual(1228520L, tx.NetworkFee);

            // ----
            // Sign
            // ----

            var data = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            // 'from' is always required as witness
            // if not included on cosigner with a scope, its scope should be considered 'CalledByEntry'
            Assert.HasCount(1, data.ScriptHashes);
            Assert.AreEqual(acc.ScriptHash, data.ScriptHashes[0]);
            // will sign tx
            bool signed = wallet.Sign(data);
            Assert.IsTrue(signed);
            // get witnesses from signed 'data'
            tx.Witnesses = data.GetWitnesses();
            Assert.HasCount(1, tx.Witnesses);

            // Fast check

            Assert.IsTrue(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshotCache, tx.NetworkFee));

            // Check

            long feePerByte = 0;
            long verificationGas = 0;

            foreach (var witness in tx.Witnesses)
            {
                var settings = TestProtocolSettings.Default with
                {
                    Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Gorgon, 1).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
                };
                using var engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshotCache,
                    settings: settings, gas: tx.NetworkFee);
                engine.LoadScript(witness.VerificationScript);
                engine.LoadScript(witness.InvocationScript);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
                verificationGas += engine.FeeConsumed;
                feePerByte = NativeContract.Policy.GetFeePerByte(snapshotCache);
            }

            // ------------------
            // check tx_size cost
            // ------------------
            Assert.AreEqual(245, tx.Size);

            // will verify tx size, step by step

            // Part I
            Assert.AreEqual(25, Transaction.HeaderSize);
            // Part II
            Assert.AreEqual(1, tx.Attributes.GetVarSize());
            Assert.IsEmpty(tx.Attributes);
            Assert.HasCount(1, tx.Signers);
            // Note that Data size and Usage size are different (because of first byte on GetVarSize())
            Assert.AreEqual(22, tx.Signers.GetVarSize());
            // Part III
            Assert.AreEqual(88, tx.Script.GetVarSize());
            // Part IV
            Assert.AreEqual(109, tx.Witnesses.GetVarSize());
            // I + II + III + IV
            Assert.AreEqual(25 + 22 + 1 + 88 + 109, tx.Size);

            Assert.AreEqual(1000, feePerByte);
            var sizeGas = tx.Size * feePerByte;

            // final check: verification_cost and tx_size
            Assert.AreEqual(245000, sizeGas);
            Assert.AreEqual(983520, verificationGas);

            // final assert
            Assert.AreEqual(tx.NetworkFee, verificationGas + sizeGas);
        }

        [TestMethod]
        public void FeeIsSignatureContract_TestScope_Global()
        {
            var wallet = TestUtils.GenerateTestWallet("", PreHuyaoSettings);
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var acc = wallet.CreateAccount();

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);

            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            snapshotCache.Commit();

            // Make transaction
            // Manually creating script

            byte[] script;
            using (ScriptBuilder sb = new())
            {
                // self-transfer of 1e-8 GAS
                var value = new BigDecimal(BigInteger.One, 8).Value;
                sb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", acc.ScriptHash, acc.ScriptHash, value, null);
                sb.Emit(OpCode.ASSERT);
                script = sb.ToArray();
            }

            // trying global scope
            var signers = new[]{ new Signer
                {
                    Account = acc.ScriptHash,
                    Scopes = WitnessScope.Global
                } };

            // using this...

            var tx = wallet.MakeTransaction(snapshotCache, script, acc.ScriptHash, signers);

            Assert.IsNotNull(tx);

            // ----
            // Sign
            // ----

            var data = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            bool signed = wallet.Sign(data);
            Assert.IsTrue(signed);

            // get witnesses from signed 'data'
            tx.Witnesses = data.GetWitnesses();
            Assert.HasCount(1, tx.Witnesses);

            // Fast check
            Assert.IsTrue(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshotCache, tx.NetworkFee));

            // Check
            long feePerByte = 0;
            long verificationGas = 0;

            foreach (var witness in tx.Witnesses)
            {
                var settings = TestProtocolSettings.Default with
                {
                    Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Gorgon, 1).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
                };
                using ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshotCache,
                    settings: settings, gas: tx.NetworkFee);
                engine.LoadScript(witness.VerificationScript);
                engine.LoadScript(witness.InvocationScript);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
                verificationGas += engine.FeeConsumed;
                feePerByte = NativeContract.Policy.GetFeePerByte(snapshotCache);
            }
            // get sizeGas
            var sizeGas = tx.Size * feePerByte;
            // final check on sum: verification_cost + tx_size
            Assert.AreEqual(1228520, verificationGas + sizeGas);
            // final assert
            Assert.AreEqual(tx.NetworkFee, verificationGas + sizeGas);
        }

        [TestMethod]
        public void FeeIsSignatureContract_TestScope_CurrentHash_GAS()
        {
            var wallet = TestUtils.GenerateTestWallet("", PreHuyaoSettings);
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var acc = wallet.CreateAccount();

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);

            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            snapshotCache.Commit();

            // Make transaction
            // Manually creating script

            byte[] script;
            using (ScriptBuilder sb = new())
            {
                // self-transfer of 1e-8 GAS
                BigInteger value = new BigDecimal(BigInteger.One, 8).Value;
                sb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", acc.ScriptHash, acc.ScriptHash, value, null);
                sb.Emit(OpCode.ASSERT);
                script = sb.ToArray();
            }

            // trying global scope
            var signers = new[]{ new Signer
                {
                    Account = acc.ScriptHash,
                    Scopes = WitnessScope.CustomContracts,
                    AllowedContracts = [NativeContract.GAS.Hash]
                } };

            // using this...

            var tx = wallet.MakeTransaction(snapshotCache, script, acc.ScriptHash, signers);

            Assert.IsNotNull(tx);

            // ----
            // Sign
            // ----

            var data = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            bool signed = wallet.Sign(data);
            Assert.IsTrue(signed);

            // get witnesses from signed 'data'
            tx.Witnesses = data.GetWitnesses();
            Assert.HasCount(1, tx.Witnesses);

            // Fast check
            Assert.IsTrue(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshotCache, tx.NetworkFee));

            // Check
            long feePerByte = 0;
            long verificationGas = 0;
            foreach (var witness in tx.Witnesses)
            {
                var settings = TestProtocolSettings.Default with
                {
                    Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Gorgon, 1).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
                };
                using ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshotCache,
                    settings: settings, gas: tx.NetworkFee);
                engine.LoadScript(witness.VerificationScript);
                engine.LoadScript(witness.InvocationScript);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
                verificationGas += engine.FeeConsumed;
                feePerByte = NativeContract.Policy.GetFeePerByte(snapshotCache);
            }
            // get sizeGas
            var sizeGas = tx.Size * feePerByte;
            // final check on sum: verification_cost + tx_size
            Assert.AreEqual(1249520, verificationGas + sizeGas);
            // final assert
            Assert.AreEqual(tx.NetworkFee, verificationGas + sizeGas);
        }

        [TestMethod]
        public void FeeIsSignatureContract_TestScope_CalledByEntry_Plus_GAS()
        {
            var wallet = TestUtils.GenerateTestWallet("", PreHuyaoSettings);
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var acc = wallet.CreateAccount();

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);

            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            snapshotCache.Commit();

            // Make transaction
            // Manually creating script

            byte[] script;
            using (ScriptBuilder sb = new())
            {
                // self-transfer of 1e-8 GAS
                var value = new BigDecimal(BigInteger.One, 8).Value;
                sb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", acc.ScriptHash, acc.ScriptHash, value, null);
                sb.Emit(OpCode.ASSERT);
                script = sb.ToArray();
            }

            // trying CalledByEntry together with GAS
            var signers = new[]{ new Signer
                {
                    Account = acc.ScriptHash,
                    // This combination is supposed to actually be an OR,
                    // where it's valid in both Entry and also for Custom hash provided (in any execution level)
                    // it would be better to test this in the future including situations
                    // where a deeper call level uses this custom witness successfully
                    Scopes = WitnessScope.CustomContracts | WitnessScope.CalledByEntry,
                    AllowedContracts = [NativeContract.GAS.Hash]
                } };

            // using this...

            var tx = wallet.MakeTransaction(snapshotCache, script, acc.ScriptHash, signers);

            Assert.IsNotNull(tx);

            // ----
            // Sign
            // ----

            var data = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            bool signed = wallet.Sign(data);
            Assert.IsTrue(signed);

            // get witnesses from signed 'data'
            tx.Witnesses = data.GetWitnesses();
            Assert.HasCount(1, tx.Witnesses);

            // Fast check
            Assert.IsTrue(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshotCache, tx.NetworkFee));

            // Check
            long feePerByte = 0;
            long verificationGas = 0;

            foreach (var witness in tx.Witnesses)
            {
                var settings = TestProtocolSettings.Default with
                {
                    Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Gorgon, 1).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
                };
                using ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshotCache,
                    settings: settings, gas: tx.NetworkFee);
                engine.LoadScript(witness.VerificationScript);
                engine.LoadScript(witness.InvocationScript);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
                verificationGas += engine.FeeConsumed;
                feePerByte = NativeContract.Policy.GetFeePerByte(snapshotCache);
            }
            // get sizeGas
            var sizeGas = tx.Size * feePerByte;
            // final check on sum: verification_cost + tx_size
            Assert.AreEqual(1249520, verificationGas + sizeGas);
            // final assert
            Assert.AreEqual(tx.NetworkFee, verificationGas + sizeGas);
        }

        [TestMethod]
        public void FeeIsSignatureContract_TestScope_CurrentHash_NEO_FAULT()
        {
            var wallet = TestUtils.GenerateTestWallet("");
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var acc = wallet.CreateAccount();

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);

            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            // Make transaction
            // Manually creating script

            byte[] script;
            using (ScriptBuilder sb = new())
            {
                // self-transfer of 1e-8 GAS
                BigInteger value = new BigDecimal(BigInteger.One, 8).Value;
                sb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", acc.ScriptHash, acc.ScriptHash, value);
                sb.Emit(OpCode.ASSERT);
                script = sb.ToArray();
            }

            // trying global scope
            var signers = new[]{ new Signer
                {
                    Account = acc.ScriptHash,
                    Scopes = WitnessScope.CustomContracts,
                    AllowedContracts = [NativeContract.NEO.Hash]
                } };

            // using this...

            Transaction tx = null;
            // expects FAULT on execution of 'transfer' Application script
            // due to lack of a valid witness validation
            Assert.ThrowsExactly<InvalidOperationException>(
                () => _ = tx = wallet.MakeTransaction(snapshotCache, script, acc.ScriptHash, signers));
            Assert.IsNull(tx);
        }

        [TestMethod]
        public void FeeIsSignatureContract_TestScope_CurrentHash_NEO_GAS()
        {
            var wallet = TestUtils.GenerateTestWallet("", PreHuyaoSettings);
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var acc = wallet.CreateAccount();

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);

            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            snapshotCache.Commit();

            // Make transaction
            // Manually creating script

            byte[] script;
            using (ScriptBuilder sb = new())
            {
                // self-transfer of 1e-8 GAS
                BigInteger value = new BigDecimal(BigInteger.One, 8).Value;
                sb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", acc.ScriptHash, acc.ScriptHash, value, null);
                sb.Emit(OpCode.ASSERT);
                script = sb.ToArray();
            }

            // trying two custom hashes, for same target account
            var signers = new[]{ new Signer
                {
                    Account = acc.ScriptHash,
                    Scopes = WitnessScope.CustomContracts,
                    AllowedContracts = [NativeContract.NEO.Hash, NativeContract.GAS.Hash]
                } };

            // using this...

            var tx = wallet.MakeTransaction(snapshotCache, script, acc.ScriptHash, signers);

            Assert.IsNotNull(tx);

            // ----
            // Sign
            // ----

            var data = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            bool signed = wallet.Sign(data);
            Assert.IsTrue(signed);

            // get witnesses from signed 'data'
            tx.Witnesses = data.GetWitnesses();
            // only a single witness should exist
            Assert.HasCount(1, tx.Witnesses);
            // no attributes must exist
            Assert.IsEmpty(tx.Attributes);
            // one cosigner must exist
            Assert.HasCount(1, tx.Signers);

            // Fast check
            Assert.IsTrue(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshotCache, tx.NetworkFee));

            // Check
            long feePerByte = 0;
            long verificationGas = 0;

            foreach (var witness in tx.Witnesses)
            {
                var settings = TestProtocolSettings.Default with
                {
                    Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Gorgon, 1).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
                };
                using ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshotCache,
                    settings: settings, gas: tx.NetworkFee);
                engine.LoadScript(witness.VerificationScript);
                engine.LoadScript(witness.InvocationScript);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
                verificationGas += engine.FeeConsumed;
                feePerByte = NativeContract.Policy.GetFeePerByte(snapshotCache);
            }
            // get sizeGas
            var sizeGas = tx.Size * feePerByte;
            // final check on sum: verification_cost + tx_size
            Assert.AreEqual(1269520, verificationGas + sizeGas);
            // final assert
            Assert.AreEqual(tx.NetworkFee, verificationGas + sizeGas);
        }

        [TestMethod]
        public void FeeIsSignatureContract_TestScope_NoScopeFAULT()
        {
            var wallet = TestUtils.GenerateTestWallet("");
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var acc = wallet.CreateAccount();

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);

            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            // Make transaction
            // Manually creating script

            byte[] script;
            using (ScriptBuilder sb = new())
            {
                // self-transfer of 1e-8 GAS
                BigInteger value = new BigDecimal(BigInteger.One, 8).Value;
                sb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", acc.ScriptHash, acc.ScriptHash, value);
                sb.Emit(OpCode.ASSERT);
                script = sb.ToArray();
            }

            // trying with no scope
            var attributes = Array.Empty<TransactionAttribute>();
            var signers = new[]{ new Signer
                {
                    Account = acc.ScriptHash,
                    Scopes = WitnessScope.CustomContracts,
                    AllowedContracts = [NativeContract.NEO.Hash, NativeContract.GAS.Hash]
                } };

            // using this...

            // expects FAULT on execution of 'transfer' Application script
            // due to lack of a valid witness validation
            Transaction tx = null;
            Assert.ThrowsExactly<InvalidOperationException>(
                () => _ = tx = wallet.MakeTransaction(snapshotCache, script, acc.ScriptHash, signers, attributes));
            Assert.IsNull(tx);
        }

        [TestMethod]
        public void FeeIsSignatureContract_UnexistingVerificationContractFAULT()
        {
            var wallet = TestUtils.GenerateTestWallet("");
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var acc = wallet.CreateAccount();

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);

            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            snapshotCache.Commit();

            // Make transaction
            // Manually creating script

            byte[] script;
            using (ScriptBuilder sb = new())
            {
                // self-transfer of 1e-8 GAS
                BigInteger value = new BigDecimal(BigInteger.One, 8).Value;
                sb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", acc.ScriptHash, acc.ScriptHash, value, null);
                sb.Emit(OpCode.ASSERT);
                script = sb.ToArray();
            }

            // trying global scope
            var signers = new Signer[]{ new() {
                    Account = acc.ScriptHash,
                    Scopes = WitnessScope.Global
                } };

            // creating new wallet with missing account for test
            var walletWithoutAcc = TestUtils.GenerateTestWallet("");

            // using this...

            Transaction tx = null;
            // expects ArgumentException on execution of 'CalculateNetworkFee' due to
            // null witness_script (no account in the wallet, no corresponding witness
            // and no verification contract for the signer)
            Assert.ThrowsExactly<ArgumentException>(
                () => _ = walletWithoutAcc.MakeTransaction(snapshotCache, script, acc.ScriptHash, signers));
            Assert.IsNull(tx);
        }

        [TestMethod]
        public void Transaction_Reverify_Hashes_Length_Unequal_To_Witnesses_Length()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            Transaction txSimple = new()
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = 0x01020304,
                Attributes = [],
                Signers = [
                    new()
                    {
                        Account = UInt160.Parse("0x0001020304050607080900010203040506070809"),
                        Scopes = WitnessScope.Global
                    }
                ],
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Witnesses = [],
            };
            UInt160[] hashes = txSimple.GetScriptHashesForVerifying(snapshotCache);
            Assert.HasCount(1, hashes);
            Assert.AreNotEqual(VerifyResult.Succeed,
                txSimple.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void VerifyStateDependentRequiresOneWitnessPerSigner(bool extra)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var script = new byte[] { (byte)OpCode.PUSH1 };
            var account = script.ToScriptHash();
            var witness = new Witness { VerificationScript = script };
            var tx = new Transaction
            {
                Attributes = [],
                NetworkFee = 1_000_000,
                Script = script,
                Signers = [new Signer { Account = account }],
                ValidUntilBlock = NativeContract.Ledger.CurrentIndex(snapshot) + 1,
                Witnesses = [witness]
            };
            var balance = snapshot.GetAndChange(NativeContract.GAS.CreateStorageKey(20, account),
                () => new StorageItem(new AccountState()));
            balance.GetInteroperable<AccountState>().Balance = tx.NetworkFee;

            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));
            tx.Witnesses = extra ? [witness, Witness.Empty] : [];
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));
        }

        [TestMethod]
        public void Transaction_WitnessOverTheLegacyLimit_IsRejectedBeforeIara()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            uint height = NativeContract.Ledger.CurrentIndex(snapshotCache);
            Assert.IsFalse(PolicyContract.IsHardforkEnabled(TestProtocolSettings.Default, snapshotCache, Hardfork.HF_Iara, height));

            Transaction tx = new()
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = height + 1,
                Attributes = [],
                Signers = [
                    new()
                    {
                        Account = UInt160.Parse("0x0001020304050607080900010203040506070809"),
                        Scopes = WitnessScope.Global
                    }
                ],
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1], VerificationScript = new byte[10] }],
            };

            // The wider witness limits only apply from Iara.
            Assert.AreEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));

            tx.Witnesses = [new Witness { InvocationScript = new byte[10], VerificationScript = new byte[Witness.MaxLegacyVerificationScript + 1] }];
            Assert.AreEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));

            // The limits are those of the block the transaction goes into, the next one.
            snapshotCache.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(height + 1));
            tx.Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxLegacyInvocationScript + 1], VerificationScript = new byte[10] }];
            Assert.AreNotEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));
        }

        [TestMethod]
        public void Transaction_WitnessOverTheScriptLimit_IsRejectedFromIara()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            uint height = NativeContract.Ledger.CurrentIndex(snapshotCache);
            snapshotCache.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(height + 1));
            Assert.IsTrue(PolicyContract.IsHardforkEnabled(TestProtocolSettings.Default, snapshotCache, Hardfork.HF_Iara, height + 1));

            Transaction tx = new()
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = height + 1,
                Attributes = [],
                Signers = [
                    new()
                    {
                        Account = UInt160.Parse("0x0001020304050607080900010203040506070809"),
                        Scopes = WitnessScope.Global
                    }
                ],
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxInvocationScript + 1], VerificationScript = new byte[10] }],
            };

            // This transaction was built in memory and never went through deserialization, so the wider
            // limits still have to be enforced as a ceiling.
            Assert.AreEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));

            // One byte over the verification ceiling is rejected as well.
            tx.Witnesses = [new Witness { InvocationScript = new byte[10], VerificationScript = new byte[Witness.MaxVerificationScript + 1] }];
            Assert.AreEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));

            // Exactly at the ceiling is allowed.
            tx.Witnesses = [new Witness { InvocationScript = new byte[Witness.MaxInvocationScript], VerificationScript = new byte[Witness.MaxVerificationScript] }];
            Assert.AreNotEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));
        }

        [TestMethod]
        public void Transaction_WitnessesFilledInPlaceAreStillBoundedByTheTotalSize()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            uint height = NativeContract.Ledger.CurrentIndex(snapshotCache);
            snapshotCache.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(height + 1));

            Transaction tx = new()
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = height + 1,
                Attributes = [],
                Signers = [
                    new()
                    {
                        Account = UInt160.Parse("0x0001020304050607080900010203040506070809"),
                        Scopes = WitnessScope.Global
                    }
                ],
                Script = new byte[100_000],
                Witnesses = [new Witness { InvocationScript = new byte[10], VerificationScript = new byte[10] }],
            };

            // Read the size once, as fee estimation does, then replace the witness in the array.
            // Neither script exceeds its own limit, but together they push the transaction
            // over MaxTransactionSize, and the cached size no longer reflects it.
            Assert.IsTrue(tx.Size <= Transaction.MaxTransactionSize);
            tx.Witnesses[0] = new Witness
            {
                InvocationScript = new byte[Witness.MaxInvocationScript],
                VerificationScript = new byte[Witness.MaxVerificationScript]
            };
            // VerifyStateDependent is judged on its own first: callers may invoke it without
            // VerifyStateIndependent, so it must not rely on a size another method refreshed.
            Assert.AreEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));
            Assert.AreEqual(VerifyResult.OverSize, tx.VerifyStateIndependent(TestProtocolSettings.Default));
        }

        [TestMethod]
        public void Transaction_ScriptOverTheLegacyLimit_IsRejectedBeforeIara()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            uint height = NativeContract.Ledger.CurrentIndex(snapshotCache);

            Transaction tx = new()
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = height + 1,
                Attributes = [],
                Signers = [
                    new()
                    {
                        Account = UInt160.Parse("0x0001020304050607080900010203040506070809"),
                        Scopes = WitnessScope.Global
                    }
                ],
                Script = new byte[ushort.MaxValue + 1],
                Witnesses = [new Witness { InvocationScript = new byte[10], VerificationScript = new byte[10] }],
            };

            // Before Iara the script has to stay within the limit an unupgraded node deserializes, even
            // though this transaction was built in memory.
            Assert.AreEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));

            // Exactly at the legacy limit is allowed.
            tx.Script = new byte[ushort.MaxValue];
            Assert.AreNotEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));

            // From Iara the script may be as large as MaxTransactionSize, enough to push a UOV-Is-pkc
            // public key (66,581 bytes) to register it on-chain.
            snapshotCache.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(height + 1));
            tx.Script = new byte[66581];
            Assert.AreNotEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));
            var copy = tx.ToArray().AsSerializable<Transaction>();
            Assert.AreEqual(66581, copy.Script.Length);
        }

        [TestMethod]
        public void Transaction_OverMaxTransactionSize_IsRejectedByStateDependentVerification()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            uint height = NativeContract.Ledger.CurrentIndex(snapshotCache);
            snapshotCache.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(height + 1));

            Transaction tx = new()
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = height + 1,
                Attributes = [],
                Signers = [
                    new()
                    {
                        Account = UInt160.Parse("0x0001020304050607080900010203040506070809"),
                        Scopes = WitnessScope.Global
                    }
                ],
                Script = new byte[66581],
                Witnesses = [new Witness { InvocationScript = new byte[10], VerificationScript = new byte[10] }],
            };

            // Grow the script until the whole transaction is exactly MaxTransactionSize bytes. The script
            // itself stays within its own limit, so only the total size check can reject one byte more.
            int overhead = tx.Size - 66581;
            tx.Script = new byte[Transaction.MaxTransactionSize - overhead];
            Assert.AreEqual(Transaction.MaxTransactionSize, tx.Size);
            Assert.AreNotEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));

            // Callers may invoke VerifyStateDependent without VerifyStateIndependent, so the total size
            // limit has to be enforced here as well.
            tx.Script = new byte[Transaction.MaxTransactionSize - overhead + 1];
            Assert.AreEqual(VerifyResult.OverSize,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));
        }

        [TestMethod]
        public void Transaction_Serialize_Deserialize_Simple()
        {
            // good and simple transaction
            Transaction txSimple = new()
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = 0x01020304,
                Signers = [new() { Account = UInt160.Zero }],
                Attributes = [],
                Script = new[] { (byte)OpCode.PUSH1 },
                Witnesses = [Witness.Empty]
            };

            byte[] sTx = txSimple.ToArray();

            // detailed hexstring info (basic checking)
            Assert.AreEqual("00" + // version
                "04030201" + // nonce
                "00e1f50500000000" + // system fee (1 GAS)
                "0100000000000000" + // network fee (1 datoshi)
                "04030201" + // timelimit
                "01000000000000000000000000000000000000000000" + // empty signer
                "00" + // no attributes
                "0111" + // push1 script
                "010000", sTx.ToHexString()); // empty witnesses

            // try to deserialize
            Transaction tx2 = sTx.AsSerializable<Transaction>();

            Assert.AreEqual(0x00, tx2.Version);
            Assert.AreEqual(0x01020304u, tx2.Nonce);
            Assert.AreEqual(UInt160.Zero, tx2.Sender);
            Assert.AreEqual(0x0000000005f5e100, tx2.SystemFee); // 1 GAS (long)BigInteger.Pow(10, 8)
            Assert.AreEqual(0x0000000000000001, tx2.NetworkFee);
            Assert.AreEqual(0x01020304u, tx2.ValidUntilBlock);
            Assert.AreSequenceEqual(Array.Empty<TransactionAttribute>(), tx2.Attributes);
            Assert.AreSequenceEqual(new Signer[]
            {
                new()
                {
                    Account = UInt160.Zero,
                    AllowedContracts = [],
                    AllowedGroups = [],
                    Rules = [],
                }
            }, tx2.Signers);
            Assert.IsTrue(tx2.Script.SequenceEqual([(byte)OpCode.PUSH1]));
            Assert.IsTrue(tx2.Witnesses[0].InvocationScript.Span.IsEmpty);
            Assert.IsTrue(tx2.Witnesses[0].VerificationScript.Span.IsEmpty);
        }

        [TestMethod]
        public void Deserialize_SingleSignerWithCustomContractsAndNoAttributes()
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            tx.Signers[0].Scopes = WitnessScope.CustomContracts;
            tx.Signers[0].AllowedContracts = [NativeContract.GAS.Hash];

            var bytes = tx.ToArray();
            var decoded = bytes.AsSerializable<Transaction>();

            Assert.HasCount(1, decoded.Signers);
            Assert.AreSequenceEqual(tx.Signers[0].AllowedContracts, decoded.Signers[0].AllowedContracts);
            Assert.IsEmpty(decoded.Attributes);
            Assert.AreSequenceEqual(bytes, decoded.ToArray());
        }

        [TestMethod]
        public void Deserialize_SingleAttribute()
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            tx.Attributes = [new NotValidBefore { Height = 12345 }];

            var bytes = tx.ToArray();
            var decoded = bytes.AsSerializable<Transaction>();

            Assert.HasCount(1, decoded.Attributes);
            Assert.AreEqual(12345u, ((NotValidBefore)decoded.Attributes[0]).Height);
            Assert.AreSequenceEqual(bytes, decoded.ToArray());
        }

        [TestMethod]
        public void Transaction_Serialize_Deserialize_DistinctSigners()
        {
            // the `Signers` must be distinct (regarding account)
            var txDoubleSigners = new Transaction
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = 0x01020304,
                Attributes = [],
                Signers =
                [
                    new()
                    {
                        Account = UInt160.Parse("0x0001020304050607080900010203040506070809"),
                        Scopes = WitnessScope.Global
                    },
                    new()
                    {
                        Account = UInt160.Parse("0x0001020304050607080900010203040506070809"), // same account as above
                        Scopes = WitnessScope.CalledByEntry // different scope, but still, same account (cannot do that)
                    }
                ],
                Script = new[] { (byte)OpCode.PUSH1 },
                Witnesses = [Witness.Empty]
            };

            var sTx = txDoubleSigners.ToArray();

            // no need for detailed hexstring here (see basic tests for it)
            var expected = "000403020100e1f50500000000010000000000000004030201020908070605040302010009080706050403020" +
                "10080090807060504030201000908070605040302010001000111010000";
            Assert.AreEqual(expected, sTx.ToHexString());

            // back to transaction (should fail, due to non-distinct signers)
            Transaction tx2 = null;
            Assert.ThrowsExactly<FormatException>(() => _ = tx2 = sTx.AsSerializable<Transaction>());
            Assert.IsNull(tx2);
        }


        [TestMethod]
        public void Transaction_Serialize_Deserialize_MaxSizeSigners()
        {
            // the `Signers` must respect count
            int maxSigners = 16;

            // --------------------------------------
            // this should pass (respecting max size)
            var signers1 = new Signer[maxSigners];
            for (int i = 0; i < signers1.Length; i++)
            {
                string hex = i.ToString("X4");
                while (hex.Length < 40)
                    hex = hex.Insert(0, "0");
                signers1[i] = new Signer
                {
                    Account = UInt160.Parse(hex),
                    Scopes = WitnessScope.CalledByEntry
                };
            }

            var txSigners1 = new Transaction
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = 0x01020304,
                Attributes = [],
                Signers = signers1, // max + 1 (should fail)
                Script = new[] { (byte)OpCode.PUSH1 },
                Witnesses = [Witness.Empty]
            };

            var sTx1 = txSigners1.ToArray();

            // back to transaction (should fail, due to non-distinct signers)
            Assert.ThrowsExactly<FormatException>(() => _ = sTx1.AsSerializable<Transaction>());

            // ----------------------------
            // this should fail (max + 1)

            var signers = new Signer[maxSigners + 1];
            for (var i = 0; i < maxSigners + 1; i++)
            {
                var hex = i.ToString("X4");
                while (hex.Length < 40)
                    hex = hex.Insert(0, "0");
                signers[i] = new Signer
                {
                    Account = UInt160.Parse(hex)
                };
            }

            var txSigners = new Transaction
            {
                Version = 0x00,
                Nonce = 0x01020304,
                SystemFee = (long)BigInteger.Pow(10, 8), // 1 GAS
                NetworkFee = 0x0000000000000001,
                ValidUntilBlock = 0x01020304,
                Attributes = [],
                Signers = signers, // max + 1 (should fail)
                Script = new[] { (byte)OpCode.PUSH1 },
                Witnesses = [Witness.Empty]
            };

            var sTx2 = txSigners.ToArray();

            // back to transaction (should fail, due to non-distinct signers)
            Transaction tx2 = null;
            Assert.ThrowsExactly<FormatException>(() => _ = tx2 = sTx2.AsSerializable<Transaction>());
            Assert.IsNull(tx2);
        }

        [TestMethod]
        public void FeeIsSignatureContract_TestScope_FeeOnly_Default()
        {
            // None is supposed to be default
            var signer = (Signer)RuntimeHelpers.GetUninitializedObject(typeof(Signer));
            Assert.AreEqual(WitnessScope.None, signer.Scopes);

            var wallet = TestUtils.GenerateTestWallet("", PreHuyaoSettings);
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var acc = wallet.CreateAccount();

            // Fake balance
            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);
            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));
            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            snapshotCache.Commit();

            // Make transaction
            // Manually creating script

            byte[] script;
            using (var sb = new ScriptBuilder())
            {
                // self-transfer of 1e-8 GAS
                BigInteger value = new BigDecimal(BigInteger.One, 8).Value;
                sb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", acc.ScriptHash, acc.ScriptHash, value, null);
                sb.Emit(OpCode.ASSERT);
                script = sb.ToArray();
            }

            // try to use fee only inside the smart contract
            var signers = new[]{
                new Signer()
                {
                    Account = acc.ScriptHash,
                    Scopes =  WitnessScope.None
                }
            };

            Assert.ThrowsExactly<InvalidOperationException>(
                () => _ = wallet.MakeTransaction(snapshotCache, script, acc.ScriptHash, signers));

            // change to global scope
            signers[0].Scopes = WitnessScope.Global;

            var tx = wallet.MakeTransaction(snapshotCache, script, acc.ScriptHash, signers);

            Assert.IsNotNull(tx);

            // ----
            // Sign
            // ----

            var data = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            bool signed = wallet.Sign(data);
            Assert.IsTrue(signed);

            // get witnesses from signed 'data'
            tx.Witnesses = data.GetWitnesses();
            Assert.HasCount(1, tx.Witnesses);

            // Fast check
            Assert.IsTrue(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshotCache, tx.NetworkFee));

            // Check
            long feePerByte = 0;
            long verificationGas = 0;
            foreach (var witness in tx.Witnesses)
            {
                var settings = TestProtocolSettings.Default with
                {
                    Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Gorgon, 1).SetItem(Hardfork.HF_Huyao, uint.MaxValue)
                };
                using ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, tx, snapshotCache,
                    settings: settings, gas: tx.NetworkFee);
                engine.LoadScript(witness.VerificationScript);
                engine.LoadScript(witness.InvocationScript);
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.HasCount(1, engine.ResultStack);
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
                verificationGas += engine.FeeConsumed;
                feePerByte = NativeContract.Policy.GetFeePerByte(snapshotCache);
            }
            // get sizeGas
            var sizeGas = tx.Size * feePerByte;
            // final check on sum: verification_cost + tx_size
            Assert.AreEqual(1228520, verificationGas + sizeGas);
            // final assert
            Assert.AreEqual(tx.NetworkFee, verificationGas + sizeGas);
        }

        [TestMethod]
        public void ToJson()
        {
            _uut.Script = TestUtils.GetByteArray(32, 0x42);
            _uut.SystemFee = 4200000000;
            _uut.Signers = [new() { Account = UInt160.Zero }];
            _uut.Attributes = [];
            _uut.Witnesses = [Witness.Empty];

            JObject jObj = _uut.ToJson(ProtocolSettings.Default);
            Assert.IsNotNull(jObj);
            Assert.AreEqual("0x0ab073429086d9e48fc87386122917989705d1c81fe4a60bf90e2fc228de3146", jObj["hash"].AsString());
            Assert.AreEqual(84, jObj["size"].AsNumber());
            Assert.AreEqual(0, jObj["version"].AsNumber());
            Assert.IsEmpty((JArray)jObj["attributes"]);
            Assert.AreEqual("0", jObj["netfee"].AsString());
            Assert.AreEqual("QiAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA=", jObj["script"].AsString());
            Assert.AreEqual("4200000000", jObj["sysfee"].AsString());
        }

        [TestMethod]
        public void ToJsonPreservesOrderOfTransactionArrays()
        {
            _uut.Signers =
            [
                new Signer { Account = UInt160.Zero },
                new Signer { Account = UInt160.Parse("0x0102030405060708090a0b0c0d0e0f1011121314") }
            ];
            _uut.Attributes = [new HighPriorityAttribute(), new Conflicts { Hash = UInt256.Zero }];
            _uut.Witnesses = [Witness.Empty, new Witness { InvocationScript = new byte[] { 1 }, VerificationScript = new byte[] { 2 } }];

            var json = _uut.ToJson(ProtocolSettings.Default);
            Assert.AreSequenceEqual(_uut.Signers.Select(s => s.ToJson().ToString()), ((JArray)json["signers"]).Select(s => s.ToString()));
            Assert.AreSequenceEqual(_uut.Attributes.Select(a => a.ToJson().ToString()), ((JArray)json["attributes"]).Select(a => a.ToString()));
            Assert.AreSequenceEqual(_uut.Witnesses.Select(w => w.ToJson().ToString()), ((JArray)json["witnesses"]).Select(w => w.ToString()));
        }

        [TestMethod]
        public void Test_GetAttribute()
        {
            var tx = new Transaction
            {
                Attributes = [],
                NetworkFee = 0,
                Nonce = (uint)Environment.TickCount,
                Script = new byte[Transaction.MaxTransactionSize],
                Signers = [new Signer { Account = UInt160.Zero }],
                SystemFee = 0,
                ValidUntilBlock = 0,
                Version = 0,
                Witnesses = [],
            };

            Assert.IsNull(tx.GetAttribute<OracleResponse>());
            Assert.IsNull(tx.GetAttribute<HighPriorityAttribute>());

            tx.Attributes = [new HighPriorityAttribute()];

            Assert.IsNull(tx.GetAttribute<OracleResponse>());
            Assert.IsNotNull(tx.GetAttribute<HighPriorityAttribute>());
            tx.Attributes = [];
            Assert.IsEmpty(tx.GetAttributes<HighPriorityAttribute>());
        }

        [TestMethod]
        public void ScriptHashesAreAnOrderedSnapshot()
        {
            var first = UInt160.Zero;
            var second = UInt160.Parse("0x0102030405060708090a0b0c0d0e0f1011121314");
            _uut.Signers = [new Signer { Account = first }, new Signer { Account = second }];
            var hashes = _uut.GetScriptHashesForVerifying(null);
            _uut.Signers[0].Account = second;
            Assert.AreSequenceEqual(new[] { first, second }, hashes);
            _uut.Signers = [];
            Assert.IsEmpty(_uut.GetScriptHashesForVerifying(null));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Test_Verify_MalformedMultiSigWitness(bool matchingScriptHash)
        {
            using var system = TestBlockchain.GetSystem();
            using var snapshot = system.GetSnapshotCache();
            using var verification = new ScriptBuilder();
            verification.EmitPush(1);
            verification.EmitPush(new byte[33]);
            verification.EmitPush(1);
            verification.EmitSysCall(ApplicationEngine.System_Crypto_CheckMultisig);
            var verificationScript = verification.ToArray();
            var signer = matchingScriptHash
                ? verificationScript.ToScriptHash()
                : new UInt160(Neo.Cryptography.Crypto.Hash160([1, 2, 3]));

            var balance = snapshot.GetAndChange(NativeContract.GAS.CreateStorageKey(20, signer),
                () => new StorageItem(new AccountState()));
            balance.GetInteroperable<AccountState>().Balance = 100_00000000;
            snapshot.Commit();

            using var invocation = new ScriptBuilder();
            invocation.EmitPush(new byte[64]);
            var tx = new Transaction
            {
                Version = 0,
                Nonce = 123456,
                SystemFee = 0,
                NetworkFee = 1_00000000,
                ValidUntilBlock = NativeContract.Ledger.CurrentIndex(snapshot) + 10,
                Signers = [new Signer { Account = signer, Scopes = WitnessScope.Global }],
                Attributes = [],
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Witnesses = [new Witness
                {
                    InvocationScript = invocation.ToArray(),
                    VerificationScript = verificationScript
                }]
            };
            tx = tx.ToArray().AsSerializable<Transaction>();
            Assert.AreEqual(matchingScriptHash, signer == tx.Witnesses[0].ScriptHash);

            // Nonstandard witnesses are deferred to state-dependent verification.
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));
            Assert.AreEqual(VerifyResult.Invalid, tx.Verify(TestProtocolSettings.Default, snapshot, new(), []));
            Assert.AreEqual(VerifyResult.Invalid, system.MemPool.TryAdd(tx, snapshot));
            Assert.AreEqual(0, system.MemPool.VerifiedCount);
        }

        [TestMethod]
        public void Test_VerifyStateIndependent()
        {
            var tx = new Transaction
            {
                Attributes = [],
                NetworkFee = 0,
                Nonce = (uint)Environment.TickCount,
                Script = new byte[Transaction.MaxTransactionSize],
                Signers = [new() { Account = UInt160.Zero }],
                SystemFee = 0,
                ValidUntilBlock = 0,
                Version = 0,
                Witnesses = [Witness.Empty],
            };
            Assert.AreEqual(VerifyResult.OverSize, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            tx.Script = Array.Empty<byte>();
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateIndependent(TestProtocolSettings.Default));

            var walletA = TestUtils.GenerateTestWallet("123");
            var walletB = TestUtils.GenerateTestWallet("123");
            var walletC = TestUtils.GenerateTestWallet("123");
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();

            var a = walletA.CreateAccount();
            var b = walletB.CreateAccount();
            var c = walletC.CreateAccount();

            var multiSignContract = Contract.CreateMultiSigContract(2,
            [
                a.GetKey().PublicKey,
                b.GetKey().PublicKey
            ]);
            var wrongMultisigContract = Contract.CreateMultiSigContract(2,
            [
                a.GetKey().PublicKey,
                c.GetKey().PublicKey
            ]);

            walletA.CreateAccount(multiSignContract, a.GetKey());
            var acc = walletB.CreateAccount(multiSignContract, b.GetKey());

            walletA.CreateAccount(wrongMultisigContract, a.GetKey());
            var wrongAcc = walletC.CreateAccount(wrongMultisigContract, c.GetKey());

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);
            var entry = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));

            entry.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            snapshotCache.Commit();

            // Make transaction

            tx = walletA.MakeTransaction(snapshotCache, [
                new TransferOutput
                {
                    AssetId = NativeContract.GAS.Hash,
                    ScriptHash = acc.ScriptHash,
                    Value = new BigDecimal(BigInteger.One, 8)
                }
            ], acc.ScriptHash);

            // Sign

            var data = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            Assert.IsTrue(walletA.Sign(data));
            Assert.IsTrue(walletB.Sign(data));
            Assert.IsTrue(data.Completed);

            tx.Witnesses = data.GetWitnesses();
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateIndependent(TestProtocolSettings.Default));

            // Replacing a witness bypasses the setter, but a different instance must miss the cache.
            var originalWitness = tx.Witnesses[0];
            var invalidInvocation = originalWitness.InvocationScript.ToArray();
            invalidInvocation[^1] ^= 1;
            tx.Witnesses[0] = new Witness
            {
                InvocationScript = invalidInvocation,
                VerificationScript = originalWitness.VerificationScript
            };
            Assert.AreEqual(VerifyResult.InvalidSignature, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            tx.Witnesses[0] = originalWitness;
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateIndependent(TestProtocolSettings.Default));

            // Different invocation script (contains signatures of A&C whereas originally signatures
            // from A&B are required).
            tx.Signers[0].Account = wrongAcc.ScriptHash; // temporary replace Sender's scripthash to be able to construct A&C signature.
            var wrongData = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            Assert.IsTrue(walletA.Sign(wrongData));
            Assert.IsTrue(walletC.Sign(wrongData));
            Assert.IsTrue(wrongData.Completed);

            tx.Signers[0].Account = acc.ScriptHash; // get back the original value of Sender's scripthash.
            tx.Witnesses[0] = new Witness
            {
                InvocationScript = wrongData.GetWitnesses()[0].InvocationScript.ToArray(),
                VerificationScript = originalWitness.VerificationScript
            };
            tx.InvalidateCaches();
            Assert.AreEqual(VerifyResult.InvalidSignature, tx.VerifyStateIndependent(TestProtocolSettings.Default));
        }

        [TestMethod]
        public void Test_VerifyStateDependent()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var height = NativeContract.Ledger.CurrentIndex(snapshotCache);
            var tx = new Transaction()
            {
                Attributes = [],
                NetworkFee = 55000,
                Nonce = (uint)Environment.TickCount,
                Script = Array.Empty<byte>(),
                Signers = [new Signer() { Account = UInt160.Zero }],
                SystemFee = 0,
                ValidUntilBlock = height + 1,
                Version = 0,
                Witnesses =
                [
                    Witness.Empty,
                    new() { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = new byte[1] }
                ]
            };

            // Fake balance

            var key = NativeContract.GAS.CreateStorageKey(20, tx.Sender);
            var balance = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));
            balance.GetInteroperable<AccountState>().Balance = tx.NetworkFee;
            var conflicts = new List<Transaction>();

            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), conflicts));
            balance.GetInteroperable<AccountState>().Balance = 0;
            tx.SystemFee = 10;
            Assert.AreEqual(VerifyResult.InsufficientFunds, tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), conflicts));

            var walletA = TestUtils.GenerateTestWallet("123");
            var walletB = TestUtils.GenerateTestWallet("123");

            var a = walletA.CreateAccount();
            var b = walletB.CreateAccount();

            var multiSignContract = Contract.CreateMultiSigContract(2,
            [
                a.GetKey().PublicKey,
                b.GetKey().PublicKey
            ]);

            walletA.CreateAccount(multiSignContract, a.GetKey());
            var acc = walletB.CreateAccount(multiSignContract, b.GetKey());

            // Fake balance

            snapshotCache = TestBlockchain.GetTestSnapshotCache();
            key = NativeContract.GAS.CreateStorageKey(20, acc.ScriptHash);
            balance = snapshotCache.GetAndChange(key, () => new StorageItem(new AccountState()));
            balance.GetInteroperable<AccountState>().Balance = 10000 * NativeContract.GAS.Factor;

            // Make transaction

            snapshotCache.Commit();
            tx = walletA.MakeTransaction(snapshotCache, new[]
            {
                    new TransferOutput()
                    {
                         AssetId = NativeContract.GAS.Hash,
                         ScriptHash = acc.ScriptHash,
                         Value = new BigDecimal(BigInteger.One,8)
                    }
            }, acc.ScriptHash);

            // Sign

            var data = new ContractParametersContext(snapshotCache, tx, TestProtocolSettings.Default.Network);
            Assert.IsTrue(walletA.Sign(data));
            Assert.IsTrue(walletB.Sign(data));
            Assert.IsTrue(data.Completed);

            tx.Witnesses = data.GetWitnesses();
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(TestProtocolSettings.Default, snapshotCache, new(), []));
        }

        [TestMethod]
        public void Test_VerifyStateDependent_LimitsUncachedWitnessToRemainingNetworkFee()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var verificationScript = new byte[] { (byte)OpCode.PUSH1 };
            var account = verificationScript.ToScriptHash();
            var tx = new Transaction
            {
                Attributes = [],
                NetworkFee = 0,
                Nonce = 1,
                Script = new byte[] { (byte)OpCode.PUSH1 },
                Signers = [new Signer { Account = account }],
                SystemFee = 0,
                ValidUntilBlock = NativeContract.Ledger.CurrentIndex(snapshot) + 1,
                Version = 0,
                Witnesses = [new Witness { VerificationScript = verificationScript }]
            };
            tx.NetworkFee = tx.Size * NativeContract.Policy.GetFeePerByte(snapshot);
            var balance = snapshot.GetAndChange(NativeContract.GAS.CreateStorageKey(20, account),
                () => new StorageItem(new AccountState()));
            balance.GetInteroperable<AccountState>().Balance = tx.NetworkFee;

            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateIndependent(TestProtocolSettings.Default));
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));
        }

        [TestMethod]
        public void Iara_RejectsBlockedTransactionScript()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var height = NativeContract.Ledger.CurrentIndex(snapshot);
            var wallet = TestUtils.GenerateTestWallet("123");
            var account = wallet.CreateAccount();
            snapshot.Add(NativeContract.GAS.CreateStorageKey(20, account.ScriptHash),
                new StorageItem(new AccountState { Balance = 10 * NativeContract.GAS.Factor }));
            var tx = TestUtils.CreateValidTx(snapshot, wallet, account);

            var blockedKey = NativeContract.Policy.CreateStorageKey(15, tx.Script.ToScriptHash());
            snapshot.Add(blockedKey, new StorageItem([1]));
            Assert.AreEqual(VerifyResult.Succeed,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));

            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(height + 1));
            Assert.AreEqual(VerifyResult.PolicyFail,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));

            snapshot.Delete(blockedKey);
            Assert.AreEqual(VerifyResult.Succeed,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));
        }

        [TestMethod]
        public void Iara_RejectsSystemFeeAboveUInt64GasLimit()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var height = NativeContract.Ledger.CurrentIndex(snapshot);
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            tx.SystemFee = ApplicationEngine.MaxGas + 1;
            tx.ValidUntilBlock = height + 1;

            Assert.AreEqual(VerifyResult.InsufficientFunds,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));

            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(height + 1));
            Assert.AreEqual(VerifyResult.Invalid,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));

            tx.SystemFee = ApplicationEngine.MaxGas;
            Assert.AreEqual(VerifyResult.InsufficientFunds,
                tx.VerifyStateDependent(TestProtocolSettings.Default, snapshot, new(), []));
        }

        [TestMethod]
        public void Test_VerifyStateInDependent_Multi()
        {
            var txData = Convert.FromBase64String("AHXd31W0NlsAAAAAAJRGawAAAAAA3g8CAAGSs5x3qmDym1fBc87ZF/F/0yGm6wEAX" +
                "wsDAOQLVAIAAAAMFLqZBJj+L0XZPXNHHM9MBfCza5HnDBSSs5x3qmDym1fBc87ZF/F/0yGm6xTAHwwIdHJhbnNmZXIMFM924ovQ" +
                "BixKR47jVWEBExnzz6TSQWJ9W1I5Af1KAQxAnZvOQOCdkM+j22dS5SdEncZVYVVi1F26MhheNzNImTD4Ekw5kFR6Fojs7gD57Bd" +
                "euo8tLS1UXpzflmKcQ3pniAxAYvGgxtokrk6PVdduxCBwVbdfie+ZxiaDsjK0FYregl24cDr2v5cTLHrURVfJJ1is+4G6Jaer7n" +
                "B1JrDrw+Qt6QxATA5GdR4rKFPPPQQ24+42OP2tz0HylG1LlANiOtIdag3ZPkUfZiBfEGoOteRD1O0UnMdJP4Su7PFhDuCdHu4Ml" +
                "wxAuGFEk2m/rdruleBGYz8DIzExJtwb/TsFxZdHxo4VV8ktv2Nh71Fwhg2bhW2tq8hV6RK2GFXNAU72KAgf/Qv6BQxA0j3srkwY" +
                "333KvGNtw7ZvSG8X36Tqu000CEtDx4SMOt8qhVYGMr9PClsUVcYFHdrJaodilx8ewXDHNIq+OnS7SfwVDCEDAJt1QOEPJWLl/Y+" +
                "snq7CUWaliybkEjSP9ahpJ7+sIqIMIQMCBenO+upaHfxYCvIMjVqiRouwFI8aXkYF/GIsgOYEugwhAhS68M7qOmbxfn4eg56iX9" +
                "i+1s2C5rtuaCUBiQZfRP8BDCECPpsy6om5TQZuZJsST9UOOW7pE2no4qauGxHBcNAiJW0MIQNAjc1BY5b2R4OsWH6h4Vk8V9n+q" +
                "IDIpqGSDpKiWUd4BgwhAqeDS+mzLimB0VfLW706y0LP0R6lw7ECJNekTpjFkQ8bDCECuixw9ZlvNXpDGYcFhZ+uLP6hPhFyligA" +
                "dys9WIqdSr0XQZ7Q3Do=");

            var tx = (Transaction)RuntimeHelpers.GetUninitializedObject(typeof(Transaction));
            MemoryReader reader = new(txData);
            ((ISerializable)tx).Deserialize(ref reader);

            var settings = ProtocolSettings.Default with { Network = 844378958 };
            var result = tx.VerifyStateIndependent(settings);
            Assert.AreEqual(VerifyResult.Succeed, result);
        }

        [TestMethod]
        [DoNotParallelize]
        public void TestToJsonFeesInvariantAcrossCultures()
        {
            var tx = TestUtils.GetTransaction(UInt160.Zero);
            tx.SystemFee = -12345;
            tx.NetworkFee = -67890;
            var original = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                foreach (var cultureName in new[] { "sv-SE", "ar-SA", "fa-IR", "he-IL" })
                {
                    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(cultureName);
                    var json = tx.ToJson(TestProtocolSettings.Default);
                    Assert.AreEqual("-12345", json["sysfee"]!.GetString(), $"sysfee mismatch under {cultureName}");
                    Assert.AreEqual("-67890", json["netfee"]!.GetString(), $"netfee mismatch under {cultureName}");
                }
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = original;
            }
        }
    }
}
