// Copyright (C) 2015-2026 The Neo Project.
//
// OracleContract.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

#pragma warning disable IDE0051

using Neo.Cryptography;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract.Manifest;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Array = Neo.VM.Types.Array;

namespace Neo.SmartContract.Native
{
    /// <summary>
    /// The native Oracle service for NEO system.
    /// </summary>
    public sealed class OracleContract : NativeContract
    {
        private const int MaxUrlLength = 256;
        private const int MaxFilterLength = 128;
        private const int MaxCallbackLength = 32;
        private const int MaxUserDataLength = 512;
        private const long MinGasForResponse = 0_10000000;

        private const byte Prefix_Price = 5;
        private const byte Prefix_RequestId = 9;
        private const byte Prefix_Request = 7;
        private const byte Prefix_IdList = 6;

        [ContractEvent(0, name: "OracleRequest",
            "Id", ContractParameterType.Integer,
            "RequestContract", ContractParameterType.Hash160,
            "Url", ContractParameterType.String,
            "Filter", ContractParameterType.String)]
        [ContractEvent(1, name: "OracleResponse",
            "Id", ContractParameterType.Integer,
            "OriginalTx", ContractParameterType.Hash256)]
        internal OracleContract() : base() { }

        public override ImmutableHashSet<Hardfork?> Activations => [null, Hardfork.HF_Faun]; // Active from begining, but supported standards update at Faun.

        protected override void OnManifestCompose(IsHardforkEnabledDelegate hfChecker, ProtocolSettings settings, IReadOnlyStore snapshot, uint blockHeight, ContractManifest manifest)
        {
            if (hfChecker(settings, snapshot, Hardfork.HF_Faun, blockHeight))
            {
                manifest.SupportedStandards = ["NEP-30"];
            }
        }

        /// <summary>
        /// Sets the price for an Oracle request. Only committee members can call this method.
        /// </summary>
        /// <param name="snapshot">The snapshot used to write data.</param>
        /// <param name="price">The price for an Oracle request.</param>
        [ContractMethod(CpuFee = 1 << 15, RequiredCallFlags = CallFlags.States, CommitteeOnly = true)]
        private void SetPrice(DataCache snapshot, long price)
        {
            if (price <= 0) throw new ArgumentOutOfRangeException(nameof(price), "Price must be positive");

            snapshot.GetAndChange(CreateStorageKey(Prefix_Price))!.Set(price);
        }

        /// <summary>
        /// Gets the price for an Oracle request.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <returns>The price for an Oracle request, in the unit of datoshi, 1 datoshi = 1e-8 GAS.</returns>
        [ContractMethod(CpuFee = 1 << 15, RequiredCallFlags = CallFlags.ReadStates)]
        public long GetPrice(IReadOnlyStore snapshot)
        {
            return (long)(BigInteger)snapshot[CreateStorageKey(Prefix_Price)];
        }

        /// <summary>
        /// Finishes an Oracle response.
        /// </summary>
        /// <param name="engine">The engine used to check witness and read data.</param>
        /// <returns><see langword="true"/> if the response is finished; otherwise, <see langword="false"/>.</returns>
        [ContractMethod(RequiredCallFlags = CallFlags.States | CallFlags.AllowCall | CallFlags.AllowNotify)]
        private ContractTask Finish(ApplicationEngine engine)
        {
            if (engine.InvocationStack.Count != 2) throw new InvalidOperationException();
            if (engine.GetInvocationCounter() != 1) throw new InvalidOperationException();
            Transaction tx = (Transaction)engine.ScriptContainer!;
            OracleResponse? response = tx.GetAttribute<OracleResponse>();
            if (response == null) throw new ArgumentException("Oracle response not found");
            OracleRequest? request = GetRequest(engine.SnapshotCache, response.Id);
            if (request == null) throw new ArgumentException("Oracle request not found");
            if (engine.IsHardforkEnabled(Hardfork.HF_Iara))
            {
                var original = Ledger.GetTransaction(engine.SnapshotCache, request.OriginalTxid)
                    ?? throw new InvalidOperationException("Original Oracle request transaction not found");
                if (original.Signers.Any(p => Policy.IsBlocked(engine.SnapshotCache, p.Account)))
                    throw new InvalidOperationException("An original Oracle request signer is blocked");
            }
            engine.SendNotification(Hash, "OracleResponse", new Array() { response.Id, request.OriginalTxid.ToArray() });
            StackItem userData = BinarySerializer.Deserialize(request.UserData, engine.Limits);
            return engine.CallFromNativeContractAsync(Hash, request.CallbackContract, request.CallbackMethod, request.Url, userData, (int)response.Code, response.Result);
        }

