// Copyright (C) 2015-2026 The Neo Project.
//
// UT_OracleContract.cs file belongs to the neo project and is free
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
using Neo.VM.Types;
using Neo.Wallets;
using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Neo.UnitTests.SmartContract.Native
{
    [TestClass]
    public class UT_OracleContract
    {
        private static readonly byte[] Ret = [(byte)OpCode.RET];

        private DataCache _snapshot;

        [TestInitialize]
        public void Setup()
        {
            _snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
        }

        private static OracleRequest SampleRequest(string url = "https://example.com/api", string filter = "$.a")
        {
            return new OracleRequest
            {
                OriginalTxid = UInt256.Zero,
                GasForResponse = 10_00000000,
                Url = url,
                Filter = filter,
                CallbackContract = UInt160.Parse("0x0000000000000000000000000000000000000001"),
                CallbackMethod = "callback",
                UserData = [1, 2, 3]
            };
        }

        private void SeedRequest(ulong id, OracleRequest request)
        {
            var key = new KeyBuilder(NativeContract.Oracle.Id, 7).AddBigEndian(id);
            _snapshot.Add(key, StorageItem.CreateSealed(request));
        }

        private void SeedOracleNodes(int count)
        {
            if (count == 0) return;
            var nodes = new Neo.VM.Types.Array(Enumerable.Range(1, count)
                .Select(i => new KeyPair(Enumerable.Repeat((byte)i, 32).ToArray()).PublicKey)
                .OrderBy(p => p).Select(p => (StackItem)(ByteString)p.EncodePoint(true)));
            _snapshot.Add(NativeContract.RoleManagement.CreateStorageKey((byte)Role.Oracle, 1u),
                new StorageItem(BinarySerializer.Serialize(nodes, ExecutionEngineLimits.Default)));
        }

        [TestMethod]
        [DataRow(2u, 32, 1000000L, 10000000L)]
        [DataRow(2u, 4, 1000000L, 10000000L)]
        [DataRow(1u, 0, 300000L, 10000000L)]
        [DataRow(1u, 1, 300000L, 10000000L)]
        [DataRow(1u, 4, 300000L, 10000000L)]
        [DataRow(1u, 8, 300000L, 10000000L)]
        [DataRow(1u, 9, 300000L, 10000000L)]
        [DataRow(1u, 22, 300000L, 10000000L)]
        [DataRow(1u, 32, 300000L, 13000000L)]
        [DataRow(1u, 4, 1000000L, 11000000L)]
        [DataRow(0u, 4, 1000000L, 11000000L)]
        public void RequestResponseBudgetIsGatedByHuyao(uint activationHeight, int nodeCount, long picoFactor, long minimum)
        {
            SeedOracleNodes(nodeCount);
            _snapshot.GetAndChange(NativeContract.Policy.CreateStorageKey(18)).Set(picoFactor);
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, activationHeight)
            };
            foreach (long budget in new[] { minimum - 1, minimum })
            {
                var snapshot = _snapshot.CloneCache();
                using var engine = ApplicationEngine.Create(TriggerType.Application, EmptyTx(), snapshot, settings: settings);
                using var script = new ScriptBuilder();
                script.EmitDynamicCall(NativeContract.Oracle.Hash, "request",
                    "https://example.invalid", null, "callback", null, budget);
                engine.LoadScript(script.ToArray());
                engine.CurrentContext.GetState<ExecutionContextState>().ScriptHash = NativeContract.StdLib.Hash;
                Assert.AreEqual(budget < minimum ? VMState.FAULT : VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
                if (budget < minimum)
                {
                    Assert.Contains($"must be at least {minimum}", engine.FaultException.GetBaseException().Message);
                    Assert.IsEmpty(NativeContract.Oracle.GetRequestsByUrl(snapshot, "https://example.invalid"));
                }
                else
                {
                    var requests = NativeContract.Oracle.GetRequestsByUrl(snapshot, "https://example.invalid").ToArray();
                    Assert.HasCount(1, requests);
                    Assert.AreEqual(budget, requests[0].Item2.GasForResponse);
                }
            }
        }

        [TestMethod]
        [DataRow(4, 10000L, 1000L, 0u, 0L)]
        [DataRow(4, 15000L, 1000L, 0u, 0L)]
        [DataRow(4, 300000L, 1000L, 0u, 0L)]
        [DataRow(1, 300000L, 1000L, 0u, 0L)]
        [DataRow(3, 300000L, 1000L, 0u, 0L)]
        [DataRow(4, 305000L, 1000L, 0u, 0L)]
        [DataRow(8, 300000L, 1000L, 0u, 0L)]
        [DataRow(9, 300000L, 1000L, 0u, 0L)]
        [DataRow(16, 300000L, 1000L, 0u, 0L)]
        [DataRow(17, 300000L, 1000L, 0u, 0L)]
        [DataRow(22, 300000L, 1000L, 0u, 0L)]
        [DataRow(31, 300000L, 1000L, 0u, 0L)]
        [DataRow(32, 300000L, 1000L, 0u, 0L)]
        [DataRow(4, 300000L, 10000L, 0u, 0L)]
        [DataRow(4, 1000000L, 1000L, 0u, 0L)]
        [DataRow(16, 300000L, 100000000L, 0u, 0L)]
        [DataRow(32, 300000L, 100000000L, 0u, 0L)]
        [DataRow(4, 300000L, 1000L, 5000000u, 0L)]
        [DataRow(4, 300000L, 1000L, 0u, 5000000L)]
        public void ResponseBudgetCoversNetworkAndFinish(int nodeCount, long picoFactor, long feePerByte, uint attributeFee, long fixedFinishFee)
        {
            SeedOracleNodes(nodeCount);
            _snapshot.GetAndChange(NativeContract.Policy.CreateStorageKey(18)).Set(picoFactor);
            _snapshot.GetAndChange(NativeContract.Policy.CreateStorageKey(10)).Set(feePerByte);
            _snapshot.Add(NativeContract.Policy.CreateStorageKey(20, (byte)TransactionAttributeType.OracleResponse), new StorageItem(attributeFee));
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks.SetItem(Hardfork.HF_Huyao, 0u)
            };
            if (fixedFinishFee > 0)
            {
                var method = NativeContract.ContractManagement.GetContract(_snapshot, NativeContract.Oracle.Hash)
                    .Manifest.Abi.GetMethod("finish", 0);
                _snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 16, NativeContract.Oracle.Hash, method.Offset),
                    new StorageItem(new WhitelistedContract
                    {
                        ContractHash = NativeContract.Oracle.Hash,
                        Method = "finish",
                        ArgCount = 0,
                        FixedFee = fixedFinishFee
                    }));
            }
            var nodes = Enumerable.Range(1, nodeCount)
                .Select(i => new KeyPair(Enumerable.Repeat((byte)i, 32).ToArray()).PublicKey).ToArray();
            var contract = Contract.CreateMultiSigContract(nodeCount - (nodeCount - 1) / 3, nodes);
            var tx = EmptyTx([new OracleResponse { Id = 1, Code = OracleResponseCode.InsufficientFunds, Result = ReadOnlyMemory<byte>.Empty }]);
            tx.Script = OracleResponse.FixedScript;
            tx.Signers = [new() { Account = NativeContract.Oracle.Hash }, new() { Account = contract.ScriptHash }];
            tx.Witnesses = [Witness.Empty, new Witness { VerificationScript = contract.Script }];
            var networkFee = tx.CalculateNetworkFee(_snapshot, settings,
                hash => hash == contract.ScriptHash ? contract.Script : null);

            var callback = new ContractState
            {
                Id = 123,
                Hash = UInt160.Parse("0x0000000000000000000000000000000000000001"),
                Nef = new NefFile { Compiler = "test", Source = "", Script = new byte[] { (byte)OpCode.INITSLOT, 0, 4, (byte)OpCode.RET }, Tokens = [] },
                Manifest = TestUtils.CreateDefaultManifest()
            };
            callback.Nef.CheckSum = NefFile.ComputeChecksum(callback.Nef);
            callback.Manifest.Abi.Methods = [new Neo.SmartContract.Manifest.ContractMethodDescriptor
            {
                Name = "callback", Offset = 0, ReturnType = ContractParameterType.Void,
                Parameters = [
                    new() { Name = "url", Type = ContractParameterType.String },
                    new() { Name = "userData", Type = ContractParameterType.Any },
                    new() { Name = "code", Type = ContractParameterType.Integer },
                    new() { Name = "result", Type = ContractParameterType.ByteArray }
                ]
            }];
            _snapshot.Add(NativeContract.ContractManagement.CreateStorageKey(8, callback.Hash), new StorageItem(callback));
            var request = SampleRequest();
            request.CallbackContract = callback.Hash;
            request.UserData = BinarySerializer.Serialize(StackItem.Null, ExecutionEngineLimits.Default);
            SeedRequest(1, request);
            using var engine = ApplicationEngine.Create(TriggerType.Application, tx, _snapshot, settings: settings);
            long minimum = NativeContract.Oracle.GetMinimumResponseBudget(engine);
            Assert.AreEqual(0L, engine.FeeConsumed, "Estimation must not execute scripts or charge fees.");
            engine.LoadScript(tx.Script);
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            long expected = Math.Max(10000000L, (2 * (networkFee + engine.FeeConsumed) + 999999) / 1000000 * 1000000);
            Assert.IsTrue(minimum >= expected, $"nodes={nodeCount}, network={networkFee}, finish={engine.FeeConsumed}, expected at least {expected}, got {minimum}");
            Assert.AreEqual(0L, minimum % 1000000, "The minimum must be rounded up to 0.01 GAS.");
        }

        private static Transaction EmptyTx(TransactionAttribute[] attributes = null)
        {
            return new Transaction
            {
                Version = 0,
                Nonce = 1,
                SystemFee = 0,
                NetworkFee = 0,
                ValidUntilBlock = 100,
                Attributes = attributes ?? [],
                Signers = [new Signer { Account = UInt160.Zero, Scopes = WitnessScope.CalledByEntry }],
                Script = Ret,
                Witnesses = []
            };
        }

        [TestMethod]
        public void GetPrice_Default_IsPositive_AndMatchesCall()
        {
            var price = NativeContract.Oracle.GetPrice(_snapshot);
            Assert.IsTrue(price > 0);

            var viaCall = NativeContract.Oracle.Call(_snapshot, "getPrice");
            Assert.IsInstanceOfType<Integer>(viaCall);
            Assert.AreEqual(price, (long)viaCall.GetInteger());
        }

        [TestMethod]
        public void GetRequest_Missing_ReturnsNull()
        {
            Assert.IsNull(NativeContract.Oracle.GetRequest(_snapshot, 999_999));
        }

        [TestMethod]
        public void GetRequest_Seeded_ReturnsClone()
        {
            var original = SampleRequest();
            SeedRequest(42, original);

            var got = NativeContract.Oracle.GetRequest(_snapshot, 42);
            Assert.IsNotNull(got);
            Assert.AreEqual(original.Url, got.Url);
            Assert.AreEqual(original.Filter, got.Filter);
            Assert.AreEqual(original.CallbackMethod, got.CallbackMethod);
            Assert.AreEqual(original.CallbackContract, got.CallbackContract);
            Assert.AreEqual(original.GasForResponse, got.GasForResponse);
            Assert.AreSequenceEqual(original.UserData, got.UserData);
        }

        [TestMethod]
        public void GetRequests_EnumeratesSeeded()
        {
            SeedRequest(1, SampleRequest("https://a.test"));
            SeedRequest(2, SampleRequest("https://b.test"));

            var all = NativeContract.Oracle.GetRequests(_snapshot).OrderBy(p => p.Item1).ToArray();
            Assert.IsTrue(all.Length >= 2);
            Assert.IsTrue(all.Any(p => p.Item1 == 1 && p.Item2.Url == "https://a.test"));
            Assert.IsTrue(all.Any(p => p.Item1 == 2 && p.Item2.Url == "https://b.test"));
        }

        [TestMethod]
        public void GetRequestsByUrl_Empty_WhenNoList()
        {
            var list = NativeContract.Oracle.GetRequestsByUrl(_snapshot, "https://no-such-url").ToArray();
            Assert.IsEmpty(list);
        }

        [TestMethod]
        public void Verify_WithoutOracleResponseAttribute_ReturnsFalse()
        {
            var result = NativeContract.Oracle.Call(_snapshot, EmptyTx(), null, "verify");
            Assert.IsInstanceOfType<Neo.VM.Types.Boolean>(result);
            Assert.IsFalse(result.GetBoolean());
        }

        [TestMethod]
        public void Verify_WithOracleResponseAttribute_ReturnsTrue()
        {
            var tx = EmptyTx(
            [
                new OracleResponse
                {
                    Id = 1,
                    Code = OracleResponseCode.Success,
                    Result = new byte[] { 0x01 }
                }
            ]);
            tx.Nonce = 2;

            var result = NativeContract.Oracle.Call(_snapshot, tx, null, "verify");
            Assert.IsTrue(result.GetBoolean());
        }

        [TestMethod]
        public void SetPrice_NonCommittee_Throws()
        {
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                NativeContract.Oracle.Call(_snapshot, "setPrice",
                    new ContractParameter(ContractParameterType.Integer) { Value = 1_00000000L }));
        }

        [TestMethod]
        public void SetPrice_NonPositive_Throws()
        {
            var committee = NativeContract.NEO.GetCommitteeAddress(_snapshot);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                NativeContract.Oracle.Call(_snapshot, new Nep17NativeContractExtensions.ManualWitness(committee), null, "setPrice",
                    new ContractParameter(ContractParameterType.Integer) { Value = 0L }));
        }

        [TestMethod]
        public void Request_UrlTooLong_Throws()
        {
            var longUrl = new string('x', 300);
            Assert.ThrowsExactly<ArgumentException>(() =>
                NativeContract.Oracle.Call(_snapshot, "request",
                    new ContractParameter(ContractParameterType.String) { Value = longUrl },
                    new ContractParameter(ContractParameterType.String) { Value = null },
                    new ContractParameter(ContractParameterType.String) { Value = "cb" },
                    new ContractParameter(ContractParameterType.Any) { Value = null },
                    new ContractParameter(ContractParameterType.Integer) { Value = 10_00000000L }));
        }

        [TestMethod]
        public void Request_CallbackStartsWithUnderscore_Throws()
        {
            Assert.ThrowsExactly<ArgumentException>(() =>
                NativeContract.Oracle.Call(_snapshot, "request",
                    new ContractParameter(ContractParameterType.String) { Value = "https://ok" },
                    new ContractParameter(ContractParameterType.String) { Value = null },
                    new ContractParameter(ContractParameterType.String) { Value = "_hidden" },
                    new ContractParameter(ContractParameterType.Any) { Value = null },
                    new ContractParameter(ContractParameterType.Integer) { Value = 10_00000000L }));
        }

        [TestMethod]
        public void Request_GasForResponseTooLow_Throws()
        {
            Assert.ThrowsExactly<ArgumentException>(() =>
                NativeContract.Oracle.Call(_snapshot, "request",
                    new ContractParameter(ContractParameterType.String) { Value = "https://ok" },
                    new ContractParameter(ContractParameterType.String) { Value = null },
                    new ContractParameter(ContractParameterType.String) { Value = "cb" },
                    new ContractParameter(ContractParameterType.Any) { Value = null },
                    new ContractParameter(ContractParameterType.Integer) { Value = 1L }));
        }

        [TestMethod]
        public void Finish_WithoutOracleResponse_Throws()
        {
            Assert.ThrowsExactly<ArgumentException>(() =>
                NativeContract.Oracle.Call(_snapshot, EmptyTx(), null, "finish"));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task BlockedSignerOrRequester_FaultsResponseAndReleasesUrlSlot(bool blockRequester)
        {
            const ulong id = 7;
            const string url = "https://example.com/blocked";
            var signer = UInt160.Parse("0x0000000000000000000000000000000000001234");
            var callback = TestUtils.GetContract(Ret, TestUtils.CreateManifest("callback", ContractParameterType.Void,
                ContractParameterType.String, ContractParameterType.Any, ContractParameterType.Integer, ContractParameterType.ByteArray));
            _snapshot.AddContract(callback.Hash, callback);
            var original = EmptyTx();
            original.Signers = [new Signer { Account = signer, Scopes = WitnessScope.Global }];
            original.Witnesses = [Witness.Empty];
            _snapshot.Add(NativeContract.Ledger.CreateStorageKey(11, original.Hash),
                new StorageItem(new TransactionState { BlockIndex = 0, Transaction = original }));
            SeedRequest(id, new OracleRequest
            {
                OriginalTxid = original.Hash,
                GasForResponse = 10_00000000,
                Url = url,
                CallbackContract = callback.Hash,
                CallbackMethod = "callback",
                UserData = BinarySerializer.Serialize(StackItem.Null, ExecutionEngineLimits.Default)
            });
            var urlKey = new KeyBuilder(NativeContract.Oracle.Id, 6)
                .Add(Neo.Cryptography.Crypto.Hash160(url.ToStrictUtf8Bytes()));
            var ids = new Neo.VM.Types.Array { new Integer(id) };
            _snapshot.Add(urlKey, new StorageItem(BinarySerializer.Serialize(ids, ExecutionEngineLimits.Default)));
            _snapshot.Add(new KeyBuilder(NativeContract.Policy.Id, 25).Add("Iara".ToStrictUtf8Bytes()), new StorageItem(0));
            _snapshot.Add(NativeContract.Policy.CreateStorageKey(15, blockRequester ? callback.Hash : signer), new StorageItem([1]));

            var response = new OracleResponse { Id = id, Code = OracleResponseCode.Timeout };
            var responseTx = EmptyTx([response]);
            responseTx.Script = OracleResponse.FixedScript;
            responseTx.SystemFee = 10_00000000;
            using (var engine = ApplicationEngine.Create(TriggerType.Application, responseTx, _snapshot,
                settings: TestProtocolSettings.Default, gas: responseTx.SystemFee))
            {
                engine.LoadScript(responseTx.Script);
                Assert.AreEqual(VMState.FAULT, engine.Execute());
                Assert.Contains(blockRequester ? "has been blocked" : "original Oracle request signer is blocked",
                    engine.FaultException.ToString());
            }

            Assert.IsNotNull(NativeContract.Oracle.GetRequest(_snapshot, id));
            var block = new Block
            {
                Header = new Header
                {
                    Index = 1,
                    Timestamp = 1,
                    PrevHash = UInt256.Zero,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    Witness = Witness.Empty
                },
                Transactions = [responseTx]
            };
            using (var engine = ApplicationEngine.Create(TriggerType.PostPersist, null, _snapshot, block,
                settings: TestProtocolSettings.Default))
            {
                await NativeContract.Oracle.PostPersistAsync(engine);
            }
            Assert.IsNull(NativeContract.Oracle.GetRequest(_snapshot, id));
            Assert.IsEmpty(NativeContract.Oracle.GetRequestsByUrl(_snapshot, url));
            Assert.IsFalse(_snapshot.Contains(urlKey));
        }
    }
}
