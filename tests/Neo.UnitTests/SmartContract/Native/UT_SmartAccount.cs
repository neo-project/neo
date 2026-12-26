// Copyright (C) 2015-2026 The Neo Project.
//
// UT_SmartAccount.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.UnitTests.Cryptography;
using Neo.VM;
using Neo.Wallets;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Pqc.Crypto.Falcon;
using Org.BouncyCastle.Security;
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using ECCurve = Neo.Cryptography.ECC.ECCurve;

namespace Neo.UnitTests.SmartContract.Native
{
    [TestClass]
    public class UT_SmartAccount
    {
        private const long Gas = 1_0000_0000L;

        private static Block BlockAt(uint index) => new()
        {
            Header = new Header
            {
                Index = index,
                PrevHash = UInt256.Zero,
                MerkleRoot = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Witness = Witness.Empty
            },
            Transactions = []
        };

        private static DataCache CreateIaraActivatedSnapshot(uint iaraHeight = 1)
        {
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var settings = TestProtocolSettings.Default;
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(iaraHeight));

            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
            using var engine = ApplicationEngine.Create(TriggerType.OnPersist, null, snapshot, BlockAt(iaraHeight), settings);
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            return snapshot;
        }

        private static void MintGas(DataCache snapshot, UInt160 account, long amount)
        {
            var key = new KeyBuilder(NativeContract.GAS.Id, 20).Add(account);
            var item = snapshot.GetAndChange(key, () => new StorageItem(new AccountState()));
            var state = item.GetInteroperable<AccountState>();
            state.Balance += amount;
            var supplyKey = new KeyBuilder(NativeContract.GAS.Id, 11);
            var supply = snapshot.GetAndChange(supplyKey, () => new StorageItem(BigInteger.Zero));
            supply.Set((BigInteger)supply + amount);
        }