        private UInt256 GetOriginalTxid(ApplicationEngine engine)
        {
            Transaction tx = (Transaction)engine.ScriptContainer!;
            OracleResponse? response = tx.GetAttribute<OracleResponse>();
            if (response is null) return tx.Hash;
            OracleRequest request = GetRequest(engine.SnapshotCache, response.Id)!;
            return request.OriginalTxid;
        }

        /// <summary>
        /// Gets a pending request with the specified id.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="id">The id of the request.</param>
        /// <returns>The pending request. Or <see langword="null"/> if no request with the specified id is found.</returns>
        public OracleRequest? GetRequest(IReadOnlyStore snapshot, ulong id)
        {
            var key = CreateStorageKey(Prefix_Request, id);
            return snapshot.TryGet(key, out var item) ? item.GetInteroperableClone<OracleRequest>() : null;
        }

        /// <summary>
        /// Gets all the pending requests.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <returns>All the pending requests.</returns>
        public IEnumerable<(ulong, OracleRequest)> GetRequests(IReadOnlyStore snapshot)
        {
            var key = CreateStorageKey(Prefix_Request);
            return snapshot.Find(key)
                .Select(p => (BinaryPrimitives.ReadUInt64BigEndian(p.Key.Key.Span[1..]), p.Value.GetInteroperableClone<OracleRequest>()));
        }

        /// <summary>
        /// Gets the requests with the specified url.
        /// </summary>
        /// <param name="snapshot">The snapshot used to read data.</param>
        /// <param name="url">The url of the requests.</param>
        /// <returns>All the requests with the specified url.</returns>
        public IEnumerable<(ulong, OracleRequest)> GetRequestsByUrl(IReadOnlyStore snapshot, string url)
        {
            var listKey = CreateStorageKey(Prefix_IdList, GetUrlHash(url));
            IdList? list = snapshot.TryGet(listKey, out var item) ? item.GetInteroperable<IdList>() : null;
            if (list is null) yield break;
            foreach (ulong id in list)
            {
                var key = CreateStorageKey(Prefix_Request, id);
                yield return (id, snapshot[key].GetInteroperableClone<OracleRequest>());
            }
        }

        private static ReadOnlySpan<byte> GetUrlHash(string url)
        {
            return Crypto.Hash160(url.ToStrictUtf8Bytes());
        }

        internal override ContractTask InitializeAsync(ApplicationEngine engine, Hardfork? hardfork)
        {
            if (hardfork == ActiveIn)
            {
                engine.SnapshotCache.Add(CreateStorageKey(Prefix_RequestId), new StorageItem(BigInteger.Zero));
                engine.SnapshotCache.Add(CreateStorageKey(Prefix_Price), new StorageItem(0_50000000));
            }
            return ContractTask.CompletedTask;
        }

        internal override async ContractTask PostPersistAsync(ApplicationEngine engine)
        {
            (UInt160 Account, BigInteger GAS)[]? nodes = null;
            foreach (Transaction tx in engine.PersistingBlock!.Transactions)
            {
                //Filter the response transactions
                OracleResponse? response = tx.GetAttribute<OracleResponse>();
                if (response is null) continue;

                //Remove the request from storage
                StorageKey key = CreateStorageKey(Prefix_Request, response.Id);
                // Don't need to seal because it's read-only
                var request = engine.SnapshotCache.TryGet(key)?.GetInteroperable<OracleRequest>();
                if (request == null) continue;
                engine.SnapshotCache.Delete(key);

                //Remove the id from IdList
                key = CreateStorageKey(Prefix_IdList, GetUrlHash(request.Url));
                using (var sealInterop = engine.SnapshotCache.GetAndChange(key)!.GetInteroperable(out IdList list))
                {
                    if (!list.Remove(response.Id)) throw new InvalidOperationException();
                    if (list.Count == 0) engine.SnapshotCache.Delete(key);
                }

                //Mint GAS for oracle nodes
                nodes ??= RoleManagement.GetDesignatedByRole(engine.SnapshotCache, Role.Oracle, engine.PersistingBlock.Index)
                    .Select(p => (Contract.CreateSignatureRedeemScript(p).ToScriptHash(), BigInteger.Zero))
                    .ToArray();
                if (nodes.Length > 0)
                {
                    int index = (int)(response.Id % (ulong)nodes.Length);
                    nodes[index].GAS += GetPrice(engine.SnapshotCache);
                }
            }
            if (nodes != null)
            {
                foreach (var (account, gas) in nodes)
                {
                    if (gas.Sign > 0)
                        await GAS.Mint(engine, account, gas, false);
                }
            }
        }

