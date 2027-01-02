// Copyright (C) 2015-2026 The Neo Project.
//
// ApplicationEngine.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.IO;
using Neo.Json;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Array = System.Array;
using Buffer = Neo.VM.Types.Buffer;
using VMArray = Neo.VM.Types.Array;

namespace Neo.SmartContract
{
    /// <summary>
    /// A virtual machine used to execute smart contracts in the NEO system.
    /// </summary>
    public partial class ApplicationEngine : ExecutionEngine
    {
        protected static readonly JumpTable DefaultJumpTable = ComposeDefaultJumpTable();
        protected static readonly JumpTable NotHuyaoJumpTable = ComposeNotHuyaoJumpTable();

        /// <summary>
        /// The maximum cost that can be spent when a contract is executed in test mode.
        /// In the unit of datoshi, 1 datoshi = 1e-8 GAS
        /// </summary>
        public const long TestModeGas = 20_00000000;

        private const uint MaxInvocationStackSizeBeforeIara = 1024;

        public delegate void OnInstanceHandlerEvent(ApplicationEngine engine);
        public delegate void OnLogEvent(ApplicationEngine engine, LogEventArgs args);
        public delegate void OnNotifyEvent(ApplicationEngine engine, NotifyEventArgs args);

        /// <summary>
        /// Triggered when a contract calls System.Runtime.Notify.
        /// </summary>
        public event OnNotifyEvent? Notify;

        /// <summary>
        /// Triggered when a contract calls System.Runtime.Log.
        /// </summary>
        public event OnLogEvent? Log;

        /// <summary>
        /// On Application Engine
        /// </summary>
        public static OnInstanceHandlerEvent? InstanceHandler;

        private static Dictionary<uint, InteropDescriptor>? services;
        // Initial budget in datoshi. All charges and running totals are in femtoGAS.
        private readonly long _gas;
        private readonly ulong _feeLimit;
        private ulong _feeConsumed;
        private BigInteger _legacyFeeConsumed;
        private readonly uint _legacyFeeFactor;
        // Decimals for fee calculation
        private const int PicoGasPerDatoshi = 10000;
        private const ulong FemtoGasPerDatoshi = PicoGasPerDatoshi * OpcodePriceMultiplier;
        public static readonly BigInteger FeeFactor = PicoGasPerDatoshi;
        /// <summary>
        /// The largest datoshi budget whose femtoGAS value fits in a <see cref="ulong"/>:
        /// 1,844,674,407,370 datoshi (18,446.74407370 GAS).
        /// </summary>
        public const long MaxGas = (long)(ulong.MaxValue / FemtoGasPerDatoshi);
        private Dictionary<Type, object>? states;
        private readonly DataCache originalSnapshotCache;
        private List<NotifyEventArgs>? notifications;
        private List<IDisposable>? disposables;
        private readonly Dictionary<UInt160, int> invocationCounter = new();
        private Dictionary<ExecutionContext, ContractTaskAwaiter>? contractTasks;
        // In the unit of picoGAS, 1 picoGAS = 1e-12 GAS
        private readonly BigInteger _execFeeFactor;
        // In the unit of datoshi, 1 datoshi = 1e-8 GAS
        internal readonly uint StoragePrice;
        private NonceBuffer nonceData;

        // InlineArray repeats the single byte field 16 times inside the engine.
        // This avoids a separate byte[] allocation even when GetRandom is never called.
        [InlineArray(16)]
        private struct NonceBuffer
        {
            private byte _element0;
        }

        /// <summary>
        /// Charges VM instruction price prior to opcode execution. Applied before Huyao hardfork.
        /// </summary>
        private readonly Action<Instruction>? _preExecuteInstruction;
        /// <summary>
        /// Charges VM instruction price after opcode execution. Applied starting from Huyao hardfork.
        /// </summary>
        private readonly Action<Instruction?, RunStats?>? _postExecuteInstruction;

        /// <summary>
        /// Gets or sets the provider used to create the <see cref="ApplicationEngine"/>.
        /// </summary>
        public static IApplicationEngineProvider? Provider { get; set; }

        /// <summary>
        /// Whether execution has used only stateless operations across all loaded scripts.
        /// The result can still depend on the input, protocol rules and execution fees.
        /// </summary>
        public bool IsStateless { get; private set; } = true;

        private HardforkChecks _hardforkChecks;
        internal HardforkChecks HardforkChecks => _hardforkChecks;

        /// <summary>
        /// Gets the descriptors of all interoperable services available in NEO.
        /// </summary>
        public static IReadOnlyDictionary<uint, InteropDescriptor> Services => services ?? (IReadOnlyDictionary<uint, InteropDescriptor>)ImmutableDictionary<uint, InteropDescriptor>.Empty;

        /// <summary>
        /// The diagnostic used by the engine. This property can be <see langword="null"/>.
        /// </summary>
        public IDiagnostic? Diagnostic { get; }

        private List<IDisposable> Disposables => disposables ??= new List<IDisposable>();

        /// <summary>
        /// The trigger of the execution.
        /// </summary>
        [InteropPrice(Hardfork.HF_Huyao, 8700)]
        public TriggerType Trigger { get; }

        /// <summary>
        /// The container that containing the executed script. This field could be <see langword="null"/> if the contract is invoked by system.
        /// </summary>
        public IVerifiable? ScriptContainer { get; }

        /// <summary>
        /// The snapshotcache <see cref="SnapshotCache"/> used to read or write data.
        /// </summary>
        public DataCache SnapshotCache => CurrentContext?.GetState<ExecutionContextState>().SnapshotCache ?? originalSnapshotCache;

