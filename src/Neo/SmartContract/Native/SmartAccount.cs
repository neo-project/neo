// Copyright (C) 2015-2026 The Neo Project.
//
// SmartAccount.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

#pragma warning disable IDE0051

using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;
using System.Security.Cryptography;
using Boolean = Neo.VM.Types.Boolean;
using VMArray = Neo.VM.Types.Array;

namespace Neo.SmartContract.Native
{
    /// <summary>
    /// Native SmartAccount contract implementing the two-script verification model:
    /// a fixed 62-byte proxy verification script bound to <c>accountId = Hash160(initialVerificationScript)</c>,
    /// backed by a replaceable on-chain controller verification script.
    /// </summary>
    public sealed class SmartAccount : NativeContract
    {
        private const long BaseCpuFee = 1L << 15;
        private const string CoreHashHex = "0x398dc3f0227d7efac5533ed5ce9937390c158084";

        internal const int ControllerScriptMaxBytes = ApplicationEngine.MaxStorageValueSizeFromIara;
        private const int MaxControllerVerifyDepth = 1;

        internal const int ProxyScriptLength = 62;
        internal const int MaxProxyArgs = byte.MaxValue;
        private const int SigningDigestSize = 32;

        // Native storage prefix.
        private const byte PrefixVerificationScript = 0x52;

        // Core ABI method and event names.
        private const string MethodCreateAccount = "createAccount";
        private const string MethodGetSigningDigest = "getSigningDigest";
        private const string MethodVerify = "verify";

        private const string EventAccountCreated = "AccountCreated";
        private const string EventVerificationScriptUpdated = "VerificationScriptUpdated";

        // Diagnostic error codes.
        internal const string ErrorAccountIdInvalid = "SA_ACCOUNT_ID_INVALID";
        internal const string ErrorAccountNotFound = "SA_ACCOUNT_NOT_FOUND";
        internal const string ErrorAccountAlreadyExists = "SA_ACCOUNT_ALREADY_EXISTS";
        internal const string ErrorScriptInvalid = "SA_VERIFICATION_SCRIPT_INVALID";
        internal const string ErrorScriptUnchanged = "SA_VERIFICATION_SCRIPT_UNCHANGED";
        internal const string ErrorUnauthorized = "SA_UNAUTHORIZED";
        internal const string ErrorSigningContextInvalid = "SA_SIGNING_CONTEXT_INVALID";

        private static ReadOnlySpan<byte> TxDomainPrefix => "NeoSA/Tx"u8;
        private const byte TxDomainVersion = 0x01;
        private const byte OpDepth = (byte)OpCode.DEPTH;
        private const byte OpPack = (byte)OpCode.PACK;
        private const byte PushData1 = (byte)OpCode.PUSHDATA1;
        private const byte PushData2 = (byte)OpCode.PUSHDATA2;
        private const byte PushData4 = (byte)OpCode.PUSHDATA4;

        internal static UInt160 CoreHash { get; } = UInt160.Parse(CoreHashHex);

        private static readonly byte[] s_proxyTail = BuildCallTail(2, CallFlags.ReadOnly, MethodVerify);
        internal static readonly byte[] CreateAccountTail = BuildCallTail(1, CallFlags.All, MethodCreateAccount);
        internal static readonly byte[] GetSigningDigestCall = BuildCallTail(0, CallFlags.ReadOnly, MethodGetSigningDigest);

        private sealed class ControllerVerifyStack : Stack<UInt160>;

        [ContractEvent(0, EventAccountCreated,
            "accountId", ContractParameterType.Hash160,
            "receivingAddress", ContractParameterType.Hash160)]
        [ContractEvent(1, EventVerificationScriptUpdated,
            "accountId", ContractParameterType.Hash160,
            "scriptHash", ContractParameterType.Hash160)]
        internal SmartAccount() : base()
        {
            if (Hash != CoreHash)
                throw new InvalidOperationException(
                    $"SmartAccount hash {Hash} does not match pinned protocol hash {CoreHash}.");
        }

