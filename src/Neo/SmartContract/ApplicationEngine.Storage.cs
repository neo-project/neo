// Copyright (C) 2015-2026 The Neo Project.
//
// ApplicationEngine.Storage.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Persistence;
using Neo.SmartContract.Iterators;
using Neo.SmartContract.Native;
using System;
using System.Linq;

namespace Neo.SmartContract
{
    partial class ApplicationEngine
    {
        /// <summary>
        /// The maximum size of storage keys.
        /// </summary>
        public const int MaxStorageKeySize = 64;

        /// <summary>
        /// The maximum size of storage values.
        /// </summary>
        public const int MaxStorageValueSize = ushort.MaxValue;

        /// <summary>
        /// The maximum size of storage values from <see cref="Hardfork.HF_Iara"/>.
        /// </summary>
        /// <remarks>
        /// A post-quantum public key has to fit into a single storage value together with its metadata:
        /// UOV-Is-pkc needs 66,576 bytes, which is beyond <see cref="MaxStorageValueSize"/> and would otherwise
        /// force a contract to split one key across several entries. The limit is 96 KiB, and it stays well
        /// within the largest item the VM can hold, so that a contract can read the value back.
        /// </remarks>
        public const int MaxStorageValueSizeFromIara = 98304;

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.GetContext.
        /// Gets the storage context for the current contract.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_GetContext = Register("System.Storage.GetContext", nameof(GetStorageContext), 1 << 4, CallFlags.ReadStates);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.GetReadOnlyContext.
        /// Gets the readonly storage context for the current contract.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_GetReadOnlyContext = Register("System.Storage.GetReadOnlyContext", nameof(GetReadOnlyContext), 1 << 4, CallFlags.ReadStates);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.AsReadOnly.
        /// Converts the specified storage context to a new readonly storage context.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_AsReadOnly = Register("System.Storage.AsReadOnly", nameof(AsReadOnly), 1 << 4, CallFlags.ReadStates);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.Get.
        /// Gets the entry with the specified key from the storage.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_Get = Register("System.Storage.Get", nameof(Get), 1 << 15, CallFlags.ReadStates);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.Find.
        /// Finds the entries from the storage.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_Find = Register("System.Storage.Find", nameof(Find), 1 << 15, CallFlags.ReadStates);

        /// <summary>
        /// Finds storage entries with the specified prefix, starting at an inclusive suffix.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_FindWithStart = Register("System.Storage.FindWithStart", nameof(FindWithStart), 1 << 15, CallFlags.ReadStates, Hardfork.HF_Huyao);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.Put.
        /// Puts a new entry into the storage.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_Put = Register("System.Storage.Put", nameof(Put), 1 << 15, CallFlags.WriteStates);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.Delete.
        /// Deletes an entry from the storage.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_Delete = Register("System.Storage.Delete", nameof(Delete), 1 << 15, CallFlags.WriteStates);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.Local.Get.
        /// Gets the entry with the specified key from the storage.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_Local_Get = Register("System.Storage.Local.Get", nameof(GetLocal), 1 << 15, CallFlags.ReadStates, Hardfork.HF_Faun);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.Local.Find.
        /// Finds the entries from the storage.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_Local_Find = Register("System.Storage.Local.Find", nameof(FindLocal), 1 << 15, CallFlags.ReadStates, Hardfork.HF_Faun);

        /// <summary>
        /// Finds storage entries for the current contract, starting at an inclusive suffix.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_Local_FindWithStart = Register("System.Storage.Local.FindWithStart", nameof(FindLocalWithStart), 1 << 15, CallFlags.ReadStates, Hardfork.HF_Huyao);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.Local.Put.
        /// Puts a new entry into the storage.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_Local_Put = Register("System.Storage.Local.Put", nameof(PutLocal), 1 << 15, CallFlags.WriteStates, Hardfork.HF_Faun);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Storage.Local.Delete.
        /// Deletes an entry from the storage.
        /// </summary>
        public static readonly InteropDescriptor System_Storage_Local_Delete = Register("System.Storage.Local.Delete", nameof(DeleteLocal), 1 << 15, CallFlags.WriteStates, Hardfork.HF_Faun);

        /// <summary>
        /// The implementation of System.Storage.GetContext.
        /// Gets the storage context for the current contract.
        /// </summary>
        /// <returns>The storage context for the current contract.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 12200)]
        protected internal StorageContext GetStorageContext()
        {
            int contractId = NativeContract.ContractManagement.GetContractId(SnapshotCache, CurrentScriptHash!)
                ?? throw new InvalidOperationException("This method can only be called by a deployed contract.");
            return new StorageContext
            {
                Id = contractId,
                IsReadOnly = false
            };
        }