        /// <summary>
        /// The block being persisted. This field could be <see langword="null"/> if the <see cref="Trigger"/> is <see cref="TriggerType.Verification"/>.
        /// Use <see cref="GetPersistingIndex()"/> to get the index of persisting block.
        /// </summary>
        public Block? PersistingBlock { get; }

        /// <summary>
        /// The <see cref="Neo.ProtocolSettings"/> used by the engine.
        /// </summary>
        public ProtocolSettings ProtocolSettings { get; }

        /// <summary>
        /// Exec Fee Factor. In the unit of datoshi, 1 datoshi = 1e-8 GAS
        /// </summary>
        internal long ExecFeeFactor => (long)_execFeeFactor.DivideCeiling(FeeFactor);

        /// <summary>
        /// GAS spent to execute.
        /// In the unit of datoshi, 1 datoshi = 1e-8 GAS, 1 GAS = 1e8 datoshi
        /// </summary>
        public long FeeConsumed
        {
            get
            {
                if (!_legacyFeeConsumed.IsZero)
                {
                    var consumed = _legacyFeeConsumed.DivideCeiling(FemtoGasPerDatoshi);
                    return consumed > long.MaxValue ? _gas : (long)consumed;
                }

                var (whole, remainder) = ulong.DivRem(_feeConsumed, FemtoGasPerDatoshi);
                return (long)whole + (remainder == 0 ? 0 : 1);
            }
        }

        /// <summary>
        /// Exec Fee Factor. In the unit of picoGAS, 1 picoGAS = 1e-12 GAS
        /// </summary>
        internal BigInteger ExecFeePicoFactor => _execFeeFactor;

        /// <summary>
        /// The remaining GAS that can be spent in order to complete the execution.
        /// In the unit of datoshi, 1 datoshi = 1e-8 GAS, 1 GAS = 1e8 datoshi
        /// </summary>
        [InteropPrice(Hardfork.HF_Huyao, 8900)]
        public long GasLeft
        {
            get
            {
                // The budget is in whole datoshi, so subtracting the rounded-up fee rounds down the balance.
                return _gas <= 0 ? 0 : Math.Max(0, _gas - FeeConsumed);
            }
        }

        /// <summary>
        /// The exception that caused the execution to terminate abnormally. This field could be <see langword="null"/> if no exception is thrown.
        /// </summary>
        public Exception? FaultException { get; protected set; }

        /// <summary>
        /// The script hash of the current context. This field could be <see langword="null"/> if no context is loaded to the engine.
        /// </summary>
        [InteropPrice(Hardfork.HF_Huyao, 9900)]
        public UInt160? CurrentScriptHash => CurrentContext?.GetScriptHash();

        /// <summary>
        /// The script hash of the calling contract. This field could be <see langword="null"/> if the current context is the entry context.
        /// </summary>
        [InteropPrice(Hardfork.HF_Huyao, 9567)]
        public virtual UInt160? CallingScriptHash
        {
            get
            {
                if (CurrentContext is null) return null;
                var state = CurrentContext.GetState<ExecutionContextState>();
                return state.NativeCallingScriptHash ?? state.CallingContext?.GetState<ExecutionContextState>().ScriptHash;
            }
        }

        /// <summary>
        /// The script hash of the entry context. This field could be <see langword="null"/> if no context is loaded to the engine.
        /// </summary>
        [InteropPrice(Hardfork.HF_Huyao, 9900)]
        public virtual UInt160? EntryScriptHash => EntryContext?.GetScriptHash();

        /// <summary>
        /// The notifications sent during the execution.
        /// </summary>
        public IReadOnlyList<NotifyEventArgs> Notifications => notifications ?? (IReadOnlyList<NotifyEventArgs>)Array.Empty<NotifyEventArgs>();

