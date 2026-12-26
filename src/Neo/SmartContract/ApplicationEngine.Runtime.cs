// Copyright (C) 2015-2026 The Neo Project.
//
// ApplicationEngine.Runtime.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Array = Neo.VM.Types.Array;

namespace Neo.SmartContract
{
    partial class ApplicationEngine
    {
        private Dictionary<(int Slot, UInt160 AccountId, ulong AccountVersion), bool>? _proxyWitnessLivenessCache;
        private HashSet<(int Slot, UInt160 AccountId)>? _proxyWitnessFreeLiveUsed;

        internal bool TryGetProxyWitnessCache(int slot, UInt160 accountId, ulong accountVersion, out bool valid)
        {
            if (_proxyWitnessLivenessCache is not null
                && _proxyWitnessLivenessCache.TryGetValue((slot, accountId, accountVersion), out valid))
                return true;
            valid = false;
            return false;
        }

        internal void SetProxyWitnessCache(int slot, UInt160 accountId, ulong accountVersion, bool valid)
        {
            (_proxyWitnessLivenessCache ??= new())[(slot, accountId, accountVersion)] = valid;
        }

        internal bool TryConsumeFreeLiveWitnessCheck(int slot, UInt160 accountId) =>
            (_proxyWitnessFreeLiveUsed ??= new()).Add((slot, accountId));

        /// <summary>
        /// The maximum length of event name.
        /// </summary>
        public const int MaxEventName = 32;

        /// <summary>
        /// The maximum size of notification objects.
        /// </summary>
        public const int MaxNotificationSize = 1024;

        /// <summary>
        /// The maximum number of notifications per application execution.
        /// </summary>
        public const int MaxNotificationCount = 512;

        private uint randomTimes = 0;

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.Platform.
        /// Gets the name of the current platform.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_Platform = Register("System.Runtime.Platform", nameof(GetPlatform), 1 << 3, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetNetwork.
        /// Gets the magic number of the current network.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetNetwork = Register("System.Runtime.GetNetwork", nameof(GetNetwork), 1 << 3, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetAddressVersion.
        /// Gets the address version of the current network.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetAddressVersion = Register("System.Runtime.GetAddressVersion", nameof(GetAddressVersion), 1 << 3, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetTrigger.
        /// Gets the trigger of the execution.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetTrigger = Register("System.Runtime.GetTrigger", nameof(Trigger), 1 << 3, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetTime.
        /// Gets the timestamp of the current block.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetTime = Register("System.Runtime.GetTime", nameof(GetTime), 1 << 3, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetScriptContainer.
        /// Gets the current script container.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetScriptContainer = Register("System.Runtime.GetScriptContainer", nameof(GetScriptContainer), 1 << 3, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetExecutingScriptHash.
        /// Gets the script hash of the current context.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetExecutingScriptHash = Register("System.Runtime.GetExecutingScriptHash", nameof(CurrentScriptHash), 1 << 4, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetCallingScriptHash.
        /// Gets the script hash of the calling contract.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetCallingScriptHash = Register("System.Runtime.GetCallingScriptHash", nameof(CallingScriptHash), 1 << 4, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetEntryScriptHash.
        /// Gets the script hash of the entry context.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetEntryScriptHash = Register("System.Runtime.GetEntryScriptHash", nameof(EntryScriptHash), 1 << 4, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.LoadScript.
        /// Loads a script at rumtime.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_LoadScript = Register("System.Runtime.LoadScript", nameof(RuntimeLoadScript), 1 << 15, CallFlags.AllowCall);

        /// <summary>
        /// The price of System.Runtime.LoadScript per script byte since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        private const long LoadScriptPricePerByte = 187;

        /// <summary>
        /// The base price of System.Runtime.LoadScript since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        private const long LoadScriptBasePrice = 700000;

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.CheckWitness.
        /// Determines whether the specified account has witnessed the current transaction.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_CheckWitness = Register("System.Runtime.CheckWitness", nameof(CheckWitness), 1 << 10, CallFlags.None);