        [ContractMethod(RequiredCallFlags = CallFlags.States | CallFlags.AllowNotify)]
        private async ContractTask Request(ApplicationEngine engine, string url, string? filter, string callback,
            StackItem userData, long gasForResponse /* In the unit of datoshi, 1 datoshi = 1e-8 GAS */)
        {
            var urlSize = url.GetStrictUtf8ByteCount();
            if (urlSize > MaxUrlLength)
                throw new ArgumentException($"URL size {urlSize} bytes exceeds maximum allowed size of {MaxUrlLength} bytes.");

            var filterSize = filter is null ? 0 : filter.GetStrictUtf8ByteCount();
            if (filterSize > MaxFilterLength)
                throw new ArgumentException($"Filter size {filterSize} bytes exceeds maximum allowed size of {MaxFilterLength} bytes.");

            var callbackSize = callback.GetStrictUtf8ByteCount();
            if (callbackSize > MaxCallbackLength)
                throw new ArgumentException($"Callback size {callbackSize} bytes exceeds maximum allowed size of {MaxCallbackLength} bytes.");

            if (callback.StartsWith('_'))
                throw new ArgumentException("Callback cannot start with underscore.");

            var minimum = engine.IsHardforkEnabled(Hardfork.HF_Huyao)
                ? GetMinimumResponseBudget(engine) : MinGasForResponse;
            if (gasForResponse < minimum)
                throw new ArgumentException($"gasForResponse {gasForResponse} must be at least {minimum} Datoshi.");

            engine.AddFee(GetPrice(engine.SnapshotCache), true);

            //Mint gas for the response
            engine.AddFee(gasForResponse, true);
            await GAS.Mint(engine, Hash, gasForResponse, false);

            //Increase the request id
            var itemId = engine.SnapshotCache.GetAndChange(CreateStorageKey(Prefix_RequestId))!;
            var id = (ulong)(BigInteger)itemId;
            itemId.Add(1);

            // Put the request to storage
            if (!ContractManagement.IsContract(engine.SnapshotCache, engine.CallingScriptHash!))
                throw new InvalidOperationException("Only contracts can make Oracle requests");
            var request = new OracleRequest
            {
                OriginalTxid = GetOriginalTxid(engine),
                GasForResponse = gasForResponse,
                Url = url,
                Filter = filter,
                CallbackContract = engine.CallingScriptHash!,
                CallbackMethod = callback,
                UserData = BinarySerializer.Serialize(userData, MaxUserDataLength, engine.Limits.MaxStackSize)
            };
            engine.SnapshotCache.Add(CreateStorageKey(Prefix_Request, id), StorageItem.CreateSealed(request));

            //Add the id to the IdList
            using (var sealInterop = engine.SnapshotCache.GetAndChange
                (CreateStorageKey(Prefix_IdList, GetUrlHash(url)), () => new StorageItem(new IdList()))
                .GetInteroperable(out IdList list))
            {
                if (list.Count >= 256)
                    throw new InvalidOperationException("There are too many pending responses for this url");
                list.Add(id);
            }

            engine.SendNotification(Hash, "OracleRequest", new Array() {
                id,
                engine.CallingScriptHash!.ToArray(),
                url,
                filter ?? StackItem.Null
            });
        }