        /// <summary>
        /// Initializes a new instance of the <see cref="ApplicationEngine"/> class.
        /// </summary>
        /// <param name="trigger">The trigger of the execution.</param>
        /// <param name="container">The container of the script.</param>
        /// <param name="snapshotCache">The snapshot used by the engine during execution.</param>
        /// <param name="persistingBlock">
        /// The block being persisted.
        /// It should be <see langword="null"/> if the <paramref name="trigger"/> is <see cref="TriggerType.Verification"/>.
        /// </param>
        /// <param name="settings">The <see cref="Neo.ProtocolSettings"/> used by the engine.</param>
        /// <param name="gas">
        /// The maximum gas, in the unit of datoshi, used in this execution.
        /// The execution will fail when the gas is exhausted.
        /// </param>
        /// <param name="diagnostic">The diagnostic to be used by the <see cref="ApplicationEngine"/>.</param>
        /// <param name="jumpTable">The jump table to be used by the <see cref="ApplicationEngine"/>.</param>
        /// <param name="dynamicPriceTable">The dynamic price table to be used by the <see cref="ApplicationEngine"/> since Huyao hardfork.</param>
        protected ApplicationEngine(
            TriggerType trigger, IVerifiable? container, DataCache snapshotCache, Block? persistingBlock,
            ProtocolSettings settings, long gas, IDiagnostic? diagnostic = null, JumpTable? jumpTable = null,
            DynamicPriceTable? dynamicPriceTable = null)
            : base(jumpTable ?? DefaultJumpTable, GetExecutionEngineLimits(settings, snapshotCache, persistingBlock))
        {
            Trigger = trigger;
            ScriptContainer = container;
            originalSnapshotCache = snapshotCache;
            PersistingBlock = persistingBlock;
            ProtocolSettings = settings;
            var persistingIndex = GetPersistingIndex();
            if (IsHardforkEnabled(Hardfork.HF_Iara, enabledWithoutSnapshot: true))
                gas = Math.Min(gas, MaxGas);
            _gas = gas;
            if (gas > 0)
                _feeLimit = gas > MaxGas ? ulong.MaxValue : (ulong)gas * FemtoGasPerDatoshi;
            Diagnostic = diagnostic;
            DynamicPriceTable = dynamicPriceTable ?? DefaultDynamicPriceTable;
            // Without a transaction, all 16 bytes remain zero until the block nonce is mixed in.
            if (container is Transaction tx)
                tx.Hash.GetSpan()[..16].CopyTo(nonceData);

            if (snapshotCache is null || persistingIndex == 0)
            {
                // Policy storage isn't available yet (genesis or no snapshot): fall back to the defaults.
                _execFeeFactor = PolicyContract.DefaultExecFeeFactor * FeeFactor; // Add fee decimals
                StoragePrice = PolicyContract.DefaultStoragePrice;
            }
            else
            {
                // OnPersist reads the Policy value stored by the previous block.
                // Faun adds the decimals to that value during OnPersist of its activation block.
                var feeFactorIndex = trigger == TriggerType.OnPersist ? persistingIndex - 1 : persistingIndex;
                _execFeeFactor = NativeContract.Policy.GetExecFeeFactorWithDecimals(settings, snapshotCache, feeFactorIndex);
                StoragePrice = NativeContract.Policy.GetStoragePrice(snapshotCache);
            }

            // Use the same Huyao decision for the jump table, opcode prices and syscalls.
            var huyao = settings is not null && settings.IsHardforkEnabled(Hardfork.HF_Huyao, persistingIndex);
            _hardforkChecks.Record(Hardfork.HF_Huyao, huyao);
            if (!huyao)
            {
                var factor = _execFeeFactor * OpcodePriceMultiplier;
                if (factor > 0 && factor <= uint.MaxValue)
                    _legacyFeeFactor = (uint)factor;

                _preExecuteInstruction = instruction =>
                {
                    long price = OpCodePriceTable[(byte)instruction.OpCode];
                    // Two unsigned 32-bit operands always have an exact 64-bit product.
                    if (_legacyFeeFactor != 0 && price is >= 0 and <= uint.MaxValue)
                        AddFemtoGas(_legacyFeeFactor * (ulong)price);
                    else
                        AddFee(_execFeeFactor * price, false);
                };
            }
            else
            {
                _postExecuteInstruction = (instruction, runStats) =>
                {
                    var stats = runStats ?? new RunStats();
                    ulong price = instruction is null ? 0 : GetOpcodeV1Price((long)_execFeeFactor, instruction.OpCode, stats);
                    AddFemtoGas(price);
                };
            }

            if (persistingBlock is not null)
            {
                ulong nonce = BinaryPrimitives.ReadUInt64LittleEndian(nonceData) ^ persistingBlock.Nonce;
                BinaryPrimitives.WriteUInt64LittleEndian(nonceData, nonce);
            }
            diagnostic?.Initialized(this);
        }

        private static ExecutionEngineLimits GetExecutionEngineLimits(ProtocolSettings settings, DataCache snapshotCache, Block? persistingBlock)
        {
            if (snapshotCache is null)
                return ExecutionEngineLimits.Default;

            var index = GetPersistingIndex(persistingBlock, snapshotCache);
            return settings is not null && PolicyContract.IsHardforkEnabled(settings, snapshotCache, Hardfork.HF_Iara, index)
                ? ExecutionEngineLimits.Default
                : ExecutionEngineLimits.Default with
                {
                    MaxInvocationStackSize = MaxInvocationStackSizeBeforeIara,
                    ExceptionMessageFormat = ExceptionMessageFormat.Debug
                };
        }

        #region JumpTable

        private static JumpTable ComposeDefaultJumpTable()
        {
            var table = new JumpTable();

            table[OpCode.SYSCALL] = OnSysCall;
            table[OpCode.CALLT] = OnCallT;

            return table;
        }

        public static JumpTable ComposeNotHuyaoJumpTable()
        {
            var table = ComposeDefaultJumpTable();

            table[OpCode.CALLA] = CallA_BeforeHuyao;
            table[OpCode.EQUAL] = Equal_BeforeHuyao;
            table[OpCode.NOTEQUAL] = NotEqual_BeforeHuyao;

            // Before https://github.com/neo-project/neo-vm/pull/606
            table[OpCode.SETITEM] = SetItem_Before606;
            // Before https://github.com/neo-project/neo-vm/pull/575
            table[OpCode.ROLL] = Roll_Before575;

            return table;
        }

        private static void Roll_Before575(ExecutionEngine engine, Instruction instruction, ref RunStats runStats)
        {
            var stack = engine.CurrentContext!.EvaluationStack;
            if (stack.Count == 1 && stack.Peek().GetInteger().IsZero)
            {
                engine.Pop();
                return;
            }

            DefaultJumpTable.Roll(engine, instruction, ref runStats);
        }