        /// <summary>
        /// The price of System.Runtime.CheckWitness per checked witness rule since Huyao hardfork,
        /// in the unit of 1e-11 GAS.
        /// </summary>
        private const long CheckWitnessPricePerRule = 297286;

        /// <summary>
        /// The base price of System.Runtime.CheckWitness since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        private const long CheckWitnessBasePrice = 1035000;

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetInvocationCounter.
        /// Gets the number of times the current contract has been called during the execution.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetInvocationCounter = Register("System.Runtime.GetInvocationCounter", nameof(GetInvocationCounter), 1 << 4, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetRandom.
        /// Gets the random number generated from the VRF.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetRandom = Register("System.Runtime.GetRandom", nameof(GetRandom), 0, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.Log.
        /// Writes a log.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_Log = Register("System.Runtime.Log", nameof(RuntimeLog), 1 << 15, CallFlags.AllowNotify);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.Notify.
        /// Sends a notification.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_Notify = Register("System.Runtime.Notify", nameof(RuntimeNotify), 1 << 15, CallFlags.AllowNotify);

        /// <summary>
        /// The price of System.Runtime.Notify per item visited while copying the arguments since Huyao hardfork,
        /// in the unit of 1e-11 GAS.
        /// </summary>
        private const long NotifyPricePerItem = 30024;

        /// <summary>
        /// The base price of System.Runtime.Notify since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        private const long NotifyBasePrice = 2245000;

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GetNotifications.
        /// Gets the notifications sent by the specified contract during the execution.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GetNotifications = Register("System.Runtime.GetNotifications", nameof(GetNotifications), 1 << 12, CallFlags.None);
        /// <summary>
        /// The price of System.Runtime.GetNotifications per notification since Huyao hardfork,
        /// in the unit of 1e-11 GAS.
        /// </summary>
        private const long GetNotificationsPricePerNotification = 6926;

        /// <summary>
        /// The base price of System.Runtime.GetNotifications since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        private const long GetNotificationsBasePrice = 205000;

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.GasLeft.
        /// Gets the remaining GAS that can be spent in order to complete the execution.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_GasLeft = Register("System.Runtime.GasLeft", nameof(GasLeft), 1 << 4, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.BurnGas.
        /// Burning GAS to benefit the NEO ecosystem.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_BurnGas = Register("System.Runtime.BurnGas", nameof(BurnGas), 1 << 4, CallFlags.None);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Runtime.CurrentSigners.
        /// Get the Signers of the current transaction.
        /// </summary>
        public static readonly InteropDescriptor System_Runtime_CurrentSigners = Register("System.Runtime.CurrentSigners", nameof(RuntimeCurrentSigners), 1 << 4, CallFlags.None);

        /// <summary>
        /// The price of System.Runtime.CurrentSigners per reference pushed onto the stack since Huyao hardfork,
        /// in the unit of 1e-11 GAS.
        /// </summary>
        private const long CurrentSignersPricePerRef = 2892;

        /// <summary>
        /// The base price of System.Runtime.CurrentSigners since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        private const long CurrentSignersBasePrice = 18429;

        /// <summary>
        /// The implementation of System.Runtime.Platform.
        /// Gets the name of the current platform.
        /// </summary>
        /// <returns>It always returns "NEO".</returns>
        [InteropPrice(Hardfork.HF_Huyao, 8867)]
        internal protected static string GetPlatform()
        {
            return "NEO";
        }

        /// <summary>
        /// The implementation of System.Runtime.GetNetwork.
        /// Gets the magic number of the current network.
        /// </summary>
        /// <returns>The magic number of the current network.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 9833)]
        internal protected uint GetNetwork()
        {
            return ProtocolSettings.Network;
        }

        /// <summary>
        /// The implementation of System.Runtime.GetAddressVersion.
        /// Gets the address version of the current network.
        /// </summary>
        /// <returns>The address version of the current network.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 8867)]
        internal protected byte GetAddressVersion()
        {
            return ProtocolSettings.AddressVersion;
        }