        public override ImmutableHashSet<Hardfork?> Activations { get; } = [Hardfork.HF_Iara];

        private StorageKey ScriptKey(UInt160 accountId) => CreateStorageKey(PrefixVerificationScript, accountId);

        private static void WriteStorageWithFee(ApplicationEngine engine, StorageKey key, ReadOnlyMemory<byte> value)
        {
            int chargeableSize = engine.CalculateChargableSize(key, value, null, out StorageItem? item);
            engine.AddFee((BigInteger)chargeableSize * engine.StoragePrice, true);
            byte[] copy = value.ToArray();
            if (item is null)
                engine.SnapshotCache.Add(key, new StorageItem(copy));
            else
                engine.SnapshotCache.GetAndChange(key)!.Value = copy;
        }

        internal bool IsAccountInitialized(IReadOnlyStore snapshot, UInt160 accountId) =>
            snapshot.Contains(ScriptKey(accountId));

        internal bool TryGetStoredAccount(IReadOnlyStore snapshot, UInt160 accountId, out ReadOnlyMemory<byte> script)
        {
            script = default;
            if (!snapshot.TryGet(ScriptKey(accountId), out StorageItem? scriptItem) || scriptItem.Value.IsEmpty)
                return false;
            script = scriptItem.Value;
            return true;
        }

        private static bool TryReadProxyArgs(Transaction tx, int slot, out ReadOnlyMemory<byte>[] args)
        {
            args = [];
            if (tx.Witnesses is null || slot < 0 || slot >= tx.Witnesses.Length)
                return false;
            if (!TryReadDataPushes(tx.Witnesses[slot].InvocationScript, Witness.MaxInvocationScript, out ReadOnlyMemory<byte>[] pushes))
                return false;
            // Proxy DEPTH; PACK pops top-of-stack first, so reverse bytecode push order.
            System.Array.Reverse(pushes);
            args = pushes;
            return true;
        }

        private static bool TryFindProxyArgs(Transaction tx, UInt160 proxyAddress, UInt160 expectedAccountId, out ReadOnlyMemory<byte>[] args)
        {
            args = [];
            if (tx.Signers is null || tx.Witnesses is null || tx.Signers.Length != tx.Witnesses.Length)
                return false;
            for (int i = 0; i < tx.Signers.Length; i++)
            {
                if (tx.Signers[i].Account != proxyAddress) continue;
                if (!IsProxyVerificationScript(tx.Witnesses[i].VerificationScript.Span, out UInt160 witnessId)
                    || witnessId != expectedAccountId)
                    return false;
                return TryReadProxyArgs(tx, i, out args);
            }
            return false;
        }

        private static void RequireApplicationTransaction(ApplicationEngine engine)
        {
            if (engine.Trigger != TriggerType.Application)
                throw new InvalidOperationException(ErrorUnauthorized);
        }

        private static void RequireNonZeroAccountId(UInt160? accountId)
        {
            if (accountId is null || accountId == UInt160.Zero)
                throw new ArgumentException(ErrorAccountIdInvalid, nameof(accountId));
        }