        private static void SetItem_Before606(ExecutionEngine engine, Instruction instruction, ref RunStats _)
        {
            var value = engine.Pop();
            if (value is Struct s)
            {
                value = s.Clone(engine.Limits, out var _);
            }
            var key = engine.Pop<PrimitiveType>();
            var x = engine.Pop();
            switch (x)
            {
                case VMArray array:
                    {
                        var index = key.GetInteger();
                        if (index < 0 || index >= array.Count)
                        {
                            // Convert once: ExecuteThrow moves this same, already-counted reference.
                            StackItem message = FormattableString.Invariant($"The index of {nameof(VMArray)} is out of range, {index}/[0, {array.Count}).");
                            engine.ReferenceCounter.AddStackReference(message);
                            engine.JumpTable.ExecuteThrow(engine, message, out int _);
                            return;
                        }
                        var i = (int)index;
                        if (array.IsStackReferenced)
                            engine.ReferenceCounter.RemoveStackReference(array[i]);
                        array[i] = value;
                        if (array.IsStackReferenced)
                            engine.ReferenceCounter.AddStackReference(value);
                        break;
                    }
                case Map map:
                    {
                        if (map.IsStackReferenced)
                        {
                            if (map.TryGetValue(key, out var value1))
                            {
                                engine.ReferenceCounter.RemoveStackReference(value1);
                            }
                            else
                            {
                                engine.ReferenceCounter.AddStackReference(key);
                            }
                            engine.ReferenceCounter.AddStackReference(value);
                        }
                        map[key] = value;
                        break;
                    }
                case Buffer buffer:
                    {
                        var index = key.GetInteger();
                        if (index < 0 || index >= buffer.Size)
                        {
                            // Convert once: ExecuteThrow moves this same, already-counted reference.
                            StackItem message = FormattableString.Invariant($"The index of {nameof(Buffer)} is out of range, {index}/[0, {buffer.Size}).");
                            engine.ReferenceCounter.AddStackReference(message);
                            engine.JumpTable.ExecuteThrow(engine, message, out int _);
                            return;
                        }
                        if (value is not PrimitiveType p)
                            throw new InvalidOperationException($"Only primitive type values can be set in {nameof(Buffer)} in {instruction.OpCode}.");
                        var b = p.GetInteger();
                        if (b < sbyte.MinValue || b > byte.MaxValue)
                            throw new InvalidOperationException($"Overflow in {instruction.OpCode}, {b} is not a byte type.");
                        buffer.InnerBuffer.Span[(int)index] = (byte)b;
                        break;
                    }
                default:
                    throw new InvalidOperationException($"Invalid type for {instruction.OpCode}: {x.Type}");
            }
        }

        protected static void OnCallT(ExecutionEngine engine, Instruction instruction, ref RunStats _)
        {
            if (engine is ApplicationEngine app)
            {
                uint tokenId = instruction.TokenU16;

                app.IsStateless = false;
                app.ValidateCallFlags(CallFlags.ReadStates | CallFlags.AllowCall);
                ContractState? contract = app.CurrentContext!.GetState<ExecutionContextState>().Contract;
                if (contract is null || tokenId >= contract.Nef.Tokens.Length)
                    throw new InvalidOperationException();
                MethodToken token = contract.Nef.Tokens[tokenId];
                if (token.ParametersCount > app.CurrentContext.EvaluationStack.Count)
                    throw new InvalidOperationException();
                StackItem[] args = new StackItem[token.ParametersCount];
                for (int i = 0; i < token.ParametersCount; i++)
                    args[i] = app.Pop();
                app.CallContractInternal(token.Hash, token.Method, token.CallFlags, token.HasReturnValue, args, chargeCallFee: true);
            }
            else
            {
                throw new InvalidOperationException();
            }
        }

        protected static void OnSysCall(ExecutionEngine engine, Instruction instruction, ref RunStats _)
        {
            if (engine is ApplicationEngine app)
            {
                var interop = GetInteropDescriptor(instruction.TokenU32);
                if (app.IsStateless && !interop.IsStateless)
                    app.IsStateless = false;

                if (interop.Hardfork != null && !app.IsHardforkEnabled(interop.Hardfork.Value))
                {
                    // The syscall is not active

                    throw new KeyNotFoundException();
                }

                app.OnSysCall(interop);
                return;
            }
            throw new InvalidOperationException();
        }

        #endregion

        /// <summary>
        /// Adds GAS to <see cref="FeeConsumed"/> and checks if it has exceeded the maximum limit.
        /// </summary>
        /// <param name="gas">The amount of GAS to add, in datoshi (applyFactor=true) or picoGAS (applyFactor=false); internally this is tracked in femtoGAS.</param>
        /// <param name="applyFactor">Indicates whether to apply the fee factor to the gas argument.</param>
        protected internal void AddFee(BigInteger gas, bool applyFactor)
        {
            AddFemtoGas(gas * OpcodePriceMultiplier, applyFactor);
        }

        /// <summary>
        /// Adds GAS to <see cref="FeeConsumed"/> and checks if it has exceeded the maximum limit.
        /// </summary>
        /// <param name="gas">The amount of GAS, in the unit of femtoGAS, 1 femtoGAS = 1e-15 GAS, to be added.</param>
        /// <param name="applyFactor">Indicates whether to apply the fee factor to the gas argument.</param>
        protected internal void AddFemtoGas(BigInteger gas, bool applyFactor)
        {
            if (gas < 0) ThrowNegativeFee();

            if (applyFactor)
                gas *= FeeFactor;

            if (gas.GetBitLength() > 64)
                AddLargeFee(gas);
            else
                AddFemtoGas((ulong)gas);
        }

        private void AddFemtoGas(ulong gas)
        {
            if (gas >= ulong.MaxValue - _feeConsumed)
            {
                AddLargeFee(gas);
                return;
            }

            _feeConsumed += gas;
            if (_feeConsumed > _feeLimit || _gas < 0) ThrowInsufficientGas();
        }

        private void AddLargeFee(BigInteger gas)
        {
            // Only pre-Iara snapshots can have a budget above MaxGas.
            var previous = _feeConsumed;
            _feeConsumed = ulong.MaxValue;
            if (_gas <= MaxGas) ThrowInsufficientGas();

            if (_legacyFeeConsumed.IsZero)
                _legacyFeeConsumed = previous;
            _legacyFeeConsumed += gas;
            if (_legacyFeeConsumed > (BigInteger)_gas * FemtoGasPerDatoshi) ThrowInsufficientGas();
        }

        private static void ThrowNegativeFee() =>
            throw new InvalidOperationException("AddFemtoGas can't be negative.");

