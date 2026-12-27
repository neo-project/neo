// Copyright (C) 2015-2026 The Neo Project.
//
// PostQuantumContract.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography.PostQuantum;
using Neo.Extensions;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Linq;

namespace Neo.SmartContract
{
    /// <summary>
    /// Builds transaction witnesses for the post-quantum CryptoLib methods available from HF_Iara.
    /// </summary>
    public sealed class PostQuantumContract
    {
        private readonly byte[] _script;
        private readonly int _signatureSize;
        private readonly Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, byte[]> _sign;

        /// <summary>The account to include in the transaction's signers.</summary>
        public UInt160 ScriptHash { get; }

        private PostQuantumContract(UInt160 scriptHash, byte[] script, int signatureSize,
            Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, byte[]> sign)
        {
            ScriptHash = scriptHash;
            _script = script;
            _signatureSize = signatureSize;
            _sign = sign;
        }

        /// <summary>Creates a verification contract containing the prefixed Falcon-1024 public key.</summary>
        public static PostQuantumContract CreateFalconPadded1024(ReadOnlySpan<byte> publicKey)
        {
            if (!FalconPadded1024.IsValidPublicKey(publicKey))
                throw new ArgumentException("Invalid Falcon-1024 public key.", nameof(publicKey));
            var script = CreateScript(publicKey, "verifyWithFalconPadded1024");
            return new(script.ToScriptHash(), script, FalconPadded1024.SignatureSize, FalconPadded1024.Sign);
        }

        /// <summary>Creates a verification contract containing the SQIsign-I public key.</summary>
        public static PostQuantumContract CreateSqiSignI(ReadOnlySpan<byte> publicKey)
        {
            if (!SqiSignI.IsValidPublicKey(publicKey))
                throw new ArgumentException("Invalid SQIsign-I public key.", nameof(publicKey));
            var script = CreateScript(publicKey, "verifyWithSQIsignI");
            return new(script.ToScriptHash(), script, SqiSignI.SignatureSize, SqiSignI.Sign);
        }

        /// <summary>
        /// Uses a deployed contract whose verify method accepts a UOV-Is-pkc signature.
        /// The contract supplies the public key, which exceeds the witness script limit.
        /// </summary>
        public static PostQuantumContract CreateUovIsPkc(UInt160 scriptHash)
        {
            ArgumentNullException.ThrowIfNull(scriptHash);
            return new(scriptHash, [], UovIsPkc.SignatureSize, UovIsPkc.Sign);
        }

        /// <summary>Creates a witness with a full-size placeholder signature for network fee estimation.</summary>
        public Witness CreateFeeWitness() => CreateWitness(_script.ToArray(), new byte[_signatureSize]);

        /// <summary>
        /// Signs the transaction after its fees have been set. Adds the signature only if the account
        /// is required, has no existing parameters and accepts this witness in the current snapshot.
        /// Other signers and the total fee are checked during transaction verification.
        /// </summary>
        public bool Sign(ContractParametersContext context, ProtocolSettings settings, ReadOnlySpan<byte> privateKey)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(settings);
            if (context.Verifiable is not Transaction tx || settings.Network != context.Network ||
                !context.ScriptHashes.Contains(ScriptHash) || context.GetParameters(ScriptHash) is not null)
                return false;

            var signature = _sign(privateKey, tx.GetSignData(context.Network));
            var script = _script.ToArray();
            var witness = CreateWitness(script, signature);
            if (!tx.VerifyWitness(settings, context.SnapshotCache, ScriptHash, witness, Helper.MaxVerificationGas, out _))
                return false;

            var contract = script.Length == 0
                ? Contract.Create(ScriptHash, ContractParameterType.ByteArray)
                : Contract.Create([ContractParameterType.ByteArray], script);
            return context.Add(contract, 0, signature);
        }

        private static Witness CreateWitness(byte[] script, ReadOnlySpan<byte> signature)
        {
            using var invocation = new ScriptBuilder();
            invocation.EmitPush(signature);
            return new Witness { InvocationScript = invocation.ToArray(), VerificationScript = script };
        }

        private static byte[] CreateScript(ReadOnlySpan<byte> publicKey, string method)
        {
            using var script = new ScriptBuilder();
            script.EmitPush(publicKey);
            // Adding 2^32 before LEFT preserves all four little-endian bytes even for small networks.
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetNetwork);
            script.EmitPush(1L << 32);
            script.Emit(OpCode.ADD, OpCode.PUSH4, OpCode.LEFT);
            script.EmitSysCall(ApplicationEngine.System_Runtime_GetScriptContainer);
            script.Emit(OpCode.PUSH0, OpCode.PICKITEM, OpCode.CAT, OpCode.PUSH3, OpCode.PACK);
            script.EmitPush((byte)CallFlags.None);
            script.EmitPush(method);
            script.EmitPush(NativeContract.CryptoLib.Hash);
            script.EmitSysCall(ApplicationEngine.System_Contract_Call);
            return script.ToArray();
        }
    }
}
