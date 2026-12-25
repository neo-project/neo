// Copyright (C) 2015-2026 The Neo Project.
//
// UT_InteropBytes.cs file belongs to the neo project and is free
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
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Linq;
using VMArray = Neo.VM.Types.Array;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_InteropBytes
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void RuntimeCalls(bool buffer)
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var script = new ScriptBuilder();
            void Push(byte[] bytes)
            {
                script.EmitPush(bytes);
                if (buffer) script.Emit(OpCode.CONVERT, [(byte)StackItemType.Buffer]);
            }

            var account = NativeContract.GAS.Hash;
            Push(account.ToArray());
            script.EmitSysCall(ApplicationEngine.System_Runtime_CheckWitness);
            Push("hello"u8.ToArray());
            script.EmitSysCall(ApplicationEngine.System_Runtime_Log);
            script.Emit(OpCode.NEWARRAY0);
            Push("TransferDone"u8.ToArray());
            script.EmitSysCall(ApplicationEngine.System_Runtime_Notify);

            var contract = TestUtils.GetContract(script.ToArray());
            contract.Manifest.Abi.Events = [new ContractEventDescriptor { Name = "TransferDone", Parameters = [] }];
            using var engine = TestEngineRunner.Create(snapshot, TestEngineRunner.EmptyTx(account));
            string message = null;
            engine.Log += (_, args) => message = args.Message;
            engine.LoadScript(script.ToArray()).GetState<ExecutionContextState>().Contract = contract;
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.IsTrue(engine.ResultStack.Pop().GetBoolean());
            Assert.AreEqual("hello", message);
            Assert.AreEqual("TransferDone", engine.Notifications.Single().EventName);
        }

        [TestMethod]
        public void RuntimeCallsRejectNull()
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            foreach (var service in new[] { ApplicationEngine.System_Runtime_CheckWitness,
                ApplicationEngine.System_Runtime_Log, ApplicationEngine.System_Runtime_Notify })
            {
                using var script = new ScriptBuilder();
                if (service == ApplicationEngine.System_Runtime_Notify) script.Emit(OpCode.NEWARRAY0);
                script.Emit(OpCode.PUSHNULL).EmitSysCall(service);
                using var engine = TestEngineRunner.CreateWithScript(snapshot, script.ToArray());
                Assert.AreEqual(VMState.FAULT, engine.Execute(), service.Name);
                Assert.Contains($"The argument `{service.Parameters[0].Name}` can't be null.", engine.FaultException.Message);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void StdLibCalls(bool buffer)
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var script = new ScriptBuilder();
            void Call(string method, params object[] args)
            {
                for (int i = args.Length - 1; i >= 0; i--)
                {
                    script.EmitPush(args[i]);
                    if (buffer && args[i] is byte[]) script.Emit(OpCode.CONVERT, [(byte)StackItemType.Buffer]);
                }
                script.EmitPush(args.Length).Emit(OpCode.PACK);
                script.EmitPush(CallFlags.All).EmitPush(method).EmitPush(NativeContract.StdLib.Hash);
                script.EmitSysCall(ApplicationEngine.System_Contract_Call);
            }

            byte[] data = [1, 2, 3];
            byte[] text = "abcabc"u8.ToArray();
            byte[] needle = "bc"u8.ToArray();
            Call("jsonDeserialize", "42"u8.ToArray());
            Call("base64Encode", data);
            Call("base58Encode", data);
            Call("base58CheckEncode", data);
            Call("hexEncode", data);
            Call("memoryCompare", text, needle);
            Call("memorySearch", text, needle);
            Call("memorySearch", text, needle, 2);
            Call("memorySearch", text, needle, 4, true);

            using var engine = TestEngineRunner.CreateWithScript(snapshot, script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            var stack = engine.ResultStack;
            Assert.AreEqual(1, (int)stack.Pop().GetInteger());
            Assert.AreEqual(4, (int)stack.Pop().GetInteger());
            Assert.AreEqual(1, (int)stack.Pop().GetInteger());
            Assert.AreEqual(-1, (int)stack.Pop().GetInteger());
            Assert.AreEqual("010203", stack.Pop().GetString());
            Assert.AreEqual("3DUz7ncyT", stack.Pop().GetString());
            Assert.AreEqual("Ldp", stack.Pop().GetString());
            Assert.AreEqual("AQID", stack.Pop().GetString());
            Assert.AreEqual(42, (int)stack.Pop().GetInteger());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void DeployManifest(bool withData)
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            var contract = TestUtils.GetContract([(byte)OpCode.RET]);
            var nef = contract.Nef.ToArray();
            var manifest = contract.Manifest.ToJson().ToByteArray(false);
            object[] args = withData ? [nef, manifest, 42] : [nef, manifest];
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.ContractManagement.Hash, "deploy", args);
            using var engine = TestEngineRunner.CreateWithScript(snapshot, script.ToArray(), TestEngineRunner.EmptyTx(UInt160.Zero));
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            var deployed = engine.ResultStack.Pop<VMArray>();
            Assert.AreEqual(contract.Manifest.Name, ((VMArray)deployed[4])[0].GetString());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void TemporaryStorageCalls(bool explicitHash)
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            var caller = NativeContract.GAS.Hash;
            var storage = NativeContract.TemporaryStorage.Hash;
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
                Transactions = []
            };
            byte[] key = [1, 2];
            byte[] value = [3, 4];
            byte[] prefix = [1];
            object[] read = explicitHash ? [caller, key] : [key];
            object[] find = explicitHash ? [caller, prefix, FindOptions.ValuesOnly] : [prefix, FindOptions.ValuesOnly];
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(storage, "put", key, value, 1000).Emit(OpCode.DROP);
            script.EmitDynamicCall(storage, "get", read);
            script.EmitDynamicCall(storage, "renew", key, 2000).Emit(OpCode.DROP);
            script.EmitDynamicCall(storage, "getExpiration", read);
            script.EmitDynamicCall(storage, "find", find);
            script.Emit(OpCode.DUP).EmitSysCall(ApplicationEngine.System_Iterator_Next).Emit(OpCode.ASSERT);
            script.EmitSysCall(ApplicationEngine.System_Iterator_Value);
            script.EmitDynamicCall(storage, "delete", key).Emit(OpCode.DROP);
            script.EmitDynamicCall(storage, "get", read);

            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, block, TestProtocolSettings.Default);
            engine.LoadScript(script.ToArray()).GetState<ExecutionContextState>().ScriptHash = caller;
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.IsTrue(engine.ResultStack.Pop().IsNull);
            Assert.AreSequenceEqual(value, engine.ResultStack.Pop().GetSpan().ToArray());
            Assert.AreEqual(2000, (int)engine.ResultStack.Pop().GetInteger());
            Assert.AreSequenceEqual(value, engine.ResultStack.Pop().GetSpan().ToArray());
        }

        [TestMethod]
        public void NativeByteArgumentsRejectNull()
        {
            using var snapshot = TestBlockchain.GetTestSnapshotCache();
            using var metadata = TestEngineRunner.Create(snapshot);
            NativeContract[] contracts = [NativeContract.StdLib, NativeContract.Ledger,
                NativeContract.TemporaryStorage, NativeContract.ContractManagement];
            int tested = 0;
            foreach (var contract in contracts)
            {
                foreach (var method in contract.GetContractMethods(metadata).Values)
                {
                    for (int i = 0; i < method.Parameters.Length; i++)
                    {
                        var parameter = method.Parameters[i];
                        if (contract == NativeContract.ContractManagement && method.Name == "deploy" && i == 0)
                            Assert.AreEqual(typeof(byte[]), parameter.Type);
                        else if (parameter.Type != typeof(ReadOnlyMemory<byte>)) continue;
                        Assert.AreEqual(ContractParameterType.ByteArray, method.Descriptor.Parameters[i].Type);
                        // Earlier parameters must be convertible to reach the null under test.
                        object[] args = method.Parameters.Select(p => p.Type == typeof(UInt160)
                            ? (object)NativeContract.GAS.Hash : new byte[] { 1 }).ToArray();
                        args[i] = null;
                        using var script = new ScriptBuilder();
                        script.EmitDynamicCall(contract.Hash, method.Name, args);
                        using var engine = TestEngineRunner.CreateWithScript(snapshot, script.ToArray());
                        Assert.AreEqual(VMState.FAULT, engine.Execute(), method.Name);
                        Assert.Contains($"The argument `{parameter.Name}` can't be null.", engine.FaultException.Message);
                        tested++;
                    }
                }
            }
            Assert.AreEqual(29, tested);
        }
    }
}
