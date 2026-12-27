// Copyright (C) 2015-2026 The Neo Project.
//
// UT_TaskManagerMailbox.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Akka.TestKit.MsTest;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;

namespace Neo.UnitTests.Network.P2P
{
    [TestClass]
    public class UT_TaskManagerMailbox : TestKit
    {
        TaskManagerMailbox uut;

        [TestCleanup]
        public void Cleanup()
        {
            Shutdown();
        }

        [TestInitialize]
        public void TestSetup()
        {
            ActorSystem system = Sys;
            var config = DefaultConfig;
            var akkaSettings = new Settings(system, config);
            uut = new TaskManagerMailbox(akkaSettings, config);
        }

        [TestMethod]
        public void ShallDrop_RequiresMatchingTypeAndHashes()
        {
            static TaskManager.NewTasks Tasks(InventoryType type, UInt256 hash) => new(InvPayload.Create(type, hash));
            var queue = new object[] { Tasks(InventoryType.Block, UInt256.Zero) };

            Assert.IsTrue(uut.ShallDrop(Tasks(InventoryType.Block, UInt256.Zero), queue));
            Assert.IsFalse(uut.ShallDrop(Tasks(InventoryType.TX, UInt256.Zero), queue));
            Assert.IsFalse(uut.ShallDrop(Tasks(InventoryType.Block, UInt256.Parse("0x" + new string('1', 64))), queue));
        }

        [TestMethod]
        public void TaskManager_Test_IsHighPriority()
        {
            // high priority
            Assert.IsTrue(uut.IsHighPriority(new TaskManager.Register(null!)));
            Assert.IsTrue(uut.IsHighPriority(new TaskManager.RestartTasks(null!)));

            // low priority
            // -> NewTasks: generic InvPayload
            Assert.IsFalse(uut.IsHighPriority(new TaskManager.NewTasks(new InvPayload { Hashes = null! })));

            // high priority
            // -> NewTasks: payload Block or Consensus
            Assert.IsTrue(uut.IsHighPriority(new TaskManager.NewTasks(new InvPayload { Type = InventoryType.Block, Hashes = null! })));
            Assert.IsTrue(uut.IsHighPriority(new TaskManager.NewTasks(new InvPayload { Type = InventoryType.Extensible, Hashes = null! })));

            // any random object should not have priority
            object obj = null;
            Assert.IsFalse(uut.IsHighPriority(obj));
        }
    }
}
