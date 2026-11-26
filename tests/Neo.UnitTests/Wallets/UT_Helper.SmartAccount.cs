// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Helper.SmartAccount.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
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
using Neo.Wallets.NEP6;
using System;

namespace Neo.UnitTests.Wallets
{
    [TestClass]
    public class UT_Helper_SmartAccount
    {
        private static ProtocolSettings Settings => TestProtocolSettings.Default with
        {
            Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_SmartAccountV1, 0)
        };

        private static Transaction Transaction(params byte[][] verificationScripts) => new()
        {
            Version = 0,
            Nonce = 1,
            Script = new byte[] { (byte)OpCode.RET },
            Signers = System.Array.ConvertAll(verificationScripts, script => new Signer
            {
                Account = script.ToScriptHash(),
                Scopes = WitnessScope.None
            }),
            Attributes = [],
            ValidUntilBlock = 100,
            Witnesses = System.Array.ConvertAll(verificationScripts, script => new Witness
            {
                InvocationScript = ReadOnlyMemory<byte>.Empty,
                VerificationScript = script
            })
        };

        /// <summary> A deployed contract is the simplest custom witness: it is neither a standard signature nor a
        /// deployed-contract witness with an empty verification script, so it has to be executed and sized. </summary>
        private static byte[] ContractWitness(DataCache snapshot)
        {
            var contract = TestUtils.GetContract(new byte[] { (byte)OpCode.PUSHT, (byte)OpCode.RET },
                TestUtils.CreateManifest("value", ContractParameterType.Boolean));
            if (NativeContract.ContractManagement.GetContract(snapshot, contract.Hash) is null) snapshot.AddContract(contract.Hash, contract);
            using var script = new ScriptBuilder();
            script.Emit(OpCode.NEWARRAY0).EmitPush(CallFlags.ReadOnly).EmitPush("value")
                .EmitPush(contract.Hash).EmitSysCall(ApplicationEngine.System_Contract_Call);
            return script.ToArray();
        }

        private static long ByteFee(DataCache snapshot, Transaction transaction) =>
            transaction.Size * NativeContract.Policy.GetFeePerByte(snapshot);