        private static void ThrowInsufficientGas() =>
            throw new InvalidOperationException("Insufficient GAS.");

        protected override void OnFault(Exception ex)
        {
            FaultException = ex;
            notifications = null;
            base.OnFault(ex);
        }

        internal void Throw(Exception ex)
        {
            OnFault(ex);
        }

        private ExecutionContext CallContractInternal(UInt160 contractHash, string method, CallFlags flags, bool hasReturnValue, StackItem[] args, bool chargeCallFee = false)
        {
            ContractState? contract = NativeContract.ContractManagement.GetContract(SnapshotCache, contractHash);
            if (chargeCallFee)
                AddContractCallFee(contract);
            if (contract is null) throw new InvalidOperationException($"Called Contract Does Not Exist: {contractHash}");
            ContractMethodDescriptor? md = contract.Manifest.Abi.GetMethod(method, args.Length);
            if (md is null) throw new InvalidOperationException($"Method \"{method}\" with {args.Length} parameter(s) doesn't exist in the contract {contractHash}.");
            return CallContractInternal(contract, md, flags, hasReturnValue, args);
        }

        private ExecutionContext CallContractInternal(ContractState contract, ContractMethodDescriptor method, CallFlags flags, bool hasReturnValue, IReadOnlyList<StackItem> args, ExecutionContextCallType callType = ExecutionContextCallType.None)
        {
            if (NativeContract.Policy.IsBlocked(SnapshotCache, contract.Hash))
                throw new InvalidOperationException($"The contract {contract.Hash} has been blocked.");

            ExecutionContext currentContext = CurrentContext!;
            ExecutionContextState state = currentContext.GetState<ExecutionContextState>();
            if (method.Safe)
            {
                flags &= ~(CallFlags.WriteStates | CallFlags.AllowNotify);
            }
            else
            {
                // use executing contract state to avoid possible contract update/destroy side-effects, ref. https://github.com/neo-project/neo/pull/3290.
                if (state.Contract?.CanCall(contract, method.Name) == false)
                    throw new InvalidOperationException($"Cannot Call Method {method.Name} Of Contract {contract.Hash} From Contract {CurrentScriptHash}");
            }

            if (invocationCounter.TryGetValue(contract.Hash, out var counter))
            {
                invocationCounter[contract.Hash] = counter + 1;
            }
            else
            {
                invocationCounter[contract.Hash] = 1;
            }

            CallFlags callingFlags = state.CallFlags;

            if (args.Count != method.Parameters.Length) throw new InvalidOperationException($"Method {method} Expects {method.Parameters.Length} Arguments But Receives {args.Count} Arguments");
            if (hasReturnValue ^ (method.ReturnType != ContractParameterType.Void)) throw new InvalidOperationException("The return value type does not match.");

            var contextNew = LoadContract(contract, method, flags & callingFlags);
            state = contextNew.GetState<ExecutionContextState>();
            state.CallingContext = currentContext;
            state.CallType |= callType;
            for (int i = args.Count - 1; i >= 0; i--)
                contextNew.EvaluationStack.Push(args[i]);

            return contextNew;
        }

        internal ContractTask CallFromNativeContractAsync(UInt160 callingScriptHash, UInt160 hash, string method, params StackItem[] args)
        {
            Diagnostic?.CallFromNative(hash, method, args);
            var contextNew = CallContractInternal(hash, method, CallFlags.All, false, args);
            var state = contextNew.GetState<ExecutionContextState>();
            state.NativeCallingScriptHash = callingScriptHash;
            ContractTask task = new();
            (contractTasks ??= []).Add(contextNew, task.GetAwaiter());
            return task;
        }

        internal ContractTask<T> CallFromNativeContractAsync<T>(UInt160 callingScriptHash, UInt160 hash, string method, params StackItem[] args)
        {
            Diagnostic?.CallFromNative(hash, method, args);
            var contextNew = CallContractInternal(hash, method, CallFlags.All, true, args);
            var state = contextNew.GetState<ExecutionContextState>();
            state.NativeCallingScriptHash = callingScriptHash;
            ContractTask<T> task = new();
            (contractTasks ??= []).Add(contextNew, task.GetAwaiter());
            return task;
        }

        protected override void ContextUnloaded(ExecutionContext context)
        {
            base.ContextUnloaded(context);
            if (!ReferenceEquals(context.Script, CurrentContext?.Script))
            {
                ExecutionContextState state = context.GetState<ExecutionContextState>();
                if (UncaughtException is null)
                {
                    state.SnapshotCache?.Commit();
                    if (CurrentContext != null)
                    {
                        ExecutionContextState contextState = CurrentContext.GetState<ExecutionContextState>();
                        contextState.NotificationCount += state.NotificationCount;
                        if (state.CallType.HasFlag(ExecutionContextCallType.Dynamic))
                        {
                            if (context.EvaluationStack.Count == 0)
                                Push(StackItem.Null);
                            else if (context.EvaluationStack.Count > 1)
                                throw new NotSupportedException("Multiple return values are not allowed in cross-contract calls.");
                        }
                    }
                }
                else
                {
                    if (state.NotificationCount > 0)
                        notifications!.RemoveRange(notifications.Count - state.NotificationCount, state.NotificationCount);
                }
            }
            Diagnostic?.ContextUnloaded(context);
            if (contractTasks is not null && contractTasks.Remove(context, out var awaiter))
            {
                if (UncaughtException is not null)
                    throw new VMUnhandledException(UncaughtException);
                awaiter.SetResult(this);
            }
        }

