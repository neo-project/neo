// Copyright (C) 2015-2026 The Neo Project.
//
// NativeContract.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography.ECC;
using Neo.Persistence;
using Neo.SmartContract.Manifest;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.SmartContract.Native
{
    /// <summary>
    /// The base class of all native contracts.
    /// </summary>
    public abstract class NativeContract
    {
        // Every native method has the same entry point. Derive the dispatch offset
        // and stride from the exact instructions used to build the NEF.
        private static class MethodStub
        {
            internal static readonly int SyscallOffset;
            internal static readonly byte[] Code;

            static MethodStub()
            {
                using var builder = new ScriptBuilder();
                builder.EmitPush(0); // version
                SyscallOffset = builder.Length;
                builder.EmitSysCall(ApplicationEngine.System_Contract_CallNative);
                builder.Emit(OpCode.RET);
                Code = builder.ToArray();
            }
        }

        private class NativeContractsCache
        {
            // The outer key is the native contract ID. Each inner dictionary maps the byte offset
            // of a System.Contract.CallNative SYSCALL in that contract's script to its method metadata.
            private readonly Dictionary<int, Dictionary<int, ContractMethodMetadata>> _methods = new();

            public Dictionary<int, ContractMethodMetadata> GetAllowedMethods(NativeContract native, ApplicationEngine engine)
            {
                if (_methods.TryGetValue(native.Id, out var methods)) return methods;

                methods = native.GetAllowedMethods(PolicyContract.IsHardforkEnabled, engine.ProtocolSettings, engine.SnapshotCache, engine.GetPersistingIndex());
                _methods[native.Id] = methods;
                return methods;
            }
        }

        public delegate bool IsHardforkEnabledDelegate(ProtocolSettings settings, IReadOnlyStore snapshot, Hardfork hf, uint blockHeight);
        private static readonly List<NativeContract> s_contractsList = [];
        private static readonly Dictionary<UInt160, NativeContract> s_contractsDictionary = new();
        private readonly ImmutableHashSet<Hardfork> _usedHardforks;
        private readonly ReadOnlyCollection<ContractMethodMetadata> _methodDescriptors;
        private readonly ReadOnlyCollection<ContractEventAttribute> _eventsDescriptors;
        private static int idCounter = 0;

        #region Named Native Contracts

        /// <summary>
        /// Gets the instance of the <see cref="Native.ContractManagement"/> class.
        /// </summary>
        public static ContractManagement ContractManagement { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="Native.StdLib"/> class.
        /// </summary>
        public static StdLib StdLib { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="Native.CryptoLib"/> class.
        /// </summary>
        public static CryptoLib CryptoLib { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="LedgerContract"/> class.
        /// </summary>
        public static LedgerContract Ledger { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="NeoToken"/> class.
        /// </summary>
        public static NeoToken NEO { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="GasToken"/> class.
        /// </summary>
        public static GasToken GAS { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="PolicyContract"/> class.
        /// </summary>
        public static PolicyContract Policy { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="Native.RoleManagement"/> class.
        /// </summary>
        public static RoleManagement RoleManagement { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="OracleContract"/> class.
        /// </summary>
        public static OracleContract Oracle { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="Notary"/> class.
        /// </summary>
        public static Notary Notary { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="Treasury"/> class.
        /// </summary>
        public static Treasury Treasury { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="TemporaryStorage"/> class.
        /// </summary>
        public static TemporaryStorage TemporaryStorage { get; } = new();

        /// <summary>
        /// Gets the instance of the <see cref="Native.SmartAccount"/> class.
        /// </summary>
        public static SmartAccount SmartAccount { get; } = new();

        #endregion

        /// <summary>
        /// Gets all native contracts.
        /// </summary>
        public static IReadOnlyCollection<NativeContract> Contracts { get; } = s_contractsList;

        /// <summary>
        /// The name of the native contract.
        /// </summary>
        public string Name => GetType().Name;

        /// <summary>
        /// Since Hardfork has to start having access to the native contract.
        /// </summary>
        public Hardfork? ActiveIn => Activations.FirstOrDefault();

        /// <summary>
        /// The set of hardforks that contract should be updated at, except the ActiveIn
        /// the first entry is the hardfork when the contract will be activated.
        /// </summary>
        public virtual ImmutableHashSet<Hardfork?> Activations { get; } = [];

        /// <summary>
        /// The hash of the native contract.
        /// </summary>
        public UInt160 Hash { get; }

        /// <summary>
        /// The id of the native contract.
        /// </summary>
        public int Id { get; } = --idCounter;

        /// <summary>
        /// Initializes a new instance of the <see cref="NativeContract"/> class.
        /// </summary>
        protected NativeContract()
        {
            Hash = Helper.GetContractHash(UInt160.Zero, 0, Name);

            // Reflection to get the methods

            List<ContractMethodMetadata> listMethods = [];
            foreach (var member in GetType().GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
            {
                foreach (var attribute in member.GetCustomAttributes<ContractMethodAttribute>())
                {
                    listMethods.Add(new ContractMethodMetadata(member, attribute));
                }
            }
            _methodDescriptors = listMethods.OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Parameters.Length).ToList().AsReadOnly();

            // Reflection to get the events
            _eventsDescriptors =
                GetType().GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, Array.Empty<Type>(), null)!.
                GetCustomAttributes<ContractEventAttribute>().
                // Take into account not only the contract constructor, but also the base type constructor for proper FungibleToken events handling.
                Concat(GetType().BaseType?.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, Array.Empty<Type>(), null)!.
                GetCustomAttributes<ContractEventAttribute>() ?? []).
                OrderBy(p => p.Order).ToList().AsReadOnly();

            // Calculate the initializations forks
            _usedHardforks =
                _methodDescriptors.Select(u => u.ActiveIn)
                    .Concat(_methodDescriptors.Select(u => u.DeprecatedIn))
                    .Concat(_eventsDescriptors.Select(u => u.DeprecatedIn))
                    .Concat(_eventsDescriptors.Select(u => u.ActiveIn))
                    .Concat(Activations)
                    .Where(u => u.HasValue)
                    .Select(u => u!.Value)
                    .OrderBy(u => (byte)u)
                    .Cast<Hardfork>().ToImmutableHashSet();
            s_contractsList.Add(this);
            s_contractsDictionary.Add(Hash, this);
        }

        private Dictionary<int, ContractMethodMetadata> GetAllowedMethods(IsHardforkEnabledDelegate hfChecker,
            ProtocolSettings settings, IReadOnlyStore snapshot, uint blockHeight)
        {
            Dictionary<int, ContractMethodMetadata> methods = new(_methodDescriptors.Count);
            int offset = MethodStub.SyscallOffset;
            foreach (var method in _methodDescriptors)
            {
                if (!IsActive(method, hfChecker, settings, snapshot, blockHeight)) continue;
                methods.Add(offset, method);
                offset += MethodStub.Code.Length;
            }
            return methods;
        }

        /// <summary>
        /// The <see cref="ContractState"/> of the native contract, including on-chain Policy hardforks.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ContractState GetContractState(ProtocolSettings settings, IReadOnlyStore snapshot, uint blockHeight)
            => GetContractState(PolicyContract.IsHardforkEnabled, settings, snapshot, blockHeight);

        internal static bool IsActive(IHardforkActivable u, IsHardforkEnabledDelegate hfChecker, ProtocolSettings settings, IReadOnlyStore snapshot, uint blockHeight)
        {
            // Method/event is active iff ActiveIn hardfork IS active AND DeprecatedIn hardfork IS NOT active.
            return (u.ActiveIn is null || hfChecker(settings, snapshot, u.ActiveIn.Value, blockHeight)) && (u.DeprecatedIn is null || !hfChecker(settings, snapshot, u.DeprecatedIn.Value, blockHeight));
        }

        /// <summary>
        /// The <see cref="ContractState"/> of the native contract.
        /// </summary>
        /// <param name="hfChecker">Hardfork checker</param>
        /// <param name="settings">The <see cref="ProtocolSettings"/> where the Hardforks are configured.</param>
        /// <param name="snapshot">Store used for on-chain Policy hardfork heights.</param>
        /// <param name="blockHeight">Block height. Used to check hardforks and active methods.</param>
        /// <returns>The <see cref="ContractState"/>.</returns>
        public ContractState GetContractState(IsHardforkEnabledDelegate hfChecker, ProtocolSettings settings, IReadOnlyStore snapshot, uint blockHeight)
        {
            // Get allowed methods and nef script
            var allowedMethods = GetAllowedMethods(hfChecker, settings, snapshot, blockHeight);

            using var builder = new ScriptBuilder();
            foreach (var (offset, method) in allowedMethods)
            {
                method.Descriptor.Offset = offset - MethodStub.SyscallOffset;
                builder.EmitRaw(MethodStub.Code);
            }

            // Compose nef file
            var nef = new NefFile()
            {
                Compiler = "neo-core-v3.0",
                Source = string.Empty,
                Tokens = [],
                // We generate these fixed stubs ourselves, so we can skip strict validation.
                // Decode instructions on demand because the NEF does not persist the instruction cache.
                Script = new Script(builder.ToArray())
            };
            nef.CheckSum = NefFile.ComputeChecksum(nef);

            // Compose manifest
            var manifest = new ContractManifest()
            {
                Name = Name,
                Groups = [],
                SupportedStandards = [],
                Abi = new ContractAbi
                {
                    Events = _eventsDescriptors
                        .Where(u => IsActive(u, hfChecker, settings, snapshot, blockHeight))
                        .Select(p => p.Descriptor).ToArray(),
                    Methods = allowedMethods.Values
                        .Select(p => p.Descriptor).ToArray()
                },
                Permissions = [ContractPermission.DefaultPermission],
                Trusts = WildcardContainer<ContractPermissionDescriptor>.Create(),
                Extra = null
            };

            OnManifestCompose(hfChecker, settings, snapshot, blockHeight, manifest);

            // Return ContractState
            return new ContractState
            {
                Id = Id,
                Nef = nef,
                Hash = Hash,
                Manifest = manifest
            };
        }

        protected virtual void OnManifestCompose(IsHardforkEnabledDelegate hfChecker, ProtocolSettings settings, IReadOnlyStore snapshot, uint blockHeight, ContractManifest manifest) { }

        /// <summary>
        /// It is the initialize block
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> where the Hardforks are configured.</param>
        /// <param name="snapshot">Store used for on-chain Policy hardfork heights.</param>
        /// <param name="index">Block index</param>
        /// <param name="hardforks">Active hardforks</param>
        /// <returns>True if the native contract must be initialized</returns>
        internal bool IsInitializeBlock(ProtocolSettings settings, IReadOnlyStore snapshot, uint index, [NotNullWhen(true)] out Hardfork[]? hardforks)
        {
            var hfs = new List<Hardfork>();

            // If is in the hardfork height, add them to return array
            foreach (var hf in _usedHardforks)
            {
                // Height comes from Policy when stored (A–H after Huyao), else ProtocolSettings.
                if (PolicyContract.TryGetActivationHeight(settings, snapshot, hf, index, out var activeIn) && activeIn == index)
                    hfs.Add(hf);
            }

            // Return all initialize hardforks
            if (hfs.Count > 0)
            {
                hardforks = hfs.ToArray();
                return true;
            }

            // If is not configured, the Genesis is an initialization block.
            if (index == 0 && ActiveIn is null)
            {
                hardforks = hfs.ToArray();
                return true;
            }

            // Initialized not required
            hardforks = null;
            return false;
        }

        /// <summary>
        /// Is the native contract active, consulting on-chain Policy hardforks when needed.
        /// A hardfork omitted from <paramref name="settings"/> stays inactive, matching <see cref="IsInitializeBlock"/>.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> where the Hardforks are configured.</param>
        /// <param name="snapshot">Store used for Policy hardfork heights.</param>
        /// <param name="blockHeight">Block height</param>
        /// <returns>True if the native contract is active</returns>
        public bool IsActive(ProtocolSettings settings, IReadOnlyStore snapshot, uint blockHeight)
        {
            if (ActiveIn is null) return true;

            return PolicyContract.IsHardforkEnabled(settings, snapshot, ActiveIn.Value, blockHeight);
        }

        /// <summary>
        /// Checks whether the committee has witnessed the current transaction.
        /// </summary>
        /// <param name="engine">The <see cref="ApplicationEngine"/> that is executing the contract.</param>
        /// <returns><see langword="true"/> if the committee has witnessed the current transaction; otherwise, <see langword="false"/>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected static bool CheckCommittee(ApplicationEngine engine)
        {
            var committeeMultiSigAddr = NEO.GetCommitteeAddress(engine.SnapshotCache);
            return engine.CheckWitnessInternal(committeeMultiSigAddr);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected static void AssertCommittee(ApplicationEngine engine)
        {
            if (!CheckCommittee(engine))
                throw new InvalidOperationException("Invalid committee signature. It should be a multisig(len(committee) - (len(committee) - 1) / 2)).");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected static UInt160 AssertAlmostFullCommittee(ApplicationEngine engine)
        {
            // Signed by maximum of (half committee + 1) and (committee - 2)

            UInt160 committeeMultiSigAddr;
            var committees = NativeContract.NEO.GetCommittee(engine.SnapshotCache);

            // Min must be almost the committee address
            var min = Math.Max(1, committees.Length - (committees.Length - 1) / 2);
            committeeMultiSigAddr = Contract.CreateMultiSigRedeemScript(Math.Max(min, committees.Length - 2), committees).ToScriptHash();

            if (!engine.CheckWitnessInternal(committeeMultiSigAddr))
                throw new InvalidOperationException("Invalid committee signature. It should be a multisig(max(1,len(committee) - 2))).");

            return committeeMultiSigAddr;
        }

        #region Storage keys

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix) => StorageKey.Create(Id, prefix);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, byte data) => StorageKey.Create(Id, prefix, data);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, int bigEndianKey) => StorageKey.Create(Id, prefix, bigEndianKey);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, uint bigEndianKey) => StorageKey.Create(Id, prefix, bigEndianKey);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, long bigEndianKey) => StorageKey.Create(Id, prefix, bigEndianKey);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, ulong bigEndianKey) => StorageKey.Create(Id, prefix, bigEndianKey);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, ReadOnlySpan<byte> content) => StorageKey.Create(Id, prefix, content);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, UInt160 hash) => StorageKey.Create(Id, prefix, hash);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, UInt256 hash) => StorageKey.Create(Id, prefix, hash);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, ECPoint pubKey) => StorageKey.Create(Id, prefix, pubKey);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private protected StorageKey CreateStorageKey(byte prefix, UInt256 hash, UInt160 signer) => StorageKey.Create(Id, prefix, hash, signer);

        #endregion

        /// <summary>
        /// Gets the native contract with the specified hash.
        /// </summary>
        /// <param name="hash">The hash of the native contract.</param>
        /// <returns>The native contract with the specified hash.</returns>
        public static NativeContract? GetContract(UInt160 hash)
        {
            s_contractsDictionary.TryGetValue(hash, out var contract);
            return contract;
        }

        internal Dictionary<int, ContractMethodMetadata> GetContractMethods(ApplicationEngine engine)
        {
            var nativeContracts = engine.GetState(() => new NativeContractsCache());
            return nativeContracts.GetAllowedMethods(this, engine);
        }

        internal async void Invoke(ApplicationEngine engine, byte version)
        {
            try
            {
                if (version != 0)
                    throw new InvalidOperationException($"The native contract of version {version} is not active.");
                // Get native contracts invocation cache
                var currentAllowedMethods = GetContractMethods(engine);
                // Check if the method is allowed
                var context = engine.CurrentContext!;
                var method = currentAllowedMethods[context.InstructionPointer];
                if (method.ActiveIn is not null && !engine.IsHardforkEnabled(method.ActiveIn.Value))
                    throw new InvalidOperationException($"Cannot call this method before hardfork {method.ActiveIn}.");
                if (method.DeprecatedIn is not null && engine.IsHardforkEnabled(method.DeprecatedIn.Value))
                    throw new InvalidOperationException($"Cannot call this method after hardfork {method.DeprecatedIn}.");
                var state = context.GetState<ExecutionContextState>();
                if (!state.CallFlags.HasFlag(method.RequiredCallFlags))
                    throw new InvalidOperationException($"Cannot call this method with the flag {state.CallFlags}.");
                // In the unit of picoGAS, 1 picoGAS = 1e-12 GAS
                engine.AddFee(
                    (method.CpuFee * engine.ExecFeePicoFactor) +
                    (method.StorageFee * engine.StoragePrice * ApplicationEngine.FeeFactor), false);
                if (method.CommitteeOnly) AssertCommittee(engine);
                int count = method.Parameters.Length + (method.NeedApplicationEngine ? 1 : 0) + (method.NeedSnapshot ? 1 : 0);
                object?[] parameters = count == 0 ? [] : new object?[count];
                int index = 0;
                if (method.NeedApplicationEngine) parameters[index++] = engine;
                if (method.NeedSnapshot) parameters[index++] = engine.SnapshotCache;
                for (int i = 0; i < method.Parameters.Length; i++)
                    parameters[index++] = engine.Convert(context.EvaluationStack.Peek(i), method.Parameters[i]);
                object? returnValue = method.Handler.Invoke(this, parameters);
                if (returnValue is ContractTask task)
                {
                    await task;
                    returnValue = task.GetResult();
                }
                for (int i = 0; i < method.Parameters.Length; i++)
                {
                    context.EvaluationStack.Pop();
                }
                if (method.Handler.ReturnType != typeof(void) && method.Handler.ReturnType != typeof(ContractTask))
                {
                    context.EvaluationStack.Push(engine.Convert(returnValue));
                }
            }
            catch (Exception ex)
            {
                engine.Throw(ex);
            }
        }

        /// <summary>
        /// Determine whether the specified contract is a native contract.
        /// </summary>
        /// <param name="hash">The hash of the contract.</param>
        /// <returns><see langword="true"/> if the contract is native; otherwise, <see langword="false"/>.</returns>
        public static bool IsNative(UInt160 hash)
        {
            return s_contractsDictionary.ContainsKey(hash);
        }

        internal static bool IsNative(ApplicationEngine engine, UInt160 hash)
        {
            if (!s_contractsDictionary.TryGetValue(hash, out var contract))
                return false;
            return contract != SmartAccount || engine.IsHardforkEnabled(Hardfork.HF_Iara);
        }

        internal static bool IsNative(UInt160 hash, ProtocolSettings settings, IReadOnlyStore? snapshot, uint blockHeight)
        {
            if (!s_contractsDictionary.TryGetValue(hash, out var contract))
                return false;
            return contract != SmartAccount
                || (snapshot is null
                    ? settings.IsHardforkEnabled(Hardfork.HF_Iara, blockHeight)
                    : PolicyContract.IsHardforkEnabled(settings, snapshot, Hardfork.HF_Iara, blockHeight));
        }

        internal virtual ContractTask InitializeAsync(ApplicationEngine engine, Hardfork? hardFork)
        {
            return ContractTask.CompletedTask;
        }

        internal virtual ContractTask OnPersistAsync(ApplicationEngine engine)
        {
            return ContractTask.CompletedTask;
        }

        internal virtual ContractTask PostPersistAsync(ApplicationEngine engine)
        {
            return ContractTask.CompletedTask;
        }
    }
}