        /// <summary>
        /// The implementation of System.Runtime.GetTime.
        /// Gets the timestamp of the current block.
        /// </summary>
        /// <returns>The timestamp of the current block.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 9033)]
        protected internal ulong GetTime()
        {
            if (PersistingBlock is null)
                throw new InvalidOperationException("GetTime can only be called with Application trigger.");
            return PersistingBlock.Timestamp;
        }

        /// <summary>
        /// The implementation of System.Runtime.GetScriptContainer.
        /// Gets the current script container.
        /// </summary>
        /// <returns>The current script container.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 36533)]
        protected internal StackItem GetScriptContainer()
        {
            if (ScriptContainer is not IInteroperable interop) throw new InvalidOperationException();
            return interop.ToStackItem();
        }

        /// <summary>
        /// The implementation of System.Runtime.LoadScript.
        /// Loads a script at rumtime.
        /// </summary>
        [InteropPrice(Hardfork.HF_Huyao, LoadScriptBasePrice)]
        protected internal void RuntimeLoadScript(byte[] script, CallFlags callFlags, Array args)
        {
            if ((callFlags & ~CallFlags.All) != 0)
                throw new ArgumentOutOfRangeException(nameof(callFlags), $"Invalid call flags: {callFlags}");
            if (IsHardforkEnabled(Hardfork.HF_Huyao))
                AddFemtoGas(LoadScriptPricePerByte * script.Length * _execFeeFactor, false);
            ExecutionContextState state = CurrentContext!.GetState<ExecutionContextState>();
            ExecutionContext context = LoadScript(new Script(script, true), configureState: p =>
            {
                p.CallingContext = CurrentContext;
                p.CallFlags = callFlags & state.CallFlags & CallFlags.ReadOnly;
                p.CallType = ExecutionContextCallType.LoadedScript;
            });

            for (int i = args.Count - 1; i >= 0; i--)
                context.EvaluationStack.Push(args[i]);
        }

        /// <summary>
        /// The implementation of System.Runtime.CheckWitness.
        /// Determines whether the specified account has witnessed the current transaction.
        /// </summary>
        /// <param name="hashOrPubkey">The hash or public key of the account.</param>
        /// <returns><see langword="true"/> if the account has witnessed the current transaction; otherwise, <see langword="false"/>.</returns>
        [InteropPrice(Hardfork.HF_Huyao, CheckWitnessBasePrice)]
        protected internal bool CheckWitness(ReadOnlyMemory<byte> hashOrPubkey)
        {
            UInt160 hash = hashOrPubkey.Length switch
            {
                20 => new UInt160(hashOrPubkey.Span),
                33 => Contract.CreateSignatureRedeemScript(ECPoint.DecodePoint(hashOrPubkey.Span, ECCurve.Secp256r1)).ToScriptHash(),
                _ => throw new ArgumentException("Invalid hashOrPubkey length", nameof(hashOrPubkey))
            };
            var result = CheckWitnessInternal(hash, out var rulesCount);
            if (IsHardforkEnabled(Hardfork.HF_Huyao))
                AddFemtoGas(CheckWitnessPricePerRule * rulesCount * _execFeeFactor, false);
            return result;
        }

        /// <summary>
        /// Determines whether the specified account has witnessed the current transaction.
        /// </summary>
        /// <param name="hash">The hash of the account.</param>
        /// <returns><see langword="true"/> if the account has witnessed the current transaction; otherwise, <see langword="false"/>.</returns>
        protected internal bool CheckWitnessInternal(UInt160 hash)
        {
            return CheckWitnessInternal(hash, out _);
        }

