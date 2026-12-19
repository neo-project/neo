// Copyright (C) 2015-2026 The Neo Project.
//
// NeoSystem.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Neo.Extensions;
using Neo.IO.Caching;
using Neo.Ledger;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.Persistence.Providers;
using Neo.Plugins;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

namespace Neo
{
    /// <summary>
    /// Represents the basic unit that contains all the components required for running of a NEO node.
    /// </summary>
    public class NeoSystem : IDisposable
    {
        /// <summary>
        /// Triggered when a service is added to the <see cref="NeoSystem"/>.
        /// </summary>
        public event EventHandler<object>? ServiceAdded;

        /// <summary>
        /// The protocol settings of the <see cref="NeoSystem"/>.
        /// </summary>
        public ProtocolSettings Settings { get; }

        /// <summary>
        /// The <see cref="Akka.Actor.ActorSystem"/> used to create actors for the <see cref="NeoSystem"/>.
        /// </summary>
        public ActorSystem ActorSystem { get; } = ActorSystem.Create(nameof(NeoSystem),
            $"akka {{ log-dead-letters = off , loglevel = warning, loggers = [ \"{typeof(Logs.LogActor).AssemblyQualifiedName}\" ] }}" +
            $"blockchain-mailbox {{ mailbox-type: \"{typeof(BlockchainMailbox).AssemblyQualifiedName}\" }}" +
            $"task-manager-mailbox {{ mailbox-type: \"{typeof(TaskManagerMailbox).AssemblyQualifiedName}\" }}" +
            $"remote-node-mailbox {{ mailbox-type: \"{typeof(RemoteNodeMailbox).AssemblyQualifiedName}\" }}");

        /// <summary>
        /// The genesis block of the NEO blockchain.
        /// </summary>
        public Block GenesisBlock { get; }

        /// <summary>
        /// The <see cref="Ledger.Blockchain"/> actor of the <see cref="NeoSystem"/>.
        /// </summary>
        public IActorRef Blockchain { get; }

        /// <summary>
        /// The <see cref="Network.P2P.LocalNode"/> actor of the <see cref="NeoSystem"/>.
        /// </summary>
        public IActorRef LocalNode { get; }

        /// <summary>
        /// The <see cref="Network.P2P.TaskManager"/> actor of the <see cref="NeoSystem"/>.
        /// </summary>
        public IActorRef TaskManager { get; }

        /// <summary>
        /// The transaction router actor of the <see cref="NeoSystem"/>.
        /// </summary>
        public IActorRef TxRouter { get; }

        /// <summary>
        /// A readonly view of the store.
        /// </summary>
        /// <remarks>
        /// It doesn't need to be disposed because the <see cref="IStoreSnapshot"/> inside it is null.
        /// </remarks>
        public StoreCache StoreView => new(_store);

        /// <summary>
        /// The memory pool of the <see cref="NeoSystem"/>.
        /// </summary>
        public MemoryPool MemPool { get; }

        /// <summary>
        /// The header cache of the <see cref="NeoSystem"/>.
        /// </summary>
        public HeaderCache HeaderCache { get; } = [];

        internal RelayCache RelayCache { get; } = new(100);
        protected IStoreProvider StorageProvider { get; }

        private sealed record ExtensibleWhiteListCache(uint Height, ImmutableHashSet<UInt160> WhiteList);

        private ImmutableList<object> _services = ImmutableList<object>.Empty;
        private readonly IStore _store;
        private ChannelsConfig? _startMessage = null;
        private int _suspend = 0;
        private volatile ExtensibleWhiteListCache? _extensibleWitnessWhiteList;
        private readonly Lock _extensibleWhiteListLock = new();
        private readonly Lock _extensibleSnapshotLock = new();
        // Keep unauthenticated messages separate from those that have passed admission.
        // Each budget must be able to accommodate a maximum-sized protocol payload.
        private readonly ExtensiblePayloadBudget _verifiedExtensibleBudget = new(32L * 1024 * 1024);
        private readonly ExtensiblePayloadBudget _unverifiedExtensibleBudget = new(32L * 1024 * 1024);

        internal enum ExtensibleAdmissionResult
        {
            Verified,
            Unverified,
            Expired,
            InvalidSignature,
            Overloaded
        }

