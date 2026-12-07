// Copyright (C) 2015-2026 The Neo Project.
//
// NativeContractExtensions.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Runtime.CompilerServices;

namespace Neo.UnitTests.Extensions
{
    public static class NativeContractExtensions
    {
        /// <summary>
        /// Deploy a contract to the blockchain.
        /// </summary>
        /// <param name="snapshot">The snapshot used for deploying the contract.</param>
        /// <param name="sender">The address of the contract deployer.</param>
        /// <param name="nefFile">The <see cref="NefFile"/> file of the contract to be deployed.</param>
        /// <param name="manifest">The manifest of the contract to be deployed.</param>
        /// <param name="datoshi">The gas fee to spend for deploying the contract in the unit of datoshi, 1 datoshi = 1e-8 GAS.</param>
        /// <returns></returns>
        /// <exception cref="Exception"></exception>
        public static ContractState DeployContract(this DataCache snapshot, UInt160 sender, byte[] nefFile, byte[] manifest, long datoshi = 200_00000000)
        {
            var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.ContractManagement.Hash, "deploy", nefFile, manifest, null);

            var engine = ApplicationEngine.Create(TriggerType.Application,
                sender != null ? new Transaction() { Signers = [new() { Account = sender }], Attributes = [], Witnesses = null! } : null,
                snapshot, settings: TestProtocolSettings.Default, gas: datoshi);
            engine.LoadScript(script.ToArray());

            if (engine.Execute() != VMState.HALT)
            {
                Exception exception = engine.FaultException;
                while (exception?.InnerException != null) exception = exception.InnerException;
                throw exception ?? new InvalidOperationException();
            }

            var ret = (ContractState)RuntimeHelpers.GetUninitializedObject(typeof(ContractState));
            ((IInteroperable)ret).FromStackItem(engine.ResultStack.Pop());
            return ret;
        }

        public static void UpdateContract(this DataCache snapshot, UInt160 callingScriptHash, byte[] nefFile, byte[] manifest)
        {
            var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.ContractManagement.Hash, "update", nefFile, manifest, null);

            var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, settings: TestProtocolSettings.Default);
            engine.LoadScript(script.ToArray());

            // Fake calling script hash
            if (callingScriptHash != null)
            {
                engine.CurrentContext.GetState<ExecutionContextState>().NativeCallingScriptHash = callingScriptHash;
                engine.CurrentContext.GetState<ExecutionContextState>().ScriptHash = callingScriptHash;
            }

            if (engine.Execute() != VMState.HALT)
            {
                Exception exception = engine.FaultException;
                while (exception?.InnerException != null) exception = exception.InnerException;
                throw exception ?? new InvalidOperationException();
            }
        }

        public static void DestroyContract(this DataCache snapshot, UInt160 callingScriptHash)
        {
            var persistingBlock = new Block()
            {
                Header = new Header()
                {
                    Index = 0,
                    MerkleRoot = UInt256.Zero,
                    Timestamp = 0,
                    Witness = Witness.Empty,
                    NextConsensus = UInt160.Zero.ToArray(),
                    Nonce = 0,
                    PrevHash = UInt256.Zero,
                },
                Transactions = []
            };

            var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.ContractManagement.Hash, "destroy");

            var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                persistingBlock: persistingBlock, settings: TestProtocolSettings.Default);
            engine.LoadScript(script.ToArray());

            // Fake calling script hash
            if (callingScriptHash != null)
            {
                engine.CurrentContext.GetState<ExecutionContextState>().NativeCallingScriptHash = callingScriptHash;
                engine.CurrentContext.GetState<ExecutionContextState>().ScriptHash = callingScriptHash;
            }

            if (engine.Execute() != VMState.HALT)
            {
                Exception exception = engine.FaultException;
                while (exception?.InnerException != null) exception = exception.InnerException;
                throw exception ?? new InvalidOperationException();
            }
        }

        public static void AddContract(this DataCache snapshot, UInt160 hash, ContractState state)
        {
            //key: hash, value: ContractState
            var key = new KeyBuilder(NativeContract.ContractManagement.Id, 8).Add(hash);
            snapshot.Add(key, new StorageItem(state));
            //key: id, value: hash
            var key2 = new KeyBuilder(NativeContract.ContractManagement.Id, 12).AddBigEndian(state.Id);
            if (!snapshot.Contains(key2)) snapshot.Add(key2, new StorageItem(hash.ToArray()));
        }

        public static void DeleteContract(this DataCache snapshot, UInt160 hash)
        {
            //key: hash, value: ContractState
            var key = new KeyBuilder(NativeContract.ContractManagement.Id, 8).Add(hash);
            var value = snapshot.TryGet(key)?.GetInteroperable<ContractState>();
            snapshot.Delete(key);
            if (value != null)
            {
                //key: id, value: hash
                var key2 = new KeyBuilder(NativeContract.ContractManagement.Id, 12).AddBigEndian(value.Id);
                snapshot.Delete(key2);
            }
        }

        public static StackItem Call(this NativeContract contract, DataCache snapshot, string method, params ContractParameter[] args)
        {
            return Call(contract, snapshot, null, null, method, null, args);
        }

        public static StackItem Call(this NativeContract contract, DataCache snapshot, string method, ApplicationEngine.OnNotifyEvent onNotify, params ContractParameter[] args)
        {
            return Call(contract, snapshot, null, null, method, onNotify, args);
        }

        public static StackItem Call(
           this NativeContract contract, DataCache snapshot, IVerifiable container,
           Block persistingBlock, string method, params ContractParameter[] args
           )
        {
            return Call(contract, snapshot, container, persistingBlock, method, null, args);
        }

        public static StackItem Call(
            this NativeContract contract, DataCache snapshot, IVerifiable container,
            Block persistingBlock, string method, ApplicationEngine.OnNotifyEvent onNotify, params ContractParameter[] args
            )
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, container, snapshot, persistingBlock, settings: TestProtocolSettings.Default);

            if (onNotify != null)
            {
                engine.Notify += onNotify;
            }

            return Call(contract, engine, method, args);
        }

        public static StackItem Call(this NativeContract contract, ApplicationEngine engine, string method, params ContractParameter[] args)
        {
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(contract.Hash, method, args);
            engine.LoadScript(script.ToArray());

            if (engine.Execute() != VMState.HALT)
            {
                Exception exception = engine.FaultException;
                while (exception?.InnerException != null) exception = exception.InnerException;
                throw exception ?? new InvalidOperationException();
            }

            if (0 < engine.ResultStack.Count)
                return engine.ResultStack.Pop();
            return null;
        }
    }
}