        [TestMethod]
        public void CustomWitnessIncludesExactBytesAndVerificationExecution()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var transaction = Transaction(new byte[] { (byte)OpCode.PUSHT, (byte)OpCode.RET });
            Assert.IsTrue(transaction.VerifyWitness(Settings, snapshot, transaction.Sender, transaction.Witnesses[0],
                Neo.SmartContract.Helper.MaxVerificationGas, out long consumed));
            long quoted = transaction.CalculateNetworkFee(snapshot, Settings);
            Assert.AreEqual(ByteFee(snapshot, transaction) + consumed, quoted);
        }

        [TestMethod]
        public void ContractWitnessIsQuotedUnderThePlatformVerificationCap()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var transaction = Transaction(ContractWitness(snapshot));
            long quoted = transaction.CalculateNetworkFee(snapshot, Settings);
            long verificationFee = quoted - ByteFee(snapshot, transaction);
            Assert.IsLessThan(Neo.SmartContract.Helper.MaxVerificationGas, verificationFee);
            Assert.IsTrue(transaction.VerifyWitnesses(Settings, snapshot, Neo.SmartContract.Helper.MaxVerificationGas));
            Assert.IsTrue(transaction.VerifyWitnesses(Settings, snapshot, verificationFee), "The fee quote must admit the exact witness.");
            Assert.IsFalse(transaction.VerifyWitnesses(Settings, snapshot, verificationFee - 1));
        }

        [TestMethod]
        public void InvalidCustomWitnessDoesNotReturnSuccessfulQuote()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            foreach (var script in new byte[][] {
                [(byte)OpCode.PUSHF, (byte)OpCode.RET], [(byte)OpCode.ABORT],
                [(byte)OpCode.PUSHT, (byte)OpCode.PUSHT, (byte)OpCode.RET], [(byte)OpCode.SYSCALL] })
            {
                var transaction = Transaction(script);
                Assert.Throws<ArgumentException>(() => transaction.CalculateNetworkFee(snapshot, Settings));
            }
            var mismatched = Transaction(new byte[] { (byte)OpCode.PUSHT, (byte)OpCode.RET });
            mismatched.Signers[0].Account = UInt160.Zero;
            Assert.Throws<ArgumentException>(() => mismatched.CalculateNetworkFee(snapshot, Settings));
            var extraWitness = Transaction(new byte[] { (byte)OpCode.PUSHT, (byte)OpCode.RET });
            extraWitness.Witnesses = [extraWitness.Witnesses[0], extraWitness.Witnesses[0]];
            Assert.Throws<ArgumentException>(() => extraWitness.CalculateNetworkFee(snapshot, Settings));
        }

        [TestMethod]
        [DataRow(OpCode.PUSH1)]
        [DataRow(OpCode.NEWARRAY0)]
        public void CustomWitnessUsesTheSameBooleanConversionAsConsensus(OpCode value)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var transaction = Transaction(new byte[] { (byte)value, (byte)OpCode.RET });
            long quoted = transaction.CalculateNetworkFee(snapshot, Settings);
            Assert.IsTrue(transaction.VerifyWitnesses(Settings, snapshot, quoted - ByteFee(snapshot, transaction)));
        }

        /// <summary> A witness that burns the given amount of GAS, and so costs its own opcode fee plus that amount. </summary>
        private static byte[] BurningWitness(long datoshi)
        {
            using var script = new ScriptBuilder();
            script.EmitPush(datoshi).EmitSysCall(ApplicationEngine.System_Runtime_BurnGas).Emit(OpCode.PUSHT);
            return script.ToArray();
        }

        [TestMethod]
        public void WalletQuoteGivesAWitnessNoMoreThanTheNodeWill()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            long cap = Neo.SmartContract.Helper.MaxVerificationGas;
            // The opcode fee of the witness: its total under the cap less the placeholder it burns.
            var probe = Transaction(BurningWitness(100_000_000));
            Assert.IsTrue(probe.VerifyWitness(Settings, snapshot, probe.Sender, probe.Witnesses[0], cap, out long total));
            long opcodeFee = total - 100_000_000;
            // The node (Transaction.VerifyStateDependent) hands one witness the network fee less the byte fee,
            // capped: the most this witness can burn is the cap less the byte fee less its own opcode fee.
            long byteFee = ByteFee(snapshot, probe);
            var boundary = Transaction(BurningWitness(cap - byteFee - opcodeFee));
            Assert.AreEqual(probe.Size, boundary.Size);
            Assert.AreEqual(ByteFee(snapshot, boundary), byteFee);
            long quoted = boundary.CalculateNetworkFee(snapshot, Settings);
            Assert.AreEqual(cap, quoted);
            // On the node's own path the quote admits the witness: the cap as network fee, the byte fee taken, the
            // witness gets exactly what it burns.
            boundary.NetworkFee = quoted;
            Assert.AreEqual(VerifyResult.Succeed, boundary.VerifyStateDependent(Settings, snapshot, null, System.Array.Empty<Transaction>()));
            Assert.IsFalse(boundary.VerifyWitnesses(Settings, snapshot, cap - byteFee - 1));
            // One datoshi more is past what any network fee up to the cap can give it on chain. The wallet must refuse
            // to quote it rather than return a fee the witness would FAULT on.
            var past = Transaction(BurningWitness(cap - byteFee - opcodeFee + 1));
            Assert.Throws<ArgumentException>(() => past.CalculateNetworkFee(snapshot, Settings));
            past.NetworkFee = cap;
            Assert.AreNotEqual(VerifyResult.Succeed, past.VerifyStateDependent(Settings, snapshot, null, System.Array.Empty<Transaction>()));
        }

        [TestMethod]
        public void WalletChargesTheConsumedSystemFeeOnly()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            // This is an in-memory test wallet; no file is saved and no transaction is broadcast.
            var wallet = new NEP6Wallet(null, "test-only", Settings);
            byte[] secret = new byte[32]; secret[^1] = 4;
            var account = wallet.CreateAccount(secret);
            var balance = snapshot.GetAndChange(NativeContract.GAS.CreateStorageKey(20, account.ScriptHash),
                () => new StorageItem(new AccountState()));
            balance.GetInteroperable<AccountState>().Balance = 1_000_000_000;
            var transaction = wallet.MakeTransaction(snapshot, ContractWitness(snapshot), account.ScriptHash, maxGas: 1_000_000_000);
            // The system fee is the GAS the script consumed, with no per-call budget margin on top.
            using var replay = ApplicationEngine.Run(transaction.Script, snapshot.CloneCache(), transaction,
                settings: Settings, gas: ApplicationEngine.TestModeGas);
            Assert.AreEqual(VMState.HALT, replay.State, replay.FaultException?.ToString());
            Assert.AreEqual(replay.FeeConsumed, transaction.SystemFee);
            Assert.IsTrue(replay.ResultStack.Peek().GetBoolean());
        }

        [TestMethod]
        public void WalletRejectsCombinedFeeOverflowEvenWhenTheAccountHasEnoughGAS()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var wallet = new NEP6Wallet(null, "test-only", Settings);
            byte[] secret = new byte[32]; secret[^1] = 5;
            var account = wallet.CreateAccount(secret);
            var balance = snapshot.GetAndChange(NativeContract.GAS.CreateStorageKey(20, account.ScriptHash),
                () => new StorageItem(new AccountState()));
            balance.GetInteroperable<AccountState>().Balance = (System.Numerics.BigInteger)long.MaxValue * 2;
            // The script burns all but a fraction of the representable system fee, so the network fee pushes the
            // combined fee past the protocol limit although the account could pay both.
            using var script = new ScriptBuilder();
            script.EmitPush(long.MaxValue - 100_000).EmitSysCall(ApplicationEngine.System_Runtime_BurnGas);
            var error = Assert.Throws<InvalidOperationException>(() => wallet.MakeTransaction(snapshot,
                script.ToArray(), account.ScriptHash, maxGas: long.MaxValue));
            Assert.Contains("combined transaction fees", error.Message);
        }

        [TestMethod]
        public void StandardSponsorSignsFeesAndExactCustomWitnessTransaction()
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var privateKey = new byte[32]; privateKey[^1] = 1;
            var key = new KeyPair(privateKey);
            var transaction = Transaction(Contract.CreateSignatureRedeemScript(key.PublicKey), ContractWitness(snapshot));
            using (var placeholder = new ScriptBuilder())
                transaction.Witnesses[0].InvocationScript = placeholder.EmitPush(new byte[64]).ToArray();
            transaction.NetworkFee = transaction.CalculateNetworkFee(snapshot, Settings);
            using (var invocation = new ScriptBuilder())
                transaction.Witnesses[0].InvocationScript = invocation.EmitPush(transaction.Sign(key, Settings.Network)).ToArray();
            Assert.AreEqual(VerifyResult.Succeed, transaction.VerifyStateIndependent(Settings));
            Assert.IsTrue(transaction.VerifyWitnesses(Settings, snapshot, transaction.NetworkFee - ByteFee(snapshot, transaction)));
            transaction.NetworkFee++;
            Assert.AreEqual(VerifyResult.InvalidSignature, transaction.VerifyStateIndependent(Settings));
        }
    }
}
