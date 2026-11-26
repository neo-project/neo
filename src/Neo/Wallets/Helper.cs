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
using Neo.Extensions;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Numerics;
using static Neo.SmartContract.Helper;
using Array = System.Array;

namespace Neo.Wallets
{
    /// <summary>
    /// A helper class related to wallets.
    /// </summary>
    public static class Helper
    {
        /// <summary>
        /// Signs an <see cref="IVerifiable"/> with the specified private key.
        /// </summary>
        /// <param name="verifiable">The <see cref="IVerifiable"/> to sign.</param>
        /// <param name="key">The private key to be used.</param>
        /// <param name="network">The magic number of the NEO network.</param>
        /// <returns>The signature for the <see cref="IVerifiable"/>.</returns>
        public static byte[] Sign(this IVerifiable verifiable, KeyPair key, uint network)
        {
            return Crypto.Sign(verifiable.GetSignData(network), key);
        }

        /// <summary>
        /// Converts the specified script hash to an address.
        /// </summary>
        /// <param name="scriptHash">The script hash to convert.</param>
        /// <param name="version">The address version.</param>
        /// <returns>The converted address.</returns>
        public static string ToAddress(this UInt160 scriptHash, byte version)
        {
            Span<byte> data = stackalloc byte[21];
            data[0] = version;
            scriptHash.Serialize(data[1..]);
            return Base58.Base58CheckEncode(data);
        }

        /// <summary>
        /// Converts the specified address to a script hash.
        /// </summary>
        /// <param name="address">The address to convert.</param>
        /// <param name="version">The address version.</param>
        /// <returns>The converted script hash.</returns>
        public static UInt160 ToScriptHash(this string address, byte version)
        {
            var data = address.Base58CheckDecode();
            if (data.Length != 21)
                throw new FormatException($"Invalid address format: expected 21 bytes after Base58Check decoding, but got {data.Length} bytes. The address may be corrupted or in an invalid format.");
            if (data[0] != version)
                throw new FormatException($"Invalid address version: expected version {version}, but got {data[0]}. The address may be for a different network.");
            return new UInt160(data.AsSpan(1));
        }

        internal static byte[] XOR(byte[] x, byte[] y)
        {
            if (x.Length != y.Length)
                throw new ArgumentException($"The x.Length({x.Length}) and y.Length({y.Length}) must be equal.");
            var r = new byte[x.Length];
            for (var i = 0; i < r.Length; i++)
                r[i] = (byte)(x[i] ^ y[i]);
            return r;
        }

        /// <summary>
        /// Calculates the network fee for the specified transaction.
        /// In the unit of datoshi, 1 datoshi = 1e-8 GAS
        /// </summary>
        /// <param name="tx">The transaction to calculate.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="settings">Thr protocol settings to use.</param>
        /// <param name="wallet">User wallet.</param>
        /// <param name="maxExecutionCost">The maximum cost that can be spent when a contract is executed.</param>
        /// <returns>The network fee of the transaction.</returns>
        public static long CalculateNetworkFee(this Transaction tx, DataCache snapshot, ProtocolSettings settings, Wallet? wallet = null, long maxExecutionCost = ApplicationEngine.TestModeGas)
        {
            Func<UInt160, byte[]?>? accountScript = wallet != null ? (scriptHash) => wallet.GetAccount(scriptHash)?.Contract?.Script : null;
            return CalculateNetworkFee(tx, snapshot, settings, accountScript, maxExecutionCost);
        }