        /// <summary>
        /// Determines whether the specified account has witnessed the current transaction.
        /// </summary>
        /// <param name="hash">The hash of the account.</param>
        /// <param name="rulesCount">The number of checked <see cref="Signer.Rules"/>.</param>
        /// <returns><see langword="true"/> if the account has witnessed the current transaction; otherwise, <see langword="false"/>.</returns>
        private bool CheckWitnessInternal(UInt160 hash, out int rulesCount)
        {
            rulesCount = 0;
            bool saActive = IsHardforkEnabled(Hardfork.HF_Iara);
            if (saActive && hash == NativeContract.SmartAccount.Hash)
                return false;
            if (hash.Equals(CallingScriptHash)) return true;

            if (ScriptContainer is Transaction tx)
            {
                Transaction? authTx;
                OracleResponse? response = tx.GetAttribute<OracleResponse>();
                if (response is null)
                {
                    authTx = tx;
                }
                else
                {
                    OracleRequest? request = NativeContract.Oracle.GetRequest(SnapshotCache, response.Id);
                    authTx = request is null ? null : NativeContract.Ledger.GetTransaction(SnapshotCache, request.OriginalTxid);
                }
                if (authTx?.Signers is not { } signers) return false;
                Signer? signer = null;
                int slot = -1;
                for (int i = 0; i < signers.Length; i++)
                {
                    if (signers[i].Account.Equals(hash))
                    {
                        signer = signers[i];
                        slot = i;
                        break;
                    }
                }
                if (signer is null) return false;
                bool scopeAllowed = false;
                bool scopeMatched = false;
                foreach (WitnessRule rule in signer.GetScopeRules())
                {
                    if (rule.Condition.Match(this))
                    {
                        scopeAllowed = rule.Action == WitnessRuleAction.Allow;
                        scopeMatched = true;
                        break;
                    }
                }
                if (!scopeMatched && signer.Scopes.HasFlag(WitnessScope.WitnessRules))
                {
                    for (int i = 0; i < signer.Rules!.Length; i++)
                    {
                        if (signer.Rules[i].Condition.Match(this))
                        {
                            rulesCount = i + 1;
                            scopeAllowed = signer.Rules[i].Action == WitnessRuleAction.Allow;
                            scopeMatched = true;
                            break;
                        }
                    }
                    if (!scopeMatched) rulesCount = signer.Rules.Length;
                }
                if (!scopeAllowed) return false;
                if (saActive)
                {
                    bool isOracleResponse = response is not null;
                    Witness? slotWitness = authTx.Witnesses is not null && slot >= 0 && slot < authTx.Witnesses.Length
                        ? authTx.Witnesses[slot]
                        : null;
                    if (slotWitness is not null
                        && SmartAccountProtocol.IsProxyVerificationScript(slotWitness.VerificationScript.Span, out UInt160 saId))
                    {
                        if (SmartAccountProtocol.GetAccountAddress(saId) != hash)
                            return false;
                        bool isUnsignedDryRun = Trigger == TriggerType.Application
                            && !isOracleResponse
                            && IsDryRun
                            && slotWitness.InvocationScript.IsEmpty;
                        if (!isUnsignedDryRun
                            && !NativeContract.SmartAccount.IsProxyWitnessLiveInSnapshot(this, authTx, isOracleResponse, slot, saId))
                        {
                            return false;
                        }
                    }
                    else if (NativeContract.SmartAccount.IsRegisteredProxyAddress(SnapshotCache, hash))
                    {
                        bool hasNonEmptyWitness = slotWitness is not null
                            && (!slotWitness.VerificationScript.IsEmpty || !slotWitness.InvocationScript.IsEmpty);
                        if (Trigger != TriggerType.Application || isOracleResponse || !IsDryRun || hasNonEmptyWitness)
                            return false;
                    }
                }
                return true;
            }

            // If we don't have the ScriptContainer, we consider that there are no script hashes for verifying
            if (ScriptContainer is null) return false;

            // Check allow state callflag
            ValidateCallFlags(CallFlags.ReadStates);

            // only for non-Transaction types (Block, etc)
            return ScriptContainer.GetScriptHashesForVerifying(SnapshotCache).Contains(hash);
        }

        /// <summary>
        /// The implementation of System.Runtime.GetInvocationCounter.
        /// Gets the number of times the current contract has been called during the execution.
        /// </summary>
        /// <returns>The number of times the current contract has been called during the execution.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 10267)]
        protected internal int GetInvocationCounter()
        {
            if (!invocationCounter.TryGetValue(CurrentScriptHash!, out var counter))
            {
                invocationCounter[CurrentScriptHash!] = counter = 1;
            }
            return counter;
        }

