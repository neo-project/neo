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

        internal ImmutableHashSet<UInt160> GetExtensibleWitnessWhiteList(DataCache snapshot)
        {
            var currentHeight = NativeContract.Ledger.CurrentIndex(snapshot);
            var cached = _extensibleWitnessWhiteList;
            if (cached is not null && cached.Height == currentHeight)
                return cached.WhiteList;

            var whiteList = Ledger.Blockchain.CreateExtensibleWitnessWhiteList(Settings, snapshot);
            _extensibleWitnessWhiteList = new ExtensibleWhiteListCache(currentHeight, whiteList);
            return whiteList;
        }

        internal void InvalidateExtensibleWitnessWhiteList()
        {
            _extensibleWitnessWhiteList = null;
        }

        /// <summary>
        /// Admission gate for extensible payloads received from the network: the payload must not be
        /// expired, its sender must be whitelisted and its witness must carry a valid signature, so
        /// forged payloads cannot consume the blockchain mailbox budget shared with legitimate
        /// consensus messages.
        /// </summary>
        /// <remarks>
        /// Only <paramref name="abort"/> being <see langword="true"/> justifies closing the
        /// connection: an un-whitelisted sender can legitimately differ between honest nodes at
        /// different heights (e.g. right after a validator change). A whitelisted sender with an
        /// invalid signature cannot come from an honest peer, which only relays verified payloads.
        /// The start of the valid-block window is intentionally not checked here, because the
        /// blockchain actor may still be persisting the block that makes the payload valid; it
        /// verifies the window in order.
        /// </remarks>
        internal bool CanAdmitExtensiblePayload(ExtensiblePayload payload, out bool abort)
        {
            abort = false;
            var snapshot = StoreView;
            // The height only grows, so an expired payload can never become valid again and this
            // cannot reject a payload that is only valid at the next height.
            if (NativeContract.Ledger.CurrentIndex(snapshot) >= payload.ValidBlockEnd)
                return false;

            var whiteList = GetExtensibleWitnessWhiteList(snapshot);
            if (!whiteList.Contains(payload.Sender))
                return false;

            if (payload.VerifySignature(Settings, snapshot, whiteList))
                return true;

            abort = true;
            return false;
        }
    }
}
