// Copyright (C) 2015-2026 The Neo Project.
//
// DataCache.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.SmartContract;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Neo.Persistence
{
    /// <summary>
    /// Represents a cache for the underlying storage of the NEO blockchain.
    /// </summary>
    public abstract class DataCache : IReadOnlyStore
    {
        /// <summary>
        /// Represents an entry in the cache.
        /// </summary>
        [DebuggerDisplay("{Item.ToString()}, State = {State.ToString()}")]
        public class Trackable(StorageItem item, TrackState state)
        {
            private DataCache? _owner;
            private StorageItem _item = item;
            private TrackState _state = state;

            internal void Attach(DataCache owner) => _owner = owner;

            /// <summary>
            /// The data of the entry.
            /// </summary>
            public StorageItem Item
            {
                get => _item;
                set
                {
                    if (_owner is null)
                    {
                        _item = value;
                        return;
                    }
                    lock (_owner._dictionary)
                    {
                        _item = value;
                        _owner.InvalidateSortedSnapshot();
                    }
                }
            }

            /// <summary>
            /// The state of the entry.
            /// </summary>
            public TrackState State
            {
                get => _state;
                set
                {
                    if (_owner is null)
                    {
                        _state = value;
                        return;
                    }
                    lock (_owner._dictionary)
                    {
                        _state = value;
                        _owner.InvalidateSortedSnapshot();
                    }
                }
            }
        }

        /// <summary>
        /// Delegate for storage entries
        /// </summary>
        /// <param name="sender">DataCache</param>
        /// <param name="key">Key</param>
        /// <param name="item">Item</param>
        public delegate void OnEntryDelegate(DataCache sender, StorageKey key, StorageItem item);

        private readonly Dictionary<StorageKey, Trackable> _dictionary = [];
        private readonly HashSet<StorageKey>? _changeSet;
        // Published arrays are never modified. Existing iterators keep their captured version.
        private (StorageKey Key, StorageItem? Item)[]? _sortedSnapshot;
        private long _dictionaryVersion;

        // Call only while holding _dictionary's lock, after changing keys, state, or Item.
        private void InvalidateSortedSnapshot()
        {
            _dictionaryVersion++;
            _sortedSnapshot = null;
        }

        private Trackable CreateTrackable(StorageItem item, TrackState state)
        {
            var entry = new Trackable(item, state);
            entry.Attach(this);
            return entry;
        }

        private (StorageKey Key, StorageItem? Item)[] CaptureSortedSnapshot()
        {
            (StorageKey Key, StorageItem? Item)[] rows;
            long version;
            lock (_dictionary)
            {
                if (_sortedSnapshot is { } current) return current;
                version = _dictionaryVersion;
                rows = new (StorageKey, StorageItem?)[_dictionary.Count];
                var index = 0;
                foreach (var (key, entry) in _dictionary)
                    rows[index++] = (key, entry.State is TrackState.Deleted or TrackState.NotFound ? null : entry.Item);
            }

            // Keep the expensive sort outside the dictionary lock, as Seek does today.
            Array.Sort(rows, (a, b) => StorageKeyComparer.Default.Compare(a.Key, b.Key));
            lock (_dictionary)
            {
                // A concurrent mutation does not change this iterator's captured view.
                // It only prevents publishing the old view for future iterators.
                if (version == _dictionaryVersion)
                    return _sortedSnapshot ??= rows;
            }
            return rows;
        }

        private readonly struct SortedRange((StorageKey Key, StorageItem? Item)[] rows, int offset, bool forward)
        {
            public int Count => rows.Length - offset;

            public (StorageKey Key, StorageItem? Item) this[int index] =>
                rows[forward ? offset + index : rows.Length - 1 - offset - index];
        }

        private static SortedRange GetRange((StorageKey Key, StorageItem? Item)[] rows,
            byte[]? boundary, SeekDirection direction)
        {
            var forward = direction == SeekDirection.Forward;
            if (boundary is null) return new SortedRange(rows, 0, forward);

            // Lower bound for forward; upper bound for backward. The latter keeps
            // the start key inclusive when iterating the same array in reverse.
            var low = 0;
            var high = rows.Length;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                var order = rows[mid].Key.Compare(StorageKeyComparer.Default, boundary);
                if (order < 0 || (!forward && order == 0)) low = mid + 1;
                else high = mid;
            }
            return new SortedRange(rows, forward ? low : rows.Length - low, forward);
        }

        public event OnEntryDelegate? OnRead;
        public event OnEntryDelegate? OnUpdate;

        /// <summary>
        /// True if DataCache is readOnly
        /// </summary>
        public bool IsReadOnly => _changeSet == null;

        /// <summary>
        /// Reads a specified entry from the cache. If the entry is not in the cache, it will be automatically loaded from the underlying storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <returns>The cached data.</returns>
        /// <exception cref="KeyNotFoundException">If the entry doesn't exist.</exception>
        public StorageItem this[StorageKey key]
        {
            get
            {
                lock (_dictionary)
                {
                    if (_dictionary.TryGetValue(key, out var trackable))
                    {
                        if (trackable.State == TrackState.Deleted || trackable.State == TrackState.NotFound)
                            throw new KeyNotFoundException();
                    }
                    else
                    {
                        trackable = CreateTrackable(GetInternal(key), TrackState.None);
                        _dictionary.Add(key, trackable);
                        InvalidateSortedSnapshot();
                    }
                    return trackable.Item;
                }
            }
        }

        /// <summary>
        /// Data cache constructor
        /// </summary>
        /// <param name="readOnly">True if you don't want to allow writes</param>
        protected DataCache(bool readOnly)
        {
            if (!readOnly)
                _changeSet = [];
        }

        /// <summary>
        /// Adds a new entry to the cache.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <param name="value">The data of the entry.</param>
        /// <exception cref="ArgumentException">The entry has already been cached.</exception>
        /// <remarks>Note: This method does not read the internal storage to check whether the record already exists.</remarks>
        public void Add(StorageKey key, StorageItem value)
        {
            lock (_dictionary)
            {
                if (_dictionary.TryGetValue(key, out var trackable))
                {
                    trackable.State = trackable.State switch
                    {
                        TrackState.Deleted => TrackState.Changed,
                        TrackState.NotFound => TrackState.Added,
                        _ => throw new ArgumentException($"The element currently has state {trackable.State}")
                    };
                    trackable.Item = value;
                }
                else
                {
                    _dictionary[key] = CreateTrackable(value, TrackState.Added);
                    InvalidateSortedSnapshot();
                }
                _changeSet?.Add(key);
            }
        }

        /// <summary>
        /// Adds a new entry to the underlying storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <param name="value">The data of the entry.</param>
        protected abstract void AddInternal(StorageKey key, StorageItem value);

        /// <summary>
        /// Commits all changes in the cache to the underlying storage.
        /// </summary>
        public virtual void Commit()
        {
            if (_changeSet is null)
            {
                throw new InvalidOperationException("DataCache is read only");
            }

            lock (_dictionary)
            {
                foreach (var key in _changeSet)
                {
                    var trackable = _dictionary[key];
                    switch (trackable.State)
                    {
                        case TrackState.Added:
                            AddInternal(key, trackable.Item);
                            trackable.State = TrackState.None;
                            break;
                        case TrackState.Changed:
                            UpdateInternalWrapper(key, trackable.Item);
                            trackable.State = TrackState.None;
                            break;
                        case TrackState.Deleted:
                            DeleteInternal(key);
                            _dictionary.Remove(key);
                            InvalidateSortedSnapshot();
                            break;
                    }
                }
                _changeSet.Clear();
            }
        }

        /// <summary>
        /// Gets the change set in the cache.
        /// </summary>
        /// <returns>The change set.</returns>
        public IEnumerable<KeyValuePair<StorageKey, Trackable>> GetChangeSet()
        {
            if (_changeSet is null)
            {
                throw new InvalidOperationException("DataCache is read only");
            }

            lock (_dictionary)
            {
                foreach (var key in _changeSet)
                    yield return new(key, _dictionary[key]);
            }
        }

        /// <summary>
        /// Creates a clone of the snapshot cache, which uses this instance as the underlying storage.
        /// </summary>
        /// <returns>The <see cref="ClonedCache"/> of this <see cref="DataCache"/> instance.</returns>
        public DataCache CloneCache()
        {
            return new ClonedCache(this);
        }

        /// <summary>
        /// Deletes an entry from the cache.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        public void Delete(StorageKey key)
        {
            lock (_dictionary)
            {
                if (_dictionary.TryGetValue(key, out var trackable))
                {
                    if (trackable.State == TrackState.Added)
                    {
                        trackable.State = TrackState.NotFound;
                        _changeSet?.Remove(key);
                    }
                    else if (trackable.State != TrackState.NotFound)
                    {
                        trackable.State = TrackState.Deleted;
                        _changeSet?.Add(key);
                    }
                }
                else
                {
                    var item = TryGetInternalWrapper(key);
                    if (item == null) return;
                    _dictionary.Add(key, CreateTrackable(item, TrackState.Deleted));
                    _changeSet?.Add(key);
                    InvalidateSortedSnapshot();
                }
            }
        }

        /// <summary>
        /// Deletes an entry from the underlying storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        protected abstract void DeleteInternal(StorageKey key);

        /// <summary>
        /// Finds the entries starting with the specified prefix.
        /// </summary>
        /// <param name="direction">The search direction.</param>
        /// <param name="skip">Number of entries to skip.</param>
        /// <returns>The entries found with the desired prefix.</returns>
        public IEnumerable<(StorageKey Key, StorageItem Value)> Find(SeekDirection direction = SeekDirection.Forward, int skip = 0)
        {
            return Find((byte[]?)null, direction, skip);
        }

        /// <inheritdoc/>
        public IEnumerable<(StorageKey Key, StorageItem Value)> Find(StorageKey? keyPrefix = null, SeekDirection direction = SeekDirection.Forward, int skip = 0)
        {
            var key = keyPrefix?.ToArray();
            return Find(key, direction, skip);
        }

        /// <summary>
        /// Finds the entries starting with the specified prefix.
        /// </summary>
        /// <param name="keyPrefix">The prefix of the key.</param>
        /// <param name="direction">The search direction.</param>
        /// <param name="skip">Number of entries to skip.</param>
        /// <returns>The entries found with the desired prefix.</returns>
        public IEnumerable<(StorageKey Key, StorageItem Value)> Find(byte[]? keyPrefix = null, SeekDirection direction = SeekDirection.Forward, int skip = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(skip);

            var seekPrefix = keyPrefix;
            if (direction == SeekDirection.Backward)
            {
                ArgumentNullException.ThrowIfNull(keyPrefix);
                if (keyPrefix.Length == 0)
                {
                    // Backwards seek for zero prefix is not supported for now.
                    throw new ArgumentOutOfRangeException(nameof(keyPrefix));
                }
                seekPrefix = null;
                for (var i = keyPrefix.Length - 1; i >= 0; i--)
                {
                    if (keyPrefix[i] < 0xff)
                    {
                        seekPrefix = keyPrefix.AsSpan(0, i + 1).ToArray();
                        // The next key after the keyPrefix.
                        seekPrefix[i]++;
                        break;
                    }
                }
                if (seekPrefix == null)
                {
                    throw new ArgumentException($"{nameof(keyPrefix)} with all bytes being 0xff is not supported now");
                }
            }

            return FindInternal(keyPrefix, seekPrefix, direction, skip);
        }
        private IEnumerable<(StorageKey Key, StorageItem Value)> FindInternal(byte[]? keyPrefix, byte[]? seekPrefix, SeekDirection direction, int skip)
        {
            // For backward scans the seekPrefix is a sentinel that may itself exist in the store.
            // Passing `skip` down to Seek would let that sentinel key consume offset slots before
            // the prefix filter runs, skipping too few real prefix matches. Instead, pass skip=0
            // to Seek and apply the offset here, after the prefix (and sentinel) checks, so it
            // only counts against keys that actually match keyPrefix.
            // For forward scans seekPrefix == keyPrefix, so every key Seek returns before the
            // first prefix mismatch already matches keyPrefix; skip can be forwarded to Seek directly.
            var (seekSkip, skipInMemory) = direction == SeekDirection.Backward ? (0, skip) : (skip, 0);

            foreach (var (key, value) in Seek(seekPrefix, direction, seekSkip))
            {
                if (keyPrefix == null || key.StartsWith(keyPrefix))
                {
                    if (skipInMemory > 0)
                    {
                        skipInMemory--;
                        continue;
                    }
                    yield return (key, value);
                }
                else if (direction == SeekDirection.Forward || (seekPrefix == null || !key.SequenceEqual(seekPrefix)))
                    yield break;
            }
        }

        /// <summary>
        /// Finds the entries that between [start, end).
        /// </summary>
        /// <param name="keyOrPrefixStart">The start key or prefix (inclusive).</param>
        /// <param name="keyOrPrefixStartEnd">The end key (exclusive).</param>
        /// <param name="skip">Number of entries to skip.</param>
        /// <param name="direction">The search direction.</param>
        /// <returns>The entries found with the desired range.</returns>
        public IEnumerable<(StorageKey Key, StorageItem Value)> FindRange(byte[] keyOrPrefixStart, byte[] keyOrPrefixStartEnd, SeekDirection direction = SeekDirection.Forward, int skip = 0)
        {
            var comparer = direction == SeekDirection.Forward
                ? ByteArrayComparer.Default
                : ByteArrayComparer.Reverse;
            foreach (var (key, value) in Seek(keyOrPrefixStart, direction, skip))
            {
                if (key.Compare(comparer, keyOrPrefixStartEnd) < 0)
                    yield return (key, value);
                else
                    yield break;
            }
        }

        /// <summary>
        /// Determines whether the cache contains the specified entry.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <returns><see langword="true"/> if the cache contains an entry with the specified key; otherwise, <see langword="false"/>.</returns>
        public bool Contains(StorageKey key)
        {
            lock (_dictionary)
            {
                if (_dictionary.TryGetValue(key, out var trackable))
                    return trackable.State != TrackState.Deleted && trackable.State != TrackState.NotFound;
                return ContainsInternal(key);
            }
        }

        /// <summary>
        /// Determines whether the underlying storage contains the specified entry.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <returns><see langword="true"/> if the underlying storage contains an entry with the specified key; otherwise, <see langword="false"/>.</returns>
        protected abstract bool ContainsInternal(StorageKey key);

        /// <summary>
        /// Reads a specified entry from the underlying storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <returns>The data of the entry. Or throw <see cref="KeyNotFoundException"/> if the entry doesn't exist.</returns>
        /// <exception cref="KeyNotFoundException">If the entry doesn't exist.</exception>
        protected abstract StorageItem GetInternal(StorageKey key);

        /// <summary>
        /// Reads a specified entry from the cache, and mark it as <see cref="TrackState.Changed"/>.
        /// If the entry is not in the cache, it will be automatically loaded from the underlying storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <param name="factory">
        /// A delegate used to create the entry if it doesn't exist.
        /// If the entry already exists, the factory will not be used.
        /// </param>
        /// <returns>
        /// The cached data, or <see langword="null"/> if it doesn't exist and the <paramref name="factory"/> is not provided.
        /// </returns>
        [return: NotNullIfNotNull(nameof(factory))]
        public StorageItem? GetAndChange(StorageKey key, Func<StorageItem>? factory = null)
        {
            lock (_dictionary)
            {
                if (_dictionary.TryGetValue(key, out var trackable))
                {
                    if (trackable.State == TrackState.Deleted || trackable.State == TrackState.NotFound)
                    {
                        if (factory == null) return null;
                        trackable.Item = factory();
                        if (trackable.State == TrackState.Deleted)
                        {
                            trackable.State = TrackState.Changed;
                        }
                        else
                        {
                            trackable.State = TrackState.Added;
                            _changeSet?.Add(key);
                        }
                    }
                    else if (trackable.State == TrackState.None)
                    {
                        trackable.State = TrackState.Changed;
                        _changeSet?.Add(key);
                    }
                }
                else
                {
                    var item = TryGetInternalWrapper(key);
                    if (item == null)
                    {
                        if (factory == null) return null;
                        trackable = CreateTrackable(factory(), TrackState.Added);
                    }
                    else
                    {
                        trackable = CreateTrackable(item, TrackState.Changed);
                    }
                    _dictionary.Add(key, trackable);
                    _changeSet?.Add(key);
                    InvalidateSortedSnapshot();
                }
                return trackable.Item;
            }
        }

        private StorageItem? TryGetInternalWrapper(StorageKey key)
        {
            var item = TryGetInternal(key);
            if (item == null) return null;

            OnRead?.Invoke(this, key, item);
            return item;
        }

        private void UpdateInternalWrapper(StorageKey key, StorageItem value)
        {
            UpdateInternal(key, value);
            OnUpdate?.Invoke(this, key, value);
        }

        /// <summary>
        /// Reads a specified entry from the cache.
        /// If the entry is not in the cache, it will be automatically loaded from the underlying storage.
        /// If the entry doesn't exist, the factory will be used to create a new one.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <param name="factory">
        /// A delegate used to create the entry if it doesn't exist.
        /// If the entry already exists, the factory will not be used.
        /// </param>
        /// <returns>The cached data.</returns>
        public StorageItem GetOrAdd(StorageKey key, Func<StorageItem> factory)
        {
            lock (_dictionary)
            {
                if (_dictionary.TryGetValue(key, out var trackable))
                {
                    if (trackable.State == TrackState.Deleted || trackable.State == TrackState.NotFound)
                    {
                        trackable.Item = factory();
                        if (trackable.State == TrackState.Deleted)
                        {
                            trackable.State = TrackState.Changed;
                        }
                        else
                        {
                            trackable.State = TrackState.Added;
                            _changeSet?.Add(key);
                        }
                    }
                }
                else
                {
                    var item = TryGetInternalWrapper(key);
                    if (item == null)
                    {
                        trackable = CreateTrackable(factory(), TrackState.Added);
                        _changeSet?.Add(key);
                    }
                    else
                    {
                        trackable = CreateTrackable(item, TrackState.None);
                    }
                    _dictionary.Add(key, trackable);
                    InvalidateSortedSnapshot();
                }
                return trackable.Item;
            }
        }

        /// <summary>
        /// Seeks to the entry with the specified key.
        /// </summary>
        /// <param name="keyOrPrefix">The key to be sought.</param>
        /// <param name="direction">The direction of seek.</param>
        /// <param name="skip">Number of entries to skip.</param>
        /// <returns>An enumerator containing all the entries after seeking.</returns>
        public IEnumerable<(StorageKey Key, StorageItem Value)> Seek(byte[]? keyOrPrefix = null, SeekDirection direction = SeekDirection.Forward, int skip = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(skip);

            var comparer = direction == SeekDirection.Forward ? StorageKeyComparer.Default : StorageKeyComparer.Reverse;
            var snapshot = CaptureSortedSnapshot();
            var cached = GetRange(snapshot, keyOrPrefix, direction);

            // Even keys outside the range historically required reading skipped rows through the cache.
            var (storeSkip, remainingSkip) = snapshot.Length == 0 ? (skip, 0) : (0, skip);
            using var store = SeekInternal(keyOrPrefix ?? [], direction, storeSkip).GetEnumerator();
            var preceding = 0; // Number of cached entries sorted before the current store entry.
            var hasStore = MoveNextUntracked(store, cached, comparer, ref preceding);
            var index = 0;
            while (index < cached.Count || hasStore)
            {
                (StorageKey Key, StorageItem Item) current = hasStore ? store.Current : default;
                if (hasStore && (current.Key is null || current.Item is null))
                    throw new NullReferenceException("SeekInternal returned a null key or item");

                var fromStore = hasStore && index == preceding;
                var (key, item) = fromStore ? current : cached[index++];
                if (item != null)
                {
                    if (remainingSkip > 0)
                        remainingSkip--;
                    else
                        yield return (key, item);
                }
                if (fromStore) hasStore = MoveNextUntracked(store, cached, comparer, ref preceding);
            }

            // Consume hidden entries while advancing the store, not after returning the cached one.
            // Callers can observe when the store is read, so this must match previous releases.
            static bool MoveNextUntracked(IEnumerator<(StorageKey Key, StorageItem Value)> store,
                SortedRange cached, StorageKeyComparer comparer, ref int preceding)
            {
                while (store.MoveNext())
                {
                    var key = store.Current.Key;
                    var order = -1;
                    while (preceding < cached.Count && (order = comparer.Compare(cached[preceding].Key, key)) < 0)
                        preceding++;
                    if (order != 0) return true;
                    preceding++;
                }
                return false;
            }
        }

        /// <summary>
        /// Seeks to the entry with the specified key in the underlying storage.
        /// </summary>
        /// <param name="keyOrPrefix">The key to be sought.</param>
        /// <param name="direction">The direction of seek.</param>
        /// <param name="skip">Number of entries to skip.</param>
        /// <returns>An enumerator containing all the entries after seeking.</returns>
        protected abstract IEnumerable<(StorageKey Key, StorageItem Value)> SeekInternal(byte[] keyOrPrefix, SeekDirection direction, int skip);

        /// <summary>
        /// Reads a specified entry from the cache. If the entry is not in the cache, it will be automatically loaded from the underlying storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <returns>The cached data. Or <see langword="null"/> if it is neither in the cache nor in the underlying storage.</returns>
        public StorageItem? TryGet(StorageKey key)
        {
            lock (_dictionary)
            {
                if (_dictionary.TryGetValue(key, out var trackable))
                {
                    if (trackable.State == TrackState.Deleted || trackable.State == TrackState.NotFound)
                        return null;
                    return trackable.Item;
                }
                var value = TryGetInternalWrapper(key);
                if (value == null) return null;
                _dictionary.Add(key, CreateTrackable(value, TrackState.None));
                InvalidateSortedSnapshot();
                return value;
            }
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet(StorageKey key, [NotNullWhen(true)] out StorageItem? item)
        {
            item = TryGet(key);
            return item != null;
        }

        /// <summary>
        /// Reads a specified entry from the underlying storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <returns>The data of the entry. Or <see langword="null"/> if it doesn't exist.</returns>
        protected abstract StorageItem? TryGetInternal(StorageKey key);

        /// <summary>
        /// Updates an entry in the underlying storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <param name="value">The data of the entry.</param>
        protected abstract void UpdateInternal(StorageKey key, StorageItem value);
    }
}