        /// <summary>
        /// Use the loaded <see cref="IApplicationEngineProvider"/> to create a new instance of the <see cref="ApplicationEngine"/> class.
        /// If no <see cref="IApplicationEngineProvider"/> is loaded, the constructor of <see cref="ApplicationEngine"/> will be called.
        /// </summary>
        /// <param name="trigger">The trigger of the execution.</param>
        /// <param name="container">The container of the script.</param>
        /// <param name="snapshot">The snapshot used by the engine during execution.</param>
        /// <param name="persistingBlock">
        /// The block being persisted.
        /// It should be <see langword="null"/> if the <paramref name="trigger"/> is <see cref="TriggerType.Verification"/>.
        /// </param>
        /// <param name="settings">The <see cref="Neo.ProtocolSettings"/> used by the engine.</param>
        /// <param name="gas">
        /// The maximum gas used in this execution, in the unit of datoshi.
        /// The execution will fail when the gas is exhausted.
        /// </param>
        /// <param name="diagnostic">The diagnostic to be used by the <see cref="ApplicationEngine"/>.</param>
        /// <returns>The engine instance created.</returns>
        public static ApplicationEngine Create(TriggerType trigger, IVerifiable? container, DataCache snapshot, Block? persistingBlock = null, ProtocolSettings? settings = null, long gas = TestModeGas, IDiagnostic? diagnostic = null)
        {
            var index = GetPersistingIndex(persistingBlock, snapshot);
            settings ??= ProtocolSettings.Default;
            // Adjust jump table according persistingBlock

            JumpTable jumpTable;

            if (settings.IsHardforkEnabled(Hardfork.HF_Huyao, index))
            {
                jumpTable = DefaultJumpTable;
            }
            else
            {
                jumpTable = NotHuyaoJumpTable;
            }

            var engine = Provider?.Create(trigger, container, snapshot, persistingBlock, settings, gas, diagnostic, jumpTable)
                  ?? new ApplicationEngine(trigger, container, snapshot, persistingBlock, settings, gas, diagnostic, jumpTable);

            InstanceHandler?.Invoke(engine);
            return engine;
        }

        public override void LoadContext(ExecutionContext context)
        {
            // Set default execution context state
            var state = context.GetState<ExecutionContextState>();
            if (state.Contract is not null)
                IsStateless = false;
            state.ScriptHash ??= context.Script.ToScriptHash();
            invocationCounter.TryAdd(state.ScriptHash, 1);
            base.LoadContext(context);
            Diagnostic?.ContextLoaded(context);
        }

        /// <summary>
        /// Loads a deployed contract to the invocation stack. If the _initialize method is found on the contract, loads it as well.
        /// </summary>
        /// <param name="contract">The contract to be loaded.</param>
        /// <param name="method">The method of the contract to be called.</param>
        /// <param name="callFlags">The <see cref="CallFlags"/> used to call the method.</param>
        /// <returns>The loaded context.</returns>
        public ExecutionContext LoadContract(ContractState contract, ContractMethodDescriptor method, CallFlags callFlags)
        {
            ExecutionContext context = LoadScript(contract.Script,
                rvcount: method.ReturnType == ContractParameterType.Void ? 0 : 1,
                initialPosition: method.Offset,
                configureState: p =>
                {
                    p.CallFlags = callFlags;
                    p.ScriptHash = contract.Hash;
                    p.Contract = new ContractState
                    {
                        Id = contract.Id,
                        UpdateCounter = contract.UpdateCounter,
                        Hash = contract.Hash,
                        Nef = contract.Nef,
                        Manifest = contract.Manifest
                    };
                    if (contract.Id < 0)
                        p.CallType |= ExecutionContextCallType.NativeContract;
                });

            // Call initialization
            var init = contract.Manifest.Abi.GetMethod(ContractBasicMethod.Initialize, ContractBasicMethod.InitializePCount);
            if (init is not null)
            {
                LoadContext(context.Clone(init.Offset));
            }

            return context;
        }

        /// <summary>
        /// Loads a script to the invocation stack.
        /// </summary>
        /// <param name="script">The script to be loaded.</param>
        /// <param name="rvcount">The number of return values of the script.</param>
        /// <param name="initialPosition">The initial position of the instruction pointer.</param>
        /// <param name="configureState">The action used to configure the state of the loaded context.</param>
        /// <returns>The loaded context.</returns>
        public ExecutionContext LoadScript(Script script, int rvcount = -1, int initialPosition = 0, Action<ExecutionContextState>? configureState = null)
        {
            // Create and configure context
            ExecutionContext context = CreateContext(script, rvcount, initialPosition);
            ExecutionContextState state = context.GetState<ExecutionContextState>();
            state.SnapshotCache = SnapshotCache?.CloneCache();
            configureState?.Invoke(state);

            // Load context
            LoadContext(context);
            return context;
        }

        /// <summary>
        /// Converts an <see cref="object"/> to a <see cref="StackItem"/> that used in the virtual machine.
        /// </summary>
        /// <param name="value">The <see cref="object"/> to convert.</param>
        /// <returns>The converted <see cref="StackItem"/>.</returns>
        protected internal StackItem Convert(object? value)
        {
            if (value is IDisposable disposable) Disposables.Add(disposable);
            return value switch
            {
                null => StackItem.Null,
                bool b => b,
                sbyte i => i,
                byte i => (BigInteger)i,
                short i => i,
                ushort i => (BigInteger)i,
                int i => i,
                uint i => i,
                long i => i,
                ulong i => i,
                Enum e => Convert(System.Convert.ChangeType(e, e.GetTypeCode())),
                byte[] data => data,
                ReadOnlyMemory<byte> m => m,
                string s => s,
                BigInteger i => i,
                JObject o => o.ToByteArray(false),
                IInteroperable interoperable => interoperable.ToStackItem(),
                ISerializable i => i.ToArray(),
                StackItem item => item,
                (object a, object b) => new Struct() { Convert(a), Convert(b) },
                Array array => new VMArray(array.OfType<object>().Select(p => Convert(p))),
                _ => StackItem.FromInterface(value)
            };
        }

