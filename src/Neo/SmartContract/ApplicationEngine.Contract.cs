// Copyright (C) 2015-2026 The Neo Project.
//
// ApplicationEngine.Contract.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography.ECC;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using System;
using System.Numerics;
using Array = Neo.VM.Types.Array;

namespace Neo.SmartContract
{
    partial class ApplicationEngine
    {
        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Contract.Call.
        /// Use it to call another contract dynamically.
        /// </summary>
        public static readonly InteropDescriptor System_Contract_Call = Register("System.Contract.Call", nameof(CallContract), 1 << 15, CallFlags.ReadStates | CallFlags.AllowCall);

        /// <summary>
        /// The price of System.Contract.Call and CALLT since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        internal const long ContractCallPrice = 2205000;

        /// <summary>
        /// The price of a single read from disk since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        private const long ReadFromDiskPrice = 6799366;

        /// <summary>
        /// The price of System.Contract.CreateMultisigAccount per public key since Huyao hardfork,
        /// in the unit of 1e-11 GAS.
        /// </summary>
        private const long CreateMultisigAccountPricePerKey = 10581;

        /// <summary>
        /// The base price of System.Contract.CreateMultisigAccount since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        private const long CreateMultisigAccountBasePrice = 62153;

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Contract.CallNative.
        /// </summary>
        /// <remarks>Note: It is for internal use only. Do not use it directly in smart contracts.</remarks>
        public static readonly InteropDescriptor System_Contract_CallNative = Register("System.Contract.CallNative", nameof(CallNativeContract), 0, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Contract.GetCallFlags.
        /// Gets the <see cref="CallFlags"/> of the current context.
        /// </summary>
        public static readonly InteropDescriptor System_Contract_GetCallFlags = Register("System.Contract.GetCallFlags", nameof(GetCallFlags), 1 << 10, CallFlags.None, stateLess: true);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Contract.CreateStandardAccount.
        /// Calculates corresponding account scripthash for the given public key.
        /// </summary>
        public static readonly InteropDescriptor System_Contract_CreateStandardAccount = Register("System.Contract.CreateStandardAccount", nameof(CreateStandardAccount), 0, CallFlags.None, stateLess: true);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Contract.CreateMultisigAccount.
        /// Calculates corresponding multisig account scripthash for the given public keys.
        /// </summary>
        public static readonly InteropDescriptor System_Contract_CreateMultisigAccount = Register("System.Contract.CreateMultisigAccount", nameof(CreateMultisigAccount), 0, CallFlags.None, stateLess: true);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Contract.NativeOnPersist.
        /// </summary>
        /// <remarks>Note: It is for internal use only. Do not use it directly in smart contracts.</remarks>
        public static readonly InteropDescriptor System_Contract_NativeOnPersist = Register("System.Contract.NativeOnPersist", nameof(NativeOnPersistAsync), 0, CallFlags.States);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Contract.NativePostPersist.
        /// </summary>
        /// <remarks>Note: It is for internal use only. Do not use it directly in smart contracts.</remarks>
        public static readonly InteropDescriptor System_Contract_NativePostPersist = Register("System.Contract.NativePostPersist", nameof(NativePostPersistAsync), 0, CallFlags.States);

        /// <summary>
        /// The implementation of System.Contract.Call.
        /// Use it to call another contract dynamically.
        /// </summary>
        /// <param name="contractHash">The hash of the contract to be called.</param>
        /// <param name="method">The method of the contract to be called.</param>
        /// <param name="callFlags">The <see cref="CallFlags"/> to be used to call the contract.</param>
        /// <param name="args">The arguments to be used.</param>
        [InteropPrice(Hardfork.HF_Huyao, ContractCallPrice)]
        protected internal void CallContract(UInt160 contractHash, string method, CallFlags callFlags, Array args)
        {
            if ((callFlags & ~CallFlags.All) != 0)
                throw new ArgumentOutOfRangeException(nameof(callFlags));
            if (method.StartsWith('_'))
                throw new ArgumentException($"Method name '{method}' cannot start with underscore.", nameof(method));

            ContractState? contract = NativeContract.ContractManagement.GetContract(SnapshotCache, contractHash);
            AddContractCallFee(contract);
            if (contract is null) throw new InvalidOperationException($"Called Contract Does Not Exist: {contractHash}.{method}");

            ContractMethodDescriptor? md = contract.Manifest.Abi.GetMethod(method, args.Count);
            if (md is null) throw new InvalidOperationException($"Method \"{method}\" with {args.Count} parameter(s) doesn't exist in the contract {contractHash}.");
            bool hasReturnValue = md.ReturnType != ContractParameterType.Void;

            CallContractInternal(contract, md, callFlags, hasReturnValue, args, ExecutionContextCallType.Dynamic);
        }

        private void AddContractCallFee(ContractState? contract)
        {
            // A missing contract lookup or a non-native contract may require a disk read.
            if ((contract is null || contract.Id >= 0) && IsHardforkEnabled(Hardfork.HF_Huyao))
                AddFemtoGas(ReadFromDiskPrice * _execFeeFactor, false);
        }

        /// <summary>
        /// The implementation of System.Contract.CallNative.
        /// Calls to a native contract.
        /// </summary>
        /// <param name="version">The version of the native contract to be called.</param>
        [InteropPrice(Hardfork.HF_Huyao, 1130000)]
        protected internal void CallNativeContract(byte version)
        {
            NativeContract? contract = NativeContract.GetContract(CurrentScriptHash!);
            if (contract is null)
                throw new InvalidOperationException("It is not allowed to use \"System.Contract.CallNative\" directly.");
            if (!contract.IsActive(ProtocolSettings, SnapshotCache, GetPersistingIndex()))
                throw new InvalidOperationException($"The native contract {contract.Name} is not active.");
            contract.Invoke(this, version);
        }

        /// <summary>
        /// The implementation of System.Contract.GetCallFlags.
        /// Gets the <see cref="CallFlags"/> of the current context.
        /// </summary>
        /// <returns>The <see cref="CallFlags"/> of the current context.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 5933)]
        protected internal CallFlags GetCallFlags()
        {
            var state = CurrentContext!.GetState<ExecutionContextState>();
            return state.CallFlags;
        }

        /// <summary>
        /// The implementation of System.Contract.CreateStandardAccount.
        /// Calculates corresponding account scripthash for the given public key.
        /// </summary>
        /// <param name="pubKey">The public key of the account.</param>
        /// <returns>The hash of the account.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 41833)]
        internal protected UInt160 CreateStandardAccount(ReadOnlyMemory<byte> pubKey)
        {
            // Note (#4941): Forcing the post-Huyao path changes TestNet block 294,482,
            // tx 0x1204a7d5b1f2b87d8f5591bba40dea9af1ead129f52ac4cdd0f891ec19c7e915:
            // both paths HALT, but GasConsumed changes from 1,006,214,866 to 1,005,723,346.
            // The state at block 405,933 matched; historical GAS still differs.
            // MainNet block 1,277,980, tx 0x9340934a261283bb4713f274283004b1d4409c6374a64c2707e7105030a62fe0:
            // both paths HALT; GasConsumed changes from 1,008,293,893 to 1,008,286,981.
            // MainNet state at block 1,638,780 matched; historical GAS still differs.
            if (!IsHardforkEnabled(Hardfork.HF_Huyao))
            {
                // In the unit of datoshi, 1 datoshi = 1e-8 GAS
                BigInteger fee = IsHardforkEnabled(Hardfork.HF_Aspidochelone)
                    ? CheckSigPrice
                    : 1 << 8;
                AddFee(fee * _execFeeFactor, false);
            }
            return Contract.CreateSignatureRedeemScript(ECPoint.DecodePoint(pubKey.Span, ECCurve.Secp256r1)).ToScriptHash();
        }

        /// <summary>
        /// The implementation of System.Contract.CreateMultisigAccount.
        /// Calculates corresponding multisig account scripthash for the given public keys.
        /// </summary>
        /// <param name="m">The number of correct signatures that need to be provided in order for the verification to pass.</param>
        /// <param name="pubKeys">The public keys of the account.</param>
        /// <returns>The hash of the account.</returns>
        [InteropPrice(Hardfork.HF_Huyao, CreateMultisigAccountBasePrice)]
        internal protected UInt160 CreateMultisigAccount(int m, [MaxArrayLength(1024)] ReadOnlyMemory<byte>[] pubKeys)
        {
            if (!(1 <= m && m <= pubKeys.Length))
                throw new ArgumentException($"Invalid multisig parameters: m={m}, publicKeys.Count={pubKeys.Length}");

            // Note (#4941): Forcing the Huyao per-key price changed TestNet block
            // 36,170, tx 0x0a4bf6b7a83b6b66366a0ed726a8241dd2411c13322256aeaf0369fa58f89554:
            // both paths HALT, but GasConsumed changes from 788,290 to 788,189.
            // The state at block 73,304 matched; historical GAS still differs.
            // MainNet block 1,394,579, tx 0xfa0f56838ac2ee726836c83f05543bd525159d707f774a1308d9692385ceaeec:
            // both paths HALT; GasConsumed changes from 85,913,699 to 85,913,154.
            // MainNet state at block 1,644,935 matched; historical GAS still differs.
            if (!IsHardforkEnabled(Hardfork.HF_Huyao))
            {
                // In the unit of datoshi, 1 datoshi = 1e-8 GAS
                BigInteger fee = IsHardforkEnabled(Hardfork.HF_Aspidochelone)
                    ? CheckSigPrice * pubKeys.Length
                    : 1 << 8;
                AddFee(fee * _execFeeFactor, false);
            }
            else
            {
                AddFemtoGas(CreateMultisigAccountPricePerKey * pubKeys.Length * _execFeeFactor, false);
            }

            ECPoint[] points = DecodePublicKeys(pubKeys);
            return Contract.CreateMultiSigRedeemScript(m, points).ToScriptHash();
        }

        private static ECPoint[] DecodePublicKeys(ReadOnlyMemory<byte>[] pubKeys)
        {
            ECPoint[] points = new ECPoint[pubKeys.Length];
            for (int i = 0; i < points.Length; i++)
                points[i] = ECPoint.DecodePoint(pubKeys[i].Span, ECCurve.Secp256r1);
            return points;
        }

        /// <summary>
        /// The implementation of System.Contract.NativeOnPersist.
        /// Calls to the <see cref="NativeContract.OnPersistAsync"/> of all native contracts.
        /// </summary>
        protected internal async void NativeOnPersistAsync()
        {
            try
            {
                if (Trigger != TriggerType.OnPersist)
                    throw new InvalidOperationException();
                foreach (NativeContract contract in NativeContract.Contracts)
                {
                    if (contract.IsActive(ProtocolSettings, SnapshotCache, PersistingBlock!.Index))
                        await contract.OnPersistAsync(this);
                }
            }
            catch (Exception ex)
            {
                Throw(ex);
            }
        }

        /// <summary>
        /// The implementation of System.Contract.NativePostPersist.
        /// Calls to the <see cref="NativeContract.PostPersistAsync"/> of all native contracts.
        /// </summary>
        protected internal async void NativePostPersistAsync()
        {
            try
            {
                if (Trigger != TriggerType.PostPersist)
                    throw new InvalidOperationException();
                foreach (NativeContract contract in NativeContract.Contracts)
                {
                    if (contract.IsActive(ProtocolSettings, SnapshotCache, PersistingBlock!.Index))
                        await contract.PostPersistAsync(this);
                }
            }
            catch (Exception ex)
            {
                Throw(ex);
            }
        }
    }
}