        /// <summary>
        /// The implementation of System.Runtime.GetRandom.
        /// Gets the next random number.
        /// </summary>
        /// <returns>The next random number.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 15833)]
        protected internal BigInteger GetRandom()
        {
            byte[] buffer;
            // In the unit of datoshi, 1 datoshi = 1e-8 GAS
            long price;
            if (IsHardforkEnabled(Hardfork.HF_Aspidochelone))
            {
                buffer = Cryptography.Helper.Murmur128(nonceData, ProtocolSettings.Network + randomTimes++);
                price = 1 << 13;
            }
            else
            {
                buffer = nonceData = Cryptography.Helper.Murmur128(nonceData, ProtocolSettings.Network);
                price = 1 << 4;
            }
            if (!IsHardforkEnabled(Hardfork.HF_Huyao))
                AddFee(price * _execFeeFactor, false);
            return new BigInteger(buffer, isUnsigned: true);
        }

        /// <summary>
        /// The implementation of System.Runtime.Log.
        /// Writes a log.
        /// </summary>
        /// <param name="state">The message of the log.</param>
        [InteropPrice(Hardfork.HF_Huyao, 31767)]
        protected internal void RuntimeLog(ReadOnlyMemory<byte> state)
        {
            if (state.Length > MaxNotificationSize)
                throw new ArgumentException($"Notification size {state.Length} exceeds maximum allowed size of {MaxNotificationSize} bytes", nameof(state));
            try
            {
                if (Log is null)
                {
                    // Invalid UTF-8 must still fault even when nobody consumes the message.
                    _ = Utility.StrictUTF8.GetCharCount(state.Span);
                    return;
                }
                string message = state.Span.ToStrictUtf8String();
                Log(this, new LogEventArgs(ScriptContainer, CurrentScriptHash!, message));
            }
            catch
            {
                throw new ArgumentException("Failed to convert byte array to string: Invalid UTF-8 sequence", nameof(state));
            }
        }

        /// <summary>
        /// The implementation of System.Runtime.Notify.
        /// Sends a notification.
        /// </summary>
        /// <param name="eventName">The name of the event.</param>
        /// <param name="state">The arguments of the event.</param>
        [InteropPrice(Hardfork.HF_Huyao, NotifyBasePrice)]
        protected internal void RuntimeNotify(ReadOnlyMemory<byte> eventName, Array state)
        {
            // Note (#4815): HF_Basilisk is required by both public histories.
            // Mainnet block 597,933, tx
            // 0x5159a37c617c79c66aadb6867ee415f330fc2b423c376bd56279443464c4d2c6
            // HALTs with the original check (applied SHA-256
            // 66C24E8AE493345A2F393D5D7DA8D3C538145055E253EF6D42AD1ADECF9C2CBD),
            // but forcing the modern path FAULTs and discards its changes.
            // Testnet block 288,724, tx
            // 0x1c3e08bf35a4d034d8bdee54c7368d31860e29cd13506bd12704e32a0f0c1928
            // similarly HALTs with the original check (applied SHA-256
            // 04D8BCBEC46080B162011D972892D85ECACAFFF484B831C2E040FB118CFB2B44)
            // but FAULTs on the modern path. The empty applied SHA-256 is
            // E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855.
            if (!IsHardforkEnabled(Hardfork.HF_Basilisk))
            {
                RuntimeNotifyV1(eventName, state);
                return;
            }
            if (eventName.Length > MaxEventName)
                throw new ArgumentException($"Event name size {eventName.Length} exceeds maximum allowed size of {MaxEventName} bytes", nameof(eventName));

            string name = eventName.Span.ToStrictUtf8String();
            ContractState? contract = CurrentContext!.GetState<ExecutionContextState>().Contract;
            if (contract is null)
                throw new InvalidOperationException("Notifications are not allowed in dynamic scripts.");
            var @event = contract.Manifest.Abi.Events.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
            if (@event is null)
                throw new InvalidOperationException($"Event `{name}` does not exist.");
            if (@event.Parameters.Length != state.Count)
                throw new InvalidOperationException("The number of the arguments does not match the formal parameters of the event.");
            for (int i = 0; i < @event.Parameters.Length; i++)
            {
                var p = @event.Parameters[i];
                if (!CheckItemType(state[i], p.Type))
                    throw new InvalidOperationException($"The type of the argument `{p.Name}` does not match the formal parameter.");
            }
            BinarySerializer.Validate(state, MaxNotificationSize, Limits.MaxStackSize);
            SendNotification(CurrentScriptHash!, name, state, out var count);
            if (IsHardforkEnabled(Hardfork.HF_Huyao))
                AddFemtoGas(NotifyPricePerItem * count * _execFeeFactor, false);
        }

