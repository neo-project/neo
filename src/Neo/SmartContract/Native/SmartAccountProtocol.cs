// Copyright (C) 2015-2026 The Neo Project.
//
// SmartAccountProtocol.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.VM;
using System;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Neo.SmartContract.Native
{
    /// <summary>
    /// Wire encodings, 60-byte proxy verification script derivation, canonical <c>createAccount</c>
    /// prefix parsing, and version-bound transaction signing digest for <see cref="SmartAccount"/>.
    /// </summary>
    public static class SmartAccountProtocol
    {
        public const string CoreContractName = "SmartAccount";
        public const string CoreHashHex = "0x398dc3f0227d7efac5533ed5ce9937390c158084";

        public const int ControllerScriptMaxBytes = ApplicationEngine.MaxStorageValueSizeFromIara;
        public const int MaxControllerVerifyDepth = 1;
        public const long BaseCpuUnits = 1L << 15;

        public const int AccountIdSize = UInt160.Length;
        public const int ProxyScriptLength = 60;
        public const int SigningDigestSize = 32;

        // Native storage prefixes.
        public const byte PrefixProxyIndex = 0x11;
        public const byte PrefixAccountVersion = 0x51;
        public const byte PrefixVerificationScript = 0x52;

        // Core ABI method and event names.
        public const string MethodCreateAccount = "createAccount";
        public const string MethodUpdateVerificationScript = "updateVerificationScript";
        public const string MethodGetVerificationScript = "getVerificationScript";
        public const string MethodGetAccountVersion = "getAccountVersion";
        public const string MethodGetAccountAddress = "getAccountAddress";
        public const string MethodGetSigningDigest = "getSigningDigest";
        public const string MethodVerify = "verify";

        public const string EventAccountCreated = "AccountCreated";
        public const string EventVerificationScriptUpdated = "VerificationScriptUpdated";

        // Diagnostic error codes.
        public const string ErrorAccountIdInvalid = "SA_ACCOUNT_ID_INVALID";
        public const string ErrorAccountNotFound = "SA_ACCOUNT_NOT_FOUND";
        public const string ErrorAccountAlreadyExists = "SA_ACCOUNT_ALREADY_EXISTS";
        public const string ErrorScriptInvalid = "SA_VERIFICATION_SCRIPT_INVALID";
        public const string ErrorScriptUnchanged = "SA_VERIFICATION_SCRIPT_UNCHANGED";
        public const string ErrorUnauthorized = "SA_UNAUTHORIZED";
        public const string ErrorSigningContextInvalid = "SA_SIGNING_CONTEXT_INVALID";

        private static ReadOnlySpan<byte> TxDomainPrefix => "NeoSA/Tx"u8;
        private const byte TxDomainVersion = 0x01;
        private const byte PushData1 = (byte)OpCode.PUSHDATA1;
        private const byte PushData2 = (byte)OpCode.PUSHDATA2;
        private const byte PushData4 = (byte)OpCode.PUSHDATA4;

        public static UInt160 CoreHash { get; } = UInt160.Parse(CoreHashHex);

        private static readonly byte[] s_proxyTail = BuildCallTail(2, CallFlags.ReadOnly, MethodVerify);
        internal static readonly byte[] CreateAccountTail = BuildCallTail(1, CallFlags.All, MethodCreateAccount);
        internal static readonly byte[] GetSigningDigestCall = BuildCallTail(0, CallFlags.ReadOnly, MethodGetSigningDigest);

        private static byte[] BuildCallTail(int argCount, CallFlags flags, string method)
        {
            using ScriptBuilder sb = new();
            sb.EmitPush(argCount);
            sb.Emit(OpCode.PACK);
            sb.EmitPush((byte)flags);
            sb.EmitPush(method);
            sb.EmitPush(CoreHash.GetSpan());
            sb.EmitSysCall(ApplicationEngine.System_Contract_Call);
            return sb.ToArray();
        }

        /// <summary>
        /// Derives the permanent 20-byte SmartAccount identifier from its initial controller verification script:
        /// <c>accountId = Hash160(initialVerificationScript)</c>.
        /// </summary>
        public static UInt160 GetAccountId(ReadOnlySpan<byte> initialVerificationScript)
        {
            if (!IsValidControllerScript(initialVerificationScript))
                throw new ArgumentException(ErrorScriptInvalid, nameof(initialVerificationScript));
            return GetAccountIdFromValidatedScript(initialVerificationScript);
        }

        internal static UInt160 GetAccountIdFromValidatedScript(ReadOnlySpan<byte> validatedScript)
        {
            UInt160 id = validatedScript.ToScriptHash();
            if (id == UInt160.Zero)
                throw new ArgumentException(ErrorAccountIdInvalid, nameof(validatedScript));
            return id;
        }

        /// <summary>
        /// Validates that a controller verification script is non-empty, within the Iara storage ceiling
        /// (<see cref="ControllerScriptMaxBytes"/>), and passes strict NeoVM bytecode verification.
        /// </summary>
        public static bool IsValidControllerScript(ReadOnlySpan<byte> scriptBytes)
        {
            if (scriptBytes.Length == 0 || scriptBytes.Length > ControllerScriptMaxBytes)
                return false;
            try
            {
                _ = new Script(scriptBytes.ToArray(), true);
                return true;
            }
            catch (BadScriptException)
            {
                return false;
            }
        }

        /// <summary>
        /// Builds the fixed 60-byte SmartAccount proxy verification script:
        /// <c>0C 14 || accountId(20 B) || 12 C0 15 || 0C 06 "verify" || 0C 14 core20 || 41 62 7D 5B 52</c>.
        /// </summary>
        public static byte[] CreateProxyScript(UInt160 accountId)
        {
            ArgumentNullException.ThrowIfNull(accountId);
            if (accountId == UInt160.Zero)
                throw new ArgumentException(ErrorAccountIdInvalid, nameof(accountId));
            byte[] script = new byte[ProxyScriptLength];
            script[0] = PushData1;
            script[1] = AccountIdSize;
            accountId.GetSpan().CopyTo(script.AsSpan(2, AccountIdSize));
            s_proxyTail.CopyTo(script.AsSpan(22));
            return script;
        }

        /// <summary>
        /// Recognizes the exact 60-byte SmartAccount proxy verification script and extracts its non-zero <paramref name="accountId"/>.
        /// </summary>
        public static bool IsProxyVerificationScript(ReadOnlySpan<byte> script, out UInt160 accountId)
        {
            accountId = UInt160.Zero;
            if (script.Length != ProxyScriptLength
                || script[0] != PushData1
                || script[1] != AccountIdSize
                || !script[22..].SequenceEqual(s_proxyTail))
                return false;
            var candidate = new UInt160(script.Slice(2, AccountIdSize));
            if (candidate == UInt160.Zero) return false;
            accountId = candidate;
            return true;
        }

        /// <summary>
        /// Computes the permanent receiving script hash (<c>Hash160(CreateProxyScript(accountId))</c>).
        /// </summary>
        public static UInt160 GetAccountAddress(UInt160 accountId) =>
            CreateProxyScript(accountId).AsSpan().ToScriptHash();

        /// <summary>
        /// Computes the minimal canonical NeoVM <c>PUSHDATA1/2/4</c> byte length for a payload of <paramref name="payloadLength"/> bytes.
        /// </summary>
        public static int DataPushSize(int payloadLength) => payloadLength switch
        {
            < 0 => throw new ArgumentOutOfRangeException(nameof(payloadLength)),
            <= byte.MaxValue => 2 + payloadLength,
            <= ushort.MaxValue => 3 + payloadLength,
            _ => 5 + payloadLength,
        };

        /// <summary>
        /// Encodes <paramref name="payload"/> using minimal canonical <c>PUSHDATA1/2/4</c>.
        /// </summary>
        public static byte[] EncodeDataPush(ReadOnlySpan<byte> payload)
        {
            byte[] encoded = new byte[DataPushSize(payload.Length)];
            if (payload.Length <= byte.MaxValue)
            {
                encoded[0] = PushData1;
                encoded[1] = (byte)payload.Length;
                payload.CopyTo(encoded.AsSpan(2));
            }
            else if (payload.Length <= ushort.MaxValue)
            {
                encoded[0] = PushData2;
                BinaryPrimitives.WriteUInt16LittleEndian(encoded.AsSpan(1, 2), (ushort)payload.Length);
                payload.CopyTo(encoded.AsSpan(3));
            }
            else
            {
                encoded[0] = PushData4;
                BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(1, 4), payload.Length);
                payload.CopyTo(encoded.AsSpan(5));
            }
            return encoded;
        }

        internal static bool TryReadLeadingDataPush(ReadOnlyMemory<byte> script, out ReadOnlyMemory<byte> payload, out int consumed)
        {
            payload = default;
            consumed = 0;
            ReadOnlySpan<byte> s = script.Span;
            if (s.Length < 2) return false;
            int header, length;
            switch (s[0])
            {
                case PushData1:
                    header = 2;
                    length = s[1];
                    break;
                case PushData2:
                    if (s.Length < 3) return false;
                    header = 3;
                    length = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(1, 2));
                    if (length <= byte.MaxValue) return false;
                    break;
                case PushData4:
                    if (s.Length < 5) return false;
                    header = 5;
                    length = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(1, 4));
                    if (length <= ushort.MaxValue) return false;
                    break;
                default:
                    return false;
            }
            if ((long)header + length > s.Length) return false;
            payload = script.Slice(header, length);
            consumed = header + length;
            return true;
        }

        /// <summary>
        /// Reads an invocation script that consists solely of one minimal <c>PUSHDATA1/2/4</c> push within <paramref name="maxBytes"/>.
        /// </summary>
        public static bool TryReadSingleDataPush(ReadOnlyMemory<byte> invocationScript, int maxBytes, out ReadOnlyMemory<byte> payload)
        {
            payload = default;
            if (invocationScript.Length == 0 || invocationScript.Length > maxBytes) return false;
            if (!TryReadLeadingDataPush(invocationScript, out ReadOnlyMemory<byte> inner, out int consumed)
                || consumed != invocationScript.Length)
                return false;
            payload = inner;
            return true;
        }

        /// <summary>
        /// Extracts <paramref name="initialVerificationScript"/> from a transaction script beginning with the canonical
        /// <c>SmartAccount.createAccount(initialVerificationScript)</c> call, without executing the script.
        /// </summary>
        public static bool TryReadCreateAccountPrefix(ReadOnlyMemory<byte> txScript, out ReadOnlyMemory<byte> initialVerificationScript)
        {
            initialVerificationScript = default;
            if (!TryReadLeadingDataPush(txScript, out ReadOnlyMemory<byte> candidate, out int consumed))
                return false;
            if (candidate.IsEmpty || candidate.Length > ControllerScriptMaxBytes)
                return false;
            if (txScript.Length - consumed < CreateAccountTail.Length)
                return false;
            if (!txScript.Span.Slice(consumed, CreateAccountTail.Length).SequenceEqual(CreateAccountTail))
                return false;
            initialVerificationScript = candidate;
            return true;
        }

        /// <summary>
        /// Computes the canonical 32-byte version-bound transaction signing digest:
        /// <c>SHA256("NeoSA/Tx" || 0x01 || LE32(network) || core20 || accountId20 || BE64(version) || txHash32)</c>.
        /// </summary>
        public static byte[] ComputeSigningDigest(uint networkMagic, UInt160 coreHash, UInt160 accountId, ulong version, ReadOnlySpan<byte> txHash32)
        {
            if (txHash32.Length != SigningDigestSize)
                throw new ArgumentException("Transaction hash must be 32 bytes.", nameof(txHash32));
            Span<byte> preimage = stackalloc byte[8 + 1 + 4 + 20 + 20 + 8 + 32];
            TxDomainPrefix.CopyTo(preimage[..8]);
            preimage[8] = TxDomainVersion;
            BinaryPrimitives.WriteUInt32LittleEndian(preimage.Slice(9, 4), networkMagic);
            coreHash.GetSpan().CopyTo(preimage.Slice(13, 20));
            accountId.GetSpan().CopyTo(preimage.Slice(33, 20));
            BinaryPrimitives.WriteUInt64BigEndian(preimage.Slice(53, 8), version);
            txHash32.CopyTo(preimage.Slice(61, 32));
            return SHA256.HashData(preimage);
        }
    }
}
