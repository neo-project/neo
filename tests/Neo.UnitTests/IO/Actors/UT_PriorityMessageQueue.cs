// Copyright (C) 2015-2026 The Neo Project.
//
// UT_PriorityMessageQueue.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IO.Actors;
using System.Collections;

namespace Neo.UnitTests.IO.Actors
{
    [TestClass]
    public class UT_PriorityMessageQueue
    {
        private static Envelope Env(object message) => new(message, ActorRefs.NoSender);

        [TestMethod]
        public void Enqueue_Dequeue_RespectsPriority()
        {
            var queue = new PriorityMessageQueue(
                dropper: static (_, _) => false,
                priorityGenerator: static msg => msg is string s && s == "high");

            queue.Enqueue(ActorRefs.NoSender, Env("low"));
            queue.Enqueue(ActorRefs.NoSender, Env("high"));
            Assert.IsTrue(queue.HasMessages);
            Assert.AreEqual(2, queue.Count);

            Assert.IsTrue(queue.TryDequeue(out var first));
            Assert.AreEqual("high", first.Message);
            Assert.IsTrue(queue.TryDequeue(out var second));
            Assert.AreEqual("low", second.Message);
        }

        [TestMethod]
        public void Dropper_PreventsEnqueue()
        {
            var queue = new PriorityMessageQueue(
                dropper: static (_, _) => true,
                priorityGenerator: static _ => false);

            queue.Enqueue(ActorRefs.NoSender, Env("x"));
            Assert.IsFalse(queue.HasMessages);
            Assert.AreEqual(0, queue.Count);
        }

        [TestMethod]
        public void Idle_Message_IsNotQueued_ButCanBeSyntheticDequeued()
        {
            var queue = new PriorityMessageQueue(
                dropper: static (_, _) => false,
                priorityGenerator: static _ => false);

            queue.Enqueue(ActorRefs.NoSender, Env(Idle.Instance));
            Assert.IsFalse(queue.HasMessages);
            // After an enqueue (even Idle), TryDequeue may synthesize Idle once.
            Assert.IsTrue(queue.TryDequeue(out var idle));
            Assert.AreSame(Idle.Instance, idle.Message);
            Assert.IsFalse(queue.TryDequeue(out _));
        }

        [TestMethod]
        public void CleanUp_IsNoOp()
        {
            var queue = new PriorityMessageQueue(static (_, _) => false, static _ => false);
            queue.CleanUp(ActorRefs.NoSender, null!);
        }

        [TestMethod]
        public void ByteBudget_DropsOverflowingSizedMessages_AndReleasesOnDequeueAndCleanUp()
        {
            var queue = new PriorityMessageQueue(
                dropper: static (_, _) => false,
                priorityGenerator: static msg => msg is byte[],
                sizeGenerator: static msg => msg is byte[] b ? b.Length : 0,
                maxQueuedBytes: 100);

            queue.Enqueue(ActorRefs.NoSender, Env(new byte[60]));
            queue.Enqueue(ActorRefs.NoSender, Env(new byte[40]));
            Assert.AreEqual(100L, queue.QueuedBytes);
            Assert.AreEqual(2, queue.Count);

            // Over-budget sized message is dropped, while unsized control message still enqueues.
            queue.Enqueue(ActorRefs.NoSender, Env(new byte[1]));
            queue.Enqueue(ActorRefs.NoSender, Env("control"));
            Assert.AreEqual(100L, queue.QueuedBytes);
            Assert.AreEqual(3, queue.Count);

            // Dequeue high-priority sized message frees 60 bytes so another 50-byte message fits.
            Assert.IsTrue(queue.TryDequeue(out var first));
            Assert.IsInstanceOfType<byte[]>(first.Message);
            Assert.AreEqual(40L, queue.QueuedBytes);

            queue.Enqueue(ActorRefs.NoSender, Env(new byte[50]));
            Assert.AreEqual(90L, queue.QueuedBytes);

            // CleanUp drains both high and low queues, resets QueuedBytes, and forwards to deadletters if non-null.
            var deadLetters = new PriorityMessageQueue(static (_, _) => false, static _ => false);
            queue.CleanUp(ActorRefs.NoSender, deadLetters);
            Assert.AreEqual(0L, queue.QueuedBytes);
            Assert.AreEqual(0, queue.Count);
            Assert.AreEqual(3, deadLetters.Count);
        }
    }
}