        protected internal void RuntimeNotifyV1(ReadOnlyMemory<byte> eventName, Array state)
        {
            if (eventName.Length > MaxEventName)
                throw new ArgumentException($"Event name size {eventName.Length} exceeds maximum allowed size of {MaxEventName} bytes", nameof(eventName));
            if (CurrentContext!.GetState<ExecutionContextState>().Contract is null)
                throw new InvalidOperationException("Notifications are not allowed in dynamic scripts.");
            BinarySerializer.Validate(state, MaxNotificationSize, Limits.MaxStackSize);
            SendNotification(CurrentScriptHash!, eventName.Span.ToStrictUtf8String(), state);
        }

        /// <summary>
        /// Sends a notification for the specified contract.
        /// </summary>
        /// <param name="hash">The hash of the specified contract.</param>
        /// <param name="eventName">The name of the event.</param>
        /// <param name="state">The arguments of the event.</param>
        protected internal void SendNotification(UInt160 hash, string eventName, Array state)
        {
            SendNotification(hash, eventName, state, out _);
        }

        /// <summary>
        /// Sends a notification for the specified contract.
        /// </summary>
        /// <param name="hash">The hash of the specified contract.</param>
        /// <param name="eventName">The name of the event.</param>
        /// <param name="state">The arguments of the event.</param>
        /// <param name="count">The number of items visited while copying the arguments.</param>
        private void SendNotification(UInt160 hash, string eventName, Array state, out int count)
        {
            notifications ??= new List<NotifyEventArgs>();
            // Restrict the number of notifications for Application executions. Do not check
            // persisting triggers to avoid native persist failure. Do not check verification
            // trigger since verification context is loaded with ReadOnly flag.
            // Note (#4815): Keep the pre-Echidna path. On Mainnet at block 288842,
            // tx 0x61995cd2ea03a6e3b3b5a9910cb56f54b4c7fa5fecf42e1369620c6dc0fa37d5
            // HALTs with 2000 notifications and persisted changes. Applying this cap
            // before Echidna makes it FAULT at 512 notifications and drops those changes.
            if (Trigger == TriggerType.Application && notifications.Count >= MaxNotificationCount && IsHardforkEnabled(Hardfork.HF_Echidna))
            {
                throw new InvalidOperationException($"Maximum number of notifications `{MaxNotificationCount}` is reached.");
            }
            NotifyEventArgs notification = new(ScriptContainer, hash, eventName, (Array)state.DeepCopy(out count));
            Notify?.Invoke(this, notification);
            notifications.Add(notification);
            CurrentContext!.GetState<ExecutionContextState>().NotificationCount++;
        }

        /// <summary>
        /// The implementation of System.Runtime.GetNotifications.
        /// Gets the notifications sent by the specified contract during the execution.
        /// </summary>
        /// <param name="hash">The hash of the specified contract. It can be set to <see langword="null"/> to get all notifications.</param>
        /// <returns>The notifications sent during the execution.</returns>
        [InteropPrice(Hardfork.HF_Huyao, GetNotificationsBasePrice)]
        protected internal Array GetNotifications(UInt160? hash)
        {
            IEnumerable<NotifyEventArgs> notifications = Notifications;
            if (hash != null) // must filter by scriptHash
                notifications = notifications.Where(p => p.ScriptHash == hash);
            var array = notifications.ToArray();
            if (array.Length > Limits.MaxStackSize) throw new InvalidOperationException();
            if (IsHardforkEnabled(Hardfork.HF_Huyao))
                AddFemtoGas(GetNotificationsPricePerNotification * array.Length * _execFeeFactor, false);
            Array notifyArray = new();
            foreach (var notify in array)
            {
                notifyArray.Add(notify.ToStackItem());
            }
            return notifyArray;
        }

