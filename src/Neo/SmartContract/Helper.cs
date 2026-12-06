// Copyright (C) 2015-2026 The Neo Project.
//
// Helper.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Neo.SmartContract
{
    /// <summary>
    /// Stores the required signature count (M), public key count (N), and the opcodes that encode each count.
    /// </summary>
    public readonly record struct MultiSigContractParameters(int M, int N, OpCode MOpcode, OpCode NOpcode);

    /// <summary>
    /// A helper class related to smart contract.
    /// </summary>
    public static class Helper
    {
        /// <summary>
        /// The maximum GAS that can be consumed when <see cref="VerifyWitnesses"/> is called with the GAS cap enabled.
        /// The unit is datoshi, 1 datoshi = 1e-8 GAS
        /// </summary>
        public const long MaxVerificationGas = 1_50000000;

        /// <summary>
        /// Calculates the verification fee for a signature address multiplied by the execution fee factor.
        /// In the unit of datoshi, 1 datoshi = 1e-8 GAS
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used to check hardfork activation.</param>
        /// <param name="index">The index of the block the verification is performed for.</param>
        /// <param name="execFeeFactor">The execution fee factor with the decimals defined in <see cref="ApplicationEngine.FeeFactor"/>.</param>
        /// <returns>The calculated cost.</returns>
        public static long SignatureContractCost(ProtocolSettings settings, uint index, BigInteger execFeeFactor)
        {
            var (prices, multiplier) = GetOpCodePrices(settings, index);
            long fee = (prices[(byte)OpCode.PUSHDATA1] * 2 + prices[(byte)OpCode.SYSCALL]) * multiplier;
            fee += GetCheckSigPrice(settings, index);
            return ApplyExecFeeFactor(execFeeFactor, fee);
        }

        /// <summary>
        /// Calculates the verification fee for a multi-signature address multiplied by the execution fee factor.
        /// In the unit of datoshi, 1 datoshi = 1e-8 GAS
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> used to check hardfork activation.</param>
        /// <param name="index">The index of the block the verification is performed for.</param>
        /// <param name="execFeeFactor">The execution fee factor with the decimals defined in <see cref="ApplicationEngine.FeeFactor"/>.</param>
        /// <param name="parameters">The multisignature parameters parsed from its verification script.</param>
        /// <returns>The calculated cost.</returns>
        public static long MultiSignatureContractCost(ProtocolSettings settings, uint index, BigInteger execFeeFactor, MultiSigContractParameters parameters)
        {
            var (prices, multiplier) = GetOpCodePrices(settings, index);
            long fee = prices[(byte)OpCode.PUSHDATA1] * (parameters.M + parameters.N);
            fee += prices[(byte)parameters.MOpcode];
            fee += prices[(byte)parameters.NOpcode];
            fee += prices[(byte)OpCode.SYSCALL];
            fee *= multiplier;
            // CheckMultisig charges the price of a single signature check per public key.
            fee += GetCheckSigPrice(settings, index) * parameters.N;
            return ApplyExecFeeFactor(execFeeFactor, fee);
        }

        // The multiplier scales the prices to 1e-11 GAS:
        // OpCodePriceTable is in datoshi, StaticCoefficients is already in 1e-11 GAS.
        private static (long[], long) GetOpCodePrices(ProtocolSettings settings, uint index) =>
            settings.IsHardforkEnabled(Hardfork.HF_Huyao, index)
                ? (ApplicationEngine.StaticCoefficients, 1)
                : (ApplicationEngine.OpCodePriceTable, ApplicationEngine.OpcodePriceMultiplier);

        // In the unit of 1e-11 GAS, selected by hardfork the same way as for the System.Crypto.CheckSig syscall.
        private static long GetCheckSigPrice(ProtocolSettings settings, uint index) =>
            ApplicationEngine.System_Crypto_CheckSig.GetPrice(hardfork => settings.IsHardforkEnabled(hardfork, index));

        // The full factor is applied and the result is rounded up, the same way as ApplicationEngine.FeeConsumed does.
        private static long ApplyExecFeeFactor(BigInteger execFeeFactor, long cost) =>
            (long)(execFeeFactor * cost).DivideCeiling(ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier);

        /// <summary>
        /// Check the correctness of the script and ABI.
        /// </summary>
        /// <param name="script">The script of the contract.</param>
        /// <param name="abi">The ABI of the contract.</param>
        public static void Check(byte[] script, ContractAbi abi)
        {
            Check(new Script(script, true), abi);
        }

        /// <summary>
        /// Check the correctness of the script and ABI.
        /// </summary>
        /// <param name="script">The script of the contract.</param>
        /// <param name="abi">The ABI of the contract.</param>
        /// <remarks>Note: The <see cref="Script"/> passed to this method should be constructed with strict mode.</remarks>
        public static void Check(this Script script, ContractAbi abi)
        {
            foreach (ContractMethodDescriptor method in abi.Methods)
                script.GetInstruction(method.Offset);
            abi.GetMethod(string.Empty, 0); // Trigger the construction of ContractAbi.methodDictionary to check the uniqueness of the method names.
            _ = abi.Events.ToDictionary(p => p.Name); // Check the uniqueness of the event names.
        }

        /// <summary>
        /// Computes the hash of a deployed contract.
        /// </summary>
        /// <param name="sender">The sender of the transaction that deployed the contract.</param>
        /// <param name="nefCheckSum">The checksum of the nef file of the contract.</param>
        /// <param name="name">The name of the contract.</param>
        /// <returns>The hash of the contract.</returns>
        public static UInt160 GetContractHash(UInt160 sender, uint nefCheckSum, string name)
        {
            using var sb = new ScriptBuilder();
            sb.Emit(OpCode.ABORT);
            sb.EmitPush(sender);
            sb.EmitPush(nefCheckSum);
            sb.EmitPush(name);

            return sb.ToArray().ToScriptHash();
        }

        /// <summary>
        /// Gets the script hash of the specified <see cref="ExecutionContext"/>.
        /// </summary>
        /// <param name="context">The specified <see cref="ExecutionContext"/>.</param>
        /// <returns>The script hash of the context.</returns>
        public static UInt160 GetScriptHash(this ExecutionContext context)
        {
            return context.GetState<ExecutionContextState>().ScriptHash!;
        }

        /// <summary>
        /// Determines whether the specified contract is a multi-signature contract.
        /// </summary>
        /// <param name="script">The script of the contract.</param>
        /// <returns><see langword="true"/> if the contract is a multi-signature contract; otherwise, <see langword="false"/>.</returns>
        public static bool IsMultiSigContract(ReadOnlySpan<byte> script)
        {
            return IsMultiSigContract(script, out _, null);
        }

        /// <summary>
        /// Determines whether the specified contract is a multi-signature contract.
        /// </summary>
        /// <param name="script">The script of the contract.</param>
        /// <param name="m">The number of correct signatures that need to be provided in order for the verification to pass.</param>
        /// <param name="n">The number of public keys in the account.</param>
        /// <returns><see langword="true"/> if the contract is a multi-signature contract; otherwise, <see langword="false"/>.</returns>
        public static bool IsMultiSigContract(ReadOnlySpan<byte> script, out int m, out int n)
        {
            if (IsMultiSigContract(script, out var parameters, null))
            {
                m = parameters.M;
                n = parameters.N;
                return true;
            }
            m = n = 0;
            return false;
        }

        /// <summary>
        /// Determines whether the specified contract is a multi-signature contract and returns its <see cref="MultiSigContractParameters"/>.
        /// </summary>
        public static bool IsMultiSigContract(ReadOnlySpan<byte> script, out MultiSigContractParameters parameters)
        {
            return IsMultiSigContract(script, out parameters, null);
        }

        /// <summary>
        /// Determines whether the specified contract is a multi-signature contract.
        /// </summary>
        /// <param name="script">The script of the contract.</param>
        /// <param name="m">The number of correct signatures that need to be provided in order for the verification to pass.</param>
        /// <param name="points">The public keys in the account.</param>
        /// <returns><see langword="true"/> if the contract is a multi-signature contract; otherwise, <see langword="false"/>.</returns>
        public static bool IsMultiSigContract(ReadOnlySpan<byte> script, out int m, [NotNullWhen(true)] out ECPoint[]? points)
        {
            List<ECPoint> list = new();
            if (IsMultiSigContract(script, out var parameters, list))
            {
                m = parameters.M;
                points = list.ToArray();
                return true;
            }
            else
            {
                m = 0;
                points = null;
                return false;
            }
        }

        private static bool IsMultiSigContract(ReadOnlySpan<byte> script, out MultiSigContractParameters parameters, List<ECPoint>? points)
        {
            parameters = default;
            int n = 0;
            int i = 0;
            if (script.Length < 42) return false;
            var mOpcode = (OpCode)script[i];
            int m;
            switch (script[i])
            {
                case (byte)OpCode.PUSHINT8:
                    m = (sbyte)script[++i];
                    ++i;
                    break;
                case (byte)OpCode.PUSHINT16:
                    m = BinaryPrimitives.ReadInt16LittleEndian(script[++i..]);
                    i += 2;
                    break;
                case byte b when b >= (byte)OpCode.PUSH1 && b <= (byte)OpCode.PUSH16:
                    m = b - (byte)OpCode.PUSH0;
                    ++i;
                    break;
                default:
                    return false;
            }
            if (m < 1 || m > 1024) return false;
            while (script[i] == (byte)OpCode.PUSHDATA1)
            {
                if (n >= 1024 || script.Length <= i + 35) return false;
                if (script[++i] != 33) return false;
                try
                {
                    var point = ECPoint.DecodePoint(script.Slice(i + 1, 33), ECCurve.Secp256r1);
                    points?.Add(point);
                }
                catch (Exception) // Script may contain any data, thus exceptions are allowed on point decoding.
                {
                    return false;
                }
                i += 34;
                ++n;
            }
            if (n < m || n > 1024) return false;
            var nOpcode = (OpCode)script[i];
            switch (script[i])
            {
                case (byte)OpCode.PUSHINT8:
                    if (script.Length <= i + 1 || n != (sbyte)script[++i]) return false;
                    ++i;
                    break;
                case (byte)OpCode.PUSHINT16:
                    if (script.Length < i + 3 || n != BinaryPrimitives.ReadInt16LittleEndian(script[++i..])) return false;
                    i += 2;
                    break;
                case byte b when b >= (byte)OpCode.PUSH1 && b <= (byte)OpCode.PUSH16:
                    if (n != b - (byte)OpCode.PUSH0) return false;
                    ++i;
                    break;
                default:
                    return false;
            }
            if (script.Length != i + 5) return false;
            if (script[i++] != (byte)OpCode.SYSCALL) return false;
            if (BinaryPrimitives.ReadUInt32LittleEndian(script[i..]) != ApplicationEngine.System_Crypto_CheckMultisig)
                return false;
            parameters = new MultiSigContractParameters(m, n, mOpcode, nOpcode);
            return true;
        }

        /// <summary>
        /// Determines whether the specified contract is a signature contract.
        /// </summary>
        /// <param name="script">The script of the contract.</param>
        /// <returns><see langword="true"/> if the contract is a signature contract; otherwise, <see langword="false"/>.</returns>
        public static bool IsSignatureContract(ReadOnlySpan<byte> script)
        {
            if (script.Length != 40) return false;
            if (script[0] != (byte)OpCode.PUSHDATA1
                || script[1] != 33
                || script[35] != (byte)OpCode.SYSCALL
                || BinaryPrimitives.ReadUInt32LittleEndian(script[36..]) != ApplicationEngine.System_Crypto_CheckSig)
                return false;
            return true;
        }

        /// <summary>
        /// Determines whether the specified contract is a standard contract. A standard contract is either a signature contract or a multi-signature contract.
        /// </summary>
        /// <param name="script">The script of the contract.</param>
        /// <returns><see langword="true"/> if the contract is a standard contract; otherwise, <see langword="false"/>.</returns>
        public static bool IsStandardContract(ReadOnlySpan<byte> script)
        {
            return IsSignatureContract(script) || IsMultiSigContract(script);
        }

        /// <summary>
        /// Convert the <see cref="StackItem"/> to an <see cref="IInteroperable"/>.
        /// </summary>
        /// <typeparam name="T">The type of the <see cref="IInteroperable"/>.</typeparam>
        /// <param name="item">The <see cref="StackItem"/> to convert.</param>
        /// <returns>The converted <see cref="IInteroperable"/>.</returns>
        public static T ToInteroperable<T>(this StackItem item) where T : IInteroperable
        {
            T t = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            t.FromStackItem(item);
            return t;
        }

        /// <summary>
        /// Computes the hash of the specified script.
        /// </summary>
        /// <param name="script">The specified script.</param>
        /// <returns>The hash of the script.</returns>
        public static UInt160 ToScriptHash(this byte[] script)
        {
            return new UInt160(Crypto.Hash160(script));
        }

        /// <summary>
        /// Computes the hash of the specified script.
        /// </summary>
        /// <param name="script">The specified script.</param>
        /// <returns>The hash of the script.</returns>
        public static UInt160 ToScriptHash(this ReadOnlySpan<byte> script)
        {
            return new UInt160(Crypto.Hash160(script));
        }

        /// <summary>
        /// Computes the hash of the specified script.
        /// </summary>
        /// <param name="script">The specified script.</param>
        /// <returns>The hash of the script.</returns>
        public static UInt160 ToScriptHash(this Script script)
        {
            return new UInt160(script.ScriptHash.Span);
        }

        /// <summary>
        /// Verifies the witnesses of the specified <see cref="IVerifiable"/>.
        /// </summary>
        /// <param name="verifiable">The <see cref="IVerifiable"/> to be verified.</param>
        /// <param name="settings">The <see cref="ProtocolSettings"/> to be used for the verification.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="datoshi">The maximum GAS that can be used, in the unit of datoshi, 1 datoshi = 1e-8 GAS.</param>
        /// <param name="capGas">Whether to limit the GAS to <see cref="MaxVerificationGas"/>.</param>
        /// <returns><see langword="true"/> if the <see cref="IVerifiable"/> is verified as valid; otherwise, <see langword="false"/>.</returns>
        public static bool VerifyWitnesses(this IVerifiable verifiable, ProtocolSettings settings, DataCache snapshot, long datoshi, bool capGas = true)
        {
            if (datoshi < 0) return false;
            if (capGas && datoshi > MaxVerificationGas) datoshi = MaxVerificationGas;

            UInt160[] hashes;
            try
            {
                hashes = verifiable.GetScriptHashesForVerifying(snapshot);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            if (verifiable.Witnesses == null) return false;
            if (hashes.Length != verifiable.Witnesses.Length) return false;
            for (int i = 0; i < hashes.Length; i++)
            {
                if (!verifiable.VerifyWitness(settings, snapshot, hashes[i], verifiable.Witnesses[i], datoshi, out long fee))
                    return false;
                datoshi -= fee;
            }
            return true;
        }

        internal static bool VerifyWitness(this IVerifiable verifiable, ProtocolSettings settings, DataCache snapshot, UInt160 hash, Witness witness, long datoshi, out long fee)
        {
            fee = 0;
            if (witness is null) return false;
            Script invocationScript;
            try
            {
                invocationScript = new Script(witness.InvocationScript, true);
            }
            catch (Exception)
            {
                return false;
            }
            using (ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, verifiable, snapshot.CloneCache(), null, settings, datoshi))
            {
                if (witness.VerificationScript.Length == 0)
                {
                    if (snapshot is null) throw new ArgumentNullException(nameof(snapshot), "Snapshot cannot be null when verification script is empty.");

                    // A block or header witness that carries no verification script is verified, from HF_Iara, with the
                    // m-of-n script of the validators held by the NEO native contract, provided that script hashes to the
                    // consensus address recorded by the previous header. That address was fixed by the previous block, so
                    // the validator set may be read from any state that holds the same one; a state that holds another set,
                    // or none at all, leaves the form to the rule that applied before the hardfork.
                    //
                    // Whether the hardfork is in force is read at the height of the header, as far as the state of its
                    // parent block goes. A state older than that may predate the block that scheduled the hardfork, or
                    // the block that moved it to another height: read there, an activation proves nothing. The rule is
                    // then applied only if it is in force at the height the state did reach, from where the blocks in
                    // between can not take it back. Otherwise the witness is left to the rule that applied before the
                    // hardfork, and a header that waits for the state of its parent is taken up again once it is there.
                    byte[]? consensusScript = null;
                    Header? header = verifiable as Header ?? (verifiable as Block)?.Header;
                    if (header is not null)
                    {
                        uint currentIndex = NativeContract.Ledger.CurrentIndex(snapshot);
                        uint decidedAt = currentIndex + 1 < header.Index ? currentIndex : header.Index;
                        if (PolicyContract.IsHardforkEnabled(settings, snapshot, Hardfork.HF_Iara, decidedAt))
                        {
                            try
                            {
                                byte[] derived = NativeContract.NEO.GetNextBlockVerificationScript(snapshot, settings.ValidatorsCount);
                                if (hash.Equals(derived.ToScriptHash())) consensusScript = derived;
                            }
                            catch (Exception)
                            {
                                // The validator set cannot be read from the state. That counts as "not equal": this is
                                // reachable from unauthenticated P2P input, so the node must not fail over it.
                            }
                        }
                    }

                    if (consensusScript is not null)
                    {
                        engine.LoadScript(new Script(consensusScript, true), initialPosition: 0, configureState: p =>
                        {
                            p.CallFlags = CallFlags.ReadOnly;
                            p.ScriptHash = hash;
                        });
                    }
                    else
                    {
                        ContractState? cs = NativeContract.ContractManagement.GetContract(snapshot, hash);
                        if (cs is null) return false;
                        ContractMethodDescriptor? md = cs.Manifest.Abi.GetMethod(ContractBasicMethod.Verify, ContractBasicMethod.VerifyPCount);
                        if (md?.ReturnType != ContractParameterType.Boolean) return false;
                        engine.LoadContract(cs, md, CallFlags.ReadOnly);
                    }
                }
                else
                {
                    if (NativeContract.IsNative(hash)) return false;
                    if (hash != witness.ScriptHash) return false;
                    Script verificationScript;
                    try
                    {
                        verificationScript = new Script(witness.VerificationScript, true);
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                    engine.LoadScript(verificationScript, initialPosition: 0, configureState: p =>
                    {
                        p.CallFlags = CallFlags.ReadOnly;
                        p.ScriptHash = hash;
                    });
                }

                engine.LoadScript(invocationScript, configureState: p => p.CallFlags = CallFlags.None);

                if (engine.Execute() == VMState.FAULT) return false;
                if (engine.ResultStack.Count != 1) return false;
                try
                {
                    if (!engine.ResultStack.Peek().GetBoolean()) return false;
                }
                catch
                {
                    return false;
                }
                fee = engine.FeeConsumed;
            }
            return true;
        }
    }
}
