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
            Func<Hardfork, bool> isHardforkEnabled) : this(enumerator, prefixLength, options)
        {
            // Stopping early changes both malformed-value handling and the Iterator.Value fee.
            deserializeField = fieldIndex >= 0 && isHardforkEnabled(Hardfork.HF_Iara);
        }

        public void Dispose()
        {
            enumerator.Dispose();
        }

        public bool Next()
        {
            return enumerator.MoveNext();
        }

        public StackItem Value(out int bytesDeserialized)
        {
            ReadOnlyMemory<byte> key = enumerator.Current.Key.Key;
            ReadOnlyMemory<byte> value = enumerator.Current.Value.Value;

            if (options.HasFlag(FindOptions.RemovePrefix))
                key = key[prefixLength..];

            bytesDeserialized = 0;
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

            if (options.HasFlag(FindOptions.KeysOnly))
                return key;
            if (options.HasFlag(FindOptions.ValuesOnly))
                return item;
            return new Struct() { key, item };
        }
    }
}