        /// <summary>
        /// The implementation of System.Storage.GetReadOnlyContext.
        /// Gets the readonly storage context for the current contract.
        /// </summary>
        /// <returns>The storage context for the current contract.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 11933)]
        protected internal StorageContext GetReadOnlyContext()
        {
            int contractId = NativeContract.ContractManagement.GetContractId(SnapshotCache, CurrentScriptHash!)
                ?? throw new InvalidOperationException("This method can only be called by a deployed contract.");
            return new StorageContext
            {
                Id = contractId,
                IsReadOnly = true
            };
        }

        /// <summary>
        /// The implementation of System.Storage.AsReadOnly.
        /// Converts the specified storage context to a new readonly storage context.
        /// </summary>
        /// <param name="context">The storage context to convert.</param>
        /// <returns>The readonly storage context.</returns>
        [InteropPrice(Hardfork.HF_Huyao, 11233)]
        protected internal static StorageContext AsReadOnly(StorageContext context)
        {
            if (!context.IsReadOnly)
                context = new StorageContext
                {
                    Id = context.Id,
                    IsReadOnly = true
                };
            return context;
        }

        /// <summary>
        /// The implementation of System.Storage.Get.
        /// Gets the entry with the specified key from the storage.
        /// </summary>
        /// <param name="context">The context of the storage.</param>
        /// <param name="key">The key of the entry.</param>
        /// <returns>The value of the entry. Or <see langword="null"/> if the entry doesn't exist.</returns>
        [InteropPrice(Hardfork.HF_Huyao, ReadFromDiskPrice)]
        protected internal ReadOnlyMemory<byte>? Get(StorageContext context, byte[] key)
        {
            ValidateStorageKeyLength(key.Length, "Key", nameof(key));
            return SnapshotCache.TryGet(new StorageKey
            {
                Id = context.Id,
                Key = key
            })?.Value;
        }

        private void ValidateStorageKeyLength(long length, string description, string paramName)
        {
            if (length > MaxStorageKeySize && IsHardforkEnabled(Hardfork.HF_Iara))
                throw new ArgumentException($"{description} length {length} exceeds maximum allowed size of {MaxStorageKeySize} bytes.", paramName);
        }

        /// <summary>
        /// The implementation of System.Storage.Local.Get.
        /// Gets the entry with the specified key from the storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <returns>The value of the entry. Or <see langword="null"/> if the entry doesn't exist.</returns>
        [InteropPrice(Hardfork.HF_Huyao, ReadFromDiskPrice)]
        protected internal ReadOnlyMemory<byte>? GetLocal(byte[] key)
        {
            return Get(GetReadOnlyContext(), key);
        }

        /// <summary>
        /// The implementation of System.Storage.Find.
        /// Finds the entries from the storage.
        /// </summary>
        /// <param name="context">The context of the storage.</param>
        /// <param name="prefix">The prefix of keys to find.</param>
        /// <param name="options">The options of the search.</param>
        /// <returns>An iterator for the results.</returns>
        [InteropPrice(Hardfork.HF_Huyao, ReadFromDiskPrice)]
        protected internal IIterator Find(StorageContext context, byte[] prefix, FindOptions options)
        {
            var direction = ValidateFindOptions(options);
            ValidateStorageKeyLength(prefix.Length, "Prefix", nameof(prefix));
            var prefixKey = StorageKey.CreateSearchPrefix(context.Id, prefix);
            var snapshot = SnapshotCache;
            return new StorageIterator(snapshot.Find(prefixKey, direction).GetEnumerator(), prefix.Length, options, this, snapshot);
        }

        /// <summary>
        /// Finds storage entries with the specified prefix, starting at prefix + start (inclusive).
        /// If that key does not exist, returns the next key in the requested direction.
        /// </summary>
        /// <param name="context">The context of the storage.</param>
        /// <param name="prefix">The prefix of keys to find.</param>
        /// <param name="start">The starting key suffix, relative to the prefix. An empty suffix starts at the prefix itself.</param>
        /// <param name="options">The options of the search.</param>
        /// <returns>An iterator restricted to the specified contract and prefix.</returns>
        [InteropPrice(Hardfork.HF_Huyao, ReadFromDiskPrice)]
        protected internal IIterator FindWithStart(StorageContext context, byte[] prefix, byte[] start, FindOptions options)
        {
            var direction = ValidateFindOptions(options);
            if (prefix.Length > MaxStorageKeySize)
                ValidateStorageKeyLength(prefix.Length, "Prefix", nameof(prefix));
            else
                ValidateStorageKeyLength((long)prefix.Length + start.Length, "Combined prefix and start", nameof(start));
            var prefixKey = StorageKey.CreateSearchPrefix(context.Id, prefix);
            byte[] startKey = [.. prefixKey, .. start];
            var snapshot = SnapshotCache;
            var entries = snapshot.Seek(startKey, direction).TakeWhile(p => p.Key.StartsWith(prefixKey));
            return new StorageIterator(entries.GetEnumerator(), prefix.Length, options, this, snapshot);
        }