        /// <summary>
        /// Initializes a new SmartAccount from <paramref name="verificationScript"/>.
        /// Must be called from the transaction entry frame and authorized by the account's proxy witness
        /// before persisting state and emitting <c>AccountCreated</c>.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.All)]
        private void CreateAccount(ApplicationEngine engine, ReadOnlyMemory<byte> verificationScript)
        {
            RequireApplicationTransaction(engine);
            if (engine.ScriptContainer is not Transaction tx || tx.GetAttribute<OracleResponse>() is not null)
                throw new InvalidOperationException(ErrorUnauthorized);
            if (engine.CallingScriptHash != engine.EntryScriptHash)
                throw new InvalidOperationException(ErrorUnauthorized);
            if (!IsValidControllerScript(verificationScript.Span))
                throw new ArgumentException(ErrorScriptInvalid, nameof(verificationScript));
            if (!TryReadCreateAccountPrefix(tx.Script, out ReadOnlyMemory<byte> prefixScript)
                || !prefixScript.Span.SequenceEqual(verificationScript.Span))
                throw new InvalidOperationException(ErrorUnauthorized);

            UInt160 accountId = GetAccountIdFromValidatedScript(verificationScript.Span);
            UInt160 proxyAddress = GetAccountAddress(accountId);

            if (IsAccountInitialized(engine.SnapshotCache, accountId))
                throw new InvalidOperationException(ErrorAccountAlreadyExists);
            if (NativeContract.ContractManagement.GetContract(engine.SnapshotCache, proxyAddress) is not null)
                throw new InvalidOperationException(ErrorAccountAlreadyExists);

            if (!engine.CheckWitnessInternal(proxyAddress))
                throw new InvalidOperationException(ErrorUnauthorized);

            WriteStorageWithFee(engine, ScriptKey(accountId), verificationScript);
            engine.SendNotification(Hash, EventAccountCreated,
                [accountId.ToArray(), proxyAddress.ToArray()]);
        }

        /// <summary>
        /// Replaces the stored controller verification script for <paramref name="accountId"/>.
        /// Requires witness authorization from the account's proxy address.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.All)]
        private void UpdateVerificationScript(ApplicationEngine engine, UInt160 accountId, ReadOnlyMemory<byte> newVerificationScript)
        {
            RequireApplicationTransaction(engine);
            RequireNonZeroAccountId(accountId);
            if (!IsValidControllerScript(newVerificationScript.Span))
                throw new ArgumentException(ErrorScriptInvalid, nameof(newVerificationScript));
            if (!TryGetStoredAccount(engine.SnapshotCache, accountId, out ReadOnlyMemory<byte> currentScript))
                throw new InvalidOperationException(ErrorAccountNotFound);
            if (currentScript.Span.SequenceEqual(newVerificationScript.Span))
                throw new ArgumentException(ErrorScriptUnchanged, nameof(newVerificationScript));

            UInt160 proxyAddress = GetAccountAddress(accountId);
            if (!engine.CheckWitnessInternal(proxyAddress))
                throw new InvalidOperationException(ErrorUnauthorized);

            WriteStorageWithFee(engine, ScriptKey(accountId), newVerificationScript);
            UInt160 newScriptHash = newVerificationScript.Span.ToScriptHash();
            engine.SendNotification(Hash, EventVerificationScriptUpdated,
                [accountId.ToArray(), newScriptHash.ToArray()]);
        }

        /// <summary>
        /// Returns the stored controller verification script bytes for <paramref name="accountId"/>, or <see langword="null"/> if absent.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadStates)]
        private byte[]? GetVerificationScript(IReadOnlyStore snapshot, UInt160 accountId)
        {
            RequireNonZeroAccountId(accountId);
            return TryGetStoredAccount(snapshot, accountId, out ReadOnlyMemory<byte> script)
                ? script.ToArray()
                : null;
        }

        /// <summary>
        /// Returns the permanent receiving script hash for <paramref name="accountId"/>.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.None)]
        public static UInt160 GetAccountAddress(UInt160 accountId)
        {
            RequireNonZeroAccountId(accountId);
            return CreateProxyScript(accountId).AsSpan().ToScriptHash();
        }

        /// <summary>
        /// Returns the canonical 32-byte transaction digest for the active controller verification execution:
        /// <c>SHA256("NeoSA/Tx" || 0x01 || LE32(network) || core20 || accountId20 || txHash32)</c>.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadStates)]
        private byte[] GetSigningDigest(ApplicationEngine engine)
        {
            if (engine.GetState<ControllerVerifyStack>() is not { Count: > 0 } stack || engine.ScriptContainer is not Transaction tx)
                throw new InvalidOperationException(ErrorSigningContextInvalid);
            UInt160 accountId = stack.Peek();
            return ComputeSigningDigest(
                engine.ProtocolSettings.Network, Hash, accountId, tx.Hash.GetSpan());
        }