        // Calibrated against empty responses and finish with a no-op callback under
        // Huyao. This is a minimum estimate, not a guarantee for arbitrary callbacks,
        // future policy changes, or Oracle sets exceeding the witness size limits.
        internal long GetMinimumResponseBudget(ApplicationEngine engine)
        {
            var index = engine.GetPersistingIndex();
            var n = RoleManagement.GetDesignatedByRole(engine.SnapshotCache, Role.Oracle, index).Length;
            if (n == 0) return MinGasForResponse;
            var m = n - (n - 1) / 3;
            var parameters = new MultiSigContractParameters(m, n,
                m <= 16 ? (OpCode)((byte)OpCode.PUSH0 + m) : OpCode.PUSHINT8,
                n <= 16 ? (OpCode)((byte)OpCode.PUSH0 + n) : OpCode.PUSHINT8);
            var multisigFee = Helper.MultiSignatureContractCost(engine.ProtocolSettings, index, engine.ExecFeePicoFactor, parameters);

            // The native verify and finish wrappers each execute PUSH0, SYSCALL and RET.
            // All opcodes here have static prices, except the no-op callback's INITSLOT.
            long OpcodePrice(OpCode opcode) => engine.OpcodeV1(1, opcode, default);
            var wrapperPrice = OpcodePrice(OpCode.PUSH0) + OpcodePrice(OpCode.SYSCALL) + OpcodePrice(OpCode.RET);
            var wrapper = wrapperPrice * engine.ExecFeePicoFactor + engine.GetSysCallPrice(ApplicationEngine.System_Contract_CallNative);
            var methods = GetContractMethods(engine).Values;
            var verifyCpu = methods.Single(p => p.Descriptor.Name == "verify").CpuFee;
            var finishMethod = methods.Single(p => p.Descriptor.Name == "finish");
            var denominator = ApplicationEngine.FeeFactor * ApplicationEngine.OpcodePriceMultiplier;
            var verifyFee = (long)(wrapper + verifyCpu * ApplicationEngine.OpcodePriceMultiplier * engine.ExecFeePicoFactor).DivideCeiling(denominator);

            // The fixed response script calls the native Oracle contract, so the
            // dynamic Contract.Call base fee applies, but no disk-read surcharge.
            var callbackStats = new RunStats();
            callbackStats.CollectOpLength(4);
            var finishPrice = OpcodePrice(OpCode.NEWARRAY0) + OpcodePrice(OpCode.PUSH15)
                + 2 * OpcodePrice(OpCode.PUSHDATA1) + OpcodePrice(OpCode.SYSCALL)
                + ApplicationEngine.ContractCallPrice
                + engine.OpcodeV1(1, OpCode.INITSLOT, callbackStats) + OpcodePrice(OpCode.RET);
            var finishFee = (long)(wrapper + (finishPrice + finishMethod.CpuFee * ApplicationEngine.OpcodePriceMultiplier) * engine.ExecFeePicoFactor
                + engine.GetSysCallPrice(ApplicationEngine.System_Contract_Call)).DivideCeiling(denominator);
            if (Policy.IsWhitelistFeeContract(engine.SnapshotCache, Hash, finishMethod.Descriptor, out var fixedFee))
                finishFee = checked(finishFee + fixedFee.Value);

            // The role is limited to 32 nodes, so the counts use PUSH1..PUSH16
            // or PUSHINT8. Each signature and public key uses PUSHDATA1 + length.
            var invocationSize = 66 * m;
            var verificationSize = 35 * n + (m <= 16 ? 1 : 2) + (n <= 16 ? 1 : 2) + 5; // SYSCALL + token
            var size = Transaction.HeaderSize
                + 3 + 2 * (UInt160.Length + sizeof(WitnessScope)) // signer, attribute and witness counts; two unscoped signers
                + new OracleResponse().Size + OracleResponse.FixedScript.GetVarSize()
                + Witness.Empty.Size + invocationSize.GetVarSize() + invocationSize
                + verificationSize.GetVarSize() + verificationSize;
            var fee = checked(multisigFee + verifyFee + finishFee + size * Policy.GetFeePerByte(engine.SnapshotCache)
                + Policy.GetAttributeFeeV1(engine.SnapshotCache, (byte)TransactionAttributeType.OracleResponse));
            const long RoundingUnit = 0_01000000;
            return Math.Max(MinGasForResponse, checked((2 * fee + RoundingUnit - 1) / RoundingUnit * RoundingUnit));
        }

        [ContractMethod(CpuFee = 1 << 15)]
        private bool Verify(ApplicationEngine engine)
        {
            Transaction? tx = (Transaction?)engine.ScriptContainer;
            return tx?.GetAttribute<OracleResponse>() != null;
        }

        private class IdList : InteroperableList<ulong>
        {
            protected override ulong ElementFromStackItem(StackItem item)
            {
                return (ulong)item.GetInteger();
            }

            protected override StackItem ElementToStackItem(ulong element)
            {
                return element;
            }
        }
    }
}