        /// <summary>
        /// Converts a <see cref="StackItem"/> to an <see cref="object"/> that to be used as an argument of an interoperable service or native contract.
        /// </summary>
        /// <param name="item">The <see cref="StackItem"/> to convert.</param>
        /// <param name="descriptor">The descriptor of the parameter.</param>
        /// <returns>The converted <see cref="object"/>.</returns>
        protected internal object? Convert(StackItem item, InteropParameterDescriptor descriptor)
        {
            if (item.IsNull && !descriptor.IsNullable && descriptor.Type != typeof(StackItem))
                throw new InvalidOperationException($"The argument `{descriptor.Name}` can't be null.");
            descriptor.Validate(item);
            if (descriptor.IsArray)
            {
                Array av;
                if (item is VMArray array)
                {
                    av = Array.CreateInstance(descriptor.Type.GetElementType()!, array.Count);
                    for (int i = 0; i < av.Length; i++)
                    {
                        if (array[i].IsNull && !descriptor.IsElementNullable)
                            throw new InvalidOperationException($"The element of `{descriptor.Name}` can't be null.");
                        av.SetValue(descriptor.Converter(array[i]), i);
                    }
                }
                else
                {
                    int count = (int)item.GetInteger();
                    if (count > Limits.MaxStackSize) throw new InvalidOperationException();
                    av = Array.CreateInstance(descriptor.Type.GetElementType()!, count);
                    for (int i = 0; i < av.Length; i++)
                    {
                        StackItem popped = Pop();
                        if (popped.IsNull && !descriptor.IsElementNullable)
                            throw new InvalidOperationException($"The element of `{descriptor.Name}` can't be null.");
                        av.SetValue(descriptor.Converter(popped), i);
                    }
                }
                return av;
            }
            else
            {
                object? value = descriptor.Converter(item);
                if (descriptor.IsEnum)
                    value = Enum.ToObject(descriptor.Type, value!);
                else if (descriptor.IsInterface)
                    value = ((InteropInterface?)value)?.GetInterface<object>();
                return value;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Diagnostic?.Disposed();
                if (disposables != null)
                {
                    foreach (var disposable in disposables)
                        disposable.Dispose();
                    disposables = null;
                }
            }
            base.Dispose(disposing);
        }

        /// <summary>
        /// Determines whether the <see cref="CallFlags"/> of the current context meets the specified requirements.
        /// </summary>
        /// <param name="requiredCallFlags">The requirements to check.</param>
        internal protected void ValidateCallFlags(CallFlags requiredCallFlags)
        {
            ExecutionContextState state = CurrentContext!.GetState<ExecutionContextState>();
            if (!state.CallFlags.HasFlag(requiredCallFlags))
                throw new InvalidOperationException($"Cannot call this SYSCALL with the flag {state.CallFlags}.");
        }

        /// <summary>
        /// Invokes the specified interoperable service.
        /// </summary>
        /// <param name="descriptor">The descriptor of the interoperable service.</param>
        protected virtual void OnSysCall(InteropDescriptor descriptor)
        {
            ValidateCallFlags(descriptor.RequiredCallFlags);
            AddFemtoGas(GetSysCallPrice(descriptor), false);

            int count = descriptor.Parameters.Count;
            object?[] parameters;
            if (count == 0)
            {
                parameters = [];
            }
            else
            {
                parameters = new object?[count];
                for (int i = 0; i < parameters.Length; i++)
                    parameters[i] = Convert(Pop(), descriptor.Parameters[i]);
            }

            object? returnValue = descriptor.Handler.Invoke(this, parameters);
            if (descriptor.Handler.ReturnType != typeof(void))
                Push(Convert(returnValue));
        }

        /// <summary>
        /// Gets the fixed price of the specified interoperable service. It's taken from the latest
        /// enabled <see cref="InteropDescriptor.Prices"/> entry.
        /// </summary>
        /// <param name="descriptor">The descriptor of the interoperable service.</param>
        /// <returns>The price in the unit of femtoGAS.</returns>
        private BigInteger GetSysCallPrice(InteropDescriptor descriptor)
        {
            return descriptor.GetPrice(this) * _execFeeFactor;
        }

        protected override void PreExecuteInstruction(Instruction instruction)
        {
            Diagnostic?.PreExecuteInstruction(instruction);
            _preExecuteInstruction?.Invoke(instruction);
        }

        protected override void PostExecuteInstruction(Instruction? instruction, RunStats priceArgs)
        {
            base.PostExecuteInstruction(instruction, priceArgs);
            Diagnostic?.PostExecuteInstruction(instruction ?? Instruction.RET);
            _postExecuteInstruction?.Invoke(instruction, priceArgs);
        }

        private static Block CreateDummyBlock(IReadOnlyStore snapshot, ProtocolSettings settings)
        {
            UInt256 hash = NativeContract.Ledger.CurrentHash(snapshot);
            Header currentHeader = NativeContract.Ledger.GetHeader(snapshot, hash)!;
            return new Block
            {
                Header = new Header
                {
                    Version = 0,
                    PrevHash = hash,
                    MerkleRoot = new UInt256(),
                    Timestamp = currentHeader.Timestamp + (uint)snapshot.GetTimePerBlock(settings).TotalMilliseconds,
                    Index = currentHeader.Index + 1,
                    NextConsensus = currentHeader.NextConsensus,
                    Witness = Witness.Empty,
                },
                Transactions = [],
            };
        }

