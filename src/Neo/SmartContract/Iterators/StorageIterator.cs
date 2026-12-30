// Copyright (C) 2015-2026 The Neo Project.
//
// StorageIterator.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Persistence;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using Array = Neo.VM.Types.Array;

namespace Neo.SmartContract.Iterators
{
    internal class StorageIterator : IIterator
    {
        private readonly IEnumerator<(StorageKey Key, StorageItem Value)> enumerator;
        private readonly int prefixLength;
        private readonly FindOptions options;
        private readonly int fieldIndex;
        private readonly bool deserializeField;
        private readonly ApplicationEngine? engine;
        private readonly DataCache? snapshotCache;
        private bool seekCharged;

        public StorageIterator(IEnumerator<(StorageKey, StorageItem)> enumerator, int prefixLength, FindOptions options)
        {
            this.enumerator = enumerator;
            this.prefixLength = prefixLength;
            this.options = options;
            fieldIndex = (options & (FindOptions.PickField0 | FindOptions.PickField1)) switch
            {
                FindOptions.PickField0 => 0,
                FindOptions.PickField1 => 1,
                _ => -1
            };
        }

        public StorageIterator(IEnumerator<(StorageKey, StorageItem)> enumerator, int prefixLength, FindOptions options,
            ApplicationEngine engine, DataCache? snapshotCache = null) : this(enumerator, prefixLength, options)
        {
            // Stopping early changes both malformed-value handling and the Iterator.Value fee.
            deserializeField = fieldIndex >= 0 && engine.IsHardforkEnabled(Hardfork.HF_Iara);
            if (snapshotCache is not null && engine.IsHardforkEnabled(Hardfork.HF_Iara))
            {
                this.engine = engine;
                this.snapshotCache = snapshotCache;
                // Account for and build the cache view even if Next is never called.
                ChargeAndPrepareSeekSnapshot();
            }
        }

        public void Dispose()
        {
            enumerator.Dispose();
        }

        public bool Next()
        {
            if (!seekCharged && snapshotCache is not null)
            {
                // A mutation since construction may require a new view on first MoveNext.
                ChargeAndPrepareSeekSnapshot();
                seekCharged = true;
            }
            return enumerator.MoveNext();
        }

        private void ChargeAndPrepareSeekSnapshot()
        {
            engine!.ChargeSeekSnapshot(snapshotCache!.PendingSeekSnapshotEntries);
            snapshotCache.PrepareSeekSnapshot();
        }

        public StackItem Value(out int bytesDeserialized)
        {
            ReadOnlyMemory<byte> key = enumerator.Current.Key.Key;
            ReadOnlyMemory<byte> value = enumerator.Current.Value.Value;

            if (options.HasFlag(FindOptions.RemovePrefix))
                key = key[prefixLength..];

            bytesDeserialized = 0;
            if (options.HasFlag(FindOptions.KeysOnly))
                return key;

            StackItem item;
            if (deserializeField)
                item = BinarySerializer.DeserializeField(value, ExecutionEngineLimits.Default, fieldIndex, out bytesDeserialized);
            else if (options.HasFlag(FindOptions.DeserializeValues))
            {
                item = BinarySerializer.Deserialize(value, ExecutionEngineLimits.Default, out bytesDeserialized);
                if (fieldIndex >= 0)
                    item = ((Array)item)[fieldIndex];
            }
            else
                item = value;

            if (options.HasFlag(FindOptions.ValuesOnly))
                return item;
            return new Struct() { key, item };
        }
    }
}