        /// <summary>
        /// Calculates the network fee for the specified transaction.
        /// In the unit of datoshi, 1 datoshi = 1e-8 GAS
        /// </summary>
        /// <param name="tx">The transaction to calculate.</param>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="settings">Thr protocol settings to use.</param>
        /// <param name="accountScript">Function to retrive the script's account from a hash.</param>
        /// <param name="maxExecutionCost">The maximum cost that can be spent when a contract is executed.</param>
        /// <returns>The network fee of the transaction.</returns>
        public static long CalculateNetworkFee(this Transaction tx, DataCache snapshot, ProtocolSettings settings,
            Func<UInt160, byte[]?>? accountScript, long maxExecutionCost = ApplicationEngine.TestModeGas)
        {
            var hashes = tx.GetScriptHashesForVerifying(snapshot);
            if (tx.Witnesses is { Length: > 0 } && tx.Witnesses.Length != hashes.Length)
                throw new ArgumentException("The witness count must match the signer count.", nameof(tx));
            long executionLimit = Math.Min(maxExecutionCost, MaxVerificationGas);
            if (executionLimit <= 0) throw new ArgumentOutOfRangeException(nameof(maxExecutionCost));

            // base size for transaction: includes const_header + signers + attributes + script + hashes
            int size = Transaction.HeaderSize + tx.Signers.GetVarSize() + tx.Attributes.GetVarSize()
                + tx.Script.GetVarSize() + hashes.Length.GetVarSize();
            int index = -1;
            var execFeeFactor = NativeContract.Policy.GetExecFeeFactor(settings, snapshot, NativeContract.Ledger.CurrentIndex(snapshot) + 1);
            BigInteger networkFee = 0;
            // The node hands the witness engines NetworkFee - byte fee - attribute fee - what the earlier witnesses
            // cost (Transaction.VerifyStateDependent), the byte fee covering the whole signed transaction. Before
            // each witness runs, the quote reserves the same amounts, its own bytes included: a quote that succeeds
            // here cannot FAULT on chain at the boundary.
            long feePerByte = NativeContract.Policy.GetFeePerByte(snapshot);
            BigInteger attributeFee = 0;
            foreach (var attr in tx.Attributes)
            {
                attributeFee += attr.CalculateNetworkFee(snapshot, tx);
            }
            long VerificationGas()
            {
                BigInteger gas = executionLimit - size * feePerByte - attributeFee - networkFee;
                if (gas <= 0) throw new InvalidOperationException("Insufficient GAS.");
                return (long)gas;
            }
            foreach (var hash in hashes)
            {
                index++;
                var witnessScript = accountScript != null ? accountScript(hash) : null;
                byte[]? invocationScript = tx.Witnesses is not null && index < tx.Witnesses.Length
                    ? tx.Witnesses[index]?.InvocationScript.ToArray() : null;

                if (tx.Witnesses is not null && index < tx.Witnesses.Length && witnessScript is null)
                {
                    // Try to find the script in the witnesses
                    var witness = tx.Witnesses[index];
                    witnessScript = witness?.VerificationScript.ToArray();

                    if (witnessScript is null || witnessScript.Length == 0)
                    {
                        // Then it's a contract-based witness, so try to get the corresponding invocation script for it
                        invocationScript = witness?.InvocationScript.ToArray();
                    }
                }

                if (witnessScript is null || witnessScript.Length == 0)
                {
                    // Contract-based verification
                    var contract = NativeContract.ContractManagement.GetContract(snapshot, hash);
                    if (contract is null)
                        throw new ArgumentException($"The smart contract or address {hash} ({hash.ToAddress(settings.AddressVersion)}) is not found. " +
                            $"If this is your wallet address and you want to sign a transaction with it, make sure you have opened this wallet.");
                    var md = contract.Manifest.Abi.GetMethod(ContractBasicMethod.Verify, ContractBasicMethod.VerifyPCount);
                    if (md is null)
                        throw new ArgumentException($"The smart contract {contract.Hash} haven't got verify method");
                    if (md.ReturnType != ContractParameterType.Boolean)
                        throw new ArgumentException("The verify method doesn't return boolean value.");
                    if (md.Parameters.Length > 0 && invocationScript is null)
                    {
                        var script = new ScriptBuilder();
                        foreach (var par in md.Parameters)
                        {
                            switch (par.Type)
                            {
                                case ContractParameterType.Any:
                                case ContractParameterType.Signature:
                                case ContractParameterType.String:
                                case ContractParameterType.ByteArray:
                                    script.EmitPush(new byte[64]);
                                    break;
                                case ContractParameterType.Boolean:
                                    script.EmitPush(true);
                                    break;
                                case ContractParameterType.Integer:
                                    script.Emit(OpCode.PUSHINT256, new byte[Integer.MaxSize]);
                                    break;
                                case ContractParameterType.Hash160:
                                    script.EmitPush(new byte[UInt160.Length]);
                                    break;
                                case ContractParameterType.Hash256:
                                    script.EmitPush(new byte[UInt256.Length]);
                                    break;
                                case ContractParameterType.PublicKey:
                                    script.EmitPush(new byte[33]);
                                    break;
                                case ContractParameterType.Array:
                                    script.Emit(OpCode.NEWARRAY0);
                                    break;
                            }
                        }
                        invocationScript = script.ToArray();
                    }

                    // Empty verification and non-empty invocation scripts
                    var invSize = invocationScript?.GetVarSize() ?? Array.Empty<byte>().GetVarSize();
                    size += Array.Empty<byte>().GetVarSize() + invSize;

                    // Check verify cost
                    using ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, tx,
                        snapshot.CloneCache(), settings: settings, gas: VerificationGas());

                    engine.LoadContract(contract, md, CallFlags.ReadOnly);
                    if (invocationScript != null) engine.LoadScript(invocationScript, configureState: p => p.CallFlags = CallFlags.None);
                    if (engine.Execute() == VMState.HALT)
                    {
                        // https://github.com/neo-project/neo/issues/2805
                        if (engine.ResultStack.Count != 1) throw new ArgumentException($"Smart contract {contract.Hash} verification fault.");
                        _ = engine.ResultStack.Pop().GetBoolean(); // Ensure that the result is boolean
                    }
                    maxExecutionCost -= engine.FeeConsumed;
                    if (maxExecutionCost <= 0) throw new InvalidOperationException("Insufficient GAS.");
                    networkFee += engine.FeeConsumed;
                }
                else
                {
                    // Regular signature verification.
                    if (IsSignatureContract(witnessScript))
                    {
                        size += 67 + witnessScript.GetVarSize();
                        networkFee += execFeeFactor * SignatureContractCost();
                    }
                    else if (IsMultiSigContract(witnessScript, out int m, out int n))
                    {
                        var sizeInv = 66 * m;
                        size += sizeInv.GetVarSize() + sizeInv + witnessScript.GetVarSize();
                        networkFee += execFeeFactor * MultiSignatureContractCost(m, n);
                    }
                    else
                    {
                        // Arbitrary non-empty witnesses (including native account proxies)
                        // must be executed and sized; they are neither standard signatures
                        // nor deployed-contract witnesses with an empty verification script.
                        if (NativeContract.IsNative(hash) || witnessScript.AsSpan().ToScriptHash() != hash)
                            throw new ArgumentException($"The verification script does not match account {hash}.", nameof(tx));
                        Script verification;
                        Script invocation;
                        invocationScript ??= [];
                        try
                        {
                            verification = new Script(witnessScript, true);
                            invocation = new Script(invocationScript, true);
                        }
                        catch (BadScriptException error)
                        {
                            throw new ArgumentException("The custom witness script is malformed.", nameof(tx), error);
                        }
                        size += invocationScript.GetVarSize() + witnessScript.GetVarSize();
                        using ApplicationEngine engine = ApplicationEngine.Create(TriggerType.Verification, tx,
                            snapshot.CloneCache(), settings: settings, gas: VerificationGas());
                        engine.LoadScript(verification, configureState: state =>
                        {
                            state.CallFlags = CallFlags.ReadOnly;
                            state.ScriptHash = hash;
                        });
                        engine.LoadScript(invocation, configureState: state => state.CallFlags = CallFlags.None);
                        if (engine.Execute() != VMState.HALT || engine.ResultStack.Count != 1)
                            throw new ArgumentException("The custom witness verification failed within the available GAS budget.", nameof(tx), engine.FaultException);
                        bool valid;
                        try { valid = engine.ResultStack.Peek().GetBoolean(); }
                        catch (Exception error) when (error is InvalidCastException or InvalidOperationException)
                        {
                            throw new ArgumentException("The custom witness must return a Boolean-compatible result.", nameof(tx), error);
                        }
                        if (!valid) throw new ArgumentException("The custom witness verification returned false.", nameof(tx));
                        maxExecutionCost -= engine.FeeConsumed;
                        if (maxExecutionCost <= 0) throw new InvalidOperationException("Insufficient GAS.");
                        networkFee += engine.FeeConsumed;
                    }
                }
            }
            networkFee += size * feePerByte + attributeFee;
            return (long)networkFee;
        }
    }
}
