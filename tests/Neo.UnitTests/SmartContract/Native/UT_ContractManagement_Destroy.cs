// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ContractManagement_Destroy.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using System;

namespace Neo.UnitTests.SmartContract.Native
{
    [TestClass]
    public class UT_ContractManagement_Destroy
    {
        private const uint Height = 1000;
        private const long DestroyStorageItemPrice = 1 << 15;

        [TestMethod]
        [DataRow(0, 0L)]
        [DataRow(1, DestroyStorageItemPrice)]
        [DataRow(100, 100 * DestroyStorageItemPrice)]
        public void Destroy_ChargesPerStorageItemFromJackalope(int items, long expectedExtraFee)
        {
            long legacy = Destroy(items, jackalope: false, out int legacyItems);
            long jackalope = Destroy(items, jackalope: true, out int jackalopeItems);

            Assert.AreEqual(0, legacyItems);
            Assert.AreEqual(0, jackalopeItems);
            Assert.AreEqual(expectedExtraFee, jackalope - legacy);
        }

        private static long Destroy(int items, bool jackalope, out int remainingItems)
        {
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.ContractManagement.Hash, "destroy");
            script.Emit(OpCode.DROP);
            script.Emit(OpCode.RET);
            var manifest = TestUtils.CreateManifest("destroySelf", ContractParameterType.Void);
            var contract = TestUtils.GetContract(script.ToArray(), manifest);

            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            snapshot.AddContract(contract.Hash, contract);
            for (int i = 0; i < items; i++)
            {
                snapshot.Add(new StorageKey { Id = contract.Id, Key = new[] { (byte)i } }, new StorageItem());
            }

            // Hardforks after Huyao are activated on-chain via the Policy contract storage.
            if (jackalope)
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, "Jackalope"u8.ToArray()), new StorageItem(Height));
            var settings = TestProtocolSettings.Default;
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot,
                new Block
                {
                    Header = new Header
                    {
                        Index = Height,
                        Timestamp = 1_000_000,
                        PrevHash = UInt256.Zero,
                        MerkleRoot = UInt256.Zero,
                        NextConsensus = UInt160.Zero,
                        Witness = Witness.Empty
                    },
                    Transactions = []
                }, settings);
            using var invocation = new ScriptBuilder();
            invocation.EmitDynamicCall(contract.Hash, "destroySelf");
            engine.LoadScript(invocation.ToArray());
            Assert.AreEqual(jackalope, engine.IsHardforkEnabled(Hardfork.HF_Jackalope));

            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.IsNull(NativeContract.ContractManagement.GetContract(snapshot, contract.Hash));
            remainingItems = 0;
            foreach (var _ in snapshot.Find(StorageKey.CreateSearchPrefix(contract.Id, ReadOnlySpan<byte>.Empty)))
                remainingItems++;
            return engine.FeeConsumed;
        }
    }
}
