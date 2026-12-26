// Copyright (C) 2015-2026 The Neo Project.
//
// SmartAccountTemplates.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Neo.SmartContract
{
    /// <summary>
    /// Standard SmartAccount controller verification script templates and opening-prefix builders
    /// for classical ECDSA and post-quantum CryptoLib verification methods.
    /// </summary>
    public static class SmartAccountTemplates
    {
        public const int MaxThresholdMembers = 16;
        public const int Falcon1024PublicKeySize = 1793;
        public const int Falcon1024SignatureSize = 1280;
        public const int SqiSignIPublicKeySize = 83;
        public const int SqiSignISignatureSize = 200;
        public const int UovIsPkcPublicKeySize = 66576;
        public const int UovIsPkcSignatureSize = 96;

        /// <summary>
        /// Describes one signer slot inside a heterogeneous M-of-N threshold controller script.
        /// </summary>
        public readonly record struct ThresholdMemberSpec(
            string CryptoLibMethod,
            byte[] PublicKey,
            int SignatureBytes,
            NamedCurveHash? CurveHash = null);

        /// <summary>
        /// Builds a dummy-sized SmartAccount proxy invocation script (<c>P(0x00 * proofSize)</c>)
        /// for accurate <c>CalculateNetworkFee</c> estimation before signing.
        /// </summary>
        public static byte[] CreateDummyInvocationScript(int proofSize)
        {
            if (proofSize <= 0 || SmartAccountProtocol.DataPushSize(proofSize) > Network.P2P.Payloads.Witness.MaxInvocationScript)
                throw new ArgumentOutOfRangeException(nameof(proofSize));
            return SmartAccountProtocol.EncodeDataPush(new byte[proofSize]);
        }

        /// <summary>
        /// Builds the canonical transaction script prefix for <c>SmartAccount.createAccount(initialVerificationScript)</c>,
        /// optionally followed by arbitrary trailing NeoVM instructions for atomic open-and-pay flows.
        /// </summary>
        public static byte[] BuildCreateAccountPrefixScript(ReadOnlySpan<byte> initialVerificationScript, ReadOnlySpan<byte> trailingScript = default)
        {
            if (!SmartAccountProtocol.IsValidControllerScript(initialVerificationScript))
                throw new ArgumentException(SmartAccountProtocol.ErrorScriptInvalid, nameof(initialVerificationScript));
            byte[] push = SmartAccountProtocol.EncodeDataPush(initialVerificationScript);
            byte[] tail = SmartAccountProtocol.CreateAccountTail;
            byte[] script = new byte[push.Length + tail.Length + trailingScript.Length];
            push.CopyTo(script, 0);
            tail.CopyTo(script, push.Length);
            if (!trailingScript.IsEmpty)
                trailingScript.CopyTo(script.AsSpan(push.Length + tail.Length));
            return script;
        }

        /// <summary>
        /// Builds a standard version-bound single-key PQ controller script invoking <c>SmartAccount.getSigningDigest()</c>
        /// and <c>CryptoLib.&lt;verifyMethod&gt;(digest, publicKey, proof)</c>.
        /// </summary>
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

        public static byte[] CreateFalcon1024ControllerScript(ReadOnlySpan<byte> publicKey1793)
        {
            if (publicKey1793.Length != Falcon1024PublicKeySize)
                throw new ArgumentException($"Falcon-padded-1024 public key must be {Falcon1024PublicKeySize} bytes.", nameof(publicKey1793));
            return CreatePqControllerScript("verifyWithFalconPadded1024", publicKey1793);
        }

        public static byte[] CreateSqiSignIControllerScript(ReadOnlySpan<byte> publicKey83)
        {
            if (publicKey83.Length != SqiSignIPublicKeySize)
                throw new ArgumentException($"SQIsign-I public key must be {SqiSignIPublicKeySize} bytes.", nameof(publicKey83));
            return CreatePqControllerScript("verifyWithSQIsignI", publicKey83);
        }

        public static byte[] CreateUovIsPkcControllerScript(ReadOnlySpan<byte> publicKey66576)
        {
            if (publicKey66576.Length != UovIsPkcPublicKeySize)
                throw new ArgumentException($"UOV-Is-pkc public key must be {UovIsPkcPublicKeySize} bytes.", nameof(publicKey66576));
            return CreatePqControllerScript("verifyWithUovIsPkc", publicKey66576);
        }

        /// <summary>
        /// Builds a standard version-bound ECDSA controller script invoking <c>SmartAccount.getSigningDigest()</c>
        /// and <c>CryptoLib.verifyWithECDsa(digest, publicKey, proof, curveHash)</c>.
        /// </summary>
        public static byte[] CreateEcdsaControllerScript(ReadOnlySpan<byte> compressedPublicKey33,
            NamedCurveHash curveHash = NamedCurveHash.secp256r1SHA256)
        {
            if (compressedPublicKey33.Length != 33)
                throw new ArgumentException("Compressed ECDSA public key must be 33 bytes.", nameof(compressedPublicKey33));
            if (curveHash is not (NamedCurveHash.secp256r1SHA256 or NamedCurveHash.secp256k1SHA256))
                throw new ArgumentOutOfRangeException(nameof(curveHash));
            using ScriptBuilder sb = new();
            // Entry stack: [proof]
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

        /// <summary>
        /// Builds a standard version-bound M-of-N threshold controller script accepting compact bitmask proofs
        /// <c>LE16(signerMask) || sig_0 || ... || sig_{M-1}</c> across arbitrary CryptoLib algorithms.
        /// </summary>
        public static byte[] CreateThresholdControllerScript(byte thresholdM, ReadOnlySpan<ThresholdMemberSpec> members)
        {
            int n = members.Length;
            if (thresholdM < 1 || n < thresholdM || n > MaxThresholdMembers)
                throw new ArgumentOutOfRangeException(nameof(thresholdM), $"Threshold requires 1 <= M <= N <= {MaxThresholdMembers}.");

            using ScriptBuilder sb = new();
            var failJumps = new List<int>();
            var resolvedJumps = new List<(int JumpPos, int TargetPos)>();

            int EmitJump(OpCode op)
            {
                int pos = sb.Length;
                sb.Emit(op, new byte[4]);
                return pos;
            }

            // Locals: 0=mask, 1=digest, 2=offset, 3=count; Arg: 0=proof.
            sb.Emit(OpCode.INITSLOT, [4, 1]);

            sb.Emit(OpCode.LDARG0);
            sb.Emit(OpCode.SIZE);
            sb.EmitPush(2);
            sb.Emit(OpCode.LT);
            failJumps.Add(EmitJump(OpCode.JMPIF_L));

            // mask = LE16(proof[0..2]) as non-negative integer via trailing 0x00 byte.
            sb.Emit(OpCode.LDARG0);
            sb.EmitPush(0);
            sb.EmitPush(2);
            sb.Emit(OpCode.SUBSTR);
            sb.EmitPush(new byte[] { 0x00 });
            sb.Emit(OpCode.CAT);
            sb.Emit(OpCode.CONVERT, [(byte)VM.Types.StackItemType.Integer]);
            sb.Emit(OpCode.STLOC0);

            // Reject mask <= 0 or any bit >= N.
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
}