        internal sealed class ExtensiblePayloadBudget(long maxBytes)
        {
            private long _usedBytes;
            internal long UsedBytes => Interlocked.Read(ref _usedBytes);

            internal bool TryReserve(int size)
            {
                while (true)
                {
                    var current = UsedBytes;
                    if (size > maxBytes - current) return false;
                    if (Interlocked.CompareExchange(ref _usedBytes, current + size, current) == current)
                        return true;
                }
            }

            internal void Release(int size) => Interlocked.Add(ref _usedBytes, -size);
        }

        static NeoSystem()
        {
            // Unify unhandled exceptions
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;

            Plugin.LoadPlugins();
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="NeoSystem"/> class.
        /// </summary>
        /// <param name="settings">The protocol settings of the <see cref="NeoSystem"/>.</param>
        /// <param name="storageProvider">
        /// The storage engine used to create the <see cref="IStoreProvider"/> objects.
        /// If this parameter is <see langword="null"/>, a default in-memory storage engine will be used.
        /// </param>
        /// <param name="storagePath">
        /// The path of the storage.
        /// If <paramref name="storageProvider"/> is the default in-memory storage engine, this parameter is ignored.
        /// </param>
        public NeoSystem(ProtocolSettings settings, string? storageProvider = null, string? storagePath = null) :
            this(settings, StoreFactory.GetStoreProvider(storageProvider ?? nameof(MemoryStore))
                ?? throw new ArgumentException($"Can't find the storage provider {storageProvider}", nameof(storageProvider)), storagePath)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="NeoSystem"/> class.
        /// </summary>
        /// <param name="settings">The protocol settings of the <see cref="NeoSystem"/>.</param>
        /// <param name="storageProvider">The <see cref="IStoreProvider"/> to use.</param>
        /// <param name="storagePath">
        /// The path of the storage.
        /// If <paramref name="storageProvider"/> is the default in-memory storage engine, this parameter is ignored.
        /// </param>
        public NeoSystem(ProtocolSettings settings, IStoreProvider storageProvider, string? storagePath = null)
        {
            Settings = settings;
            GenesisBlock = CreateGenesisBlock(settings);
            StorageProvider = storageProvider;
            _store = storageProvider.GetStore(storagePath);
            MemPool = new MemoryPool(this);
            Blockchain = ActorSystem.ActorOf(Ledger.Blockchain.Props(this));
            LocalNode = ActorSystem.ActorOf(Network.P2P.LocalNode.Props(this));
            TaskManager = ActorSystem.ActorOf(Network.P2P.TaskManager.Props(this));
            TxRouter = ActorSystem.ActorOf(TransactionRouter.Props(this));
            foreach (var plugin in Plugin.Plugins)
                plugin.OnSystemLoaded(this);
            Blockchain.Ask(new Blockchain.Initialize()).ConfigureAwait(false).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Creates the genesis block for the NEO blockchain.
        /// </summary>
        /// <param name="settings">The <see cref="ProtocolSettings"/> of the NEO system.</param>
        /// <returns>The genesis block.</returns>
        public static Block CreateGenesisBlock(ProtocolSettings settings) => new()
        {
            Header = new Header
            {
                PrevHash = UInt256.Zero,
                MerkleRoot = UInt256.Zero,
                Timestamp = (new DateTime(2016, 7, 15, 15, 8, 21, DateTimeKind.Utc)).ToTimestampMS(),
                Nonce = 2083236893, // nonce from the Bitcoin genesis block.
                Index = 0,
                PrimaryIndex = 0,
                NextConsensus = Contract.GetBFTAddress(settings.StandbyValidators),
                Witness = new Witness
                {
                    InvocationScript = ReadOnlyMemory<byte>.Empty,
                    VerificationScript = new[] { (byte)OpCode.PUSH1 }
                },
            },
            Transactions = [],
        };

        private static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Logs.RuntimeLogger.Fatal("UnhandledException {Exception} from {Sender}", e.ExceptionObject, sender);
        }

        public void Dispose()
        {
            EnsureStopped(LocalNode);
            EnsureStopped(Blockchain);
            foreach (var p in Plugin.Plugins)
                p.Dispose();
            // Dispose will call ActorSystem.Terminate()
            ActorSystem.Dispose();
            ActorSystem.WhenTerminated.Wait();
            HeaderCache.Dispose();
            _store.Dispose();
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Adds a service to the <see cref="NeoSystem"/>.
        /// </summary>
        /// <param name="service">The service object to be added.</param>
        public void AddService(object service)
        {
            ImmutableInterlocked.Update(ref _services, p => p.Add(service));
            ServiceAdded?.Invoke(this, service);
        }

        /// <summary>
        /// Gets a specified type of service object from the <see cref="NeoSystem"/>.
        /// </summary>
        /// <typeparam name="T">The type of the service object.</typeparam>
        /// <param name="filter">
        /// An action used to filter the service objects. his parameter can be <see langword="null"/>.
        /// </param>
        /// <returns>The service object found.</returns>
        public T? GetService<T>(Func<T, bool>? filter = null)
        {
            var result = _services.OfType<T>();
            if (filter is null)
                return result.FirstOrDefault();
            return result.FirstOrDefault(filter);
        }

        /// <summary>
        /// Blocks the current thread until the specified actor has stopped.
        /// </summary>
        /// <param name="actor">The actor to wait.</param>
        public void EnsureStopped(IActorRef actor)
        {
            using var inbox = Inbox.Create(ActorSystem);
            inbox.Watch(actor);
            ActorSystem.Stop(actor);
            inbox.Receive(TimeSpan.FromSeconds(30));
        }

        /// <summary>
        /// Loads an <see cref="IStore"/> at the specified path.
        /// </summary>
        /// <param name="path">The path of the storage.</param>
        /// <returns>The loaded <see cref="IStore"/>.</returns>
        public IStore LoadStore(string path)
        {
            return StorageProvider.GetStore(path);
        }

        /// <summary>
        /// Resumes the startup process of <see cref="LocalNode"/>.
        /// </summary>
        /// <returns><see langword="true"/> if the startup process is resumed; otherwise, <see langword="false"/>. </returns>
        public bool ResumeNodeStartup()
        {
            if (Interlocked.Decrement(ref _suspend) != 0)
                return false;
            if (_startMessage != null)
            {
                LocalNode.Tell(_startMessage);
                _startMessage = null;
            }
            return true;
        }

        /// <summary>
        /// Starts the <see cref="LocalNode"/> with the specified configuration.
        /// </summary>
        /// <param name="config">The configuration used to start the <see cref="LocalNode"/>.</param>
        public void StartNode(ChannelsConfig config)
        {
            _startMessage = config;

            if (_suspend == 0)
            {
                LocalNode.Tell(_startMessage);
                _startMessage = null;
            }
        }

        /// <summary>
        /// Suspends the startup process of <see cref="LocalNode"/>.
        /// </summary>
        public void SuspendNodeStartup()
        {
            Interlocked.Increment(ref _suspend);
        }

        /// <summary>
        /// Gets a snapshot of the blockchain storage with an execution cache.
        /// With the snapshot, we have the latest state of the blockchain, with the cache,
        /// we can run transactions in a sandboxed environment.
        /// </summary>
        /// <returns>An instance of <see cref="StoreCache"/></returns>
        public StoreCache GetSnapshotCache()
        {
            return new StoreCache(_store.GetSnapshot());
        }

        /// <summary>
        /// Determines whether the specified transaction exists in the memory pool or storage.
        /// </summary>
        /// <param name="hash">The hash of the transaction</param>
        /// <returns><see langword="true"/> if the transaction exists; otherwise, <see langword="false"/>.</returns>
        public ContainsTransactionType ContainsTransaction(UInt256 hash)
        {
            if (MemPool.ContainsKey(hash)) return ContainsTransactionType.ExistsInPool;
            return NativeContract.Ledger.ContainsTransaction(StoreView, hash) ?
                ContainsTransactionType.ExistsInLedger : ContainsTransactionType.NotExist;
        }

        /// <summary>
        /// Determines whether the specified transaction conflicts with some on-chain transaction.
        /// </summary>
        /// <param name="hash">The hash of the transaction</param>
        /// <param name="signers">The list of signer accounts of the transaction</param>
        /// <returns>
        /// <see langword="true"/> if the transaction conflicts with on-chain transaction; otherwise, <see langword="false"/>.
        /// </returns>
        public bool ContainsConflictHash(UInt256 hash, IEnumerable<UInt160> signers)
        {
            return NativeContract.Ledger.ContainsConflictHash(StoreView, hash, signers, this.GetMaxTraceableBlocks());
        }

        internal ImmutableHashSet<UInt160> GetExtensibleWitnessWhiteList(DataCache snapshot, uint height)
        {
            var cached = _extensibleWitnessWhiteList;
            if (cached?.Height == height) return cached.WhiteList;

            lock (_extensibleWhiteListLock)
            {
                cached = _extensibleWitnessWhiteList;
                if (cached?.Height == height) return cached.WhiteList;
                var whiteList = Ledger.Blockchain.CreateExtensibleWitnessWhiteList(Settings, snapshot, height);
                // A concurrent reader of an older snapshot must not replace a newer entry.
                if (cached is null || cached.Height < height)
                    _extensibleWitnessWhiteList = new(height, whiteList);
                return whiteList;
            }
        }

        internal void InvalidateExtensibleWitnessWhiteList()
        {
            lock (_extensibleWhiteListLock)
                _extensibleWitnessWhiteList = null;
        }

        internal void CommitBlockSnapshot(StoreCache snapshot)
        {
            // MemoryStore snapshots are copied from a live dictionary; avoid creating one
            // while its write batch is only partially committed.
            lock (_extensibleSnapshotLock)
                snapshot.Commit();
        }

        private StoreCache GetExtensibleSnapshot()
        {
            lock (_extensibleSnapshotLock)
                return GetSnapshotCache();
        }

        // The network actor may run concurrently with block persistence. Read the height,
        // whitelist and witness state from the same immutable store snapshot.
        internal ExtensibleAdmissionResult PreverifyExtensiblePayload(ExtensiblePayload payload, out uint? verifiedHeight)
        {
            verifiedHeight = null;
            // A cached whitelist is sufficient to route unknown senders to ordered
            // verification; avoid a potentially expensive snapshot for those messages.
            var observedHeight = NativeContract.Ledger.CurrentIndex(StoreView);
            if (observedHeight >= payload.ValidBlockEnd) return ExtensibleAdmissionResult.Expired;
            var cached = _extensibleWitnessWhiteList;
            if (cached?.Height == observedHeight && !cached.WhiteList.Contains(payload.Sender))
                return ExtensibleAdmissionResult.Unverified;

            using var snapshot = GetExtensibleSnapshot();
            var height = NativeContract.Ledger.CurrentIndex(snapshot);
            if (height >= payload.ValidBlockEnd) return ExtensibleAdmissionResult.Expired;

            var whiteList = GetExtensibleWitnessWhiteList(snapshot, height);
            // The sender may become authorized when an already queued block is persisted.
            // Defer this decision to the blockchain, using a separate bounded budget.
            if (!whiteList.Contains(payload.Sender)) return ExtensibleAdmissionResult.Unverified;
            if (!payload.VerifySignature(Settings, snapshot, whiteList)) return ExtensibleAdmissionResult.InvalidSignature;

            verifiedHeight = height;
            return ExtensibleAdmissionResult.Verified;
        }

        internal ExtensibleAdmissionResult QueueExtensiblePayload(ExtensiblePayload payload, IActorRef source)
        {
            var result = PreverifyExtensiblePayload(payload, out var verifiedHeight);
            if (result is not (ExtensibleAdmissionResult.Verified or ExtensibleAdmissionResult.Unverified))
                return result;

            var budget = verifiedHeight.HasValue ? _verifiedExtensibleBudget : _unverifiedExtensibleBudget;
            // Account for object and queue overhead as well as serialized payload bytes.
            var size = payload.Size + 256;
            if (!budget.TryReserve(size)) return ExtensibleAdmissionResult.Overloaded;
            try
            {
                Blockchain.Tell(new Ledger.Blockchain.NetworkExtensiblePayload(payload, verifiedHeight, budget, size), source);
                return result;
            }
            catch
            {
                budget.Release(size);
                throw;
            }
        }
    }
}
