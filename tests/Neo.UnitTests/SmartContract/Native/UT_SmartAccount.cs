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
using System.Collections.Generic;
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

        private static class SmartAccountTemplates
        {
            public const int MaxThresholdMembers = 16;
            public const int Falcon1024PublicKeySize = 1793;
            public const int Falcon1024SignatureSize = 1280;
            public const int SqiSignIPublicKeySize = 83;
            public const int SqiSignISignatureSize = 200;

            public readonly record struct ThresholdMemberSpec(
                string CryptoLibMethod,
                byte[] PublicKey,
                int SignatureBytes,
                NamedCurveHash? CurveHash = null);

            public static byte[] CreateDummyInvocationScript(int proofSize) =>
                SmartAccountProtocol.EncodeDataPush(new byte[proofSize]);

            public static byte[] BuildCreateAccountPrefixScript(ReadOnlySpan<byte> initialVerificationScript, ReadOnlySpan<byte> trailingScript = default)
            {
                byte[] push = SmartAccountProtocol.EncodeDataPush(initialVerificationScript);
                byte[] tail = SmartAccountProtocol.CreateAccountTail;
                byte[] script = new byte[push.Length + tail.Length + trailingScript.Length];
                push.CopyTo(script, 0);
                tail.CopyTo(script, push.Length);
                if (!trailingScript.IsEmpty)
                    trailingScript.CopyTo(script.AsSpan(push.Length + tail.Length));
                return script;
            }

            public static byte[] CreatePqControllerScript(string cryptoLibMethod, ReadOnlySpan<byte> publicKey)
            {
                byte[] pkPush = SmartAccountProtocol.EncodeDataPush(publicKey);
                byte[] digestCall = SmartAccountProtocol.GetSigningDigestCall;
                using ScriptBuilder tail = new();
                tail.EmitPush(3);
                tail.Emit(OpCode.PACK);
                tail.EmitPush((byte)CallFlags.ReadOnly);
                tail.EmitPush(cryptoLibMethod);
                tail.EmitPush(NativeContract.CryptoLib.Hash.GetSpan());
                tail.EmitSysCall(ApplicationEngine.System_Contract_Call);
                byte[] tailBytes = tail.ToArray();

                byte[] script = new byte[pkPush.Length + digestCall.Length + tailBytes.Length];
                pkPush.CopyTo(script, 0);
                digestCall.CopyTo(script, pkPush.Length);
                tailBytes.CopyTo(script, pkPush.Length + digestCall.Length);
                return script;
            }

            public static byte[] CreateFalcon1024ControllerScript(ReadOnlySpan<byte> publicKey1793) =>
                CreatePqControllerScript("verifyWithFalconPadded1024", publicKey1793);

            public static byte[] CreateSqiSignIControllerScript(ReadOnlySpan<byte> publicKey83) =>
                CreatePqControllerScript("verifyWithSQIsignI", publicKey83);

            public static byte[] CreateUovIsPkcControllerScript(ReadOnlySpan<byte> publicKey66576) =>
                CreatePqControllerScript("verifyWithUovIsPkc", publicKey66576);

            public static byte[] CreateEcdsaControllerScript(ReadOnlySpan<byte> compressedPublicKey33,
                NamedCurveHash curveHash = NamedCurveHash.secp256r1SHA256)
            {
                using ScriptBuilder sb = new();
                sb.EmitPush((byte)curveHash);
                sb.Emit(OpCode.SWAP);
                sb.EmitPush(compressedPublicKey33);
                sb.EmitRaw(SmartAccountProtocol.GetSigningDigestCall);
                sb.EmitPush(4);
                sb.Emit(OpCode.PACK);
                sb.EmitPush((byte)CallFlags.ReadOnly);
                sb.EmitPush("verifyWithECDsa");
                sb.EmitPush(NativeContract.CryptoLib.Hash.GetSpan());
                sb.EmitSysCall(ApplicationEngine.System_Contract_Call);
                return sb.ToArray();
            }

            public static byte[] CreateThresholdControllerScript(byte thresholdM, ReadOnlySpan<ThresholdMemberSpec> members)
            {
                int n = members.Length;
                if (thresholdM < 1 || n < thresholdM || n > MaxThresholdMembers)
                    throw new ArgumentOutOfRangeException(nameof(thresholdM));

                int[] sigSizes = new int[n];
                for (int i = 0; i < n; i++)
                    sigSizes[i] = members[i].SignatureBytes;
                Array.Sort(sigSizes);
                int maxProofBytes = 2;
                for (int i = n - thresholdM; i < n; i++)
                    maxProofBytes = checked(maxProofBytes + sigSizes[i]);
                if (SmartAccountProtocol.DataPushSize(maxProofBytes) > Witness.MaxInvocationScript)
                    throw new ArgumentOutOfRangeException(nameof(members), "Threshold proof exceeds Witness.MaxInvocationScript.");

                using ScriptBuilder sb = new();
                var failJumps = new List<int>();
                var resolvedJumps = new List<(int JumpPos, int TargetPos)>();

                int EmitJump(OpCode op)
                {
                    int pos = sb.Length;
                    sb.Emit(op, new byte[4]);
                    return pos;
                }

                sb.Emit(OpCode.INITSLOT, [4, 1]);
                sb.Emit(OpCode.LDARG0);
                sb.Emit(OpCode.SIZE);
                sb.EmitPush(2);
                sb.Emit(OpCode.LT);
                failJumps.Add(EmitJump(OpCode.JMPIF_L));

                sb.Emit(OpCode.LDARG0);
                sb.EmitPush(0);
                sb.EmitPush(2);
                sb.Emit(OpCode.SUBSTR);
                sb.EmitPush(new byte[] { 0x00 });
                sb.Emit(OpCode.CAT);
                sb.Emit(OpCode.CONVERT, [(byte)VM.Types.StackItemType.Integer]);
                sb.Emit(OpCode.STLOC0);

                sb.Emit(OpCode.LDLOC0);
                sb.EmitPush(0);
                sb.Emit(OpCode.LE);
                failJumps.Add(EmitJump(OpCode.JMPIF_L));
                sb.Emit(OpCode.LDLOC0);
                sb.EmitPush(n);
                sb.Emit(OpCode.SHR);
                sb.EmitPush(0);
                sb.Emit(OpCode.NOTEQUAL);
                failJumps.Add(EmitJump(OpCode.JMPIF_L));

                sb.EmitRaw(SmartAccountProtocol.GetSigningDigestCall);
                sb.Emit(OpCode.STLOC1);
                sb.EmitPush(2);
                sb.Emit(OpCode.STLOC2);
                sb.EmitPush(0);
                sb.Emit(OpCode.STLOC3);

                for (int i = 0; i < n; i++)
                {
                    var m = members[i];
                    sb.Emit(OpCode.LDLOC0);
                    sb.EmitPush(1 << i);
                    sb.Emit(OpCode.AND);
                    int skipJump = EmitJump(OpCode.JMPIFNOT_L);

                    sb.Emit(OpCode.LDLOC2);
                    sb.EmitPush(m.SignatureBytes);
                    sb.Emit(OpCode.ADD);
                    sb.Emit(OpCode.LDARG0);
                    sb.Emit(OpCode.SIZE);
                    sb.Emit(OpCode.GT);
                    failJumps.Add(EmitJump(OpCode.JMPIF_L));

                    if (m.CurveHash is { } curve)
                        sb.EmitPush((byte)curve);
                    sb.Emit(OpCode.LDARG0);
                    sb.Emit(OpCode.LDLOC2);
                    sb.EmitPush(m.SignatureBytes);
                    sb.Emit(OpCode.SUBSTR);
                    sb.EmitPush(m.PublicKey);
                    sb.Emit(OpCode.LDLOC1);
                    sb.EmitPush(m.CurveHash.HasValue ? 4 : 3);
                    sb.Emit(OpCode.PACK);
                    sb.EmitPush((byte)CallFlags.ReadOnly);
                    sb.EmitPush(m.CryptoLibMethod);
                    sb.EmitPush(NativeContract.CryptoLib.Hash.GetSpan());
                    sb.EmitSysCall(ApplicationEngine.System_Contract_Call);
                    failJumps.Add(EmitJump(OpCode.JMPIFNOT_L));

                    sb.Emit(OpCode.LDLOC2);
                    sb.EmitPush(m.SignatureBytes);
                    sb.Emit(OpCode.ADD);
                    sb.Emit(OpCode.STLOC2);
                    sb.Emit(OpCode.LDLOC3);
                    sb.Emit(OpCode.INC);
                    sb.Emit(OpCode.STLOC3);

                    resolvedJumps.Add((skipJump, sb.Length));
                }

                sb.Emit(OpCode.LDLOC3);
                sb.EmitPush(thresholdM);
                sb.Emit(OpCode.EQUAL);
                sb.Emit(OpCode.LDLOC2);
                sb.Emit(OpCode.LDARG0);
                sb.Emit(OpCode.SIZE);
                sb.Emit(OpCode.EQUAL);
                sb.Emit(OpCode.BOOLAND);
                sb.Emit(OpCode.RET);

                int failTarget = sb.Length;
                sb.Emit(OpCode.PUSHF);
                sb.Emit(OpCode.RET);

                byte[] finalBytes = sb.ToArray();
                foreach (int jumpPos in failJumps)
                    BinaryPrimitives.WriteInt32LittleEndian(finalBytes.AsSpan(jumpPos + 1, 4), failTarget - jumpPos);
                foreach (var (jumpPos, targetPos) in resolvedJumps)
                    BinaryPrimitives.WriteInt32LittleEndian(finalBytes.AsSpan(jumpPos + 1, 4), targetPos - jumpPos);
                return finalBytes;
            }
        }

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
        public void ProxyScriptMatchesProposal259ReferenceVectors()
        {
            // TC-1: Single-key genesis (neo-project/proposals#259).
            var tc1AccountId = new UInt160(Convert.FromHexString("304ff3eefb36ed085b8f785dca5dc3afd7fcfe2c"));
            byte[] tc1ExpectedScript = Convert.FromHexString(
                "0c14304ff3eefb36ed085b8f785dca5dc3afd7fcfe2c12c0150c067665726966790c148480150c393799ced53e53c5fa7e7d22f0c38d3941627d5b52");
            var tc1ExpectedAddress = new UInt160(Convert.FromHexString("b4c0e578b1799e583bc1e9c7a3f97aba131f99a6"));

            byte[] tc1ProxyScript = SmartAccountProtocol.CreateProxyScript(tc1AccountId);
            Assert.HasCount(SmartAccountProtocol.ProxyScriptLength, tc1ProxyScript);
            Assert.AreSequenceEqual(tc1ExpectedScript, tc1ProxyScript);
            Assert.IsTrue(SmartAccountProtocol.IsProxyVerificationScript(tc1ExpectedScript, out UInt160 tc1ParsedId));
            Assert.AreEqual(tc1AccountId, tc1ParsedId);
            UInt160 tc1Address = SmartAccountProtocol.GetAccountAddress(tc1AccountId);
            Assert.AreEqual(tc1ExpectedAddress, tc1Address);
            Assert.AreEqual("NcPhtxey1bKhrn31BFPXd8xnpFFQhuavov", tc1Address.ToAddress(0x35));

            // TC-2: Direct 2-of-3 genesis (neo-project/proposals#259).
            var tc2AccountId = new UInt160(Convert.FromHexString("9f53a3e38146f6bef5d88df3041a671f6d2d5d19"));
            byte[] tc2ExpectedScript = Convert.FromHexString(
                "0c149f53a3e38146f6bef5d88df3041a671f6d2d5d1912c0150c067665726966790c148480150c393799ced53e53c5fa7e7d22f0c38d3941627d5b52");
            var tc2ExpectedAddress = new UInt160(Convert.FromHexString("fa5b55e446fab1311b674080d8739f926ddafbc5"));

            byte[] tc2ProxyScript = SmartAccountProtocol.CreateProxyScript(tc2AccountId);
            Assert.HasCount(SmartAccountProtocol.ProxyScriptLength, tc2ProxyScript);
            Assert.AreSequenceEqual(tc2ExpectedScript, tc2ProxyScript);
            Assert.IsTrue(SmartAccountProtocol.IsProxyVerificationScript(tc2ExpectedScript, out UInt160 tc2ParsedId));
            Assert.AreEqual(tc2AccountId, tc2ParsedId);
            UInt160 tc2Address = SmartAccountProtocol.GetAccountAddress(tc2AccountId);
            Assert.AreEqual(tc2ExpectedAddress, tc2Address);
            Assert.AreEqual("NijjXpJUZJbW46WncrivPzsgBnZrounRR3", tc2Address.ToAddress(0x35));

            // TC-3: Proof push encoding and witness serialized lengths (neo-project/proposals#259).
            Assert.AreEqual(67, SmartAccountProtocol.DataPushSize(65));
            byte[] inv65 = SmartAccountProtocol.EncodeDataPush(new byte[65]);
            Assert.HasCount(67, inv65);
            Assert.AreEqual((byte)OpCode.PUSHDATA1, inv65[0]);
            Assert.AreEqual(65, inv65[1]);
            var witness65 = new Witness
            {
                InvocationScript = inv65,
                VerificationScript = tc1ExpectedScript
            };
            Assert.AreEqual(129, witness65.Size);

            Assert.AreEqual(3313, SmartAccountProtocol.DataPushSize(3310));
            byte[] inv3310 = SmartAccountProtocol.EncodeDataPush(new byte[3310]);
            Assert.HasCount(3313, inv3310);
            Assert.AreEqual((byte)OpCode.PUSHDATA2, inv3310[0]);
            Assert.AreEqual(3310, BinaryPrimitives.ReadUInt16LittleEndian(inv3310.AsSpan(1, 2)));
            Assert.AreEqual(3377, inv3310.GetVarSize() + tc1ExpectedScript.GetVarSize());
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

            // Malformed threshold proofs: < 2 bytes, zero mask, out-of-range bit, truncated sig, invalid sig, trailing byte.
            foreach (byte[] badProof in new byte[][]
            {
                [0x01],
                [0x00, 0x00],
                [0x08, 0x00, .. new byte[128]],
                [0x06, 0x00, .. new byte[80]],
                [0x06, 0x00, .. new byte[128]],
            })
            {
                var badTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], _ => badProof, version: 1);
                Assert.AreEqual(VerifyResult.Invalid, badTx.VerifyStateDependent(settings, snapshot, new(), []));
            }
            var trailingByteTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1],
                d => [.. SignMask(d, 0b110), 0x00], version: 1);
            Assert.AreEqual(VerifyResult.Invalid, trailingByteTx.VerifyStateDependent(settings, snapshot, new(), []));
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

        [TestMethod]
        public void ReadMethodsProtocolGuardsNonBooleanReturnAndOracleLivenessAreEnforced()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            // 1. Protocol & template validation guards.
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SmartAccountProtocol.DataPushSize(-1));
            Assert.ThrowsExactly<ArgumentException>(() => SmartAccountProtocol.CreateProxyScript(UInt160.Zero));
            Assert.ThrowsExactly<ArgumentException>(() => SmartAccountProtocol.GetAccountId([]));
            Assert.ThrowsExactly<ArgumentException>(() => SmartAccountProtocol.GetAccountId([0xff]));
            Assert.ThrowsExactly<ArgumentException>(() => SmartAccountProtocol.ComputeSigningDigest(1, NativeContract.SmartAccount.Hash, UInt160.Zero, 0, new byte[31]));
            Assert.IsFalse(SmartAccountProtocol.IsValidControllerScript([]));
            Assert.IsFalse(SmartAccountProtocol.IsValidControllerScript(new byte[SmartAccountProtocol.ControllerScriptMaxBytes + 1]));
            Assert.IsFalse(SmartAccountProtocol.IsValidControllerScript([0xff]));
            Assert.IsFalse(SmartAccountProtocol.TryReadSingleDataPush(ReadOnlyMemory<byte>.Empty, Witness.MaxInvocationScript, out _));
            Assert.IsFalse(SmartAccountProtocol.TryReadSingleDataPush(new byte[Witness.MaxInvocationScript + 1], Witness.MaxInvocationScript, out _));
            Assert.IsFalse(SmartAccountProtocol.TryReadSingleDataPush(new byte[] { 0x0d, 0x01 }, Witness.MaxInvocationScript, out _));
            Assert.IsFalse(SmartAccountProtocol.TryReadSingleDataPush(new byte[] { 0x0e, 0x01, 0x00 }, Witness.MaxInvocationScript, out _));
            Assert.IsFalse(SmartAccountProtocol.TryReadSingleDataPush(new byte[] { 0x0e, 0x00, 0x01, 0x00, 0x00 }, Witness.MaxInvocationScript, out _));
            Assert.IsFalse(SmartAccountProtocol.TryReadSingleDataPush(new byte[] { (byte)OpCode.PUSH1, (byte)OpCode.PUSH1 }, Witness.MaxInvocationScript, out _));
            Assert.IsFalse(SmartAccountProtocol.TryReadCreateAccountPrefix(ReadOnlyMemory<byte>.Empty, out _));
            Assert.IsFalse(SmartAccountProtocol.TryReadCreateAccountPrefix(SmartAccountProtocol.EncodeDataPush([(byte)OpCode.PUSH1]), out _));
            Assert.IsFalse(SmartAccountProtocol.TryReadCreateAccountPrefix((byte[])[.. SmartAccountProtocol.EncodeDataPush([(byte)OpCode.PUSH1]), .. new byte[SmartAccountProtocol.CreateAccountTail.Length]], out _));

            byte[] sqiController = SmartAccountTemplates.CreateSqiSignIControllerScript(new byte[SmartAccountTemplates.SqiSignIPublicKeySize]);
            Assert.IsTrue(SmartAccountProtocol.IsValidControllerScript(sqiController));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SmartAccountTemplates.CreateThresholdControllerScript(2,
            [
                new("verifyWithFalconPadded1024", new byte[SmartAccountTemplates.Falcon1024PublicKeySize], SmartAccountTemplates.Falcon1024SignatureSize),
                new("verifyWithFalconPadded1024", new byte[SmartAccountTemplates.Falcon1024PublicKeySize], SmartAccountTemplates.Falcon1024SignatureSize)
            ]));

            // 2. Native read methods before & after creation, plus zero-accountId rejection.
            var kp = new KeyPair(SHA256.HashData("sa-read-methods"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccountProtocol.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            using (var preReadSb = new ScriptBuilder())
            {
                preReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getAccountAddress", accountId);
                preReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getAccountVersion", accountId);
                preReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getVerificationScript", accountId);
                using var e = ApplicationEngine.Run(preReadSb.ToArray(), snapshot.CloneCache(), settings: settings);
                Assert.AreEqual(VMState.HALT, e.State, e.FaultException?.ToString());
                Assert.IsTrue(e.ResultStack.Pop().IsNull);
                Assert.AreEqual(BigInteger.Zero, e.ResultStack.Pop().GetInteger());
                Assert.AreEqual(proxyAddress, new UInt160(e.ResultStack.Pop().GetSpan()));
            }

            using (var zeroIdSb = new ScriptBuilder())
            {
                zeroIdSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getAccountVersion", UInt160.Zero);
                using var e = ApplicationEngine.Run(zeroIdSb.ToArray(), snapshot.CloneCache(), settings: settings);
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccountProtocol.ErrorAccountIdInvalid, e.FaultException?.GetBaseException().Message ?? "");
            }

            // Uninitialized live CheckWitness (before createAccount commits) succeeds with valid opening prefix.
            byte[] openScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller);
            var openTx = BuildProxyTx(proxyAddress, accountId, openScript,
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 0);
            using (var preOpenEngine = ApplicationEngine.Create(TriggerType.Application, openTx, snapshot.CloneCache(), BlockAt(2), settings, 5 * Gas))
            {
                Assert.IsTrue(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(preOpenEngine, openTx, false, 0, accountId));
                // Hit cache on second uninitialized check.
                Assert.IsTrue(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(preOpenEngine, openTx, false, 0, accountId));
                // OracleResponse must never authorize an uninitialized SmartAccount.
                Assert.IsFalse(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(preOpenEngine, openTx, true, 0, accountId));
            }

            // Commit account creation and verify read methods return stored script and version 1.
            using (var openEngine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, openEngine.State, openEngine.FaultException?.ToString());

            using (var postReadSb = new ScriptBuilder())
            {
                postReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getAccountVersion", accountId);
                postReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getVerificationScript", accountId);
                postReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "verify", accountId, new byte[] { 0x01 });
                using var e = ApplicationEngine.Run(postReadSb.ToArray(), snapshot.CloneCache(), settings: settings);
                Assert.AreEqual(VMState.HALT, e.State, e.FaultException?.ToString());
                // SmartAccount.verify returns false outside TriggerType.Verification.
                Assert.IsFalse(e.ResultStack.Pop().GetBoolean());
                Assert.IsTrue(controller.AsSpan().SequenceEqual(e.ResultStack.Pop().GetSpan()));
                Assert.AreEqual(BigInteger.One, e.ResultStack.Pop().GetInteger());
            }

            // 3. Error guards on CreateAccount, UpdateVerificationScript, and VerifyControllerScript.
            using (var createEmptySb = new ScriptBuilder())
            {
                createEmptySb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "createAccount", Array.Empty<byte>());
                using var e = ExecuteTx(snapshot.CloneCache(), BuildProxyTx(proxyAddress, accountId, createEmptySb.ToArray(), _ => [1], 1), 3);
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccountProtocol.ErrorScriptInvalid, e.FaultException?.GetBaseException().Message ?? "");
            }
            var kpUninit = new KeyPair(SHA256.HashData("sa-create-guards"u8));
            byte[] cUninit = SmartAccountTemplates.CreateEcdsaControllerScript(kpUninit.PublicKey.EncodePoint(true));
            UInt160 idUninit = SmartAccountProtocol.GetAccountId(cUninit);
            UInt160 proxyUninit = SmartAccountProtocol.GetAccountAddress(idUninit);
            byte[] openUninitScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(cUninit);

            // Missing proxy signer in CreateAccount -> SA_UNAUTHORIZED.
            var missingSignerOpenTx = new Transaction
            {
                Version = 0,
                Nonce = 310,
                SystemFee = 2 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.None }],
                Attributes = [],
                Script = openUninitScript,
                Witnesses = [Witness.Empty]
            };
            using (var e = ExecuteTx(snapshot.CloneCache(), missingSignerOpenTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccountProtocol.ErrorUnauthorized, e.FaultException?.GetBaseException().Message ?? "");
            }

            // Invalid opening proof in CreateAccount -> SA_UNAUTHORIZED.
            var badProofOpenTx = BuildProxyTx(proxyUninit, idUninit, openUninitScript, _ => new byte[64], version: 0);
            using (var e = ExecuteTx(snapshot.CloneCache(), badProofOpenTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccountProtocol.ErrorUnauthorized, e.FaultException?.GetBaseException().Message ?? "");
            }

            // OracleResponse transaction rejected by CreateAccount -> SA_UNAUTHORIZED.
            var oracleOpenTx = new Transaction
            {
                Version = 0,
                Nonce = 311,
                SystemFee = 2 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyUninit, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [new OracleResponse { Id = 99, Code = OracleResponseCode.Success, Result = ReadOnlyMemory<byte>.Empty }],
                Script = openUninitScript,
                Witnesses = badProofOpenTx.Witnesses
            };
            using (var e = ExecuteTx(snapshot.CloneCache(), oracleOpenTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccountProtocol.ErrorUnauthorized, e.FaultException?.GetBaseException().Message ?? "");
            }

            using (var updateNotFoundSb = new ScriptBuilder())
            {
                UInt160 unknownId = UInt160.Parse("0x2222222222222222222222222222222222222222");
                updateNotFoundSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", unknownId, controller);
                using var e = ApplicationEngine.Run(updateNotFoundSb.ToArray(), snapshot.CloneCache(), container: openTx, settings: settings);
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccountProtocol.ErrorAccountNotFound, e.FaultException?.GetBaseException().Message ?? "");
            }
            using (var updateBadScriptSb = new ScriptBuilder())
            {
                updateBadScriptSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, Array.Empty<byte>());
                using var e = ApplicationEngine.Run(updateBadScriptSb.ToArray(), snapshot.CloneCache(), container: openTx, settings: settings);
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccountProtocol.ErrorScriptInvalid, e.FaultException?.GetBaseException().Message ?? "");
            }
            var kpOther = new KeyPair(SHA256.HashData("sa-other-unauth"u8));
            byte[] controller2 = SmartAccountTemplates.CreateEcdsaControllerScript(kpOther.PublicKey.EncodePoint(true));
            using (var updateUnauthSb = new ScriptBuilder())
            {
                updateUnauthSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, controller2);
                var unauthTx = new Transaction
                {
                    Version = 0,
                    Nonce = 301,
                    SystemFee = 2 * Gas,
                    NetworkFee = Gas,
                    ValidUntilBlock = 100,
                    Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.None }],
                    Attributes = [],
                    Script = updateUnauthSb.ToArray(),
                    Witnesses = [Witness.Empty]
                };
                using var e = ExecuteTx(snapshot.CloneCache(), unauthTx, 3);
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccountProtocol.ErrorUnauthorized, e.FaultException?.GetBaseException().Message ?? "");
            }

            // Controller returning Integer(1) instead of Boolean(true), or two Booleans, must fail verification.
            byte[] intOneController = [(byte)OpCode.DROP, (byte)OpCode.PUSH1];
            UInt160 intOneId = SmartAccountProtocol.GetAccountId(intOneController);
            UInt160 intOneProxy = SmartAccountProtocol.GetAccountAddress(intOneId);
            MintGas(snapshot, intOneProxy, 10 * Gas);
            var intOneTx = BuildProxyTx(intOneProxy, intOneId, SmartAccountTemplates.BuildCreateAccountPrefixScript(intOneController),
                _ => [0x01], version: 0);
            Assert.AreEqual(VerifyResult.Invalid, intOneTx.VerifyStateDependent(settings, snapshot, new(), []));

            byte[] twoBoolController = [(byte)OpCode.DROP, (byte)OpCode.PUSHT, (byte)OpCode.PUSHT];
            UInt160 twoBoolId = SmartAccountProtocol.GetAccountId(twoBoolController);
            UInt160 twoBoolProxy = SmartAccountProtocol.GetAccountAddress(twoBoolId);
            MintGas(snapshot, twoBoolProxy, 10 * Gas);
            var twoBoolTx = BuildProxyTx(twoBoolProxy, twoBoolId, SmartAccountTemplates.BuildCreateAccountPrefixScript(twoBoolController),
                _ => [0x01], version: 0);
            Assert.AreEqual(VerifyResult.Invalid, twoBoolTx.VerifyStateDependent(settings, snapshot, new(), []));

            // Direct VerifyControllerScript guard branches (oversize, bad script, no container, zero remaining gas).
            using (var guardEngine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), BlockAt(3), settings, 0))
            {
                Assert.IsFalse(guardEngine.VerifyControllerScript(accountId, 1UL, ReadOnlyMemory<byte>.Empty, new byte[] { 1 }));
                Assert.IsFalse(guardEngine.VerifyControllerScript(accountId, 1UL, controller, new byte[] { 1 }));
            }
            using (var lowGasEngine = ApplicationEngine.Create(TriggerType.Application, openTx, snapshot.CloneCache(), BlockAt(3), settings, 1))
            {
                Assert.IsFalse(lowGasEngine.VerifyControllerScript(accountId, 1UL, new byte[] { 0xff }, new byte[] { 1 }, freeLive: true));
            }

            // 4. OracleResponse liveness: valid while account remains at version 1, rejected once rotated to version 2.
            using var cwSb = new ScriptBuilder();
            cwSb.EmitPush(proxyAddress);
            cwSb.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
            var origTx = new Transaction
            {
                Version = 0,
                Nonce = 400,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.Global }],
                Attributes = [],
                Script = cwSb.ToArray(),
                Witnesses = []
            };
            byte[] globalDigest = SmartAccountProtocol.ComputeSigningDigest(
                settings.Network, NativeContract.SmartAccount.Hash, accountId, 1UL, origTx.Hash.GetSpan());
            origTx.Witnesses =
            [
                new Witness
                {
                    InvocationScript = SmartAccountProtocol.EncodeDataPush(Crypto.Sign(globalDigest, kp.PrivateKey, ECCurve.Secp256r1)),
                    VerificationScript = SmartAccountProtocol.CreateProxyScript(accountId)
                }
            ];

            // Persist origTx and an OracleRequest referencing origTx.Hash in Ledger + Oracle storage.
            const ulong requestId = 1UL;
            var oracleSnap = snapshot.CloneCache();
            oracleSnap.Add(new KeyBuilder(NativeContract.Ledger.Id, 11).Add(origTx.Hash),
                new StorageItem(new TransactionState { BlockIndex = 2, Transaction = origTx }));
            oracleSnap.Add(new KeyBuilder(NativeContract.Oracle.Id, 7).AddBigEndian(requestId),
                new StorageItem(new OracleRequest
                {
                    OriginalTxid = origTx.Hash,
                    GasForResponse = Gas,
                    Url = "https://example.org",
                    CallbackContract = proxyAddress,
                    CallbackMethod = "cb",
                    UserData = []
                }));

            var oracleRespTx = new Transaction
            {
                Version = 0,
                Nonce = 401,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = NativeContract.Oracle.Hash, Scopes = WitnessScope.None }],
                Attributes = [new OracleResponse { Id = requestId, Code = OracleResponseCode.Success, Result = ReadOnlyMemory<byte>.Empty }],
                Script = cwSb.ToArray(),
                Witnesses = [Witness.Empty]
            };

            // Before rotation (version == 1): OracleResponse live CheckWitness(proxyAddress) succeeds.
            using (var okOracleEngine = ExecuteTx(oracleSnap.CloneCache(), oracleRespTx, 3))
            {
                Assert.AreEqual(VMState.HALT, okOracleEngine.State, okOracleEngine.FaultException?.ToString());
                Assert.IsTrue(okOracleEngine.ResultStack.Pop().GetBoolean());
            }

            // Rotate account to controller2 (version == 2), then execute the delayed OracleResponse: MUST return false.
            using var rotSb = new ScriptBuilder();
            rotSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, controller2);
            var rotTx = BuildProxyTx(proxyAddress, accountId, rotSb.ToArray(),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 1);
            using (var rotEngine = ExecuteTx(oracleSnap, rotTx, 3))
                Assert.AreEqual(VMState.HALT, rotEngine.State, rotEngine.FaultException?.ToString());

            using (var staleOracleEngine = ExecuteTx(oracleSnap.CloneCache(), oracleRespTx, 4))
            {
                Assert.AreEqual(VMState.HALT, staleOracleEngine.State, staleOracleEngine.FaultException?.ToString());
                Assert.IsFalse(staleOracleEngine.ResultStack.Pop().GetBoolean());
            }
        }

        [TestMethod]
        public void VerificationTriggerDisablesDryRunAndMetersSmartAccountCheckWitness()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var kp = new KeyPair(SHA256.HashData("sa-verification-trigger"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccountProtocol.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccountProtocol.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // 1. IsDryRun must be false for TriggerType.Verification even when persistingBlock is null.
            using (var verifyFlagEngine = ApplicationEngine.Create(TriggerType.Verification, null, snapshot.CloneCache(), persistingBlock: null, settings, Gas))
                Assert.IsFalse(verifyFlagEngine.IsDryRun);
            using (var appDryFlagEngine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), persistingBlock: null, settings, Gas))
                Assert.IsTrue(appDryFlagEngine.IsDryRun);

            // Register the SmartAccount on-chain (version 1).
            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1), version: 0);
            using (var openEngine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, openEngine.State, openEngine.FaultException?.ToString());

            using var cwSb = new ScriptBuilder();
            cwSb.EmitPush(proxyAddress);
            cwSb.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
            byte[] cwScript = cwSb.ToArray();

            // 2. During TriggerType.Verification, CheckWitness(registeredSmartAccountAddress) with empty or absent witness MUST return false.
            var emptyWitnessTx = new Transaction
            {
                Version = 0,
                Nonce = 500,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.Global }],
                Attributes = [],
                Script = new byte[] { (byte)OpCode.NOP },
                Witnesses = [Witness.Empty]
            };
            using (var emptyVerifyEngine = ApplicationEngine.Create(TriggerType.Verification, emptyWitnessTx, snapshot.CloneCache(), persistingBlock: null, settings, Gas))
            {
                Assert.IsFalse(emptyVerifyEngine.IsDryRun);
                emptyVerifyEngine.LoadScript(cwScript);
                Assert.AreEqual(VMState.HALT, emptyVerifyEngine.Execute(), emptyVerifyEngine.FaultException?.ToString());
                Assert.IsFalse(emptyVerifyEngine.ResultStack.Pop().GetBoolean());
            }

            var absentWitnessTx = new Transaction
            {
                Version = 0,
                Nonce = 501,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.Global }],
                Attributes = [],
                Script = new byte[] { (byte)OpCode.NOP },
                Witnesses = []
            };
            using (var absentVerifyEngine = ApplicationEngine.Create(TriggerType.Verification, absentWitnessTx, snapshot.CloneCache(), persistingBlock: null, settings, Gas))
            {
                absentVerifyEngine.LoadScript(cwScript);
                Assert.AreEqual(VMState.HALT, absentVerifyEngine.Execute(), absentVerifyEngine.FaultException?.ToString());
                Assert.IsFalse(absentVerifyEngine.ResultStack.Pop().GetBoolean());
            }

            // 3. Baseline CheckWitness cost for a regular signer during TriggerType.Verification (no controller execution).
            UInt160 regularSigner = Contract.CreateSignatureRedeemScript(kp.PublicKey).ToScriptHash();
            using var regularCwSb = new ScriptBuilder();
            regularCwSb.EmitPush(regularSigner);
            regularCwSb.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
            var regularTx = new Transaction
            {
                Version = 0,
                Nonce = 502,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = regularSigner, Scopes = WitnessScope.Global }],
                Attributes = [],
                Script = new byte[] { (byte)OpCode.NOP },
                Witnesses = [Witness.Empty]
            };
            long baselineFee;
            using (var baselineEngine = ApplicationEngine.Create(TriggerType.Verification, regularTx, snapshot.CloneCache(), persistingBlock: null, settings, Gas))
            {
                baselineEngine.LoadScript(regularCwSb.ToArray());
                Assert.AreEqual(VMState.HALT, baselineEngine.Execute(), baselineEngine.FaultException?.ToString());
                Assert.IsTrue(baselineEngine.ResultStack.Pop().GetBoolean());
                baselineFee = baselineEngine.FeeConsumed;
            }

            // 4. CheckWitness(smartAccountAddress) during TriggerType.Verification with a valid proxy witness
            //    must meter controller execution gas into the verification engine (no freeLive credit).
            var signedTx = new Transaction
            {
                Version = 0,
                Nonce = 503,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.Global }],
                Attributes = [],
                Script = new byte[] { (byte)OpCode.NOP },
                Witnesses = []
            };
            byte[] digest = SmartAccountProtocol.ComputeSigningDigest(
                settings.Network, NativeContract.SmartAccount.Hash, accountId, 1UL, signedTx.Hash.GetSpan());
            signedTx.Witnesses =
            [
                new Witness
                {
                    InvocationScript = SmartAccountProtocol.EncodeDataPush(Crypto.Sign(digest, kp.PrivateKey, ECCurve.Secp256r1)),
                    VerificationScript = SmartAccountProtocol.CreateProxyScript(accountId)
                }
            ];

            long meteredFee;
            using (var okVerifyEngine = ApplicationEngine.Create(TriggerType.Verification, signedTx, snapshot.CloneCache(), persistingBlock: null, settings, Gas))
            {
                okVerifyEngine.LoadScript(cwScript);
                Assert.AreEqual(VMState.HALT, okVerifyEngine.Execute(), okVerifyEngine.FaultException?.ToString());
                Assert.IsTrue(okVerifyEngine.ResultStack.Pop().GetBoolean());
                meteredFee = okVerifyEngine.FeeConsumed;
                Assert.IsGreaterThan(baselineFee, meteredFee);
            }

            // Tight budget sufficient for CheckWitness syscall alone, but below controller execution cost -> FAULT.
            long tightBudget = baselineFee + (meteredFee - baselineFee) / 2;
            using (var lowGasVerifyEngine = ApplicationEngine.Create(TriggerType.Verification, signedTx, snapshot.CloneCache(), persistingBlock: null, settings, tightBudget))
            {
                lowGasVerifyEngine.LoadScript(cwScript);
                Assert.AreEqual(VMState.FAULT, lowGasVerifyEngine.Execute());
                Assert.Contains("Insufficient GAS", lowGasVerifyEngine.FaultException?.GetBaseException().Message ?? "");
            }

            // 5. Same metering enforcement for uninitialized SmartAccount opening path (no freeOpening credit).
            var kpOpening = new KeyPair(SHA256.HashData("sa-verification-opening"u8));
            byte[] openingController = SmartAccountTemplates.CreateEcdsaControllerScript(kpOpening.PublicKey.EncodePoint(true));
            UInt160 openingAccountId = SmartAccountProtocol.GetAccountId(openingController);
            UInt160 openingProxy = SmartAccountProtocol.GetAccountAddress(openingAccountId);
            var openingTx = new Transaction
            {
                Version = 0,
                Nonce = 504,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = openingProxy, Scopes = WitnessScope.Global }],
                Attributes = [],
                Script = SmartAccountTemplates.BuildCreateAccountPrefixScript(openingController),
                Witnesses = []
            };
            byte[] openingDigest = SmartAccountProtocol.ComputeSigningDigest(
                settings.Network, NativeContract.SmartAccount.Hash, openingAccountId, 0UL, openingTx.Hash.GetSpan());
            openingTx.Witnesses =
            [
                new Witness
                {
                    InvocationScript = SmartAccountProtocol.EncodeDataPush(Crypto.Sign(openingDigest, kpOpening.PrivateKey, ECCurve.Secp256r1)),
                    VerificationScript = SmartAccountProtocol.CreateProxyScript(openingAccountId)
                }
            ];

            using var openingCwSb = new ScriptBuilder();
            openingCwSb.EmitPush(openingProxy);
            openingCwSb.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
            byte[] openingCwScript = openingCwSb.ToArray();

            long openingMeteredFee;
            using (var okOpeningEngine = ApplicationEngine.Create(TriggerType.Verification, openingTx, snapshot.CloneCache(), persistingBlock: null, settings, Gas))
            {
                okOpeningEngine.LoadScript(openingCwScript);
                Assert.AreEqual(VMState.HALT, okOpeningEngine.Execute(), okOpeningEngine.FaultException?.ToString());
                Assert.IsTrue(okOpeningEngine.ResultStack.Pop().GetBoolean());
                openingMeteredFee = okOpeningEngine.FeeConsumed;
                Assert.IsGreaterThan(baselineFee, openingMeteredFee);
            }

            long openingTightBudget = baselineFee + (openingMeteredFee - baselineFee) / 2;
            using (var lowGasOpeningEngine = ApplicationEngine.Create(TriggerType.Verification, openingTx, snapshot.CloneCache(), persistingBlock: null, settings, openingTightBudget))
            {
                lowGasOpeningEngine.LoadScript(openingCwScript);
                Assert.AreEqual(VMState.FAULT, lowGasOpeningEngine.Execute());
                Assert.Contains("Insufficient GAS", lowGasOpeningEngine.FaultException?.GetBaseException().Message ?? "");
            }
        }

        [TestMethod]
        public void PreIaraGovernanceMatchesHistoricalRulesUntilIaraActivation()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache();
            UInt160 committeeAddr = NativeContract.NEO.GetCommitteeAddress(snapshot);
            UInt160 controlAddr = UInt160.Parse("0x0000000000000000000000000000000000001234");

            ApplicationEngine CallBlockAccount(DataCache snap, UInt160 target, uint height)
            {
                using var sb = new ScriptBuilder();
                sb.EmitDynamicCall(NativeContract.Policy.Hash, "blockAccount", target);
                var tx = new Transaction
                {
                    Version = 0,
                    Nonce = height + 1000,
                    SystemFee = 5 * Gas,
                    NetworkFee = Gas,
                    ValidUntilBlock = height + 100,
                    Signers = [new Signer { Account = committeeAddr, Scopes = WitnessScope.CalledByEntry }],
                    Attributes = [],
                    Script = sb.ToArray(),
                    Witnesses = [Witness.Empty]
                };
                return ExecuteTx(snap, tx, height);
            }

            // 1. Iara unconfigured: SmartAccount.Hash behaves identically to an ordinary address; existing natives still fault.
            var unconfiguredSnap = snapshot.CloneCache();
            using (var eControl = CallBlockAccount(unconfiguredSnap, controlAddr, 1))
            {
                Assert.AreEqual(VMState.HALT, eControl.State, eControl.FaultException?.ToString());
                Assert.IsTrue(eControl.ResultStack.Pop().GetBoolean());
                Assert.IsTrue(NativeContract.Policy.IsBlocked(unconfiguredSnap, controlAddr));
            }
            using (var eSaUnconfigured = CallBlockAccount(unconfiguredSnap, NativeContract.SmartAccount.Hash, 1))
            {
                Assert.AreEqual(VMState.HALT, eSaUnconfigured.State, eSaUnconfigured.FaultException?.ToString());
                Assert.IsTrue(eSaUnconfigured.ResultStack.Pop().GetBoolean());
                Assert.IsTrue(NativeContract.Policy.IsBlocked(unconfiguredSnap, NativeContract.SmartAccount.Hash));
            }
            using (var eGas = CallBlockAccount(unconfiguredSnap, NativeContract.GAS.Hash, 1))
            {
                Assert.AreEqual(VMState.FAULT, eGas.State);
                Assert.Contains("Cannot block a native contract", eGas.FaultException?.GetBaseException().Message ?? "");
            }

            // 2. Iara scheduled at height 10: at height 9 (H - 1), blocking SmartAccount.Hash still HALTs.
            const uint iaraHeight = 10;
            var beforeSnap = snapshot.CloneCache();
            beforeSnap.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(iaraHeight));
            using (var eBefore = CallBlockAccount(beforeSnap, NativeContract.SmartAccount.Hash, iaraHeight - 1))
            {
                Assert.AreEqual(VMState.HALT, eBefore.State, eBefore.FaultException?.ToString());
                Assert.IsTrue(eBefore.ResultStack.Pop().GetBoolean());
                Assert.IsTrue(NativeContract.Policy.IsBlocked(beforeSnap, NativeContract.SmartAccount.Hash));
            }

            // 3. Once OnPersist at height 10 deploys SmartAccount, Policy.blockAccount(SmartAccount.Hash) FAULTs as a native contract.
            var activeSnap = snapshot.CloneCache();
            activeSnap.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(iaraHeight));
            using (var persistSb = new ScriptBuilder())
            using (var persistEngine = ApplicationEngine.Create(TriggerType.OnPersist, null, activeSnap, BlockAt(iaraHeight), settings))
            {
                persistSb.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
                persistEngine.LoadScript(persistSb.ToArray());
                Assert.AreEqual(VMState.HALT, persistEngine.Execute(), persistEngine.FaultException?.ToString());
            }

            using (var eAtH = CallBlockAccount(activeSnap.CloneCache(), NativeContract.SmartAccount.Hash, iaraHeight))
            {
                Assert.AreEqual(VMState.FAULT, eAtH.State);
                Assert.Contains("Cannot block a native contract", eAtH.FaultException?.GetBaseException().Message ?? "");
            }
            using (var eAtHPlus1 = CallBlockAccount(activeSnap.CloneCache(), NativeContract.SmartAccount.Hash, iaraHeight + 1))
            {
                Assert.AreEqual(VMState.FAULT, eAtHPlus1.State);
                Assert.Contains("Cannot block a native contract", eAtHPlus1.FaultException?.GetBaseException().Message ?? "");
            }

            // 4. NativeContract.IsNative hardfork helper and VerifyWitness guard coverage across null/pre-Iara/post-Iara snapshots.
            Assert.IsFalse(NativeContract.IsNative(controlAddr, settings, null, 0));
            Assert.IsTrue(NativeContract.IsNative(NativeContract.GAS.Hash, settings, null, 0));
            Assert.AreEqual(settings.IsHardforkEnabled(Hardfork.HF_Iara, 0),
                NativeContract.IsNative(NativeContract.SmartAccount.Hash, settings, null, 0));
            Assert.IsFalse(NativeContract.IsNative(NativeContract.SmartAccount.Hash, settings, beforeSnap, iaraHeight - 1));
            Assert.IsTrue(NativeContract.IsNative(NativeContract.SmartAccount.Hash, settings, activeSnap, iaraHeight));

            // 5. Additional SmartAccount guard branches: non-Application trigger on mutating call, mismatched witness in CreateAccount,
            //    and uninitialized Verify / live CheckWitness with missing or mismatched createAccount prefix.
            var guardSnap = CreateIaraActivatedSnapshot(1);
            var kpGuard = new KeyPair(SHA256.HashData("sa-extra-guards"u8));
            byte[] cGuard = SmartAccountTemplates.CreateEcdsaControllerScript(kpGuard.PublicKey.EncodePoint(true));
            UInt160 idGuard = SmartAccountProtocol.GetAccountId(cGuard);
            UInt160 proxyGuard = SmartAccountProtocol.GetAccountAddress(idGuard);
            MintGas(guardSnap, proxyGuard, 20 * Gas);

            byte[] openGuardScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(cGuard);
            using (var nonAppEngine = ApplicationEngine.Create(TriggerType.Verification, null, guardSnap.CloneCache(), persistingBlock: null, settings, 2 * Gas))
            {
                nonAppEngine.LoadScript(openGuardScript, configureState: p => p.CallFlags = CallFlags.All);
                Assert.AreEqual(VMState.FAULT, nonAppEngine.Execute());
                Assert.Contains(SmartAccountProtocol.ErrorUnauthorized, nonAppEngine.FaultException?.GetBaseException().Message ?? "");
            }

            // CreateAccount with Signers.Length != Witnesses.Length and with mismatched witness script -> SA_UNAUTHORIZED.
            var mismatchLenTx = new Transaction
            {
                Version = 0,
                Nonce = 801,
                SystemFee = 2 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyGuard, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = openGuardScript,
                Witnesses = []
            };
            using (var e = ExecuteTx(guardSnap.CloneCache(), mismatchLenTx, 2))
                Assert.AreEqual(VMState.FAULT, e.State);

            var wrongWitnessTx = new Transaction
            {
                Version = 0,
                Nonce = 802,
                SystemFee = 2 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyGuard, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = openGuardScript,
                Witnesses = [Witness.Empty]
            };
            using (var e = ExecuteTx(guardSnap.CloneCache(), wrongWitnessTx, 2))
                Assert.AreEqual(VMState.FAULT, e.State);

            var emptyProofWitnessTx = new Transaction
            {
                Version = 0,
                Nonce = 803,
                SystemFee = 2 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyGuard, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = openGuardScript,
                Witnesses = [new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = SmartAccountProtocol.CreateProxyScript(idGuard) }]
            };
            using (var e = ExecuteTx(guardSnap.CloneCache(), emptyProofWitnessTx, 2))
                Assert.AreEqual(VMState.FAULT, e.State);

            // Uninitialized account with non-createAccount tx.Script fails both VerifyWitness and IsProxyWitnessLiveInSnapshot.
            var noPrefixUninitTx = BuildProxyTx(proxyGuard, idGuard, [(byte)OpCode.PUSH1], _ => new byte[64], version: 0);
            Assert.IsFalse(noPrefixUninitTx.VerifyWitnesses(settings, guardSnap, Gas));
            using (var liveGuardEngine = ApplicationEngine.Create(TriggerType.Application, noPrefixUninitTx, guardSnap.CloneCache(), BlockAt(2), settings, Gas))
            {
                Assert.IsFalse(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(liveGuardEngine, noPrefixUninitTx, false, 0, idGuard));
                Assert.IsFalse(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(liveGuardEngine, noPrefixUninitTx, false, -1, idGuard));
                Assert.IsFalse(NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(liveGuardEngine, noPrefixUninitTx, false, 0, UInt160.Zero));
            }
        }
    }
}