        protected static InteropDescriptor Register(string name, string handler, long fixedPrice, CallFlags requiredCallFlags, Hardfork? hardfork = null)
            => Register(name, handler, fixedPrice, requiredCallFlags, stateLess: false, hardfork);

        private static InteropDescriptor Register(string name, string handler, long fixedPrice, CallFlags requiredCallFlags, bool stateLess, Hardfork? hardfork = null)
        {
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            MemberInfo member = (MemberInfo?)typeof(ApplicationEngine).GetMethod(handler, flags)
                ?? typeof(ApplicationEngine).GetProperty(handler, flags)
                ?? throw new ArgumentException($"Handler {handler} is not found.", nameof(handler));
            var method = member as MethodInfo ?? ((PropertyInfo)member).GetMethod
                ?? throw new ArgumentException($"Handler {handler} has no getter.", nameof(handler));
            var attributes = member.GetCustomAttributes<InteropPriceAttribute>();
            if (attributes.Select(p => p.Since).Distinct().Count() != attributes.Count())
                throw new ArgumentException($"Handler {handler} has several prices for the same hardfork.", nameof(handler));
            var prices = attributes
                .OrderByDescending(p => p.Since)
                .Select(p => new KeyValuePair<Hardfork?, long>(p.Since, p.Coefficient))
                .Append(new KeyValuePair<Hardfork?, long>(null, fixedPrice * OpcodePriceMultiplier)) // the fixed price is in the unit of 1e-8 GAS, scale it to 1e-11 GAS
                .ToArray();
            var descriptor = new InteropDescriptor()
            {
                Name = name,
                Handler = method,
                Hardfork = hardfork,
                Prices = prices,
                RequiredCallFlags = requiredCallFlags,
                IsStateless = stateLess && (requiredCallFlags & CallFlags.States) == 0
            };
            services ??= [];
            services.Add(descriptor.Hash, descriptor);
            return descriptor;
        }

        /// <summary>
        /// Get Interop Descriptor
        /// </summary>
        /// <param name="methodHash">Method Hash</param>
        /// <returns>InteropDescriptor</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static InteropDescriptor GetInteropDescriptor(uint methodHash)
        {
            return services![methodHash];
        }

        /// <summary>
        /// Creates a new instance of the <see cref="ApplicationEngine"/> class, and use it to run the specified script.
        /// </summary>
        /// <param name="script">The script to be executed.</param>
        /// <param name="snapshot">The snapshot used by the engine during execution.</param>
        /// <param name="container">The container of the script.</param>
        /// <param name="persistingBlock">The block being persisted.</param>
        /// <param name="settings">The <see cref="Neo.ProtocolSettings"/> used by the engine.</param>
        /// <param name="offset">The initial position of the instruction pointer.</param>
        /// <param name="gas">The maximum gas, in the unit of datoshi, used in this execution. The execution will fail when the gas is exhausted.</param>
        /// <param name="diagnostic">The diagnostic to be used by the <see cref="ApplicationEngine"/>.</param>
        /// <returns>The engine instance created.</returns>
        public static ApplicationEngine Run(ReadOnlyMemory<byte> script, DataCache snapshot, IVerifiable? container = null, Block? persistingBlock = null, ProtocolSettings? settings = null, int offset = 0, long gas = TestModeGas, IDiagnostic? diagnostic = null)
        {
            persistingBlock ??= CreateDummyBlock(snapshot, settings ?? ProtocolSettings.Default);
            ApplicationEngine engine = Create(TriggerType.Application, container, snapshot, persistingBlock, settings, gas, diagnostic);
            engine.LoadScript(script, initialPosition: offset);
            engine.Execute();
            return engine;
        }

        public T? GetState<T>() where T : notnull
        {
            if (states is null) return default;
            if (!states.TryGetValue(typeof(T), out object? state)) return default;
            return (T)state;
        }

        public T GetState<T>(Func<T> factory) where T : notnull
        {
            if (states is null)
            {
                T state = factory();
                SetState(state);
                return state;
            }
            else
            {
                if (!states.TryGetValue(typeof(T), out object? state))
                {
                    state = factory();
                    SetState(state);
                }
                return (T)state;
            }
        }

        public void SetState<T>(T state) where T : notnull
        {
            states ??= new Dictionary<Type, object>();
            states[typeof(T)] = state;
        }

        private bool IsHardforkEnabled(Hardfork hardfork, bool enabledWithoutSnapshot)
            => originalSnapshotCache is null ? enabledWithoutSnapshot : IsHardforkEnabled(hardfork);

        public bool IsHardforkEnabled(Hardfork hardfork)
        {
            if (ProtocolSettings == null)
                return false;

            return _hardforkChecks.GetOrAdd(this, hardfork);
        }

        /// <summary>
        /// Retrieves index of the persisting block. It's based on the <see cref="PersistingBlock"/> (if set),
        /// otherwise on the increment of native Ledger's current index (if <see cref="SnapshotCache"/> is set),
        /// otherwise 0.
        /// </summary>
        /// <returns>Index of the persisting block.</returns>
        public uint GetPersistingIndex()
        {
            return GetPersistingIndex(PersistingBlock, SnapshotCache);
        }

        /// <summary>
        /// Retrieves index of the persisting block from the given argument (if provided),
        /// otherwise from the native Ledger's contract (if <see cref="SnapshotCache"/> is set),
        /// otherwise 0.
        /// </summary>
        /// <returns>Index of the persisting block.</returns>
        public static uint GetPersistingIndex(Block? persistingBlock, DataCache? snapshot)
        {
            return persistingBlock?.Index ?? (snapshot is null ? 0 : NativeContract.Ledger.CurrentIndex(snapshot) + 1 /* Ledger.CurrentIndex returns already persisted block, hence use +1 to define _persisting_ block index */);
        }
    }
}
