// Copyright (C) 2015-2026 The Neo Project.
//
// ApplicationEngine.NativeCalls.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;

namespace Neo.SmartContract
{
    partial class ApplicationEngine
    {
        /// <summary>
        /// Originates a dynamic callback from the current native contract. Unlike
        /// <see cref="CallFromNativeContractAsync(UInt160, UInt160, string, StackItem[])"/>
        /// it takes the call flags of the callee (a read-only validator is called with
        /// <see cref="CallFlags.ReadOnly"/>), returns the exact VM type of the result, Null for a Void
        /// callee, and charges the <see cref="System_Contract_Call"/> price a script would pay for
        /// the same call. Protocol callers validate callback ABIs and results without Boolean coercion.
        /// </summary>
        internal ContractTask<StackItem> CallFromNativeContractRawAsync(UInt160 caller, UInt160 target,
            string method, CallFlags flags, params StackItem[] args)
        {
            ArgumentNullException.ThrowIfNull(caller);
            ArgumentNullException.ThrowIfNull(target);
            ArgumentNullException.ThrowIfNull(args);
            if (!IsHardforkEnabled(Hardfork.HF_SmartAccountV1) || caller != CurrentScriptHash || !NativeContract.IsNative(caller))
                throw new InvalidOperationException("Raw native dispatch requires an activated native caller.");
            ValidateCallFlags(CallFlags.ReadStates | CallFlags.AllowCall);
            if (string.IsNullOrEmpty(method) || method.StartsWith('_') || (flags & ~CallFlags.All) != 0)
                throw new ArgumentException("Invalid raw native call method or flags.");
            bool prior = _whitelisted;
            ExecutionContext context;
            try
            {
                // The dispatch belongs to the resumed native caller, not to a child whose RET is still being
                // charged. Like System.Contract.Call it is paid before anything is resolved: a refused dispatch
                // has cost the dispatch already.
                _whitelisted = CurrentContext!.GetState<ExecutionContextState>().WhiteListed;
                AddFee(System_Contract_Call.FixedPrice * _execFeeFactor, false);
                Diagnostic?.CallFromNative(target, method, args);
                var contract = NativeContract.ContractManagement.GetContract(SnapshotCache, target)
                    ?? throw new InvalidOperationException("The target contract is not deployed.");
                var descriptor = contract.Manifest.Abi.GetMethod(method, args.Length)
                    ?? throw new InvalidOperationException("The target method is not defined.");
                context = CallContractInternal(contract, descriptor, flags,
                    descriptor.ReturnType != ContractParameterType.Void, args);
            }
            finally { _whitelisted = prior; }
            var state = context.GetState<ExecutionContextState>();
            state.IsDynamicCall = true;
            state.NativeCallingScriptHash = new UInt160(caller.ToArray());
            ContractTask<StackItem> task = new();
            contractTasks.Add(context, task.GetAwaiter());
            return task;
        }
    }
}
