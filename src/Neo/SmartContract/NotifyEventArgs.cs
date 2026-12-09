// Copyright (C) 2015-2026 The Neo Project.
//
// NotifyEventArgs.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.VM;
using Neo.VM.Types;
using System;
using Array = Neo.VM.Types.Array;

namespace Neo.SmartContract
{
    /// <summary>
    /// The <see cref="EventArgs"/> of <see cref="ApplicationEngine.Notify"/>.
    /// </summary>
    public class NotifyEventArgs : EventArgs, IInteroperable
    {
        /// <summary>
        /// The container that containing the executed script.
        /// </summary>
        public IVerifiable? ScriptContainer { get; }

        /// <summary>
        /// The script hash of the contract that sends the log.
        /// </summary>
        public UInt160 ScriptHash { get; }

        /// <summary>
        /// The name of the event.
        /// </summary>
        public string EventName { get; }

        /// <summary>
        /// The arguments of the event.
        /// </summary>
        public Array State { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="NotifyEventArgs"/> class.
        /// </summary>
        /// <param name="container">The container that containing the executed script.</param>
        /// <param name="scriptHash">The script hash of the contract that sends the log.</param>
        /// <param name="eventName">The name of the event.</param>
        /// <param name="state">The arguments of the event.</param>
        public NotifyEventArgs(IVerifiable? container, UInt160 scriptHash, string eventName, Array state)
        {
            ScriptContainer = container;
            ScriptHash = scriptHash;
            EventName = eventName;
            State = state;
        }

        public void FromStackItem(StackItem stackItem)
        {
            throw new NotSupportedException();
        }

        public StackItem ToStackItem()
        {
            return new Array()
            {
                ScriptHash.ToArray(),
                EventName,
                State.DeepCopy(true),
            };
        }

        public StackItem ToStackItem(ApplicationEngine engine)
        {
            // Note (#4815): Remove the HF_Domovoi switch after paired Testnet
            // replays stopped exactly at block 4,144,000. The 105 transactions
            // that used the old false path FAULTed in both variants and applied
            // no state changes. Both complete stores had 10,387,215 identical
            // entries (SHA-256 FD7383461038250BE00DD0B3EB4BF4CD81B908AF32996C3727129AB3083F38D5).
            // This establishes equality for the observed chain through Domovoi.
            /* Previous code:
            if (engine.IsHardforkEnabled(Hardfork.HF_Domovoi))
            {
                return new Array()
                {
                    ScriptHash.ToArray(),
                    EventName,
                    State.DeepCopy(true)
                };
            }

            return new Array()
                {
                    ScriptHash.ToArray(),
                    EventName,
                    State
                };
            */
            return new Array()
            {
                ScriptHash.ToArray(),
                EventName,
                State.DeepCopy(true)
            };
        }
    }
}