        private static (byte[] PublicKey, AsymmetricKeyParameter PrivateKey) CreateFalconKeyPair(string seedTag)
        {
            var random = SecureRandom.GetInstance("SHA256PRNG", false);
            random.SetSeed(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seedTag)));
            var gen = new FalconKeyPairGenerator();
            gen.Init(new FalconKeyGenerationParameters(random, FalconParameters.falcon_1024));
            var pair = gen.GenerateKeyPair();
            byte[] pk = [0x0a, .. ((FalconPublicKeyParameters)pair.Public).GetEncoded()];
            return (pk, pair.Private);
        }

        private static byte[] SignFalconPadded(AsymmetricKeyParameter privateKey, byte[] digest, string nonceTag)
        {
            var random = SecureRandom.GetInstance("SHA256PRNG", false);
            random.SetSeed(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(nonceTag)));
            var signer = new FalconSigner();
            signer.Init(true, new ParametersWithRandom(privateKey, random));
            for (int i = 0; i < 16; i++)
            {
                var sig = signer.GenerateSignature(digest);
                if (sig.Length <= SmartAccountTemplates.Falcon1024SignatureSize)
                {
                    Array.Resize(ref sig, SmartAccountTemplates.Falcon1024SignatureSize);
                    return sig;
                }
            }
            throw new CryptographicException("Unable to generate Falcon padded signature within 1280 bytes.");
        }

        private static Transaction BuildProxyTx(UInt160 proxyAddress, UInt160 accountId, byte[] script,
            Func<byte[], byte[]> signDigest, ulong version, long sysFee = 5 * Gas, long netFee = Gas, uint validUntil = 100)
        {
            var tx = new Transaction
            {
                Version = 0,
                Nonce = 1,
                SystemFee = sysFee,
                NetworkFee = netFee,
                ValidUntilBlock = validUntil,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = script,
                Witnesses = []
            };
            byte[] digest = SmartAccountProtocol.ComputeSigningDigest(
                TestProtocolSettings.Default.Network,
                NativeContract.SmartAccount.Hash,
                accountId,
                version,
                tx.Hash.GetSpan());
            byte[] proof = signDigest(digest);
            tx.Witnesses =
            [
                new Witness
                {
                    InvocationScript = SmartAccountProtocol.EncodeDataPush(proof),
                    VerificationScript = SmartAccountProtocol.CreateProxyScript(accountId)
                }
            ];
            return tx;
        }

        private static ApplicationEngine ExecuteTx(DataCache snapshot, Transaction tx, uint blockIndex)
        {
            var settings = TestProtocolSettings.Default;
            var engine = ApplicationEngine.Create(TriggerType.Application, tx, snapshot, BlockAt(blockIndex), settings, tx.SystemFee);
            engine.LoadScript(tx.Script);
            engine.Execute();
            return engine;
        }

        [TestMethod]
        public void IaraActivatesSmartAccountWithPinnedHashAndAbi()
        {
            const uint height = 10;
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            Assert.AreEqual(SmartAccountProtocol.CoreHash, NativeContract.SmartAccount.Hash);
            Assert.AreEqual(-13, NativeContract.SmartAccount.Id);

            // Not deployed before HF_Iara.
            Assert.IsNull(NativeContract.ContractManagement.GetContract(snapshot, NativeContract.SmartAccount.Hash));
            Assert.IsFalse(SmartAccount.ProxyServiceReady(settings, snapshot, height));

            // Schedule HF_Iara at height and run OnPersist at height - 1: still absent.
            snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(height));
            using (var script = new ScriptBuilder())
            using (var engine = ApplicationEngine.Create(TriggerType.OnPersist, null, snapshot, BlockAt(height - 1), settings))
            {
                script.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
                engine.LoadScript(script.ToArray());
                Assert.AreEqual(VMState.HALT, engine.Execute());
            }
            Assert.IsNull(NativeContract.ContractManagement.GetContract(snapshot, NativeContract.SmartAccount.Hash));

            // Run OnPersist at height: SmartAccount is deployed with 7 methods and 2 events.
            using (var script = new ScriptBuilder())
            using (var engine = ApplicationEngine.Create(TriggerType.OnPersist, null, snapshot, BlockAt(height), settings))
            {
                script.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
                engine.LoadScript(script.ToArray());
                Assert.AreEqual(VMState.HALT, engine.Execute());
            }

            var state = NativeContract.ContractManagement.GetContract(snapshot, NativeContract.SmartAccount.Hash);
            Assert.IsNotNull(state);
            Assert.IsTrue(SmartAccount.ProxyServiceReady(settings, snapshot, height + 1));

            var methodNames = state.Manifest.Abi.Methods.Select(m => m.Name).ToArray();
            Assert.AreSequenceEqual(
                new[]
                {
                    "createAccount",
                    "getAccountAddress",
                    "getAccountVersion",
                    "getSigningDigest",
                    "getVerificationScript",
                    "updateVerificationScript",
                    "verify"
                },
                methodNames);
            var eventNames = state.Manifest.Abi.Events.Select(e => e.Name).ToArray();
            Assert.AreSequenceEqual(
                new[] { "AccountCreated", "VerificationScriptUpdated" },
                eventNames);
        }

        [TestMethod]
        public void ProxyScriptAndPrefixParsingEnforceCanonicalEncodings()
        {
            var kp = new KeyPair(SHA256.HashData("sa-canonical-encoding"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccountProtocol.GetAccountId(controller);
            Assert.AreEqual(controller.ToScriptHash(), accountId);

            byte[] proxy = SmartAccountProtocol.CreateProxyScript(accountId);
            Assert.HasCount(SmartAccountProtocol.ProxyScriptLength, proxy);
            Assert.IsTrue(SmartAccountProtocol.IsProxyVerificationScript(proxy, out UInt160 parsed));
            Assert.AreEqual(accountId, parsed);
            Assert.AreEqual(proxy.ToScriptHash(), SmartAccountProtocol.GetAccountAddress(accountId));

            // Mutating any byte or zeroing accountId breaks proxy recognition.
            byte[] badProxy = (byte[])proxy.Clone();
            badProxy[^1] ^= 1;
            Assert.IsFalse(SmartAccountProtocol.IsProxyVerificationScript(badProxy, out _));
            byte[] zeroIdProxy = (byte[])proxy.Clone();
            zeroIdProxy.AsSpan(2, 20).Clear();
            Assert.IsFalse(SmartAccountProtocol.IsProxyVerificationScript(zeroIdProxy, out _));

            // Minimal push check: PUSHDATA2 for a 10-byte payload must be rejected.
            byte[] nonMinimal = [0x0d, 0x0a, 0x00, .. new byte[10]];
            Assert.IsFalse(SmartAccountProtocol.TryReadSingleDataPush(nonMinimal, Witness.MaxInvocationScript, out _));

            // Canonical createAccount prefix with trailing bytes parses the exact initial script.
            byte[] opening = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller, [(byte)OpCode.NOP]);
            Assert.IsTrue(SmartAccountProtocol.TryReadCreateAccountPrefix(opening, out ReadOnlyMemory<byte> extracted));
            Assert.IsTrue(controller.AsSpan().SequenceEqual(extracted.Span));
        }

        [TestMethod]
        public void FalconPadded1024AtomicOpenPayAndRotate()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var (pk1, sk1) = CreateFalconKeyPair("falcon-sa-v1");
            var (pk2, sk2) = CreateFalconKeyPair("falcon-sa-v2");
            byte[] controllerV1 = SmartAccountTemplates.CreateFalcon1024ControllerScript(pk1);
            byte[] controllerV2 = SmartAccountTemplates.CreateFalcon1024ControllerScript(pk2);

            UInt160 accountId = SmartAccountProtocol.GetAccountId(controllerV1);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            UInt160 recipient = UInt160.Parse("0x0102030405060708090a0b0c0d0e0f1011121314");

            // Fund the permanent address offline before the account exists on-chain.
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // 1. Atomic open-and-pay: createAccount(controllerV1) + GAS.transfer(proxyAddress, recipient, 2 GAS).
            using var trailing = new ScriptBuilder();
            trailing.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", proxyAddress, recipient, (BigInteger)(2 * Gas), null);
            trailing.Emit(OpCode.ASSERT);
            byte[] openAndPayScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(controllerV1, trailing.ToArray());

            var openTx = BuildProxyTx(proxyAddress, accountId, openAndPayScript,
                d => SignFalconPadded(sk1, d, "falcon-open-nonce"), version: 0);
            Assert.AreEqual(VerifyResult.Succeed, openTx.VerifyStateDependent(settings, snapshot, new(), []));
            Assert.IsTrue(openTx.VerifyWitnesses(settings, snapshot, openTx.NetworkFee));

            using (var engine = ExecuteTx(snapshot, openTx, 2))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsTrue(engine.Notifications.Any(n => n.ScriptHash == NativeContract.SmartAccount.Hash && n.EventName == "AccountCreated"));
            }
            Assert.AreEqual((BigInteger)(2 * Gas), NativeContract.GAS.BalanceOf(snapshot, recipient));

            // 2. Subsequent payment at version 1 uses only the 60 B proxy script and 1,280 B Falcon signature.
            using var payScript = new ScriptBuilder();
            payScript.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", proxyAddress, recipient, (BigInteger)(3 * Gas), null);
            payScript.Emit(OpCode.ASSERT);

            var payTx = BuildProxyTx(proxyAddress, accountId, payScript.ToArray(),
                d => SignFalconPadded(sk1, d, "falcon-pay-v1"), version: 1);
            Assert.AreEqual(VerifyResult.Succeed, payTx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot, payTx, 3))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
            Assert.AreEqual((BigInteger)(5 * Gas), NativeContract.GAS.BalanceOf(snapshot, recipient));

            // 3. Rotate controller script from Falcon v1 to Falcon v2; receiving address remains identical.
            using var rotateScript = new ScriptBuilder();
            rotateScript.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, controllerV2);

            var rotateTx = BuildProxyTx(proxyAddress, accountId, rotateScript.ToArray(),
                d => SignFalconPadded(sk1, d, "falcon-rotate-v1"), version: 1);
            Assert.AreEqual(VerifyResult.Succeed, rotateTx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot, rotateTx, 4))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsTrue(engine.Notifications.Any(n => n.ScriptHash == NativeContract.SmartAccount.Hash && n.EventName == "VerificationScriptUpdated"));
            }

            // Old Falcon v1 key must now fail at both version 1 and version 2.
            var staleTx = BuildProxyTx(proxyAddress, accountId, payScript.ToArray(),
                d => SignFalconPadded(sk1, d, "falcon-stale"), version: 2);
            Assert.AreEqual(VerifyResult.Invalid, staleTx.VerifyStateDependent(settings, snapshot, new(), []));

            // New Falcon v2 key succeeds at version 2 under the exact same permanent proxyAddress.
            var payV2Tx = BuildProxyTx(proxyAddress, accountId, payScript.ToArray(),
                d => SignFalconPadded(sk2, d, "falcon-pay-v2"), version: 2);
            Assert.AreEqual(VerifyResult.Succeed, payV2Tx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot, payV2Tx, 5))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
            Assert.AreEqual((BigInteger)(8 * Gas), NativeContract.GAS.BalanceOf(snapshot, recipient));
        }

        [TestMethod]
        public void UovIsPkc66KBControllerScriptOpensWithinIaraLimits()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            byte[] uovPk = Convert.FromBase64String(PostQuantumOfficialKat.KatPublicKey);
            byte[] uovDigest = Convert.FromHexString(PostQuantumOfficialKat.KatDigest);
            byte[] uovSig = Convert.FromHexString(PostQuantumOfficialKat.KatSignature);

            // Standard UOV controller template exceeds the 64 KiB legacy limit and fits the 96 KiB Iara ceiling.
            byte[] pureUovController = SmartAccountTemplates.CreateUovIsPkcControllerScript(uovPk);
            Assert.IsGreaterThan(ApplicationEngine.MaxStorageValueSize, pureUovController.Length);
            Assert.IsLessThanOrEqualTo(ApplicationEngine.MaxStorageValueSizeFromIara, pureUovController.Length);
            Assert.IsTrue(SmartAccountProtocol.IsValidControllerScript(pureUovController));

            // Embed the full 66,576 B UOV public key in a controller script that invokes CryptoLib.verifyWithUovIsPkc
            // on the official KAT vector (proof = 96-byte UOV signature).
            using var sb = new ScriptBuilder();
            // Entry stack: [proof(96 B)]
            sb.EmitRaw(SmartAccountProtocol.EncodeDataPush(uovPk)); // [proof, uovPk]
            sb.EmitPush(uovDigest);                                 // [proof, uovPk, uovDigest]
            sb.EmitPush(3);
            sb.Emit(OpCode.PACK);                                   // [[uovDigest, uovPk, proof]]
            sb.EmitPush((byte)CallFlags.ReadOnly);
            sb.EmitPush("verifyWithUovIsPkc");
            sb.EmitPush(NativeContract.CryptoLib.Hash.GetSpan());
            sb.EmitSysCall(ApplicationEngine.System_Contract_Call);
            byte[] uovController = sb.ToArray();
            Assert.IsGreaterThan(ApplicationEngine.MaxStorageValueSize, uovController.Length);

            UInt160 accountId = SmartAccountProtocol.GetAccountId(uovController);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 100 * Gas);

            byte[] openScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(uovController);
            var openTx = BuildProxyTx(proxyAddress, accountId, openScript, _ => uovSig, version: 0, sysFee: 80 * Gas, netFee: 2 * Gas);
            Assert.IsLessThanOrEqualTo(Transaction.MaxTransactionSize, openTx.Size);
            Assert.AreEqual(VerifyResult.Succeed, openTx.VerifyStateDependent(settings, snapshot, new(), []));

            using (var engine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());

            // Subsequent transaction carries only the 96-byte UOV signature + 60-byte proxy script (< 200 B total witness).
            var spendTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], _ => uovSig, version: 1, sysFee: Gas, netFee: Gas);
            Assert.IsLessThan(200, spendTx.Witnesses[0].Size);
            Assert.AreEqual(VerifyResult.Succeed, spendTx.VerifyStateDependent(settings, snapshot, new(), []));
        }

        [TestMethod]
        public void HeterogeneousPostQuantumThresholdControllerWorks()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var (falconPk, falconSk) = CreateFalconKeyPair("threshold-falcon");
            byte[] r1Priv = SHA256.HashData("threshold-r1"u8);
            byte[] k1Priv = SHA256.HashData("threshold-k1"u8);
            byte[] r1Pub = (ECCurve.Secp256r1.G * r1Priv).EncodePoint(true);
            byte[] k1Pub = (ECCurve.Secp256k1.G * k1Priv).EncodePoint(true);

            byte[] controller = SmartAccountTemplates.CreateThresholdControllerScript(2,
            [
                new("verifyWithFalconPadded1024", falconPk, SmartAccountTemplates.Falcon1024SignatureSize),
                new("verifyWithECDsa", r1Pub, 64, NamedCurveHash.secp256r1SHA256),
                new("verifyWithECDsa", k1Pub, 64, NamedCurveHash.secp256k1SHA256)
            ]);
            UInt160 accountId = SmartAccountProtocol.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            byte[] SignMask(byte[] digest, ushort mask)
            {
                byte[] header = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(header, mask);
                byte[] proof = header;
                if ((mask & 1) != 0)
                    proof = [.. proof, .. SignFalconPadded(falconSk, digest, $"th-{mask}")];
                if ((mask & 2) != 0)
                    proof = [.. proof, .. Crypto.Sign(digest, r1Priv, ECCurve.Secp256r1)];
                if ((mask & 4) != 0)
                    proof = [.. proof, .. Crypto.Sign(digest, k1Priv, ECCurve.Secp256k1)];
                return proof;
            }

            // Open with Falcon + secp256r1 (mask = 0b011).
            byte[] openScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller);
            var openTx = BuildProxyTx(proxyAddress, accountId, openScript, d => SignMask(d, 0b011), version: 0);
            Assert.AreEqual(VerifyResult.Succeed, openTx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());

            // Subsequent tx succeeds with Falcon + secp256k1 (mask = 0b101) and fails with only 1 signature (mask = 0b001).
            var okTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], d => SignMask(d, 0b101), version: 1);
            Assert.AreEqual(VerifyResult.Succeed, okTx.VerifyStateDependent(settings, snapshot, new(), []));

            var oneSigTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], d => SignMask(d, 0b001), version: 1);
            Assert.AreEqual(VerifyResult.Invalid, oneSigTx.VerifyStateDependent(settings, snapshot, new(), []));
        }

        [TestMethod]
        public void MidTransactionRotationInvalidatesOldWitnessAndRollbackPreservesVersionCache()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var kp1 = new KeyPair(SHA256.HashData("rotate-live-v1"u8));
            var kp2 = new KeyPair(SHA256.HashData("rotate-live-v2"u8));
            byte[] c1 = SmartAccountTemplates.CreateEcdsaControllerScript(kp1.PublicKey.EncodePoint(true));
            byte[] c2 = SmartAccountTemplates.CreateEcdsaControllerScript(kp2.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccountProtocol.GetAccountId(c1);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            UInt160 recipient = UInt160.Parse("0xaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // Open with kp1.
            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(c1),
                d => Crypto.Sign(d, kp1.PrivateKey, ECCurve.Secp256r1), version: 0);
            using (var engine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());

            // In one transaction: rotate to c2, then attempt GAS.transfer from proxyAddress.
            // Live snapshot is now version 2 (c2), so the v1 witness MUST fail CheckWitness on the trailing transfer.
            using var rotAndSteal = new ScriptBuilder();
            rotAndSteal.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, c2);
            rotAndSteal.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", proxyAddress, recipient, (BigInteger)Gas, null);
            rotAndSteal.Emit(OpCode.ASSERT);

            var rotTx = BuildProxyTx(proxyAddress, accountId, rotAndSteal.ToArray(),
                d => Crypto.Sign(d, kp1.PrivateKey, ECCurve.Secp256r1), version: 1);
            Assert.AreEqual(VerifyResult.Succeed, rotTx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot.CloneCache(), rotTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, engine.State);
            }

            // Version-keyed cache rollback test: checking at version 2 (false) must not poison version 1 (true).
            using var checkEngine = ApplicationEngine.Create(TriggerType.Application, rotTx, snapshot.CloneCache(), BlockAt(3), settings, 5 * Gas);
            Assert.IsTrue(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(checkEngine, rotTx, false, 0, accountId));

            var verKey = StorageKey.Create(NativeContract.SmartAccount.Id, SmartAccountProtocol.PrefixAccountVersion, accountId);
            byte[] v2 = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(v2, 2UL);
            checkEngine.SnapshotCache.GetAndChange(verKey)!.Value = v2;
            Assert.IsFalse(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(checkEngine, rotTx, false, 0, accountId));

            byte[] v1 = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(v1, 1UL);
            checkEngine.SnapshotCache.GetAndChange(verKey)!.Value = v1;
            Assert.IsTrue(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(checkEngine, rotTx, false, 0, accountId));
        }

        [TestMethod]
        public void SecurityInvariantsRejectMalformedWitnessDuplicateOpenAndNestedVerify()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var kp = new KeyPair(SHA256.HashData("sa-invariants"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccountProtocol.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // 1. Non-minimal / extra-opcode proxy invocation script rejected in VerifyWitness.
            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 0);
            var badInvTx = new Transaction
            {
                Version = openTx.Version,
                Nonce = openTx.Nonce,
                SystemFee = openTx.SystemFee,
                NetworkFee = openTx.NetworkFee,
                ValidUntilBlock = openTx.ValidUntilBlock,
                Signers = openTx.Signers,
                Attributes = openTx.Attributes,
                Script = openTx.Script,
                Witnesses =
                [
                    new Witness
                    {
                        InvocationScript = (byte[])[(byte)OpCode.NOP, .. openTx.Witnesses[0].InvocationScript.ToArray()],
                        VerificationScript = openTx.Witnesses[0].VerificationScript
                    }
                ]
            };
            Assert.AreEqual(VerifyResult.Invalid, badInvTx.VerifyStateDependent(settings, snapshot, new(), []));

            // Open cleanly.
            using (var engine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());

            // 2. Duplicate createAccount fails with SA_ACCOUNT_ALREADY_EXISTS.
            var dupTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 1);
            using (var engine = ExecuteTx(snapshot.CloneCache(), dupTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, engine.State);
                Assert.Contains(SmartAccountProtocol.ErrorAccountAlreadyExists, engine.FaultException?.GetBaseException().Message ?? "");
            }

            // 3. updateVerificationScript with identical script fails with SA_VERIFICATION_SCRIPT_UNCHANGED.
            using var sameScript = new ScriptBuilder();
            sameScript.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, controller);
            var sameTx = BuildProxyTx(proxyAddress, accountId, sameScript.ToArray(),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 1);
            using (var engine = ExecuteTx(snapshot.CloneCache(), sameTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, engine.State);
                Assert.Contains(SmartAccountProtocol.ErrorScriptUnchanged, engine.FaultException?.GetBaseException().Message ?? "");
            }

            // 4. getSigningDigest outside controller verification context fails with SA_SIGNING_CONTEXT_INVALID.
            using var digestScript = new ScriptBuilder();
            digestScript.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getSigningDigest");
            using (var engine = ApplicationEngine.Create(TriggerType.Application, openTx, snapshot.CloneCache(), BlockAt(3), settings, Gas))
            {
                engine.LoadScript(digestScript.ToArray());
                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.Contains(SmartAccountProtocol.ErrorSigningContextInvalid, engine.FaultException?.GetBaseException().Message ?? "");
            }

            // 5. CheckWitness(SmartAccount.Hash) returns false when HF_Iara is active.
            using var cwScript = new ScriptBuilder();
            cwScript.EmitPush(NativeContract.SmartAccount.Hash);
            cwScript.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
            using (var engine = ApplicationEngine.Create(TriggerType.Application, openTx, snapshot.CloneCache(), BlockAt(3), settings, Gas))
            {
                engine.LoadScript(cwScript.ToArray());
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.IsFalse(engine.ResultStack.Pop().GetBoolean());
            }

            // 6. Nested SmartAccount.verify inside a controller script is rejected (MaxControllerVerifyDepth = 1).
            using var nested = new ScriptBuilder();
            nested.Emit(OpCode.DROP);
            nested.EmitDynamicCall(NativeContract.SmartAccount.Hash, "verify", CallFlags.ReadOnly, accountId, new byte[] { 0x01 });
            byte[] nestedController = nested.ToArray();
            UInt160 nestedId = SmartAccountProtocol.GetAccountId(nestedController);
            UInt160 nestedProxy = SmartAccountProtocol.GetAccountAddress(nestedId);
            MintGas(snapshot, nestedProxy, 10 * Gas);
            var nestedTx = BuildProxyTx(nestedProxy, nestedId, SmartAccountTemplates.BuildCreateAccountPrefixScript(nestedController),
                _ => [0x01], version: 0);
            Assert.AreEqual(VerifyResult.Invalid, nestedTx.VerifyStateDependent(settings, snapshot, new(), []));

            // 7. Unsigned dry-run (PersistingBlock == null && InvocationScript.IsEmpty) passes CheckWitness for RPC estimation.
            using var dryRunScript = new ScriptBuilder();
            dryRunScript.EmitPush(proxyAddress);
            dryRunScript.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
            var dryRunTx = new Transaction
            {
                Version = 0,
                Nonce = 99,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = dryRunScript.ToArray(),
                Witnesses = [new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = SmartAccountProtocol.CreateProxyScript(accountId) }]
            };
            using (var engine = ApplicationEngine.Create(TriggerType.Application, dryRunTx, snapshot.CloneCache(), persistingBlock: null, settings, Gas))
            {
                engine.LoadScript(dryRunTx.Script);
                Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
            }
        }

        [TestMethod]
        public void ApplicationEngineRunDryRunAndNetworkFeeEstimationWorkForRegisteredSmartAccount()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var kp = new KeyPair(SHA256.HashData("sa-rpc-dryrun"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccountProtocol.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            UInt160 recipient = UInt160.Parse("0x1111111111111111111111111111111111111111");
            MintGas(snapshot, proxyAddress, 20 * Gas);

            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 0);
            using (var engine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());

            using var transferSb = new ScriptBuilder();
            transferSb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", proxyAddress, recipient, (BigInteger)Gas, null);
            byte[] transferScript = transferSb.ToArray();

            // 1. RpcServer default dry-run via ApplicationEngine.Run with Witnesses = [].
            var rpcEmptyWitnessTx = new Transaction
            {
                Version = 0,
                Nonce = 101,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = transferScript,
                Witnesses = []
            };
            using (var engine = ApplicationEngine.Run(transferScript, snapshot.CloneCache(), container: rpcEmptyWitnessTx, settings: settings, gas: 5 * Gas))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
            }

            // 2. Wallet.MakeTransaction dry-run via ApplicationEngine.Run with Witnesses = null!.
            var walletDryRunTx = new Transaction
            {
                Version = 0,
                Nonce = 102,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = transferScript,
                Witnesses = null!
            };
            using (var engine = ApplicationEngine.Run(transferScript, snapshot.CloneCache(), container: walletDryRunTx, settings: settings, gas: 5 * Gas))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
            }

            // 3. RpcServer dry-run via ApplicationEngine.Run with unsigned proxy witness (InvocationScript = Empty).
            var rpcUnsignedProxyTx = new Transaction
            {
                Version = 0,
                Nonce = 103,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = transferScript,
                Witnesses =
                [
                    new Witness
                    {
                        InvocationScript = ReadOnlyMemory<byte>.Empty,
                        VerificationScript = SmartAccountProtocol.CreateProxyScript(accountId)
                    }
                ]
            };
            using (var engine = ApplicationEngine.Run(transferScript, snapshot.CloneCache(), container: rpcUnsignedProxyTx, settings: settings, gas: 5 * Gas))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
            }

            // 4. Real block persistence (PersistingBlock != null, non-dry-run) MUST still reject missing or empty proxy witness.
            using (var engine = ExecuteTx(snapshot.CloneCache(), WithSysFee(rpcEmptyWitnessTx, 5 * Gas), 3))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsFalse(engine.ResultStack.Pop().GetBoolean());
            }
            using (var engine = ExecuteTx(snapshot.CloneCache(), WithSysFee(rpcUnsignedProxyTx, 5 * Gas), 3))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsFalse(engine.ResultStack.Pop().GetBoolean());
            }

            // 5. NetworkFee estimation with a dummy-sized proof push matches the exact signed verification cost.
            var signedSpendTx = BuildProxyTx(proxyAddress, accountId, transferScript,
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 1);
            var dummySpendTx = new Transaction
            {
                Version = signedSpendTx.Version,
                Nonce = signedSpendTx.Nonce,
                SystemFee = signedSpendTx.SystemFee,
                ValidUntilBlock = signedSpendTx.ValidUntilBlock,
                Signers = signedSpendTx.Signers,
                Attributes = signedSpendTx.Attributes,
                Script = signedSpendTx.Script,
                Witnesses =
                [
                    new Witness
                    {
                        InvocationScript = SmartAccountTemplates.CreateDummyInvocationScript(64),
                        VerificationScript = SmartAccountProtocol.CreateProxyScript(accountId)
                    }
                ]
            };
            long estimatedNetFee = dummySpendTx.CalculateNetworkFee(snapshot, settings, _ => null!);
            Assert.IsTrue(signedSpendTx.VerifyWitness(settings, snapshot, proxyAddress, signedSpendTx.Witnesses[0], estimatedNetFee, out long verifyFee));
            long expectedNetFee = verifyFee + signedSpendTx.Size * NativeContract.Policy.GetFeePerByte(snapshot);
            Assert.AreEqual(expectedNetFee, estimatedNetFee);
        }

        private static Transaction WithSysFee(Transaction template, long sysFee) => new()
        {
            Version = template.Version,
            Nonce = template.Nonce,
            SystemFee = sysFee,
            NetworkFee = template.NetworkFee,
            ValidUntilBlock = template.ValidUntilBlock,
            Signers = template.Signers,
            Attributes = template.Attributes,
            Script = template.Script,
            Witnesses = template.Witnesses
        };

        [TestMethod]
        public void CrossAccountProxyWitnessSpoofingIsRejected()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var victimKp = new KeyPair(SHA256.HashData("sa-victim"u8));
            var attackerKp = new KeyPair(SHA256.HashData("sa-attacker"u8));
            byte[] victimController = SmartAccountTemplates.CreateEcdsaControllerScript(victimKp.PublicKey.EncodePoint(true));
            byte[] attackerController = SmartAccountTemplates.CreateEcdsaControllerScript(attackerKp.PublicKey.EncodePoint(true));

            UInt160 victimId = SmartAccountProtocol.GetAccountId(victimController);
            UInt160 victimProxy = SmartAccountProtocol.GetAccountAddress(victimId);
            UInt160 attackerId = SmartAccountProtocol.GetAccountId(attackerController);
            UInt160 attackerProxy = SmartAccountProtocol.GetAccountAddress(attackerId);
            MintGas(snapshot, victimProxy, 20 * Gas);
            MintGas(snapshot, attackerProxy, 20 * Gas);

            using (var e1 = ExecuteTx(snapshot, BuildProxyTx(victimProxy, victimId,
                SmartAccountTemplates.BuildCreateAccountPrefixScript(victimController),
                d => Crypto.Sign(d, victimKp.PrivateKey, ECCurve.Secp256r1), version: 0), 2))
                Assert.AreEqual(VMState.HALT, e1.State);
            using (var e2 = ExecuteTx(snapshot, BuildProxyTx(attackerProxy, attackerId,
                SmartAccountTemplates.BuildCreateAccountPrefixScript(attackerController),
                d => Crypto.Sign(d, attackerKp.PrivateKey, ECCurve.Secp256r1), version: 0), 2))
                Assert.AreEqual(VMState.HALT, e2.State);

            using var cwSb = new ScriptBuilder();
            cwSb.EmitPush(victimProxy);
            cwSb.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
            byte[] cwScript = cwSb.ToArray();

            // Attacker signs a transaction whose Signer[0] is victimProxy, attaching attacker's own valid proxy witness.
            var spoofTx = new Transaction
            {
                Version = 0,
                Nonce = 202,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = victimProxy, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = cwScript,
                Witnesses = []
            };
            byte[] attackerDigest = SmartAccountProtocol.ComputeSigningDigest(
                settings.Network, NativeContract.SmartAccount.Hash, attackerId, 1UL, spoofTx.Hash.GetSpan());
            byte[] attackerProof = Crypto.Sign(attackerDigest, attackerKp.PrivateKey, ECCurve.Secp256r1);
            spoofTx.Witnesses =
            [
                new Witness
                {
                    InvocationScript = SmartAccountProtocol.EncodeDataPush(attackerProof),
                    VerificationScript = SmartAccountProtocol.CreateProxyScript(attackerId)
                }
            ];

            // Must fail in ApplicationEngine.Run (RPC invokescript with custom witnesses), consensus block engine, and direct helper.
            using (var dryEngine = ApplicationEngine.Run(cwScript, snapshot.CloneCache(), container: spoofTx, settings: settings, gas: Gas))
            {
                Assert.AreEqual(VMState.HALT, dryEngine.State);
                Assert.IsFalse(dryEngine.ResultStack.Pop().GetBoolean());
            }
            using (var blockEngine = ExecuteTx(snapshot.CloneCache(), spoofTx, 3))
            {
                Assert.AreEqual(VMState.HALT, blockEngine.State);
                Assert.IsFalse(blockEngine.ResultStack.Pop().GetBoolean());
                Assert.IsFalse(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(blockEngine, spoofTx, false, 0, attackerId));
            }

            // Attaching a non-proxy standard ECDSA witness to victimProxy in RPC dry-run must also be rejected.
            var nonProxySpoofTx = new Transaction
            {
                Version = 0,
                Nonce = 203,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = victimProxy, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = cwScript,
                Witnesses =
                [
                    new Witness
                    {
                        InvocationScript = ReadOnlyMemory<byte>.Empty,
                        VerificationScript = Contract.CreateSignatureRedeemScript(attackerKp.PublicKey)
                    }
                ]
            };
            using (var dryEngine = ApplicationEngine.Run(cwScript, snapshot.CloneCache(), container: nonProxySpoofTx, settings: settings, gas: Gas))
            {
                Assert.AreEqual(VMState.HALT, dryEngine.State);
                Assert.IsFalse(dryEngine.ResultStack.Pop().GetBoolean());
            }
        }

        [TestMethod]
        public void CreateAccountPopulatesOpeningLiveCacheAndRequiresCanonicalPrefix()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var kp = new KeyPair(SHA256.HashData("sa-create-cache"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccountProtocol.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // Non-canonical prefix (leading NOP before createAccount) is rejected even if CreateAccount is invoked directly.
            byte[] nonCanonicalScript = [(byte)OpCode.NOP, .. SmartAccountTemplates.BuildCreateAccountPrefixScript(controller)];
            var nonCanonicalTx = BuildProxyTx(proxyAddress, accountId, nonCanonicalScript,
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 0);
            using (var badEngine = ExecuteTx(snapshot.CloneCache(), nonCanonicalTx, 2))
            {
                Assert.AreEqual(VMState.FAULT, badEngine.State);
                Assert.Contains(SmartAccountProtocol.ErrorUnauthorized, badEngine.FaultException?.GetBaseException().Message ?? "");
            }

            // Canonical createAccount populates (slot=0, accountId, version=0) cache and marks free live check used.
            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 0);
            using (var engine = ExecuteTx(snapshot, openTx, 2))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsTrue(engine.TryGetProxyWitnessCache(0, accountId, 0UL, out bool cached) && cached);
                Assert.IsFalse(engine.TryConsumeFreeLiveWitnessCheck(0, accountId));
            }
        }
    }
}