        /// <summary>
        /// The implementation of System.Runtime.BurnGas.
        /// Burning GAS to benefit the NEO ecosystem.
        /// </summary>
        /// <param name="datoshi">The amount of GAS to burn, in the unit of datoshi, 1 datoshi = 1e-8 GAS</param>
        [InteropPrice(Hardfork.HF_Huyao, 3067)]
        protected internal void BurnGas(long datoshi)
        {
            if (datoshi <= 0)
                throw new InvalidOperationException("GAS must be positive.");
            AddFee(datoshi, true);
        }

        /// <summary>
        /// Get the Signers of the current transaction.
        /// </summary>
        /// <returns>The signers of the current transaction, or null if is not related to a transaction execution.</returns>
        protected internal Signer[]? GetCurrentSigners()
        {
            if (ScriptContainer is Transaction tx)
                return tx.Signers;

            return null;
        }

        /// <summary>
        /// The implementation of System.Runtime.CurrentSigners.
        /// Pushes the Signers of the current transaction, or null if is not related to a transaction execution.
        /// </summary>
        [InteropPrice(Hardfork.HF_Huyao, CurrentSignersBasePrice)]
        protected internal void RuntimeCurrentSigners()
        {
            var r = ReferenceCounter.Count;
            Push(Convert(GetCurrentSigners()));
            if (IsHardforkEnabled(Hardfork.HF_Huyao))
            {
                var price = CurrentSignersPricePerRef * (ReferenceCounter.Count - r);
                AddFemtoGas(price * _execFeeFactor, false);
            }
        }

        private static bool CheckItemType(StackItem item, ContractParameterType type)
        {
            StackItemType aType = item.Type;
            if (aType == StackItemType.Pointer) return false;
            switch (type)
            {
                case ContractParameterType.Any:
                    return true;
                case ContractParameterType.Boolean:
                    return aType == StackItemType.Boolean;
                case ContractParameterType.Integer:
                    return aType == StackItemType.Integer;
                case ContractParameterType.ByteArray:
                    return aType is StackItemType.Any or StackItemType.ByteString or StackItemType.Buffer;
                case ContractParameterType.String:
                    {
                        if (aType is StackItemType.ByteString or StackItemType.Buffer)
                        {
                            try
                            {
                                _ = item.GetSpan().ToStrictUtf8String(); // Prevent any non-UTF8 string
                                return true;
                            }
                            catch { }
                        }
                        return false;
                    }
                case ContractParameterType.Hash160:
                    if (aType == StackItemType.Any) return true;
                    if (aType != StackItemType.ByteString && aType != StackItemType.Buffer) return false;
                    return item.GetSpan().Length == UInt160.Length;
                case ContractParameterType.Hash256:
                    if (aType == StackItemType.Any) return true;
                    if (aType != StackItemType.ByteString && aType != StackItemType.Buffer) return false;
                    return item.GetSpan().Length == UInt256.Length;
                case ContractParameterType.PublicKey:
                    if (aType == StackItemType.Any) return true;
                    if (aType != StackItemType.ByteString && aType != StackItemType.Buffer) return false;
                    return item.GetSpan().Length == 33;
                case ContractParameterType.Signature:
                    if (aType == StackItemType.Any) return true;
                    if (aType != StackItemType.ByteString && aType != StackItemType.Buffer) return false;
                    return item.GetSpan().Length == 64;
                case ContractParameterType.Array:
                    return aType is StackItemType.Any or StackItemType.Array or StackItemType.Struct;
                case ContractParameterType.Map:
                    return aType is StackItemType.Any or StackItemType.Map;
                case ContractParameterType.InteropInterface:
                    return aType is StackItemType.Any or StackItemType.InteropInterface;
                default:
                    return false;
            }
        }
    }
}
