// Copyright (C) 2015-2026 The Neo Project.
//
// PriorityMessageQueue.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Akka.Dispatch;
using Akka.Dispatch.MessageQueues;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;

namespace Neo.IO.Actors
{
    internal class PriorityMessageQueue(
        Func<object, IEnumerable, bool> dropper,
        Func<object, bool> priorityGenerator,
        Func<object, int>? sizeGenerator = null,
        long maxQueuedBytes = long.MaxValue)
        : IMessageQueue, IUnboundedMessageQueueSemantics
    {
        private readonly record struct QueueEntry(Envelope Envelope, int Size);

        private readonly ConcurrentQueue<QueueEntry> _high = new();
        private readonly ConcurrentQueue<QueueEntry> _low = new();
        private readonly Func<object, IEnumerable, bool> _dropper = dropper;
        private readonly Func<object, bool> _priorityGenerator = priorityGenerator;
        private readonly Func<object, int>? _sizeGenerator = sizeGenerator;
        private readonly long _maxQueuedBytes = maxQueuedBytes;
        private long _queuedBytes;
        private int _idle = 1;

        public bool HasMessages => !_high.IsEmpty || !_low.IsEmpty;
        public int Count => _high.Count + _low.Count;
        internal long QueuedBytes => Interlocked.Read(ref _queuedBytes);

        public void CleanUp(IActorRef owner, IMessageQueue deadletters)
        {
            while (_high.TryDequeue(out var entry))
            {
                if (entry.Size > 0) Interlocked.Add(ref _queuedBytes, -entry.Size);
                deadletters?.Enqueue(owner, entry.Envelope);
            }
            while (_low.TryDequeue(out var entry))
            {
                if (entry.Size > 0) Interlocked.Add(ref _queuedBytes, -entry.Size);
                deadletters?.Enqueue(owner, entry.Envelope);
            }
        }

        public void Enqueue(IActorRef receiver, Envelope envelope)
        {
            Interlocked.Increment(ref _idle);
            if (envelope.Message is Idle) return;
            if (_dropper(envelope.Message, _high.Concat(_low).Select(p => p.Envelope.Message)))
                return;

            var size = _sizeGenerator?.Invoke(envelope.Message) ?? 0;
            if (size > 0 && !TryReserveBytes(size))
                return;

            var queue = _priorityGenerator(envelope.Message) ? _high : _low;
            queue.Enqueue(new QueueEntry(envelope, size));
        }

        public bool TryDequeue(out Envelope envelope)
        {
            if (_high.TryDequeue(out var entry) || _low.TryDequeue(out entry))
            {
                if (entry.Size > 0)
                    Interlocked.Add(ref _queuedBytes, -entry.Size);
                envelope = entry.Envelope;
                return true;
            }
            if (Interlocked.Exchange(ref _idle, 0) > 0)
            {
                envelope = new Envelope(Idle.Instance, ActorRefs.NoSender);
                return true;
            }
            envelope = default;
            return false;
        }

        private bool TryReserveBytes(int size)
        {
            while (true)
            {
                var current = Interlocked.Read(ref _queuedBytes);
                if (size > _maxQueuedBytes - current)
                    return false;
                if (Interlocked.CompareExchange(ref _queuedBytes, current + size, current) == current)
                    return true;
            }
        }
    }
}