        /// <summary>
        /// ValidateFindOptions ensures System.Storage.Find-alike options are valid and throws an exception otherwise.
        /// </summary>
        /// <param name="options">Storage iterator options to validate.</param>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        /// <exception cref="ArgumentException"></exception>
        /// <returns>The direction of iteration.</returns>
        internal static SeekDirection ValidateFindOptions(FindOptions options)
        {
            if ((options & ~FindOptions.All) != 0)
                throw new ArgumentOutOfRangeException(nameof(options), $"Invalid find options: {options}");

            if (options.HasFlag(FindOptions.KeysOnly) &&
                (options.HasFlag(FindOptions.ValuesOnly) ||
                 options.HasFlag(FindOptions.DeserializeValues) ||
                 options.HasFlag(FindOptions.PickField0) ||
                 options.HasFlag(FindOptions.PickField1)))
            {
                throw new ArgumentException("KeysOnly cannot be used with ValuesOnly, DeserializeValues, PickField0, or PickField1", nameof(options));
            }

            if (options.HasFlag(FindOptions.ValuesOnly) && (options.HasFlag(FindOptions.KeysOnly) || options.HasFlag(FindOptions.RemovePrefix)))
                throw new ArgumentException("ValuesOnly cannot be used with KeysOnly or RemovePrefix", nameof(options));

            if (options.HasFlag(FindOptions.PickField0) && options.HasFlag(FindOptions.PickField1))
                throw new ArgumentException("PickField0 and PickField1 cannot be used together", nameof(options));

            if ((options.HasFlag(FindOptions.PickField0) || options.HasFlag(FindOptions.PickField1)) && !options.HasFlag(FindOptions.DeserializeValues))
                throw new ArgumentException("PickField0 or PickField1 requires DeserializeValues", nameof(options));

            return options.HasFlag(FindOptions.Backwards) ? SeekDirection.Backward : SeekDirection.Forward;
        }

        /// <summary>
        /// The implementation of System.Storage.Local.Find.
        /// Finds the entries from the storage.
        /// </summary>
        /// <param name="prefix">The prefix of keys to find.</param>
        /// <param name="options">The options of the search.</param>
        /// <returns>An iterator for the results.</returns>
        [InteropPrice(Hardfork.HF_Huyao, ReadFromDiskPrice)]
        protected internal IIterator FindLocal(byte[] prefix, FindOptions options)
        {
            return Find(GetReadOnlyContext(), prefix, options);
        }

        /// <summary>
        /// The implementation of System.Storage.Local.FindWithStart.
        /// Finds entries for the current contract, starting at prefix + start (inclusive).
        /// </summary>
        /// <param name="prefix">The prefix of keys to find.</param>
        /// <param name="start">The starting key suffix, relative to the prefix.</param>
        /// <param name="options">The options of the search.</param>
        /// <returns>An iterator restricted to the current contract and specified prefix.</returns>
        [InteropPrice(Hardfork.HF_Huyao, ReadFromDiskPrice)]
        protected internal IIterator FindLocalWithStart(byte[] prefix, byte[] start, FindOptions options)
        {
            return FindWithStart(GetReadOnlyContext(), prefix, start, options);
        }

        /// <summary>
        /// The implementation of System.Storage.Put.
        /// Puts a new entry into the storage.
        /// </summary>
        /// <param name="context">The context of the storage.</param>
        /// <param name="key">The key of the entry.</param>
        /// <param name="value">The value of the entry.</param>
        protected internal void Put(StorageContext context, byte[] key, byte[] value)
        {
            if (key.Length > MaxStorageKeySize)
                throw new ArgumentException($"Key length {key.Length} exceeds maximum allowed size of {MaxStorageKeySize} bytes.", nameof(key));
            // The hardfork only has to be consulted when the value is beyond the legacy limit, which keeps
            // the common path of small writes free of the hardfork lookup.
            if (value.Length > MaxStorageValueSize)
            {
                int maxValueSize = IsHardforkEnabled(Hardfork.HF_Iara) ? MaxStorageValueSizeFromIara : MaxStorageValueSize;
                if (value.Length > maxValueSize)
                    throw new ArgumentException($"Value length {value.Length} exceeds maximum allowed size of {maxValueSize} bytes.", nameof(value));
            }
            if (context.IsReadOnly) throw new ArgumentException("StorageContext is read-only", nameof(context));

            StorageKey skey = new()
            {
                Id = context.Id,
                Key = key
            };
            int newDataSize = CalculateChargableSize(skey, value, null, out var item);
            // Add item to the storage since CalculateChargableSize doesn't mark item as changed/added.
            if (item is null)
                SnapshotCache.Add(skey, item = new StorageItem());
            else
                item = SnapshotCache.GetAndChange(skey)!;

            AddFee(newDataSize * StoragePrice, true);
            item.Value = value;
        }