        /// <summary>
        /// Executes a SmartAccount controller verification script on the current verification engine
        /// with <see cref="CallFlags.ReadOnly"/>, enforcing nesting depth bounds and single Boolean
        /// <see langword="true"/> return.
        /// </summary>
        internal async ContractTask<bool> VerifyControllerScriptAsync(
            ApplicationEngine engine,
            UInt160 accountId,
            ReadOnlyMemory<byte> scriptBytes,
            ReadOnlyMemory<byte>[] args,
            bool strictMode = true)
        {
            ControllerVerifyStack stack = engine.GetState(() => new ControllerVerifyStack());
            if (stack.Count >= MaxControllerVerifyDepth)
                return false;
            if (scriptBytes.IsEmpty || scriptBytes.Length > ControllerScriptMaxBytes)
                return false;
            if (args is null || args.Length == 0 || args.Length > MaxProxyArgs)
                return false;
            if (engine.ScriptContainer is null)
                return false;

            engine.AddFemtoGas((BigInteger)ApplicationEngine.LoadScriptPricePerByte * scriptBytes.Length * engine.ExecFeePicoFactor, false);

            StackItem[] stackArgs = new StackItem[args.Length];
            for (int i = 0; i < args.Length; i++)
                stackArgs[i] = (ByteString)args[i];

            ContractTask<StackItem> task;
            try
            {
                Script parsedScript = new(scriptBytes, strictMode);
                task = engine.LoadScriptFromNativeContractAsync<StackItem>(Hash, parsedScript, stackArgs);
            }
            catch (Exception)
            {
                return false;
            }

            stack.Push(accountId);
            try
            {
                StackItem? result = await task;
                return result is Boolean b && b.GetBoolean();
            }
            finally
            {
                stack.Pop();
            }
        }

        /// <summary>
        /// Proxy witness entry point called by the 62-byte verification script during <see cref="TriggerType.Verification"/>.
        /// </summary>
        [ContractMethod(CpuFee = BaseCpuFee, RequiredCallFlags = CallFlags.ReadOnly)]
        private async ContractTask<bool> Verify(ApplicationEngine engine, UInt160 accountId, VMArray? args)
        {
            int depth = engine.GetState<ControllerVerifyStack>()?.Count ?? 0;
            if (engine.Trigger != TriggerType.Verification
                || engine.ScriptContainer is not Transaction tx
                || accountId is null || accountId == UInt160.Zero
                || args is null || args.Count == 0 || args.Count > MaxProxyArgs
                || depth >= MaxControllerVerifyDepth)
                return false;

            UInt160 proxyAddress = GetAccountAddress(accountId);
            if (engine.CallingScriptHash != proxyAddress || engine.EntryScriptHash != proxyAddress)
                return false;

            if (!TryFindProxyArgs(tx, proxyAddress, accountId, out ReadOnlyMemory<byte>[] witnessArgs)
                || witnessArgs.Length != args.Count)
                return false;
            for (int i = 0; i < witnessArgs.Length; i++)
            {
                if (args[i] is not ByteString bs || !bs.GetSpan().SequenceEqual(witnessArgs[i].Span))
                    return false;
            }

            if (TryGetStoredAccount(engine.SnapshotCache, accountId, out ReadOnlyMemory<byte> storedScript))
                return await VerifyControllerScriptAsync(engine, accountId, storedScript, witnessArgs, strictMode: false);

            // Uninitialized account: allow canonical createAccount(initialVerificationScript) opening prefix.
            if (IsAccountInitialized(engine.SnapshotCache, accountId))
                return false;
            if (NativeContract.ContractManagement.GetContract(engine.SnapshotCache, proxyAddress) is not null)
                return false;
            if (!TryReadCreateAccountPrefix(tx.Script, out ReadOnlyMemory<byte> initialScript)
                || initialScript.Span.ToScriptHash() != accountId)
                return false;

            return await VerifyControllerScriptAsync(engine, accountId, initialScript, witnessArgs, strictMode: true);
        }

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

