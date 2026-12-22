// Copyright (C) 2015-2026 The Neo Project.
//
// TransactionRouter.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Akka.Routing;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using System;

namespace Neo.Ledger
{
    internal class TransactionRouter(NeoSystem system) : UntypedActor
    {
        public record Preverify(Transaction Transaction, bool Relay);
        public record PreverifyCompleted(Transaction Transaction, bool Relay, VerifyResult Result);

        private readonly NeoSystem _system = system;

        protected override void OnReceive(object message)
        {
            if (message is not Preverify preverify) return;
            var send = new PreverifyCompleted(preverify.Transaction, preverify.Relay,
                    Verify(preverify.Transaction, _system.Settings, _system.StoreView));
            _system.Blockchain.Tell(send, Sender);
        }

        // The cheap size and state checks go first: a transaction that is oversized, expired, blocked
        // or underpaid is rejected without verifying its signatures, which cost CPU the sender never pays for.
        internal static VerifyResult Verify(Transaction transaction, ProtocolSettings settings, DataCache snapshot)
        {
            if (transaction.Size > Transaction.MaxTransactionSize) return VerifyResult.OverSize;
            VerifyResult result = transaction.VerifyStateDependentPrecheck(settings, snapshot, out _, out _);
            return result == VerifyResult.Succeed ? transaction.VerifyStateIndependent(settings) : result;
        }

        internal static Props Props(NeoSystem system)
        {
            return Akka.Actor.Props.Create(() => new TransactionRouter(system)).WithRouter(new SmallestMailboxPool(Environment.ProcessorCount));
        }
    }
}