        /// <summary>
        /// Defines whether the record should be considered as existing if found in the contract storage.
        /// </summary>
        /// <param name="record">The record.</param>
        /// <param name="chargableValueSize">The actual size of record's value that should be charged.</param>
        /// <returns>Whether the record should be considered as existing if found in the contract storage.</returns>
        public delegate bool IsRecordTraceable(StorageItem record, out int chargableValueSize);

        /// <summary>
        /// Calculates the size of the storage item (in bytes) that should be payed for by the user if stored
        /// in the contract storage.
        /// </summary>
        /// <param name="skey">The stored item key.</param>
        /// <param name="value">The stored item value.</param>
        /// <param name="isTraceable">An optional delegate defining whether the already-exists path should be applied to the calculations in case if item is already present in the storage.</param>
        /// <param name="item">The old item stored by the given key (if exists).</param>
        /// <returns>The number of bytes the user should pay for.</returns>
        public int CalculateChargableSize(StorageKey skey, ReadOnlyMemory<byte> value, IsRecordTraceable? isTraceable, out StorageItem? item)
        {
            item = SnapshotCache.TryGet(skey);
            return CalculateChargableSize(skey, value, item, isTraceable);
        }

        /// <summary>
        /// Calculates the size of the storage item (in bytes) that should be payed for by the user if stored
        /// in the contract storage. Unlike the overload above, it doesn't read the old item from the storage and
        /// expects the caller to provide it.
        /// </summary>
        /// <param name="skey">The stored item key.</param>
        /// <param name="value">The stored item value.</param>
        /// <param name="item">The old item stored by the given key (if exists).</param>
        /// <param name="isTraceable">An optional delegate defining whether the already-exists path should be applied to the calculations in case if item is already present in the storage.</param>
        /// <returns>The number of bytes the user should pay for.</returns>
        public static int CalculateChargableSize(StorageKey skey, ReadOnlyMemory<byte> value, StorageItem? item, IsRecordTraceable? isTraceable)
        {
            int newDataSize;
            int chargableValueSize = item is null ? 0 : item.Value.Length;
            if (item is null || (isTraceable is not null && !isTraceable(item, out chargableValueSize)))
            {
                newDataSize = skey.Key.Length + value.Length;
            }
            else
            {
                if (value.Length == 0)
                    newDataSize = 0;
                else if (value.Length <= chargableValueSize)
                    newDataSize = (value.Length - 1) / 4 + 1;
                else if (chargableValueSize == 0)
                    newDataSize = value.Length;
                else
                    newDataSize = (chargableValueSize - 1) / 4 + 1 + value.Length - chargableValueSize;
            }
            return newDataSize;
        }

        /// <summary>
        /// The implementation of System.Storage.Local.Put.
        /// Puts a new entry into the storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        /// <param name="value">The value of the entry.</param>
        protected internal void PutLocal(byte[] key, byte[] value)
        {
            Put(GetStorageContext(), key, value);
        }

        /// <summary>
        /// The implementation of System.Storage.Delete.
        /// Deletes an entry from the storage.
        /// </summary>
        /// <param name="context">The context of the storage.</param>
        /// <param name="key">The key of the entry.</param>
        protected internal void Delete(StorageContext context, byte[] key)
        {
            if (context.IsReadOnly) throw new ArgumentException("StorageContext is read-only", nameof(context));
            ValidateStorageKeyLength(key.Length, "Key", nameof(key));
            SnapshotCache.Delete(new StorageKey
            {
                Id = context.Id,
                Key = key
            });
        }

        /// <summary>
        /// The implementation of System.Storage.Local.Delete.
        /// Deletes an entry from the storage.
        /// </summary>
        /// <param name="key">The key of the entry.</param>
        protected internal void DeleteLocal(byte[] key)
        {
            Delete(GetStorageContext(), key);
        }
    }
}
