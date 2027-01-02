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
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.UnitTests.Cryptography;
using Neo.UnitTests.Extensions;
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
                SmartAccount.EncodeDataPush(new byte[proofSize]);

            public static byte[] BuildCreateAccountPrefixScript(ReadOnlySpan<byte> initialVerificationScript, ReadOnlySpan<byte> trailingScript = default)
            {
                byte[] push = SmartAccount.EncodeDataPush(initialVerificationScript);
                byte[] tail = SmartAccount.CreateAccountTail;
                byte[] script = new byte[push.Length + tail.Length + trailingScript.Length];
                push.CopyTo(script, 0);
                tail.CopyTo(script, push.Length);
                if (!trailingScript.IsEmpty)
                    trailingScript.CopyTo(script.AsSpan(push.Length + tail.Length));
                return script;
            }

            public static void EmitSignData(ScriptBuilder sb)
            {
                // GetSignData starts with a little-endian uint. VM integers are signed and variable-length.
                sb.EmitSysCall(ApplicationEngine.System_Runtime_GetNetwork);
                sb.EmitPush(4);
                sb.Emit(OpCode.NEWBUFFER);
                sb.Emit(OpCode.CAT);
                sb.EmitPush(4);
                sb.Emit(OpCode.LEFT);
                sb.EmitSysCall(ApplicationEngine.System_Runtime_GetScriptContainer);
                sb.EmitPush(0); // Transaction.Hash
                sb.Emit(OpCode.PICKITEM);
                sb.Emit(OpCode.CAT);
                sb.Emit(OpCode.CONVERT, [(byte)VM.Types.StackItemType.ByteString]);
            }

            public static byte[] CreatePqControllerScript(string cryptoLibMethod, ReadOnlySpan<byte> publicKey)
            {
                using ScriptBuilder sb = new();
                sb.EmitPush(publicKey);
                EmitSignData(sb);
                sb.EmitPush(3);
                sb.Emit(OpCode.PACK);
                sb.EmitPush((byte)CallFlags.ReadOnly);
                sb.EmitPush(cryptoLibMethod);
                sb.EmitPush(NativeContract.CryptoLib.Hash.GetSpan());
                sb.EmitSysCall(ApplicationEngine.System_Contract_Call);
                return sb.ToArray();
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
                EmitSignData(sb);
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

                int[] pushSizes = new int[n];
                for (int i = 0; i < n; i++)
                    pushSizes[i] = SmartAccount.DataPushSize(members[i].SignatureBytes);
                Array.Sort(pushSizes);
                int maxInvBytes = (n - thresholdM) * SmartAccount.DataPushSize(0);
                for (int i = n - thresholdM; i < n; i++)
                    maxInvBytes = checked(maxInvBytes + pushSizes[i]);
                if (n > 1)
                {
                    using ScriptBuilder packSb = new();
                    packSb.EmitPush(n);
                    packSb.Emit(OpCode.PACK);
                    maxInvBytes = checked(maxInvBytes + packSb.Length);
                }
                if (maxInvBytes > Witness.MaxInvocationScript)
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

                void EmitLoadArg(int index)
                {
                    if (index < 7) sb.Emit((OpCode)((byte)OpCode.LDARG0 + index));
                    else sb.Emit(OpCode.LDARG, [(byte)index]);
                }

                sb.Emit(OpCode.DEPTH);
                sb.EmitPush(n);
                sb.Emit(OpCode.EQUAL);
                sb.Emit(OpCode.ASSERT);
                sb.Emit(OpCode.INITSLOT, [2, (byte)n]);
                EmitSignData(sb);
                sb.Emit(OpCode.STLOC0);
                sb.EmitPush(0);
                sb.Emit(OpCode.STLOC1);

                for (int i = 0; i < n; i++)
                {
                    var m = members[i];
                    EmitLoadArg(i);
                    sb.Emit(OpCode.SIZE);
                    int skipJump = EmitJump(OpCode.JMPIFNOT_L);

                    if (m.CurveHash is { } curve)
                        sb.EmitPush((byte)curve);
                    EmitLoadArg(i);
                    sb.EmitPush(m.PublicKey);
                    sb.Emit(OpCode.LDLOC0);
                    sb.EmitPush(m.CurveHash.HasValue ? 4 : 3);
                    sb.Emit(OpCode.PACK);
                    sb.EmitPush((byte)CallFlags.ReadOnly);
                    sb.EmitPush(m.CryptoLibMethod);
                    sb.EmitPush(NativeContract.CryptoLib.Hash.GetSpan());
                    sb.EmitSysCall(ApplicationEngine.System_Contract_Call);
                    failJumps.Add(EmitJump(OpCode.JMPIFNOT_L));

                    sb.Emit(OpCode.LDLOC1);
                    sb.Emit(OpCode.INC);
                    sb.Emit(OpCode.STLOC1);

                    resolvedJumps.Add((skipJump, sb.Length));
                }

                sb.Emit(OpCode.LDLOC1);
                sb.EmitPush(thresholdM);
                sb.Emit(OpCode.GE);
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

        private static byte[] SignFalconPadded(AsymmetricKeyParameter privateKey, byte[] signData, string nonceTag)
        {
            var random = SecureRandom.GetInstance("SHA256PRNG", false);
            random.SetSeed(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(nonceTag)));
            var signer = new FalconSigner();
            signer.Init(true, new ParametersWithRandom(privateKey, random));
            for (int i = 0; i < 16; i++)
            {
                var sig = signer.GenerateSignature(signData);
                if (sig.Length <= SmartAccountTemplates.Falcon1024SignatureSize)
                {
                    Array.Resize(ref sig, SmartAccountTemplates.Falcon1024SignatureSize);
                    return sig;
                }
            }
            throw new CryptographicException("Unable to generate Falcon padded signature within 1280 bytes.");
        }

        private static byte[] EncodeProxyArgs(ReadOnlySpan<byte[]> args)
        {
            using ScriptBuilder sb = new();
            if (args.Length == 1)
            {
                sb.EmitRaw(SmartAccount.EncodeDataPush(args[0]));
                return sb.ToArray();
            }
            // Push last-to-first, then PACK so args[0..n-1] are in top-first order.
            for (int i = args.Length - 1; i >= 0; i--)
                sb.EmitRaw(SmartAccount.EncodeDataPush(args[i]));
            sb.EmitPush(args.Length);
            sb.Emit(OpCode.PACK);
            return sb.ToArray();
        }

        private static Transaction BuildProxyTx(UInt160 proxyAddress, UInt160 accountId, byte[] script,
            Func<byte[], byte[][]> argsBuilder, long sysFee = 5 * Gas, long netFee = Gas, uint validUntil = 100)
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
            byte[][] args = argsBuilder(tx.GetSignData(TestProtocolSettings.Default.Network));
            tx.Witnesses =
            [
                new Witness
                {
                    InvocationScript = EncodeProxyArgs(args),
                    VerificationScript = SmartAccount.CreateProxyScript(accountId)
                }
            ];
            return tx;
        }

        private static Transaction BuildProxyTx(UInt160 proxyAddress, UInt160 accountId, byte[] script,
            Func<byte[], byte[]> sign, long sysFee = 5 * Gas, long netFee = Gas, uint validUntil = 100) =>
            BuildProxyTx(proxyAddress, accountId, script, data => [sign(data)], sysFee, netFee, validUntil);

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
            Assert.AreEqual(SmartAccount.CoreHash, NativeContract.SmartAccount.Hash);
            Assert.AreEqual(-13, NativeContract.SmartAccount.Id);

            // Not deployed before HF_Iara.
            Assert.IsNull(NativeContract.ContractManagement.GetContract(snapshot, NativeContract.SmartAccount.Hash));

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

            // Run OnPersist at height: SmartAccount is deployed with 6 methods and 2 events.
            using (var script = new ScriptBuilder())
            using (var engine = ApplicationEngine.Create(TriggerType.OnPersist, null, snapshot, BlockAt(height), settings))
            {
                script.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
                engine.LoadScript(script.ToArray());
                Assert.AreEqual(VMState.HALT, engine.Execute());
            }

            var state = NativeContract.ContractManagement.GetContract(snapshot, NativeContract.SmartAccount.Hash);
            Assert.IsNotNull(state);

            var methodNames = state.Manifest.Abi.Methods.Select(m => m.Name).ToArray();
            Assert.AreSequenceEqual(
                new[]
                {
                    "createAccount",
                    "getAccountAddress",
                    "getVerificationScript",
                    "updateVerificationScript",
                    "verify"
                },
                methodNames);
            var eventNames = state.Manifest.Abi.Events.Select(e => e.Name).ToArray();
            Assert.AreSequenceEqual(
                new[] { "AccountCreated", "VerificationScriptUpdated" },
                eventNames);
            var updatedEvent = state.Manifest.Abi.Events.Single(e => e.Name == "VerificationScriptUpdated");
            Assert.AreSequenceEqual(
                new[] { "accountId", "scriptHash" },
                updatedEvent.Parameters.Select(p => p.Name).ToArray());
            var verifyMethod = state.Manifest.Abi.Methods.Single(m => m.Name == "verify");
            Assert.AreSequenceEqual(
                new[] { "accountId", "proof" },
                verifyMethod.Parameters.Select(p => p.Name).ToArray());
            Assert.AreSequenceEqual(
                new[] { ContractParameterType.Hash160, ContractParameterType.Any },
                verifyMethod.Parameters.Select(p => p.Type).ToArray());
        }

        [TestMethod]
        public void ProxyScriptAndPrefixParsingEnforceCanonicalEncodings()
        {
            var kp = new KeyPair(SHA256.HashData("sa-canonical-encoding"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            Assert.AreEqual(controller.ToScriptHash(), accountId);

            byte[] proxy = SmartAccount.CreateProxyScript(accountId);
            Assert.HasCount(SmartAccount.ProxyScriptLength, proxy);
            Assert.IsTrue(SmartAccount.IsProxyVerificationScript(proxy, out UInt160 parsed));
            Assert.AreEqual(accountId, parsed);
            Assert.AreEqual(proxy.ToScriptHash(), SmartAccount.GetAccountAddress(accountId));

            // Mutating any byte or zeroing accountId breaks proxy recognition.
            byte[] badProxy = (byte[])proxy.Clone();
            badProxy[^1] ^= 1;
            Assert.IsFalse(SmartAccount.IsProxyVerificationScript(badProxy, out _));
            byte[] badOpProxy = (byte[])proxy.Clone();
            badOpProxy[0] ^= 1;
            Assert.IsFalse(SmartAccount.IsProxyVerificationScript(badOpProxy, out _));
            byte[] zeroIdProxy = (byte[])proxy.Clone();
            zeroIdProxy.AsSpan(2, 20).Clear();
            Assert.IsFalse(SmartAccount.IsProxyVerificationScript(zeroIdProxy, out _));

            // Canonical createAccount prefix with trailing bytes parses the exact initial script.
            byte[] opening = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller, [(byte)OpCode.NOP]);
            Assert.IsTrue(SmartAccount.TryReadCreateAccountPrefix(opening, out ReadOnlyMemory<byte> extracted));
            Assert.IsTrue(controller.AsSpan().SequenceEqual(extracted.Span));
        }

        [TestMethod]
        public void ProxyScriptMatchesStandardSignDataReferenceVectors()
        {
            byte[] key1 = Convert.FromHexString("03b209fd4f53a7170ea4444e0cb0a6bb6a53c2bd016926989cf85f9b0fba17a70c");
            byte[] key2 = Convert.FromHexString("02df48f60e8f3e01c48ff40b9b7f1310d7a8b2a193188befe1c2e3df740e895093");
            byte[] key3 = Convert.FromHexString("03b8d9d5771d8f513aa0869b9cc8d50986403b78c6da36890638c3d46a5adce04a");

            // TC-1: Single-key controller.
            byte[] tc1Controller = SmartAccountTemplates.CreateEcdsaControllerScript(key1);
            Assert.HasCount(105, tc1Controller);
            var tc1AccountId = SmartAccount.GetAccountId(tc1Controller);
            Assert.AreEqual(new UInt160(Convert.FromHexString("015322c243091a62c93aada10db307cb995cc0dc")), tc1AccountId);
            byte[] tc1ExpectedScript = Convert.FromHexString(
                "0c14015322c243091a62c93aada10db307cb995cc0dc12c0150c067665726966790c148480150c393799ced53e53c5fa7e7d22f0c38d3941627d5b52");
            var tc1ExpectedAddress = new UInt160(Convert.FromHexString("1fe06d05b2a3d3c4a0ec3b629b20e96769ae3245"));

            byte[] tc1ProxyScript = SmartAccount.CreateProxyScript(tc1AccountId);
            Assert.HasCount(SmartAccount.ProxyScriptLength, tc1ProxyScript);
            Assert.AreSequenceEqual(tc1ExpectedScript, tc1ProxyScript);
            Assert.IsTrue(SmartAccount.IsProxyVerificationScript(tc1ExpectedScript, out UInt160 tc1ParsedId));
            Assert.AreEqual(tc1AccountId, tc1ParsedId);
            UInt160 tc1Address = SmartAccount.GetAccountAddress(tc1AccountId);
            Assert.AreEqual(tc1ExpectedAddress, tc1Address);
            Assert.AreEqual("NNpWz5uVRAjH8E4Cfoi641RetsFYuvWwuc", tc1Address.ToAddress(0x35));

            // TC-2: Direct 2-of-3 controller.
            byte[] tc2Controller = SmartAccountTemplates.CreateThresholdControllerScript(2,
            [
                new("verifyWithECDsa", key1, 64, NamedCurveHash.secp256r1SHA256),
                new("verifyWithECDsa", key2, 64, NamedCurveHash.secp256r1SHA256),
                new("verifyWithECDsa", key3, 64, NamedCurveHash.secp256r1SHA256)
            ]);
            Assert.HasCount(339, tc2Controller);
            var tc2AccountId = SmartAccount.GetAccountId(tc2Controller);
            Assert.AreEqual(new UInt160(Convert.FromHexString("817b09b4ff98cd9166a88245fd2f0d982fb9a0ea")), tc2AccountId);
            byte[] tc2ExpectedScript = Convert.FromHexString(
                "0c14817b09b4ff98cd9166a88245fd2f0d982fb9a0ea12c0150c067665726966790c148480150c393799ced53e53c5fa7e7d22f0c38d3941627d5b52");

            var tc2ExpectedAddress = new UInt160(Convert.FromHexString("7588c46184886e3aa865d2867fad05665142f00a"));

            byte[] tc2ProxyScript = SmartAccount.CreateProxyScript(tc2AccountId);
            Assert.HasCount(SmartAccount.ProxyScriptLength, tc2ProxyScript);
            Assert.AreSequenceEqual(tc2ExpectedScript, tc2ProxyScript);
            Assert.IsTrue(SmartAccount.IsProxyVerificationScript(tc2ExpectedScript, out UInt160 tc2ParsedId));
            Assert.AreEqual(tc2AccountId, tc2ParsedId);
            UInt160 tc2Address = SmartAccount.GetAccountAddress(tc2AccountId);
            Assert.AreEqual(tc2ExpectedAddress, tc2Address);
            Assert.AreEqual("NWdS5woe2E91xSwuqxYcER4S8cryKXWuyR", tc2Address.ToAddress(0x35));

            // TC-3: Proof push encoding and witness serialized lengths.
            Assert.AreEqual(67, SmartAccount.DataPushSize(65));
            byte[] inv65 = SmartAccount.EncodeDataPush(new byte[65]);
            Assert.HasCount(67, inv65);
            Assert.AreEqual((byte)OpCode.PUSHDATA1, inv65[0]);
            Assert.AreEqual(65, inv65[1]);
            var witness65 = new Witness
            {
                InvocationScript = inv65,
                VerificationScript = tc1ProxyScript
            };
            Assert.AreEqual(129, witness65.Size);

            Assert.AreEqual(3313, SmartAccount.DataPushSize(3310));
            byte[] inv3310 = SmartAccount.EncodeDataPush(new byte[3310]);
            Assert.HasCount(3313, inv3310);
            Assert.AreEqual((byte)OpCode.PUSHDATA2, inv3310[0]);
            Assert.AreEqual(3310, BinaryPrimitives.ReadUInt16LittleEndian(inv3310.AsSpan(1, 2)));
            Assert.AreEqual(3377, inv3310.GetVarSize() + tc1ProxyScript.GetVarSize());

            byte[] invTwo64 = EncodeProxyArgs([new byte[64], new byte[64]]);
            Assert.HasCount(134, invTwo64);
            Assert.AreEqual(196, invTwo64.GetVarSize() + tc2ProxyScript.GetVarSize());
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

            UInt160 accountId = SmartAccount.GetAccountId(controllerV1);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            UInt160 recipient = UInt160.Parse("0x0102030405060708090a0b0c0d0e0f1011121314");

            // Fund the permanent address offline before the account exists on-chain.
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // 1. Atomic open-and-pay: createAccount(controllerV1) + GAS.transfer(proxyAddress, recipient, 2 GAS).
            using var trailing = new ScriptBuilder();
            trailing.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", proxyAddress, recipient, (BigInteger)(2 * Gas), null);
            trailing.Emit(OpCode.ASSERT);
            byte[] openAndPayScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(controllerV1, trailing.ToArray());

            var openTx = BuildProxyTx(proxyAddress, accountId, openAndPayScript,
                d => SignFalconPadded(sk1, d, "falcon-open-nonce"));
            Assert.AreEqual(VerifyResult.Succeed, openTx.VerifyStateDependent(settings, snapshot, new(), []));
            Assert.IsTrue(openTx.VerifyWitnesses(settings, snapshot, openTx.NetworkFee));

            using (var engine = ExecuteTx(snapshot, openTx, 2))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsTrue(engine.Notifications.Any(n => n.ScriptHash == NativeContract.SmartAccount.Hash && n.EventName == "AccountCreated"));
            }
            Assert.AreEqual((BigInteger)(2 * Gas), NativeContract.GAS.BalanceOf(snapshot, recipient));

            // 2. Subsequent payment uses only the 60 B proxy script and 1,280 B Falcon signature.
            using var payScript = new ScriptBuilder();
            payScript.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", proxyAddress, recipient, (BigInteger)(3 * Gas), null);
            payScript.Emit(OpCode.ASSERT);

            var payTx = BuildProxyTx(proxyAddress, accountId, payScript.ToArray(),
                d => SignFalconPadded(sk1, d, "falcon-pay-v1"));
            Assert.AreEqual(VerifyResult.Succeed, payTx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot, payTx, 3))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
            Assert.AreEqual((BigInteger)(5 * Gas), NativeContract.GAS.BalanceOf(snapshot, recipient));

            // 3. Rotate controller script from Falcon v1 to Falcon v2; receiving address remains identical.
            using var rotateScript = new ScriptBuilder();
            rotateScript.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, controllerV2);

            var rotateTx = BuildProxyTx(proxyAddress, accountId, rotateScript.ToArray(),
                d => SignFalconPadded(sk1, d, "falcon-rotate-v1"));
            Assert.AreEqual(VerifyResult.Succeed, rotateTx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot, rotateTx, 4))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                var updated = engine.Notifications.Single(n => n.ScriptHash == NativeContract.SmartAccount.Hash && n.EventName == "VerificationScriptUpdated");
                Assert.HasCount(2, updated.State);
                Assert.AreEqual(accountId, new UInt160(updated.State[0].GetSpan()));
                Assert.AreEqual(controllerV2.ToScriptHash(), new UInt160(updated.State[1].GetSpan()));
            }
            Assert.IsTrue(NativeContract.SmartAccount.IsAccountInitialized(snapshot, accountId));
            var entries = snapshot.Find(StorageKey.CreateSearchPrefix(NativeContract.SmartAccount.Id, Array.Empty<byte>())).ToArray();
            Assert.HasCount(1, entries);
            Assert.AreEqual(StorageKey.Create(NativeContract.SmartAccount.Id, 0x52, accountId), entries[0].Key);

            // Old Falcon v1 key must now fail.
            var staleTx = BuildProxyTx(proxyAddress, accountId, payScript.ToArray(),
                d => SignFalconPadded(sk1, d, "falcon-stale"));
            Assert.AreEqual(VerifyResult.Invalid, staleTx.VerifyStateDependent(settings, snapshot, new(), []));

            // New Falcon v2 key succeeds under the exact same permanent proxyAddress.
            var payV2Tx = BuildProxyTx(proxyAddress, accountId, payScript.ToArray(),
                d => SignFalconPadded(sk2, d, "falcon-pay-v2"));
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
            Assert.IsTrue(SmartAccount.IsValidControllerScript(pureUovController));

            // Embed the full 66,576 B UOV public key in a controller script that invokes CryptoLib.verifyWithUovIsPkc
            // on the official KAT vector (proof = 96-byte UOV signature).
            using var sb = new ScriptBuilder();
            // Entry stack: [proof(96 B)]
            sb.EmitRaw(SmartAccount.EncodeDataPush(uovPk)); // [proof, uovPk]
            sb.EmitPush(uovDigest);                                 // [proof, uovPk, uovDigest]
            sb.EmitPush(3);
            sb.Emit(OpCode.PACK);                                   // [[uovDigest, uovPk, proof]]
            sb.EmitPush((byte)CallFlags.ReadOnly);
            sb.EmitPush("verifyWithUovIsPkc");
            sb.EmitPush(NativeContract.CryptoLib.Hash.GetSpan());
            sb.EmitSysCall(ApplicationEngine.System_Contract_Call);
            byte[] uovController = sb.ToArray();
            Assert.IsGreaterThan(ApplicationEngine.MaxStorageValueSize, uovController.Length);

            UInt160 accountId = SmartAccount.GetAccountId(uovController);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 100 * Gas);

            byte[] openScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(uovController);
            var openTx = BuildProxyTx(proxyAddress, accountId, openScript, _ => uovSig, sysFee: 80 * Gas, netFee: 2 * Gas);
            Assert.IsLessThanOrEqualTo(Transaction.MaxTransactionSize, openTx.Size);
            Assert.AreEqual(VerifyResult.Succeed, openTx.VerifyStateDependent(settings, snapshot, new(), []));

            using (var engine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());

            // Subsequent transaction carries only the 96-byte UOV signature + 60-byte proxy script (< 200 B total witness).
            var spendTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], _ => uovSig, sysFee: Gas, netFee: Gas);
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
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            byte[][] SignMask(byte[] signData, ushort mask) =>
            [
                (mask & 1) != 0 ? SignFalconPadded(falconSk, signData, $"th-{mask}") : [],
                (mask & 2) != 0 ? Crypto.Sign(signData, r1Priv, ECCurve.Secp256r1) : [],
                (mask & 4) != 0 ? Crypto.Sign(signData, k1Priv, ECCurve.Secp256k1) : []
            ];

            // Open with Falcon + secp256r1 (mask = 0b011).
            byte[] openScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller);
            var openTx = BuildProxyTx(proxyAddress, accountId, openScript, d => SignMask(d, 0b011));
            Assert.AreEqual(VerifyResult.Succeed, openTx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());

            // Subsequent tx succeeds with Falcon + secp256k1 (mask = 0b101) and fails with only 1 signature (mask = 0b001).
            var okTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], d => SignMask(d, 0b101));
            Assert.AreEqual(VerifyResult.Succeed, okTx.VerifyStateDependent(settings, snapshot, new(), []));

            var oneSigTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], d => SignMask(d, 0b001));
            Assert.AreEqual(VerifyResult.Invalid, oneSigTx.VerifyStateDependent(settings, snapshot, new(), []));

            // Malformed threshold args: all empty, wrong count, swapped order, invalid sig, trailing byte.
            var emptyTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], _ => [[], [], []]);
            Assert.AreEqual(VerifyResult.Invalid, emptyTx.VerifyStateDependent(settings, snapshot, new(), []));
            var tooFewTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], d => SignMask(d, 0b011)[..2]);
            Assert.AreEqual(VerifyResult.Invalid, tooFewTx.VerifyStateDependent(settings, snapshot, new(), []));
            var tooManyTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], d => [.. SignMask(d, 0b011), []]);
            Assert.AreEqual(VerifyResult.Invalid, tooManyTx.VerifyStateDependent(settings, snapshot, new(), []));
            var swappedTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], d =>
            {
                var sigs = SignMask(d, 0b011);
                return [sigs[1], sigs[0], sigs[2]];
            });
            Assert.AreEqual(VerifyResult.Invalid, swappedTx.VerifyStateDependent(settings, snapshot, new(), []));
            var badSigTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], d =>
            {
                var sigs = SignMask(d, 0b101);
                sigs[1] = new byte[64];
                return sigs;
            });
            Assert.AreEqual(VerifyResult.Invalid, badSigTx.VerifyStateDependent(settings, snapshot, new(), []));
            var trailingByteTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], d =>
            {
                var sigs = SignMask(d, 0b110);
                sigs[1] = [.. sigs[1], 0x00];
                return sigs;
            });
            Assert.AreEqual(VerifyResult.Invalid, trailingByteTx.VerifyStateDependent(settings, snapshot, new(), []));
        }

        [TestMethod]
        public void MidTransactionRotationPreservesSameTxWitnessAndEnforcesNewControllerOnSubsequentTx()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var kp1 = new KeyPair(SHA256.HashData("rotate-live-v1"u8));
            var kp2 = new KeyPair(SHA256.HashData("rotate-live-v2"u8));
            byte[] c1 = SmartAccountTemplates.CreateEcdsaControllerScript(kp1.PublicKey.EncodePoint(true));
            byte[] c2 = SmartAccountTemplates.CreateEcdsaControllerScript(kp2.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccount.GetAccountId(c1);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            UInt160 recipient = UInt160.Parse("0xaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // Open with kp1.
            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(c1),
                d => Crypto.Sign(d, kp1.PrivateKey, ECCurve.Secp256r1));
            Assert.IsTrue(openTx.VerifyWitnesses(settings, snapshot, openTx.NetworkFee));
            using (var engine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());

            // 1. In one transaction: rotate to c2, then transfer GAS from proxyAddress.
            //    Both operations were authorized by the transaction's verified witness (subject to scopes/rules).
            using var rotAndTransfer = new ScriptBuilder();
            rotAndTransfer.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, c2);
            rotAndTransfer.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", proxyAddress, recipient, (BigInteger)Gas, null);
            rotAndTransfer.Emit(OpCode.ASSERT);

            var rotTx = BuildProxyTx(proxyAddress, accountId, rotAndTransfer.ToArray(),
                d => Crypto.Sign(d, kp1.PrivateKey, ECCurve.Secp256r1));
            Assert.AreEqual(VerifyResult.Succeed, rotTx.VerifyStateDependent(settings, snapshot, new(), []));
            Assert.IsTrue(rotTx.VerifyWitnesses(settings, snapshot, rotTx.NetworkFee));

            // 2. Witness scopes/rules still restrict trailing operations in the same transaction.
            var scopedRotTx = new Transaction
            {
                Version = 0,
                Nonce = 2,
                SystemFee = 5 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers =
                [
                    new Signer
                    {
                        Account = proxyAddress,
                        Scopes = WitnessScope.CustomContracts,
                        AllowedContracts = [NativeContract.SmartAccount.Hash]
                    }
                ],
                Attributes = [],
                Script = rotAndTransfer.ToArray(),
                Witnesses = []
            };
            byte[] scopedSignData = scopedRotTx.GetSignData(settings.Network);
            scopedRotTx.Witnesses =
            [
                new Witness
                {
                    InvocationScript = SmartAccount.EncodeDataPush(Crypto.Sign(scopedSignData, kp1.PrivateKey, ECCurve.Secp256r1)),
                    VerificationScript = SmartAccount.CreateProxyScript(accountId)
                }
            ];
            Assert.IsTrue(scopedRotTx.VerifyWitnesses(settings, snapshot, scopedRotTx.NetworkFee));
            using (var scopedEngine = ExecuteTx(snapshot.CloneCache(), scopedRotTx, 3))
                Assert.AreEqual(VMState.FAULT, scopedEngine.State);

            // Commit the CalledByEntry rotate + transfer transaction.
            using (var engine = ExecuteTx(snapshot, rotTx, 3))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                var updated = engine.Notifications.Single(n => n.ScriptHash == NativeContract.SmartAccount.Hash && n.EventName == "VerificationScriptUpdated");
                Assert.HasCount(2, updated.State);
                Assert.AreEqual(accountId, new UInt160(updated.State[0].GetSpan()));
                Assert.AreEqual(c2.ToScriptHash(), new UInt160(updated.State[1].GetSpan()));
            }
            Assert.AreEqual((BigInteger)Gas, NativeContract.GAS.BalanceOf(snapshot, recipient));

            // 3. Subsequent transaction signed with the old controller (kp1) fails VerifyWitness.
            using var paySb = new ScriptBuilder();
            paySb.EmitDynamicCall(NativeContract.GAS.Hash, "transfer", proxyAddress, recipient, (BigInteger)Gas, null);
            paySb.Emit(OpCode.ASSERT);
            byte[] payScript = paySb.ToArray();

            var staleTx = BuildProxyTx(proxyAddress, accountId, payScript,
                d => Crypto.Sign(d, kp1.PrivateKey, ECCurve.Secp256r1));
            Assert.IsFalse(staleTx.VerifyWitnesses(settings, snapshot, staleTx.NetworkFee));
            Assert.AreEqual(VerifyResult.Invalid, staleTx.VerifyStateDependent(settings, snapshot, new(), []));

            // 4. Subsequent transaction signed with the new controller (kp2) succeeds.
            var newKeyTx = BuildProxyTx(proxyAddress, accountId, payScript,
                d => Crypto.Sign(d, kp2.PrivateKey, ECCurve.Secp256r1));
            Assert.IsTrue(newKeyTx.VerifyWitnesses(settings, snapshot, newKeyTx.NetworkFee));
            Assert.AreEqual(VerifyResult.Succeed, newKeyTx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot, newKeyTx, 4))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
            Assert.AreEqual((BigInteger)(2 * Gas), NativeContract.GAS.BalanceOf(snapshot, recipient));
        }

        [TestMethod]
        public void SecurityInvariantsRejectMalformedWitnessDuplicateOpenAndNestedVerify()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var kp = new KeyPair(SHA256.HashData("sa-invariants"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // 1. Extra stack item left by proxy invocation script rejected in VerifyWitness.
            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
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
                        InvocationScript = (byte[])[(byte)OpCode.PUSH1, .. openTx.Witnesses[0].InvocationScript.ToArray()],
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
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
            using (var engine = ExecuteTx(snapshot.CloneCache(), dupTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, engine.State);
                Assert.Contains(SmartAccount.ErrorAccountAlreadyExists, engine.FaultException?.GetBaseException().Message ?? "");
            }

            // 3. updateVerificationScript with identical script fails with SA_VERIFICATION_SCRIPT_UNCHANGED.
            using var sameScript = new ScriptBuilder();
            sameScript.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, controller);
            var sameTx = BuildProxyTx(proxyAddress, accountId, sameScript.ToArray(),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
            using (var engine = ExecuteTx(snapshot.CloneCache(), sameTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, engine.State);
                Assert.Contains(SmartAccount.ErrorScriptUnchanged, engine.FaultException?.GetBaseException().Message ?? "");
            }

            // 4. SmartAccount.Hash cannot pass VerifyWitness as a Signer.Account, and CheckWitness(SmartAccount.Hash) returns false.
            using var cwScript = new ScriptBuilder();
            cwScript.EmitPush(NativeContract.SmartAccount.Hash);
            cwScript.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
            using (var engine = ApplicationEngine.Create(TriggerType.Application, openTx, snapshot.CloneCache(), BlockAt(3), settings, Gas))
            {
                engine.LoadScript(cwScript.ToArray());
                Assert.AreEqual(VMState.HALT, engine.Execute());
                Assert.IsFalse(engine.ResultStack.Pop().GetBoolean());
            }

            // Direct contract-witness invocation targeting SmartAccount.Hash (empty VerificationScript) calls SmartAccount.verify
            // with EntryScriptHash == SmartAccount.Hash and CallingScriptHash == null -> always returns false.
            using var directVerifyInv = new ScriptBuilder();
            directVerifyInv.EmitPush(new byte[64]);
            directVerifyInv.EmitPush(1);
            directVerifyInv.Emit(OpCode.PACK);
            directVerifyInv.EmitPush(accountId);
            var saSignerEmptyVerTx = new Transaction
            {
                Version = 0,
                Nonce = 98,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = NativeContract.SmartAccount.Hash, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = cwScript.ToArray(),
                Witnesses = [new Witness { InvocationScript = directVerifyInv.ToArray(), VerificationScript = ReadOnlyMemory<byte>.Empty }]
            };
            Assert.IsFalse(saSignerEmptyVerTx.VerifyWitnesses(settings, snapshot, Gas));

            // Non-empty VerificationScript for SmartAccount.Hash is rejected by NativeContract.IsNative(hash).
            var saSignerNonEmptyVerTx = new Transaction
            {
                Version = 0,
                Nonce = 97,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = NativeContract.SmartAccount.Hash, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = cwScript.ToArray(),
                Witnesses = [new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = new byte[] { (byte)OpCode.PUSHT } }]
            };
            Assert.IsFalse(saSignerNonEmptyVerTx.VerifyWitnesses(settings, snapshot, Gas));

            // 5. Nested SmartAccount.verify inside a controller script is rejected.
            using var nested = new ScriptBuilder();
            nested.Emit(OpCode.DROP);
            nested.EmitPush(new byte[] { 0x01 });
            nested.EmitPush(1);
            nested.Emit(OpCode.PACK);
            nested.EmitPush(accountId);
            nested.EmitPush(2);
            nested.Emit(OpCode.PACK);
            nested.EmitPush((byte)CallFlags.ReadOnly);
            nested.EmitPush("verify");
            nested.EmitPush(NativeContract.SmartAccount.Hash);
            nested.EmitSysCall(ApplicationEngine.System_Contract_Call);
            byte[] nestedController = nested.ToArray();
            UInt160 nestedId = SmartAccount.GetAccountId(nestedController);
            UInt160 nestedProxy = SmartAccount.GetAccountAddress(nestedId);
            MintGas(snapshot, nestedProxy, 10 * Gas);
            var nestedTx = BuildProxyTx(nestedProxy, nestedId, SmartAccountTemplates.BuildCreateAccountPrefixScript(nestedController),
                _ => [0x01]);
            Assert.AreEqual(VerifyResult.Invalid, nestedTx.VerifyStateDependent(settings, snapshot, new(), []));

            // 6. Unsigned dry-run (PersistingBlock == null && InvocationScript.IsEmpty) passes CheckWitness for RPC estimation.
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
                Witnesses = [new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = SmartAccount.CreateProxyScript(accountId) }]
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
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            UInt160 recipient = UInt160.Parse("0x1111111111111111111111111111111111111111");
            MintGas(snapshot, proxyAddress, 20 * Gas);

            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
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
                        VerificationScript = SmartAccount.CreateProxyScript(accountId)
                    }
                ]
            };
            using (var engine = ApplicationEngine.Run(transferScript, snapshot.CloneCache(), container: rpcUnsignedProxyTx, settings: settings, gas: 5 * Gas))
            {
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
                Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
            }

            // 4. Witness verification MUST reject missing or empty proxy witnesses.
            var emptyWitnessVerifyTx = WithFees(rpcEmptyWitnessTx, 5 * Gas, Gas);
            var unsignedProxyVerifyTx = WithFees(rpcUnsignedProxyTx, 5 * Gas, Gas);
            Assert.IsFalse(emptyWitnessVerifyTx.VerifyWitnesses(settings, snapshot, Gas));
            Assert.IsFalse(unsignedProxyVerifyTx.VerifyWitnesses(settings, snapshot, Gas));
            Assert.AreEqual(VerifyResult.Invalid, unsignedProxyVerifyTx.VerifyStateDependent(settings, snapshot, new(), []));

            // 5. NetworkFee estimation with a dummy-sized proof push matches the exact signed verification cost.
            var signedSpendTx = BuildProxyTx(proxyAddress, accountId, transferScript,
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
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
                        VerificationScript = SmartAccount.CreateProxyScript(accountId)
                    }
                ]
            };
            long estimatedNetFee = dummySpendTx.CalculateNetworkFee(snapshot, settings, _ => null!);
            Assert.IsTrue(signedSpendTx.VerifyWitness(settings, snapshot, proxyAddress, signedSpendTx.Witnesses[0], estimatedNetFee, out long verifyFee));
            long expectedNetFee = verifyFee + signedSpendTx.Size * NativeContract.Policy.GetFeePerByte(snapshot);
            Assert.AreEqual(expectedNetFee, estimatedNetFee);

            // The signed transaction has enough fee for the extra bytes. Only the witness count differs.
            var extraWitnessTx = WithFees(signedSpendTx, signedSpendTx.SystemFee, signedSpendTx.NetworkFee);
            extraWitnessTx.Witnesses = [signedSpendTx.Witnesses[0], Witness.Empty];
            Assert.AreEqual(VerifyResult.Succeed, signedSpendTx.Verify(settings, snapshot, new(), []));
            Assert.IsFalse(extraWitnessTx.VerifyWitnesses(settings, snapshot, Gas));
            Assert.AreEqual(VerifyResult.Invalid, extraWitnessTx.Verify(settings, snapshot, new(), []));

            // A wallet can supply the proxy script before it is attached to the witness.
            Witness dummy = dummySpendTx.Witnesses[0];
            dummySpendTx.Witnesses = [new Witness { InvocationScript = dummy.InvocationScript }];
            Assert.AreEqual(expectedNetFee, dummySpendTx.CalculateNetworkFee(snapshot, settings,
                hash => hash == proxyAddress ? dummy.VerificationScript.ToArray() : null));
            Assert.IsFalse(dummySpendTx.VerifyWitnesses(settings, snapshot, Gas));

            // A trailing standard signer needs no witness during fee estimation.
            byte[] standard = Contract.CreateSignatureRedeemScript(kp.PublicKey);
            dummySpendTx.Signers = [dummySpendTx.Signers[0], new Signer { Account = standard.ToScriptHash() }];
            byte[] GetScript(UInt160 hash) => hash == proxyAddress ? dummy.VerificationScript.ToArray() : standard;
            long partialFee = dummySpendTx.CalculateNetworkFee(snapshot, settings, GetScript);
            Assert.IsFalse(dummySpendTx.VerifyWitnesses(settings, snapshot, Gas));

            dummySpendTx.Witnesses = [dummySpendTx.Witnesses[0], Witness.Empty];
            Assert.AreEqual(partialFee, dummySpendTx.CalculateNetworkFee(snapshot, settings, GetScript));
            Assert.IsFalse(dummySpendTx.VerifyWitnesses(settings, snapshot, Gas));

            dummySpendTx.NetworkFee = partialFee;
            byte[] signature = SmartAccount.EncodeDataPush(Crypto.Sign(dummySpendTx.GetSignData(settings.Network), kp.PrivateKey, ECCurve.Secp256r1));
            dummySpendTx.Witnesses =
            [
                new Witness { InvocationScript = signature, VerificationScript = dummy.VerificationScript },
                new Witness { InvocationScript = signature, VerificationScript = standard }
            ];
            Assert.AreEqual(dummySpendTx.CalculateNetworkFee(snapshot, settings), partialFee);
            Assert.IsTrue(dummySpendTx.VerifyWitnesses(settings, snapshot, Gas));
            Assert.AreEqual(VerifyResult.Succeed, dummySpendTx.Verify(settings, snapshot, new(), []));

            var partialTx = WithFees(dummySpendTx, dummySpendTx.SystemFee, dummySpendTx.NetworkFee);
            partialTx.Witnesses = [dummySpendTx.Witnesses[0]];
            Assert.AreEqual(partialFee, partialTx.CalculateNetworkFee(snapshot, settings, GetScript));
            Assert.AreEqual(VerifyResult.Invalid, partialTx.VerifyStateDependent(settings, snapshot, new(), []));
            partialTx.Witnesses = [partialTx.Witnesses[0], Witness.Empty];
            Assert.AreEqual(partialFee, partialTx.CalculateNetworkFee(snapshot, settings, GetScript));
            Assert.AreEqual(VerifyResult.Invalid, partialTx.VerifyStateDependent(settings, snapshot, new(), []));

            dummySpendTx.Witnesses = [dummySpendTx.Witnesses[1], dummySpendTx.Witnesses[0]];
            Assert.IsFalse(dummySpendTx.VerifyWitnesses(settings, snapshot, Gas));
            Assert.AreEqual(VerifyResult.Invalid, dummySpendTx.Verify(settings, snapshot, new(), []));
        }

        private static Transaction WithFees(Transaction template, long sysFee, long netFee) => new()
        {
            Version = template.Version,
            Nonce = template.Nonce,
            SystemFee = sysFee,
            NetworkFee = netFee,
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

            UInt160 victimId = SmartAccount.GetAccountId(victimController);
            UInt160 victimProxy = SmartAccount.GetAccountAddress(victimId);
            UInt160 attackerId = SmartAccount.GetAccountId(attackerController);
            UInt160 attackerProxy = SmartAccount.GetAccountAddress(attackerId);
            MintGas(snapshot, victimProxy, 20 * Gas);
            MintGas(snapshot, attackerProxy, 20 * Gas);

            using (var e1 = ExecuteTx(snapshot, BuildProxyTx(victimProxy, victimId,
                SmartAccountTemplates.BuildCreateAccountPrefixScript(victimController),
                d => Crypto.Sign(d, victimKp.PrivateKey, ECCurve.Secp256r1)), 2))
                Assert.AreEqual(VMState.HALT, e1.State);
            using (var e2 = ExecuteTx(snapshot, BuildProxyTx(attackerProxy, attackerId,
                SmartAccountTemplates.BuildCreateAccountPrefixScript(attackerController),
                d => Crypto.Sign(d, attackerKp.PrivateKey, ECCurve.Secp256r1)), 2))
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
            byte[] attackerSignData = spoofTx.GetSignData(settings.Network);
            byte[] attackerProof = Crypto.Sign(attackerSignData, attackerKp.PrivateKey, ECCurve.Secp256r1);
            spoofTx.Witnesses =
            [
                new Witness
                {
                    InvocationScript = SmartAccount.EncodeDataPush(attackerProof),
                    VerificationScript = SmartAccount.CreateProxyScript(attackerId)
                }
            ];

            // Must fail witness verification and state-dependent transaction verification.
            Assert.IsFalse(spoofTx.VerifyWitnesses(settings, snapshot, Gas));
            Assert.AreEqual(VerifyResult.Invalid, spoofTx.VerifyStateDependent(settings, snapshot, new(), []));

            // Attaching victim's proxy verification script with attacker's signature must also fail witness verification.
            var wrongSigTx = new Transaction
            {
                Version = 0,
                Nonce = 204,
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
                        InvocationScript = SmartAccount.EncodeDataPush(attackerProof),
                        VerificationScript = SmartAccount.CreateProxyScript(victimId)
                    }
                ]
            };
            Assert.IsFalse(wrongSigTx.VerifyWitnesses(settings, snapshot, Gas));
            Assert.AreEqual(VerifyResult.Invalid, wrongSigTx.VerifyStateDependent(settings, snapshot, new(), []));

            // Attaching a non-proxy standard ECDSA witness to victimProxy must also fail witness verification.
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
            Assert.IsFalse(nonProxySpoofTx.VerifyWitnesses(settings, snapshot, Gas));
            Assert.AreEqual(VerifyResult.Invalid, nonProxySpoofTx.VerifyStateDependent(settings, snapshot, new(), []));
        }

        [TestMethod]
        public void CreateAccountRequiresCanonicalPrefixAndSucceedsWithValidOpeningProof()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var kp = new KeyPair(SHA256.HashData("sa-create-cache"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // Non-canonical prefix (leading NOP before createAccount) is rejected in VerifyWitnesses and CreateAccount.
            byte[] nonCanonicalScript = [(byte)OpCode.NOP, .. SmartAccountTemplates.BuildCreateAccountPrefixScript(controller)];
            var nonCanonicalTx = BuildProxyTx(proxyAddress, accountId, nonCanonicalScript,
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
            Assert.IsFalse(nonCanonicalTx.VerifyWitnesses(settings, snapshot, nonCanonicalTx.NetworkFee));
            using (var badEngine = ExecuteTx(snapshot.CloneCache(), nonCanonicalTx, 2))
            {
                Assert.AreEqual(VMState.FAULT, badEngine.State);
                Assert.Contains(SmartAccount.ErrorUnauthorized, badEngine.FaultException?.GetBaseException().Message ?? "");
            }

            // Canonical createAccount passes VerifyWitnesses and persists verification script.
            Assert.IsFalse(NativeContract.SmartAccount.IsAccountInitialized(snapshot, accountId));
            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
            Assert.IsTrue(openTx.VerifyWitnesses(settings, snapshot, openTx.NetworkFee));
            using (var engine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
            Assert.IsTrue(NativeContract.SmartAccount.IsAccountInitialized(snapshot, accountId));
            var entries = snapshot.Find(StorageKey.CreateSearchPrefix(NativeContract.SmartAccount.Id, Array.Empty<byte>())).ToArray();
            Assert.HasCount(1, entries);
            Assert.AreEqual(StorageKey.Create(NativeContract.SmartAccount.Id, 0x52, accountId), entries[0].Key);
            Assert.IsTrue(NativeContract.SmartAccount.TryGetStoredAccount(snapshot, accountId, out ReadOnlyMemory<byte> stored));
            Assert.IsTrue(controller.AsSpan().SequenceEqual(stored.Span));
        }

        [TestMethod]
        public void ReadMethodsProtocolGuardsNonBooleanReturnAndOracleWitnessSemanticsAreEnforced()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            // 1. Protocol & template validation guards.
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SmartAccount.DataPushSize(-1));
            Assert.ThrowsExactly<ArgumentException>(() => SmartAccount.CreateProxyScript(UInt160.Zero));
            Assert.ThrowsExactly<ArgumentException>(() => SmartAccount.GetAccountId([]));
            Assert.ThrowsExactly<ArgumentException>(() => SmartAccount.GetAccountId([0xff]));
            Assert.IsFalse(SmartAccount.IsValidControllerScript([]));
            Assert.IsFalse(SmartAccount.IsValidControllerScript(new byte[SmartAccount.ControllerScriptMaxBytes + 1]));
            Assert.IsFalse(SmartAccount.IsValidControllerScript([0xff]));
            Assert.IsFalse(SmartAccount.TryReadCreateAccountPrefix(ReadOnlyMemory<byte>.Empty, out _));
            Assert.IsFalse(SmartAccount.TryReadCreateAccountPrefix(SmartAccountTemplates.BuildCreateAccountPrefixScript([]), out _));
            Assert.IsFalse(SmartAccount.TryReadCreateAccountPrefix(
                SmartAccountTemplates.BuildCreateAccountPrefixScript(new byte[SmartAccount.ControllerScriptMaxBytes + 1]), out _));
            Assert.IsFalse(SmartAccount.TryReadCreateAccountPrefix(SmartAccount.EncodeDataPush([(byte)OpCode.PUSH1]), out _));
            Assert.IsFalse(SmartAccount.TryReadCreateAccountPrefix((byte[])[.. SmartAccount.EncodeDataPush([(byte)OpCode.PUSH1]), .. new byte[SmartAccount.CreateAccountTail.Length]], out _));

            byte[] sqiController = SmartAccountTemplates.CreateSqiSignIControllerScript(new byte[SmartAccountTemplates.SqiSignIPublicKeySize]);
            Assert.IsTrue(SmartAccount.IsValidControllerScript(sqiController));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SmartAccountTemplates.CreateThresholdControllerScript(2,
            [
                new("verifyWithFalconPadded1024", new byte[SmartAccountTemplates.Falcon1024PublicKeySize], SmartAccountTemplates.Falcon1024SignatureSize),
                new("verifyWithFalconPadded1024", new byte[SmartAccountTemplates.Falcon1024PublicKeySize], SmartAccountTemplates.Falcon1024SignatureSize)
            ]));

            // 2. Native read methods before & after creation, plus zero-accountId rejection.
            var kp = new KeyPair(SHA256.HashData("sa-read-methods"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            using (var preReadSb = new ScriptBuilder())
            {
                preReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getAccountAddress", accountId);
                preReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getVerificationScript", accountId);
                using var e = ApplicationEngine.Run(preReadSb.ToArray(), snapshot.CloneCache(), settings: settings);
                Assert.AreEqual(VMState.HALT, e.State, e.FaultException?.ToString());
                Assert.IsTrue(e.ResultStack.Pop().IsNull);
                Assert.AreEqual(proxyAddress, new UInt160(e.ResultStack.Pop().GetSpan()));
            }

            using (var zeroIdSb = new ScriptBuilder())
            {
                zeroIdSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getVerificationScript", UInt160.Zero);
                using var e = ApplicationEngine.Run(zeroIdSb.ToArray(), snapshot.CloneCache(), settings: settings);
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccount.ErrorAccountIdInvalid, e.FaultException?.GetBaseException().Message ?? "");
            }

            // Commit account creation and verify read methods return stored script.
            byte[] openScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller);
            var openTx = BuildProxyTx(proxyAddress, accountId, openScript,
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
            Assert.IsTrue(openTx.VerifyWitnesses(settings, snapshot, openTx.NetworkFee));
            using (var openEngine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, openEngine.State, openEngine.FaultException?.ToString());

            using (var postReadSb = new ScriptBuilder())
            {
                postReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "getVerificationScript", accountId);
                postReadSb.EmitPush(new byte[] { 0x01 });
                postReadSb.EmitPush(1);
                postReadSb.Emit(OpCode.PACK);
                postReadSb.EmitPush(accountId);
                postReadSb.EmitPush(2);
                postReadSb.Emit(OpCode.PACK);
                postReadSb.EmitPush((byte)CallFlags.All);
                postReadSb.EmitPush("verify");
                postReadSb.EmitPush(NativeContract.SmartAccount.Hash);
                postReadSb.EmitSysCall(ApplicationEngine.System_Contract_Call);
                postReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "verify", accountId, new byte[] { 0x01 });
                postReadSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "verify", accountId, (object)null);
                using var e = ApplicationEngine.Run(postReadSb.ToArray(), snapshot.CloneCache(), settings: settings);
                Assert.AreEqual(VMState.HALT, e.State, e.FaultException?.ToString());
                // SmartAccount.verify returns false outside TriggerType.Verification for Array, ByteString, and null.
                Assert.IsFalse(e.ResultStack.Pop().GetBoolean());
                Assert.IsFalse(e.ResultStack.Pop().GetBoolean());
                Assert.IsFalse(e.ResultStack.Pop().GetBoolean());
                Assert.IsTrue(controller.AsSpan().SequenceEqual(e.ResultStack.Pop().GetSpan()));
            }

            // 3. Error guards on CreateAccount, UpdateVerificationScript, and VerifyControllerScript.
            using (var createEmptySb = new ScriptBuilder())
            {
                createEmptySb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "createAccount", Array.Empty<byte>());
                using var e = ExecuteTx(snapshot.CloneCache(), BuildProxyTx(proxyAddress, accountId, createEmptySb.ToArray(), _ => [1]), 3);
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccount.ErrorScriptInvalid, e.FaultException?.GetBaseException().Message ?? "");
            }
            var kpUninit = new KeyPair(SHA256.HashData("sa-create-guards"u8));
            byte[] cUninit = SmartAccountTemplates.CreateEcdsaControllerScript(kpUninit.PublicKey.EncodePoint(true));
            UInt160 idUninit = SmartAccount.GetAccountId(cUninit);
            UInt160 proxyUninit = SmartAccount.GetAccountAddress(idUninit);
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
                Assert.Contains(SmartAccount.ErrorUnauthorized, e.FaultException?.GetBaseException().Message ?? "");
            }

            // Invalid opening proof is rejected by SmartAccount.Verify during VerifyWitnesses.
            var badProofOpenTx = BuildProxyTx(proxyUninit, idUninit, openUninitScript, _ => new byte[64]);
            Assert.IsFalse(badProofOpenTx.VerifyWitnesses(settings, snapshot, badProofOpenTx.NetworkFee));

            // CreateAccount enforces standard CheckWitness scopes/rules (None and non-matching CustomContracts fail).
            var noneScopeOpenTx = new Transaction
            {
                Version = 0,
                Nonce = 312,
                SystemFee = 2 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyUninit, Scopes = WitnessScope.None }],
                Attributes = [],
                Script = openUninitScript,
                Witnesses = badProofOpenTx.Witnesses
            };
            using (var e = ExecuteTx(snapshot.CloneCache(), noneScopeOpenTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccount.ErrorUnauthorized, e.FaultException?.GetBaseException().Message ?? "");
            }

            var wrongContractScopeOpenTx = new Transaction
            {
                Version = 0,
                Nonce = 313,
                SystemFee = 2 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers =
                [
                    new Signer
                    {
                        Account = proxyUninit,
                        Scopes = WitnessScope.CustomContracts,
                        AllowedContracts = [NativeContract.GAS.Hash]
                    }
                ],
                Attributes = [],
                Script = openUninitScript,
                Witnesses = badProofOpenTx.Witnesses
            };
            using (var e = ExecuteTx(snapshot.CloneCache(), wrongContractScopeOpenTx, 3))
            {
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccount.ErrorUnauthorized, e.FaultException?.GetBaseException().Message ?? "");
            }

            var allowedContractScopeOpenTx = new Transaction
            {
                Version = 0,
                Nonce = 314,
                SystemFee = 2 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers =
                [
                    new Signer
                    {
                        Account = proxyUninit,
                        Scopes = WitnessScope.CustomContracts,
                        AllowedContracts = [NativeContract.SmartAccount.Hash]
                    }
                ],
                Attributes = [],
                Script = openUninitScript,
                Witnesses = []
            };
            using (var e = ExecuteTx(snapshot.CloneCache(), allowedContractScopeOpenTx, 3))
                Assert.AreEqual(VMState.HALT, e.State, e.FaultException?.ToString());

            // CreateAccount Application result and GAS cost do not depend on raw InvocationScript.
            var validProofOpenTx = BuildProxyTx(proxyUninit, idUninit, openUninitScript,
                d => Crypto.Sign(d, kpUninit.PrivateKey, ECCurve.Secp256r1));
            Assert.IsTrue(validProofOpenTx.VerifyWitnesses(settings, snapshot, validProofOpenTx.NetworkFee));
            var mutatedProofOpenTx = new Transaction
            {
                Version = validProofOpenTx.Version,
                Nonce = validProofOpenTx.Nonce,
                SystemFee = validProofOpenTx.SystemFee,
                NetworkFee = validProofOpenTx.NetworkFee,
                ValidUntilBlock = validProofOpenTx.ValidUntilBlock,
                Signers = validProofOpenTx.Signers,
                Attributes = validProofOpenTx.Attributes,
                Script = validProofOpenTx.Script,
                Witnesses =
                [
                    new Witness
                    {
                        InvocationScript = SmartAccount.EncodeDataPush(new byte[128]),
                        VerificationScript = validProofOpenTx.Witnesses[0].VerificationScript
                    }
                ]
            };
            long validFee;
            using (var eValid = ExecuteTx(snapshot.CloneCache(), validProofOpenTx, 3))
            {
                Assert.AreEqual(VMState.HALT, eValid.State, eValid.FaultException?.ToString());
                validFee = eValid.FeeConsumed;
            }
            using (var eMutated = ExecuteTx(snapshot.CloneCache(), mutatedProofOpenTx, 3))
            {
                Assert.AreEqual(VMState.HALT, eMutated.State, eMutated.FaultException?.ToString());
                Assert.AreEqual(validFee, eMutated.FeeConsumed);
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
                Assert.Contains(SmartAccount.ErrorUnauthorized, e.FaultException?.GetBaseException().Message ?? "");
            }

            using (var updateNotFoundSb = new ScriptBuilder())
            {
                UInt160 unknownId = UInt160.Parse("0x2222222222222222222222222222222222222222");
                updateNotFoundSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", unknownId, controller);
                using var e = ApplicationEngine.Run(updateNotFoundSb.ToArray(), snapshot.CloneCache(), container: openTx, settings: settings);
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccount.ErrorAccountNotFound, e.FaultException?.GetBaseException().Message ?? "");
            }
            using (var updateBadScriptSb = new ScriptBuilder())
            {
                updateBadScriptSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, Array.Empty<byte>());
                using var e = ApplicationEngine.Run(updateBadScriptSb.ToArray(), snapshot.CloneCache(), container: openTx, settings: settings);
                Assert.AreEqual(VMState.FAULT, e.State);
                Assert.Contains(SmartAccount.ErrorScriptInvalid, e.FaultException?.GetBaseException().Message ?? "");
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
                Assert.Contains(SmartAccount.ErrorUnauthorized, e.FaultException?.GetBaseException().Message ?? "");
            }

            // Controller returning Integer(1) instead of Boolean(true), two Booleans, zero items, Null,
            // uncaught THROW, or ABORT must fail verification; a subroutine CALL returning true must succeed.
            byte[] intOneController = [(byte)OpCode.DROP, (byte)OpCode.PUSH1];
            UInt160 intOneId = SmartAccount.GetAccountId(intOneController);
            UInt160 intOneProxy = SmartAccount.GetAccountAddress(intOneId);
            MintGas(snapshot, intOneProxy, 10 * Gas);
            var intOneTx = BuildProxyTx(intOneProxy, intOneId, SmartAccountTemplates.BuildCreateAccountPrefixScript(intOneController),
                _ => [0x01]);
            Assert.AreEqual(VerifyResult.Invalid, intOneTx.VerifyStateDependent(settings, snapshot, new(), []));

            byte[] twoBoolController = [(byte)OpCode.DROP, (byte)OpCode.PUSHT, (byte)OpCode.PUSHT];
            UInt160 twoBoolId = SmartAccount.GetAccountId(twoBoolController);
            UInt160 twoBoolProxy = SmartAccount.GetAccountAddress(twoBoolId);
            MintGas(snapshot, twoBoolProxy, 10 * Gas);
            var twoBoolTx = BuildProxyTx(twoBoolProxy, twoBoolId, SmartAccountTemplates.BuildCreateAccountPrefixScript(twoBoolController),
                _ => [0x01]);
            Assert.AreEqual(VerifyResult.Invalid, twoBoolTx.VerifyStateDependent(settings, snapshot, new(), []));

            foreach (byte[] badController in new byte[][]
            {
                [(byte)OpCode.DROP],
                [(byte)OpCode.DROP, (byte)OpCode.PUSHNULL],
                [(byte)OpCode.DROP, (byte)OpCode.PUSH1, (byte)OpCode.THROW],
                [(byte)OpCode.DROP, (byte)OpCode.ABORT],
            })
            {
                UInt160 badId = SmartAccount.GetAccountId(badController);
                UInt160 badProxy = SmartAccount.GetAccountAddress(badId);
                MintGas(snapshot, badProxy, 10 * Gas);
                var badTx = BuildProxyTx(badProxy, badId, SmartAccountTemplates.BuildCreateAccountPrefixScript(badController),
                    _ => [0x01]);
                Assert.AreEqual(VerifyResult.Invalid, badTx.VerifyStateDependent(settings, snapshot, new(), []));
            }

            // Controller using an internal CALL subroutine returns true cleanly through ContractTask awaiting.
            // Layout: DROP (1B), CALL +3 (2B -> offset 4), RET (1B), PUSHT (1B), RET (1B).
            byte[] callSubController = [(byte)OpCode.DROP, (byte)OpCode.CALL, 3, (byte)OpCode.RET, (byte)OpCode.PUSHT, (byte)OpCode.RET];
            UInt160 callSubId = SmartAccount.GetAccountId(callSubController);
            UInt160 callSubProxy = SmartAccount.GetAccountAddress(callSubId);
            MintGas(snapshot, callSubProxy, 10 * Gas);
            var callSubTx = BuildProxyTx(callSubProxy, callSubId, SmartAccountTemplates.BuildCreateAccountPrefixScript(callSubController),
                _ => [0x01]);
            Assert.AreEqual(VerifyResult.Succeed, callSubTx.VerifyStateDependent(settings, snapshot, new(), []));

            // Direct VerifyControllerScriptAsync guard branches (empty, no container, bad script).
            using (var guardEngine = ApplicationEngine.Create(TriggerType.Application, null, snapshot.CloneCache(), BlockAt(3), settings, 0))
            {
                Assert.IsFalse(NativeContract.SmartAccount.VerifyControllerScriptAsync(guardEngine, ReadOnlyMemory<byte>.Empty, [new byte[] { 1 }]).GetAwaiter().GetResult());
                Assert.IsFalse(NativeContract.SmartAccount.VerifyControllerScriptAsync(guardEngine, controller, []).GetAwaiter().GetResult());
                Assert.IsFalse(NativeContract.SmartAccount.VerifyControllerScriptAsync(guardEngine, controller, [new byte[] { 1 }]).GetAwaiter().GetResult());
            }
            using (var badScriptEngine = ApplicationEngine.Create(TriggerType.Application, openTx, snapshot.CloneCache(), BlockAt(3), settings, Gas))
            {
                Assert.IsFalse(NativeContract.SmartAccount.VerifyControllerScriptAsync(badScriptEngine, new byte[] { 0xff }, [new byte[] { 1 }]).GetAwaiter().GetResult());
            }

            // 4. OracleResponse callbacks follow standard CheckWitness semantics (original tx signers & scopes).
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
            byte[] globalSignData = origTx.GetSignData(settings.Network);
            origTx.Witnesses =
            [
                new Witness
                {
                    InvocationScript = SmartAccount.EncodeDataPush(Crypto.Sign(globalSignData, kp.PrivateKey, ECCurve.Secp256r1)),
                    VerificationScript = SmartAccount.CreateProxyScript(accountId)
                }
            ];

            // Persist origTx (Global scope) and an OracleRequest referencing origTx.Hash in Ledger + Oracle storage.
            const ulong requestId = 1UL;
            var oracleSnap = snapshot.CloneCache();
            using var callbackScript = new ScriptBuilder();
            callbackScript.Emit(OpCode.INITSLOT, [0, 4]);
            callbackScript.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, controller);
            callbackScript.Emit(OpCode.DROP);
            callbackScript.Emit(OpCode.RET);
            var callback = TestUtils.GetContract(callbackScript.ToArray(), TestUtils.CreateManifest("cb", ContractParameterType.Void,
                ContractParameterType.String, ContractParameterType.Any, ContractParameterType.Integer, ContractParameterType.ByteArray));
            oracleSnap.AddContract(callback.Hash, callback);
            oracleSnap.Add(new KeyBuilder(NativeContract.Ledger.Id, 11).Add(origTx.Hash),
                new StorageItem(new TransactionState { BlockIndex = 2, Transaction = origTx }));
            oracleSnap.Add(new KeyBuilder(NativeContract.Oracle.Id, 7).AddBigEndian(requestId),
                new StorageItem(new OracleRequest
                {
                    OriginalTxid = origTx.Hash,
                    GasForResponse = Gas,
                    Url = "https://example.org",
                    CallbackContract = callback.Hash,
                    CallbackMethod = "cb",
                    UserData = BinarySerializer.Serialize(VM.Types.StackItem.Null, ExecutionEngineLimits.Default)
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

            // Before rotation: OracleResponse CheckWitness(proxyAddress) succeeds under Global scope.
            using (var okOracleEngine = ExecuteTx(oracleSnap.CloneCache(), oracleRespTx, 3))
            {
                Assert.AreEqual(VMState.HALT, okOracleEngine.State, okOracleEngine.FaultException?.ToString());
                Assert.IsTrue(okOracleEngine.ResultStack.Pop().GetBoolean());
            }

            // Rotate account to controller2, then execute the delayed OracleResponse:
            // standard CheckWitness semantics preserve authorization from the original transaction's verified signer & scope.
            using var rotSb = new ScriptBuilder();
            rotSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, controller2);
            var rotTx = BuildProxyTx(proxyAddress, accountId, rotSb.ToArray(),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
            using (var rotEngine = ExecuteTx(oracleSnap, rotTx, 3))
                Assert.AreEqual(VMState.HALT, rotEngine.State, rotEngine.FaultException?.ToString());

            using (var postRotateOracleEngine = ExecuteTx(oracleSnap.CloneCache(), oracleRespTx, 4))
            {
                Assert.AreEqual(VMState.HALT, postRotateOracleEngine.State, postRotateOracleEngine.FaultException?.ToString());
                Assert.IsTrue(postRotateOracleEngine.ResultStack.Pop().GetBoolean());
            }

            // OracleResponse whose original tx used WitnessScope.None fails CheckWitness(proxyAddress).
            var noneScopeOrigTx = new Transaction
            {
                Version = 0,
                Nonce = 402,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.None }],
                Attributes = [],
                Script = cwSb.ToArray(),
                Witnesses = [Witness.Empty]
            };
            const ulong scopedRequestId = 2UL;
            oracleSnap.Add(new KeyBuilder(NativeContract.Ledger.Id, 11).Add(noneScopeOrigTx.Hash),
                new StorageItem(new TransactionState { BlockIndex = 2, Transaction = noneScopeOrigTx }));
            oracleSnap.Add(new KeyBuilder(NativeContract.Oracle.Id, 7).AddBigEndian(scopedRequestId),
                new StorageItem(new OracleRequest
                {
                    OriginalTxid = noneScopeOrigTx.Hash,
                    GasForResponse = Gas,
                    Url = "https://example.org",
                    CallbackContract = callback.Hash,
                    CallbackMethod = "cb",
                    UserData = BinarySerializer.Serialize(VM.Types.StackItem.Null, ExecutionEngineLimits.Default)
                }));
            var scopedOracleRespTx = new Transaction
            {
                Version = 0,
                Nonce = 403,
                SystemFee = Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = NativeContract.Oracle.Hash, Scopes = WitnessScope.None }],
                Attributes = [new OracleResponse { Id = scopedRequestId, Code = OracleResponseCode.Success, Result = ReadOnlyMemory<byte>.Empty }],
                Script = cwSb.ToArray(),
                Witnesses = [Witness.Empty]
            };
            using (var scopedOracleEngine = ExecuteTx(oracleSnap.CloneCache(), scopedOracleRespTx, 4))
            {
                Assert.AreEqual(VMState.HALT, scopedOracleEngine.State, scopedOracleEngine.FaultException?.ToString());
                Assert.IsFalse(scopedOracleEngine.ResultStack.Pop().GetBoolean());
            }

            // Execute Oracle.finish and the callback after rotation. Only the original signer's scope authorizes the update.
            scopedOracleRespTx.Script = OracleResponse.FixedScript;
            using (var denied = ExecuteTx(oracleSnap, scopedOracleRespTx, 4))
            {
                Assert.AreEqual(VMState.FAULT, denied.State);
                Assert.Contains(SmartAccount.ErrorUnauthorized, denied.FaultException?.GetBaseException().Message ?? "");
                Assert.IsFalse(denied.Notifications.Any(n => n.ScriptHash == NativeContract.SmartAccount.Hash));
            }
            Assert.IsTrue(NativeContract.SmartAccount.TryGetStoredAccount(oracleSnap, accountId, out var unchanged));
            Assert.IsTrue(controller2.AsSpan().SequenceEqual(unchanged.Span));

            oracleRespTx.Script = OracleResponse.FixedScript;
            using (var allowed = ExecuteTx(oracleSnap, oracleRespTx, 4))
            {
                Assert.AreEqual(VMState.HALT, allowed.State, allowed.FaultException?.ToString());
                Assert.AreEqual(1, allowed.Notifications.Count(n => n.ScriptHash == NativeContract.SmartAccount.Hash && n.EventName == "VerificationScriptUpdated"));
            }
            Assert.IsTrue(NativeContract.SmartAccount.TryGetStoredAccount(oracleSnap, accountId, out var updated));
            Assert.IsTrue(controller.AsSpan().SequenceEqual(updated.Span));
        }

        [TestMethod]
        public void VerifyWitnessMetersControllerExecutionForInitializedAndOpeningAccounts()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            var kp = new KeyPair(SHA256.HashData("sa-verification-trigger"u8));
            byte[] controller = SmartAccountTemplates.CreateEcdsaControllerScript(kp.PublicKey.EncodePoint(true));
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            // 1. Opening path: VerifyWitness meters controller execution gas and fails under a tighter gas budget.
            var openTx = BuildProxyTx(proxyAddress, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller),
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
            Assert.IsTrue(openTx.VerifyWitness(settings, snapshot, proxyAddress, openTx.Witnesses[0], Gas, out long openingFee));
            Assert.IsGreaterThan(0L, openingFee);
            Assert.IsFalse(openTx.VerifyWitness(settings, snapshot, proxyAddress, openTx.Witnesses[0], openingFee / 2, out _));

            // Commit account creation.
            using (var openEngine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, openEngine.State, openEngine.FaultException?.ToString());

            // 2. Initialized path: VerifyWitness meters controller execution gas and fails under a tighter gas budget.
            var signedTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.NOP],
                d => Crypto.Sign(d, kp.PrivateKey, ECCurve.Secp256r1));
            Assert.IsTrue(signedTx.VerifyWitness(settings, snapshot, proxyAddress, signedTx.Witnesses[0], Gas, out long verifyFee));
            Assert.IsGreaterThan(0L, verifyFee);
            Assert.IsFalse(signedTx.VerifyWitness(settings, snapshot, proxyAddress, signedTx.Witnesses[0], verifyFee / 2, out _));

            // 3. Zero-gas boundary: VerifyWitness fails when zero gas is available.
            Assert.IsFalse(signedTx.VerifyWitness(settings, snapshot, proxyAddress, signedTx.Witnesses[0], 0, out _));
        }

        [TestMethod]
        public void SmartAccountIsNativeAndGuardBranchesEnforceInvariants()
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

            // 1. NativeContract.IsNative recognizes SmartAccount unconditionally (same as other native contracts).
            Assert.IsFalse(NativeContract.IsNative(controlAddr));
            Assert.IsTrue(NativeContract.IsNative(NativeContract.GAS.Hash));
            Assert.IsTrue(NativeContract.IsNative(NativeContract.SmartAccount.Hash));

            // 2. Policy.blockAccount blocks ordinary addresses and rejects native contracts including SmartAccount.
            var unconfiguredSnap = snapshot.CloneCache();
            using (var eControl = CallBlockAccount(unconfiguredSnap, controlAddr, 1))
            {
                Assert.AreEqual(VMState.HALT, eControl.State, eControl.FaultException?.ToString());
                Assert.IsTrue(eControl.ResultStack.Pop().GetBoolean());
                Assert.IsTrue(NativeContract.Policy.IsBlocked(unconfiguredSnap, controlAddr));
            }
            using (var eSaUnconfigured = CallBlockAccount(unconfiguredSnap, NativeContract.SmartAccount.Hash, 1))
            {
                Assert.AreEqual(VMState.FAULT, eSaUnconfigured.State);
                Assert.Contains("Cannot block a native contract", eSaUnconfigured.FaultException?.GetBaseException().Message ?? "");
            }
            using (var eGas = CallBlockAccount(unconfiguredSnap, NativeContract.GAS.Hash, 1))
            {
                Assert.AreEqual(VMState.FAULT, eGas.State);
                Assert.Contains("Cannot block a native contract", eGas.FaultException?.GetBaseException().Message ?? "");
            }

            // 3. Policy.blockAccount(SmartAccount.Hash) continues to fault before and after HF_Iara activation.
            const uint iaraHeight = 10;
            var beforeSnap = snapshot.CloneCache();
            beforeSnap.Add(StorageKey.Create(NativeContract.Policy.Id, 25, "Iara"u8.ToArray()), new StorageItem(iaraHeight));
            using (var eBefore = CallBlockAccount(beforeSnap, NativeContract.SmartAccount.Hash, iaraHeight - 1))
            {
                Assert.AreEqual(VMState.FAULT, eBefore.State);
                Assert.Contains("Cannot block a native contract", eBefore.FaultException?.GetBaseException().Message ?? "");
            }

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

            // 4. Additional SmartAccount guard branches: non-Application trigger on mutating call, mismatched witness in CreateAccount,
            //    and uninitialized Verify / live CheckWitness with missing or mismatched createAccount prefix.
            var guardSnap = CreateIaraActivatedSnapshot(1);
            var kpGuard = new KeyPair(SHA256.HashData("sa-extra-guards"u8));
            byte[] cGuard = SmartAccountTemplates.CreateEcdsaControllerScript(kpGuard.PublicKey.EncodePoint(true));
            UInt160 idGuard = SmartAccount.GetAccountId(cGuard);
            UInt160 proxyGuard = SmartAccount.GetAccountAddress(idGuard);
            MintGas(guardSnap, proxyGuard, 20 * Gas);

            byte[] openGuardScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(cGuard);
            using (var nonAppEngine = ApplicationEngine.Create(TriggerType.Verification, null, guardSnap.CloneCache(), persistingBlock: null, settings, 2 * Gas))
            {
                nonAppEngine.LoadScript(openGuardScript, configureState: p => p.CallFlags = CallFlags.All);
                Assert.AreEqual(VMState.FAULT, nonAppEngine.Execute());
                Assert.Contains(SmartAccount.ErrorUnauthorized, nonAppEngine.FaultException?.GetBaseException().Message ?? "");
            }

            // Missing/mismatched/empty proxy witnesses are rejected by VerifyWitnesses.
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
            Assert.IsFalse(mismatchLenTx.VerifyWitnesses(settings, guardSnap, Gas));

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
            Assert.IsFalse(wrongWitnessTx.VerifyWitnesses(settings, guardSnap, Gas));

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
                Witnesses = [new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = SmartAccount.CreateProxyScript(idGuard) }]
            };
            Assert.IsFalse(emptyProofWitnessTx.VerifyWitnesses(settings, guardSnap, Gas));

            // Extra stack item left by invocation script must be rejected in SmartAccount.Verify.
            var validOpenTx = BuildProxyTx(proxyGuard, idGuard, openGuardScript, _ => new byte[64]);
            byte[] extraItemInvocation = [(byte)OpCode.PUSH1, .. validOpenTx.Witnesses[0].InvocationScript.Span];
            validOpenTx.Witnesses[0] = new Witness
            {
                InvocationScript = extraItemInvocation,
                VerificationScript = validOpenTx.Witnesses[0].VerificationScript
            };
            Assert.IsFalse(validOpenTx.VerifyWitnesses(settings, guardSnap, Gas));

            // Uninitialized account with non-createAccount tx.Script fails VerifyWitness.
            var noPrefixUninitTx = BuildProxyTx(proxyGuard, idGuard, [(byte)OpCode.PUSH1], _ => new byte[64]);
            Assert.IsFalse(noPrefixUninitTx.VerifyWitnesses(settings, guardSnap, Gas));
        }

        [TestMethod]
        public void ControllerScriptObservesExpectedScriptHashesInSameEngine()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            byte[] BuildHashCheckController(bool prependNop)
            {
                using var sb = new ScriptBuilder();
                if (prependNop)
                    sb.Emit(OpCode.NOP);
                // Entry stack: [proof] where proof == EntryScriptHash(20) || CallingScriptHash(20) || ExecutingScriptHash(20).
                sb.EmitSysCall(ApplicationEngine.System_Runtime_GetEntryScriptHash);
                sb.EmitSysCall(ApplicationEngine.System_Runtime_GetCallingScriptHash);
                sb.Emit(OpCode.CAT);
                sb.EmitSysCall(ApplicationEngine.System_Runtime_GetExecutingScriptHash);
                sb.Emit(OpCode.CAT);
                sb.Emit(OpCode.CONVERT, [(byte)VM.Types.StackItemType.ByteString]);
                sb.Emit(OpCode.EQUAL);
                return sb.ToArray();
            }

            byte[] controller1 = BuildHashCheckController(prependNop: false);
            UInt160 controller1Hash = controller1.ToScriptHash();
            UInt160 accountId = SmartAccount.GetAccountId(controller1);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            byte[] expectedProofV1 = [.. proxyAddress.ToArray(), .. NativeContract.SmartAccount.Hash.ToArray(), .. controller1Hash.ToArray()];

            // 1. Opening verification: Entry == proxyAddress, Calling == SmartAccount.Hash, Executing == controller1Hash.
            var openTx = BuildProxyTx(proxyAddress, accountId,
                SmartAccountTemplates.BuildCreateAccountPrefixScript(controller1),
                _ => expectedProofV1);
            Assert.IsTrue(openTx.VerifyWitnesses(settings, snapshot, openTx.NetworkFee));

            // Flipping any byte in Entry, Calling, or Executing hash must fail verification.
            foreach (int offset in new[] { 0, 20, 40 })
            {
                byte[] badProof = (byte[])expectedProofV1.Clone();
                badProof[offset] ^= 0x01;
                var badTx = BuildProxyTx(proxyAddress, accountId,
                    SmartAccountTemplates.BuildCreateAccountPrefixScript(controller1),
                    _ => badProof);
                Assert.IsFalse(badTx.VerifyWitnesses(settings, snapshot, badTx.NetworkFee));
            }

            // Persist account creation and rotate to controller2 (controller2Hash != accountId).
            using (var openEngine = ExecuteTx(snapshot, openTx, 2))
                Assert.AreEqual(VMState.HALT, openEngine.State, openEngine.FaultException?.ToString());

            byte[] controller2 = BuildHashCheckController(prependNop: true);
            UInt160 controller2Hash = controller2.ToScriptHash();
            Assert.AreNotEqual(accountId, controller2Hash);

            using var rotateSb = new ScriptBuilder();
            rotateSb.EmitDynamicCall(NativeContract.SmartAccount.Hash, "updateVerificationScript", accountId, controller2);
            var rotateTx = BuildProxyTx(proxyAddress, accountId, rotateSb.ToArray(), _ => expectedProofV1);
            Assert.IsTrue(rotateTx.VerifyWitnesses(settings, snapshot, rotateTx.NetworkFee));
            using (var rotateEngine = ExecuteTx(snapshot, rotateTx, 3))
                Assert.AreEqual(VMState.HALT, rotateEngine.State, rotateEngine.FaultException?.ToString());

            // 2. Post-rotation verification: Entry == proxyAddress, Calling == SmartAccount.Hash, Executing == controller2Hash.
            byte[] expectedProofV2 = [.. proxyAddress.ToArray(), .. NativeContract.SmartAccount.Hash.ToArray(), .. controller2Hash.ToArray()];
            var spendTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], _ => expectedProofV2);
            Assert.IsTrue(spendTx.VerifyWitnesses(settings, snapshot, spendTx.NetworkFee));

            // Old executing hash (accountId / controller1Hash) must no longer match ExecutingScriptHash.
            var staleExecTx = BuildProxyTx(proxyAddress, accountId, [(byte)OpCode.PUSH1], _ => expectedProofV1);
            Assert.IsFalse(staleExecTx.VerifyWitnesses(settings, snapshot, staleExecTx.NetworkFee));
        }

        [TestMethod]
        public void VerifyWitnessChargesPerByteLoadFeeAndSkipsStrictReparseForStoredControllers()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            byte[] smallController = [(byte)OpCode.DROP, (byte)OpCode.PUSHT, (byte)OpCode.RET];
            byte[] largeController = new byte[SmartAccount.ControllerScriptMaxBytes];
            Array.Fill(largeController, (byte)OpCode.NOP);
            smallController.CopyTo(largeController, 0);

            UInt160 smallId = SmartAccount.GetAccountId(smallController);
            UInt160 smallProxy = SmartAccount.GetAccountAddress(smallId);
            UInt160 largeId = SmartAccount.GetAccountId(largeController);
            UInt160 largeProxy = SmartAccount.GetAccountAddress(largeId);
            MintGas(snapshot, smallProxy, 200 * Gas);
            MintGas(snapshot, largeProxy, 200 * Gas);

            // 1. Opening path: fee grows by LoadScriptPricePerByte * (largeLen - smallLen) * execFeeFactor.
            var smallOpenTx = BuildProxyTx(smallProxy, smallId,
                SmartAccountTemplates.BuildCreateAccountPrefixScript(smallController), _ => [0x01]);
            var largeOpenTx = BuildProxyTx(largeProxy, largeId,
                SmartAccountTemplates.BuildCreateAccountPrefixScript(largeController), _ => [0x01],
                sysFee: 150 * Gas, netFee: 2 * Gas);
            Assert.IsLessThanOrEqualTo(Transaction.MaxTransactionSize, largeOpenTx.Size);

            Assert.IsTrue(smallOpenTx.VerifyWitness(settings, snapshot, smallProxy, smallOpenTx.Witnesses[0], 2 * Gas, out long smallOpenFee));
            Assert.IsTrue(largeOpenTx.VerifyWitness(settings, snapshot, largeProxy, largeOpenTx.Witnesses[0], 2 * Gas, out long largeOpenFee));
            Assert.IsFalse(largeOpenTx.VerifyWitness(settings, snapshot, largeProxy, largeOpenTx.Witnesses[0], smallOpenFee, out _));

            long expectedDelta;
            using (var probe = ApplicationEngine.Create(TriggerType.Verification, smallOpenTx, snapshot.CloneCache(), null, settings, Gas))
            {
                BigInteger loadDeltaFemto = (BigInteger)ApplicationEngine.LoadScriptPricePerByte
                    * (largeController.Length - smallController.Length)
                    * probe.ExecFeePicoFactor;
                expectedDelta = (long)loadDeltaFemto.DivideCeiling(ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier);
            }
            Assert.IsTrue(Math.Abs((largeOpenFee - smallOpenFee) - expectedDelta) <= 1,
                $"Expected opening load fee delta ~{expectedDelta}, got {largeOpenFee - smallOpenFee}.");

            // 2. Stored path: same per-byte fee delta and insufficient gas fails before parsing/loading.
            using (var e = ExecuteTx(snapshot, smallOpenTx, 2))
                Assert.AreEqual(VMState.HALT, e.State, e.FaultException?.ToString());
            using (var e = ExecuteTx(snapshot, largeOpenTx, 2))
                Assert.AreEqual(VMState.HALT, e.State, e.FaultException?.ToString());

            var smallStoredTx = BuildProxyTx(smallProxy, smallId, [(byte)OpCode.PUSH1], _ => [0x01]);
            var largeStoredTx = BuildProxyTx(largeProxy, largeId, [(byte)OpCode.PUSH1], _ => [0x01]);
            Assert.IsTrue(smallStoredTx.VerifyWitness(settings, snapshot, smallProxy, smallStoredTx.Witnesses[0], 2 * Gas, out long smallStoredFee));
            Assert.IsTrue(largeStoredTx.VerifyWitness(settings, snapshot, largeProxy, largeStoredTx.Witnesses[0], 2 * Gas, out long largeStoredFee));
            Assert.IsFalse(largeStoredTx.VerifyWitness(settings, snapshot, largeProxy, largeStoredTx.Witnesses[0], smallStoredFee, out _));
            Assert.IsTrue(Math.Abs((largeStoredFee - smallStoredFee) - expectedDelta) <= 1,
                $"Expected stored load fee delta ~{expectedDelta}, got {largeStoredFee - smallStoredFee}.");

            // 3. Verify strictMode=false skips eager strict re-parse while strictMode=true enforces it and rejects invalid bytecode.
            using (var storedModeEngine = ApplicationEngine.Create(TriggerType.Application, largeStoredTx, snapshot.CloneCache(), BlockAt(3), settings, Gas))
            {
                storedModeEngine.LoadScript(new byte[] { (byte)OpCode.RET });
                _ = NativeContract.SmartAccount.VerifyControllerScriptAsync(storedModeEngine, largeController, [new byte[] { 1 }], strictMode: false);
                Assert.IsFalse(storedModeEngine.CurrentContext!.Script.IsStrictMode);
            }
            using (var openModeEngine = ApplicationEngine.Create(TriggerType.Application, largeOpenTx, snapshot.CloneCache(), BlockAt(3), settings, Gas))
            {
                openModeEngine.LoadScript(new byte[] { (byte)OpCode.RET });
                _ = NativeContract.SmartAccount.VerifyControllerScriptAsync(openModeEngine, largeController, [new byte[] { 1 }], strictMode: true);
                Assert.IsTrue(openModeEngine.CurrentContext!.Script.IsStrictMode);
            }
            using (var invalidOpenEngine = ApplicationEngine.Create(TriggerType.Application, largeOpenTx, snapshot.CloneCache(), BlockAt(3), settings, Gas))
            {
                invalidOpenEngine.LoadScript(new byte[] { (byte)OpCode.RET });
                Assert.IsFalse(NativeContract.SmartAccount.VerifyControllerScriptAsync(invalidOpenEngine, new byte[] { 0xff }, [new byte[] { 1 }], strictMode: true).GetAwaiter().GetResult());
            }
        }

        [TestMethod]
        public void TestMultiPushOrder()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            using var sb = new ScriptBuilder();
            sb.Emit(OpCode.INITSLOT, [0, 2]);
            sb.Emit(OpCode.LDARG0);
            sb.EmitPush("first"u8);
            sb.Emit(OpCode.EQUAL);
            sb.Emit(OpCode.LDARG1);
            sb.EmitPush("second"u8);
            sb.Emit(OpCode.EQUAL);
            sb.Emit(OpCode.BOOLAND);
            sb.Emit(OpCode.RET);
            byte[] controller = sb.ToArray();
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            byte[] openScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller);

            byte[] first = "first"u8.ToArray();
            byte[] second = "second"u8.ToArray();
            var okTx = BuildProxyTx(proxyAddress, accountId, openScript, _ => [first, second]);
            Assert.IsTrue(okTx.VerifyWitnesses(settings, snapshot, Gas));

            var swappedTx = BuildProxyTx(proxyAddress, accountId, openScript, _ => [second, first]);
            Assert.IsFalse(swappedTx.VerifyWitnesses(settings, snapshot, Gas));

            // Omitting PACK leaves two items on the caller stack -> rejected.
            using var unpacked = new ScriptBuilder();
            unpacked.EmitRaw(SmartAccount.EncodeDataPush(second));
            unpacked.EmitRaw(SmartAccount.EncodeDataPush(first));
            var unpackedTx = BuildProxyTx(proxyAddress, accountId, openScript, _ => [first, second]);
            unpackedTx.Witnesses[0] = new Witness { InvocationScript = unpacked.ToArray(), VerificationScript = okTx.Witnesses[0].VerificationScript };
            Assert.IsFalse(unpackedTx.VerifyWitnesses(settings, snapshot, Gas));

            // PACKSTRUCT produces Struct instead of Array -> rejected.
            using var structSb = new ScriptBuilder();
            structSb.EmitRaw(SmartAccount.EncodeDataPush(second));
            structSb.EmitRaw(SmartAccount.EncodeDataPush(first));
            structSb.EmitPush(2);
            structSb.Emit(OpCode.PACKSTRUCT);
            var structTx = BuildProxyTx(proxyAddress, accountId, openScript, _ => [first, second]);
            structTx.Witnesses[0] = new Witness { InvocationScript = structSb.ToArray(), VerificationScript = okTx.Witnesses[0].VerificationScript };
            Assert.IsFalse(structTx.VerifyWitnesses(settings, snapshot, Gas));
        }

        [TestMethod]
        public void ProxyWitnessMustMatchTheSignerAtTheSameIndex()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);
            byte[] controller = [(byte)OpCode.DROP, (byte)OpCode.PUSHT, (byte)OpCode.RET];
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxy = SmartAccount.GetAccountAddress(accountId);
            var tx = BuildProxyTx(proxy, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller), _ => [0x01]);
            Witness witness = tx.Witnesses[0];
            MintGas(snapshot, proxy, 20 * Gas);

            Assert.IsTrue(tx.VerifyWitnesses(settings, snapshot, Gas));
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(settings, snapshot, new(), []));
            tx.Witnesses = [new Witness
            {
                InvocationScript = SmartAccount.EncodeDataPush([0x02]),
                VerificationScript = witness.VerificationScript
            }];
            Assert.IsTrue(tx.VerifyWitnesses(settings, snapshot, Gas));
            tx.Witnesses = [witness, Witness.Empty];
            Assert.IsFalse(tx.VerifyWitnesses(settings, snapshot, Gas));
            tx.Witnesses = [];
            Assert.IsFalse(tx.VerifyWitnesses(settings, snapshot, Gas));
            tx.Witnesses = [Witness.Empty];
            Assert.IsFalse(tx.VerifyWitnesses(settings, snapshot, Gas));

            var other = new Witness { VerificationScript = new byte[] { (byte)OpCode.PUSHT } };
            tx.Signers = [new Signer { Account = other.ScriptHash }, tx.Signers[0]];
            tx.Witnesses = [other, witness];
            Assert.IsTrue(tx.VerifyWitnesses(settings, snapshot, Gas));
            tx.Witnesses = [witness, other];
            Assert.IsFalse(tx.VerifyWitnesses(settings, snapshot, Gas));
        }

        [TestMethod]
        public void OpeningRequiresAnUnoccupiedProxyAddress()
        {
            var snapshot = CreateIaraActivatedSnapshot(1);
            byte[] controller = [(byte)OpCode.DROP, (byte)OpCode.PUSHT, (byte)OpCode.RET];
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxy = SmartAccount.GetAccountAddress(accountId);
            var tx = BuildProxyTx(proxy, accountId, SmartAccountTemplates.BuildCreateAccountPrefixScript(controller), _ => [0x01]);
            Assert.IsTrue(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshot, Gas));

            var contract = TestUtils.GetContract(SmartAccount.CreateProxyScript(accountId));
            Assert.AreEqual(proxy, contract.Hash);
            snapshot.AddContract(proxy, contract);
            Assert.IsFalse(tx.VerifyWitnesses(TestProtocolSettings.Default, snapshot, Gas));
            using var engine = ExecuteTx(snapshot, tx, 2);
            Assert.AreEqual(VMState.FAULT, engine.State);
            Assert.Contains(SmartAccount.ErrorAccountAlreadyExists, engine.FaultException?.GetBaseException().Message ?? "");
            Assert.IsFalse(NativeContract.SmartAccount.IsAccountInitialized(snapshot, accountId));
        }

        [TestMethod]
        public void TestProofValidation()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            byte[] controller = [(byte)OpCode.DROP, (byte)OpCode.PUSHT, (byte)OpCode.RET];
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            byte[] openScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller);
            byte[] proxy = SmartAccount.CreateProxyScript(accountId);

            bool CheckInvocation(byte[] invocation)
            {
                var tx = BuildProxyTx(proxyAddress, accountId, openScript, _ => [0x01]);
                tx.Witnesses[0] = new Witness { InvocationScript = invocation, VerificationScript = proxy };
                return tx.VerifyWitnesses(settings, snapshot, Gas);
            }

            byte[] Build(Action<ScriptBuilder> emit)
            {
                using var sb = new ScriptBuilder();
                emit(sb);
                return sb.ToArray();
            }

            // Benign NOPs around a single valid ByteString still pass.
            Assert.IsTrue(CheckInvocation(Build(s => { s.Emit(OpCode.NOP); s.EmitRaw(SmartAccount.EncodeDataPush([0x01])); s.Emit(OpCode.NOP); })));

            // Invalid stack count or disallowed proof types.
            Assert.IsFalse(CheckInvocation(Build(s => s.Emit(OpCode.NOP)))); // 0 items
            Assert.IsFalse(CheckInvocation(Build(s => { s.EmitRaw(SmartAccount.EncodeDataPush([0x01])); s.EmitRaw(SmartAccount.EncodeDataPush([0x02])); }))); // 2 items
            Assert.IsFalse(CheckInvocation(Build(s => s.Emit(OpCode.PUSHNULL))));
            Assert.IsFalse(CheckInvocation(Build(s => s.Emit(OpCode.PUSH1))));
            Assert.IsFalse(CheckInvocation(Build(s => s.Emit(OpCode.PUSHT))));
            Assert.IsFalse(CheckInvocation(Build(s => s.EmitRaw(SmartAccount.EncodeDataPush([]))))); // empty ByteString
            Assert.IsFalse(CheckInvocation(Build(s => { s.Emit(OpCode.PUSH4); s.Emit(OpCode.NEWBUFFER); }))); // Buffer
            Assert.IsFalse(CheckInvocation(Build(s => s.Emit(OpCode.NEWARRAY0)))); // empty Array
            Assert.IsFalse(CheckInvocation(Build(s => { s.EmitRaw(SmartAccount.EncodeDataPush([0x01])); s.Emit(OpCode.PUSH1); s.Emit(OpCode.PACKSTRUCT); }))); // Struct
            Assert.IsFalse(CheckInvocation(Build(s => s.Emit(OpCode.NEWMAP)))); // Map
            Assert.IsFalse(CheckInvocation(Build(s => { s.EmitRaw(SmartAccount.EncodeDataPush([0x01])); s.Emit(OpCode.PUSH1); s.Emit(OpCode.PACK); s.Emit(OpCode.PUSH1); s.Emit(OpCode.PACK); }))); // nested Array
            Assert.IsFalse(CheckInvocation(Build(s => { s.Emit(OpCode.PUSH1); s.EmitRaw(SmartAccount.EncodeDataPush([0x01])); s.Emit(OpCode.PUSH2); s.Emit(OpCode.PACK); }))); // Integer element
            Assert.IsFalse(CheckInvocation(Build(s => { s.Emit(OpCode.PUSH4); s.Emit(OpCode.NEWBUFFER); s.EmitRaw(SmartAccount.EncodeDataPush([0x01])); s.Emit(OpCode.PUSH2); s.Emit(OpCode.PACK); }))); // Buffer element

            // More than MaxProxyArgs elements.
            Assert.IsFalse(CheckInvocation(Build(s =>
            {
                for (int i = 0; i <= SmartAccount.MaxProxyArgs; i++)
                    s.EmitRaw(SmartAccount.EncodeDataPush([]));
                s.EmitPush(SmartAccount.MaxProxyArgs + 1);
                s.Emit(OpCode.PACK);
            })));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void TestProofByteLimit(bool packed)
        {
            var snapshot = CreateIaraActivatedSnapshot(1);
            byte[] controller = packed
                ? [(byte)OpCode.DROP, (byte)OpCode.DROP, (byte)OpCode.PUSHT, (byte)OpCode.RET]
                : [(byte)OpCode.DROP, (byte)OpCode.PUSHT, (byte)OpCode.RET];
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            byte[] script = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller);
            byte[] proxy = SmartAccount.CreateProxyScript(accountId);

            // Keep the script small while varying the size of the proof it produces.
            int limit = Witness.MaxInvocationScript;
            byte[] chunk = new byte[limit / 2 - 1];
            foreach (int length in new[] { limit - 1, limit, limit + 1 })
            {
                using var sb = new ScriptBuilder();
                sb.EmitRaw(SmartAccount.EncodeDataPush(chunk));
                sb.Emit(OpCode.DUP);
                sb.Emit(OpCode.CAT);
                if (packed)
                    sb.Emit(OpCode.CONVERT, [(byte)VM.Types.StackItemType.ByteString]);
                sb.EmitRaw(SmartAccount.EncodeDataPush(new byte[length - 2 * chunk.Length]));
                if (packed)
                {
                    sb.Emit(OpCode.PUSH2);
                    sb.Emit(OpCode.PACK);
                }
                else
                {
                    sb.Emit(OpCode.CAT);
                    sb.Emit(OpCode.CONVERT, [(byte)VM.Types.StackItemType.ByteString]);
                }

                var tx = BuildProxyTx(proxyAddress, accountId, script, _ => [0x01]);
                tx.Witnesses[0] = new Witness { InvocationScript = sb.ToArray(), VerificationScript = proxy };
                Assert.IsTrue(tx.Witnesses[0].InvocationScript.Length <= limit);
                Assert.AreEqual(length <= limit, tx.VerifyWitnesses(TestProtocolSettings.Default, snapshot, Gas), $"Proof length {length}");
            }
        }

        [TestMethod]
        [DataRow(0u)]
        [DataRow(1u)]
        [DataRow(0x00800000u)]
        [DataRow(0x334F454Eu)]
        [DataRow(0x80000000u)]
        [DataRow(uint.MaxValue)]
        public void ControllerSignDataMatchesTransaction(uint network)
        {
            var settings = TestProtocolSettings.Default with { Network = network };
            var tx = TestUtils.GetTransaction(UInt160.Zero, NativeContract.GAS.Hash);
            using var sb = new ScriptBuilder();
            SmartAccountTemplates.EmitSignData(sb);
            using var engine = ApplicationEngine.Create(TriggerType.Verification, tx,
                TestBlockchain.GetTestSnapshotCache(), settings: settings, gas: Gas);
            engine.LoadScript(sb.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.AreSequenceEqual(tx.GetSignData(network), engine.ResultStack.Pop().GetSpan().ToArray());
        }

        [TestMethod]
        public void TestNativeSignatureController()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot();
            var key = new KeyPair(SHA256.HashData("sa-checksig"u8));
            byte[] controller = Contract.CreateSignatureRedeemScript(key.PublicKey);
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 address = SmartAccount.GetAccountAddress(accountId);
            MintGas(snapshot, address, 20 * Gas);
            byte[] script = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller);
            var tx = BuildProxyTx(address, accountId, script, data => Crypto.Sign(data, key));
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(settings, snapshot, new(), []));
            using var engine = ExecuteTx(snapshot, tx, 2);
            Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
        }

        [TestMethod]
        public void TestNativeMultisigController()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = CreateIaraActivatedSnapshot(1);

            KeyPair[] keys =
            [
                new(SHA256.HashData("sa-msig-1"u8)),
                new(SHA256.HashData("sa-msig-2"u8)),
                new(SHA256.HashData("sa-msig-3"u8))
            ];
            keys = [.. keys.OrderBy(k => k.PublicKey)];
            byte[] controller = Contract.CreateMultiSigRedeemScript(2, keys.Select(k => k.PublicKey).ToArray());
            UInt160 accountId = SmartAccount.GetAccountId(controller);
            UInt160 proxyAddress = SmartAccount.GetAccountAddress(accountId);
            MintGas(snapshot, proxyAddress, 20 * Gas);

            byte[] openScript = SmartAccountTemplates.BuildCreateAccountPrefixScript(controller);
            var tx = new Transaction
            {
                Version = 0,
                Nonce = 1,
                SystemFee = 5 * Gas,
                NetworkFee = Gas,
                ValidUntilBlock = 100,
                Signers = [new Signer { Account = proxyAddress, Scopes = WitnessScope.CalledByEntry }],
                Attributes = [],
                Script = openScript,
                Witnesses = []
            };
            byte[] signData = tx.GetSignData(settings.Network);
            byte[] sig0 = Crypto.Sign(signData, keys[0].PrivateKey, ECCurve.Secp256r1);
            byte[] sig2 = Crypto.Sign(signData, keys[2].PrivateKey, ECCurve.Secp256r1);
            tx.Witnesses =
            [
                new Witness
                {
                    // CheckMultisig matches ContractParametersContext order: descending pubkey index (top-first).
                    InvocationScript = EncodeProxyArgs([sig2, sig0]),
                    VerificationScript = SmartAccount.CreateProxyScript(accountId)
                }
            ];
            Assert.AreEqual(VerifyResult.Succeed, tx.VerifyStateDependent(settings, snapshot, new(), []));
            using (var engine = ExecuteTx(snapshot, tx, 2))
                Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());

            // Single signature or swapped order must fail.
            tx.Witnesses[0] = new Witness
            {
                InvocationScript = EncodeProxyArgs([sig0]),
                VerificationScript = SmartAccount.CreateProxyScript(accountId)
            };
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(settings, snapshot, new(), []));
            tx.Witnesses[0] = new Witness
            {
                InvocationScript = EncodeProxyArgs([sig0, sig2]),
                VerificationScript = SmartAccount.CreateProxyScript(accountId)
            };
            Assert.AreEqual(VerifyResult.Invalid, tx.VerifyStateDependent(settings, snapshot, new(), []));
        }
    }
}
