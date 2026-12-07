// Copyright (C) 2015-2026 The Neo Project.
//
// HeaderCache.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.IO.Caching;
using Neo.Network.P2P.Payloads;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace Neo.Ledger
{
    /// <summary>
    /// Used to cache the headers of the blocks that have not been received.
    /// </summary>
    public sealed class HeaderCache : IDisposable, IEnumerable<Header>
    {
        public const int MaxHeaders = 10_000;

        private readonly IndexedQueue<Header> _headers = new();
        private readonly ReaderWriterLockSlim _readerWriterLock = new();
        /// <summary>
        /// The last header in the cache that records the next consensus itself, and what it records.
        /// The headers after it leave the script to it, so they share the value. It stays recorded while
        /// there are headers after it in the cache; once the cache is empty, the header that follows has
        /// a persisted parent, and the state tells.
        /// </summary>
        private Header? _nextConsensusHeader;
        private UInt160? _nextConsensusHash;
        private byte[]? _nextConsensusScript;

        /// <summary>
        /// Gets the <see cref="Header"/> at the specified index in the cache.
        /// </summary>
        /// <param name="index">The zero-based index of the <see cref="Header"/> to get.</param>
        /// <returns>The <see cref="Header"/> at the specified index in the cache.</returns>
        public Header? this[uint index]
        {
            get
            {
                _readerWriterLock.EnterReadLock();
                try
                {
                    if (_headers.Count == 0) return null;
                    var firstIndex = _headers[0].Index;
                    if (index < firstIndex) return null;
                    index -= firstIndex;
                    if (index >= _headers.Count) return null;
                    return _headers[(int)index];
                }
                finally
                {
                    _readerWriterLock.ExitReadLock();
                }
            }
        }

        /// <summary>
        /// Gets the number of elements in the cache.
        /// </summary>
        public int Count
        {
            get
            {
                _readerWriterLock.EnterReadLock();
                try
                {
                    return _headers.Count;
                }
                finally
                {
                    _readerWriterLock.ExitReadLock();
                }
            }
        }

        /// <summary>
        /// Indicates whether the cache is full.
        /// </summary>
        public bool Full => Count >= MaxHeaders;

        /// <summary>
        /// Gets the last <see cref="Header"/> in the cache. Or <see langword="null"/> if the cache is empty.
        /// </summary>
        public Header? Last
        {
            get
            {
                _readerWriterLock.EnterReadLock();
                try
                {
                    if (_headers.Count == 0) return null;
                    return _headers[^1];
                }
                finally
                {
                    _readerWriterLock.ExitReadLock();
                }
            }
        }

        public void Dispose()
        {
            _readerWriterLock.Dispose();
        }

        /// <summary>
        /// Gets the next consensus recorded for the header that follows the last one in the cache:
        /// the script hash, and the script when the headers in the cache record it. A header of version 0
        /// records a script hash only. Nothing is recorded when the cache holds no header that records
        /// one: the first header of the cache leaves the script to a header that is not in it any more,
        /// which is persisted then, and the state tells.
        /// </summary>
        /// <returns>The script hash, and the script or <see langword="null"/> when the cache records a script hash only; both <see langword="null"/> when the cache tells nothing, as when it is empty.</returns>
        internal (UInt160? Hash, byte[]? Script) GetNextConsensus()
        {
            _readerWriterLock.EnterReadLock();
            try
            {
                return (_nextConsensusHeader is null ? null : _nextConsensusHash, _nextConsensusScript);
            }
            finally
            {
                _readerWriterLock.ExitReadLock();
            }
        }

        /// <summary>
        /// Forgets the next consensus recorded by the headers of the cache, the last of which is gone.
        /// </summary>
        private void ResetNextConsensus()
        {
            _nextConsensusHeader = null;
            _nextConsensusScript = null;
        }

        internal bool Add(Header header)
        {
            _readerWriterLock.EnterWriteLock();
            try
            {
                // Enforce the cache limit when Full
                if (_headers.Count >= MaxHeaders)
                    return false;

                _headers.Enqueue(header);
                if (header.GetRecordedNextConsensusHash() is UInt160 hash)
                {
                    _nextConsensusHeader = header;
                    _nextConsensusHash = hash;
                    _nextConsensusScript = header.Version > 0 && header.NextConsensus.Length > 0 ? header.NextConsensus : null;
                }
            }
            finally
            {
                _readerWriterLock.ExitWriteLock();
            }
            return true;
        }

        internal bool TryRemoveFirst([NotNullWhen(true)] out Header? header)
        {
            _readerWriterLock.EnterWriteLock();
            try
            {
                if (!_headers.TryDequeue(out header)) return false;
                if (_headers.Count == 0) ResetNextConsensus();
                return true;
            }
            finally
            {
                _readerWriterLock.ExitWriteLock();
            }
        }

        public IEnumerator<Header> GetEnumerator()
        {
            _readerWriterLock.EnterReadLock();
            try
            {
                foreach (var header in _headers)
                    yield return header;
            }
            finally
            {
                _readerWriterLock.ExitReadLock();
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
