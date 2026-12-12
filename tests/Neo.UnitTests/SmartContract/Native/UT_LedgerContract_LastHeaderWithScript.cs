// Copyright (C) 2015-2026 The Neo Project.
//
// UT_LedgerContract_LastHeaderWithScript.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using System;
using System.Text;

namespace Neo.UnitTests.SmartContract.Native
{
    [TestClass]
    public class UT_LedgerContract_LastHeaderWithScript
    {
        /// <summary>A chain where Iara is activated from genesis, or is not activated.</summary>
        private static TestBlockchain.TestNeoSystem CreateChain(bool fromIara)
        {
            var system = new TestBlockchain.TestNeoSystem(TestProtocolSettings.Default);
            if (fromIara)
            {
                // The hardfork is activated the way the governance activation records it.
                using var snapshot = system.GetSnapshotCache();
                snapshot.Add(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes("Iara")), new StorageItem(0u));
                snapshot.Commit();
            }
            Import(system, []);
            return system;
        }

        /// <summary>Persists the blocks without verifying them.</summary>
        private static void Import(TestBlockchain.TestNeoSystem system, Block[] blocks)
        {
            var inbox = Inbox.Create(system.ActorSystem);
            inbox.Send(system.Blockchain, new Blockchain.Import(blocks, Verify: false));
            Assert.IsInstanceOfType<Blockchain.ImportCompleted>(inbox.Receive(TimeSpan.FromSeconds(10)));
        }

        /// <summary>A block after the current one, whose header carries a script or leaves it out.</summary>
        private static Block CreateBlock(TestBlockchain.TestNeoSystem system, uint version, bool carryScript)
        {
            using var snapshot = system.GetSnapshotCache();
            var block = TestUtils.MakeBlock(snapshot, NativeContract.Ledger.CurrentHash(snapshot), 0);
            block.Header.Version = version;
            if (!carryScript)
                block.Header.Witness = new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = ReadOnlyMemory<byte>.Empty };
            return block;
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void LastHeaderWithScript_FollowsHeaderVersion(bool fromIara)
        {
            using var system = CreateChain(fromIara);
            Assert.IsNull(NativeContract.Ledger.GetLastHeaderWithScript(system.StoreView));

            var legacy = CreateBlock(system, version: 0, carryScript: true);
            Import(system, [legacy]);
            Assert.IsNull(NativeContract.Ledger.GetLastHeaderWithScript(system.StoreView));

            var first = CreateBlock(system, version: 1, carryScript: true);
            Import(system, [first]);
            Assert.AreEqual(first.Hash, NativeContract.Ledger.GetLastHeaderWithScript(system.StoreView)?.Hash);

            var scriptless = CreateBlock(system, version: 1, carryScript: false);
            Import(system, [scriptless]);
            Assert.AreEqual(scriptless.Index, NativeContract.Ledger.CurrentIndex(system.StoreView));
            Assert.AreEqual(first.Hash, NativeContract.Ledger.GetLastHeaderWithScript(system.StoreView)?.Hash);

            var next = CreateBlock(system, version: 1, carryScript: true);
            Import(system, [next]);
            Assert.AreEqual(next.Hash, NativeContract.Ledger.GetLastHeaderWithScript(system.StoreView)?.Hash);
        }
    }
}