        private static UInt160 GetAccountIdFromValidatedScript(ReadOnlySpan<byte> validatedScript)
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
        /// Builds the fixed 62-byte SmartAccount proxy verification script:
        /// <c>43 C0 || 0C 14 || accountId(20 B) || 12 C0 15 || 0C 06 "verify" || 0C 14 core20 || 41 62 7D 5B 52</c>.
        /// </summary>
        public static byte[] CreateProxyScript(UInt160 accountId)
        {
            ArgumentNullException.ThrowIfNull(accountId);
            if (accountId == UInt160.Zero)
                throw new ArgumentException(ErrorAccountIdInvalid, nameof(accountId));
            byte[] script = new byte[ProxyScriptLength];
            script[0] = OpDepth;
            script[1] = OpPack;
            script[2] = PushData1;
            script[3] = UInt160.Length;
            accountId.GetSpan().CopyTo(script.AsSpan(4, UInt160.Length));
            s_proxyTail.CopyTo(script.AsSpan(24));
            return script;
        }

        /// <summary>
        /// Recognizes the exact 62-byte SmartAccount proxy verification script and extracts its non-zero <paramref name="accountId"/>.
        /// </summary>
        public static bool IsProxyVerificationScript(ReadOnlySpan<byte> script, out UInt160 accountId)
        {
            accountId = UInt160.Zero;
            if (script.Length != ProxyScriptLength
                || script[0] != OpDepth
                || script[1] != OpPack
                || script[2] != PushData1
                || script[3] != UInt160.Length
                || !script[24..].SequenceEqual(s_proxyTail))
                return false;
            var candidate = new UInt160(script.Slice(4, UInt160.Length));
            if (candidate == UInt160.Zero) return false;
            accountId = candidate;
            return true;
        }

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

        private static bool TryReadLeadingDataPush(ReadOnlyMemory<byte> script, out ReadOnlyMemory<byte> payload, out int consumed)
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
        /// Reads an invocation script consisting solely of 1 to <see cref="MaxProxyArgs"/> minimal
        /// <c>PUSHDATA1/2/4</c> pushes within <paramref name="maxBytes"/>, in bytecode order.
        /// </summary>
        public static bool TryReadDataPushes(ReadOnlyMemory<byte> invocationScript, int maxBytes, out ReadOnlyMemory<byte>[] payloads)
        {
            payloads = [];
            if (invocationScript.Length == 0 || invocationScript.Length > maxBytes) return false;
            List<ReadOnlyMemory<byte>> list = [];
            int offset = 0;
            while (offset < invocationScript.Length)
            {
                if (list.Count >= MaxProxyArgs) return false;
                if (!TryReadLeadingDataPush(invocationScript[offset..], out ReadOnlyMemory<byte> item, out int consumed))
                    return false;
                list.Add(item);
                offset += consumed;
            }
            payloads = list.ToArray();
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
        /// Computes the canonical 32-byte transaction signing digest:
        /// <c>SHA256("NeoSA/Tx" || 0x01 || LE32(network) || core20 || accountId20 || txHash32)</c>.
        /// </summary>
        public static byte[] ComputeSigningDigest(uint networkMagic, UInt160 coreHash, UInt160 accountId, ReadOnlySpan<byte> txHash32)
        {
            if (txHash32.Length != SigningDigestSize)
                throw new ArgumentException("Transaction hash must be 32 bytes.", nameof(txHash32));
            Span<byte> preimage = stackalloc byte[8 + 1 + 4 + 20 + 20 + 32];
            TxDomainPrefix.CopyTo(preimage[..8]);
            preimage[8] = TxDomainVersion;
            BinaryPrimitives.WriteUInt32LittleEndian(preimage.Slice(9, 4), networkMagic);
            coreHash.GetSpan().CopyTo(preimage.Slice(13, 20));
            accountId.GetSpan().CopyTo(preimage.Slice(33, 20));
            txHash32.CopyTo(preimage.Slice(53, 32));
            return SHA256.HashData(preimage);
        }
    }
}
