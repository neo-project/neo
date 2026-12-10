// Copyright (C) 2015-2026 The Neo Project.
//
// OracleReplayTrace.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.

using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using System;
using System.IO;
using System.Linq;

namespace Neo.Ledger
{
    /// <summary>
    /// Opt-in, read-only trace for the two blocks around a historical Oracle response.
    /// This is temporary investigation code for #4897, not a consensus change.
    /// </summary>
    internal static class OracleReplayTrace
    {
        private static readonly string? Path = Environment.GetEnvironmentVariable("NEO_ORACLE_TRACE_PATH");
        private static readonly uint? Height = uint.TryParse(Environment.GetEnvironmentVariable("NEO_ORACLE_TRACE_HEIGHT"), out uint height)
            ? height : null;

        internal static void Record(Block block, string stage, DataCache snapshot,
            Transaction? transaction = null, ApplicationEngine? engine = null)
        {
            if (string.IsNullOrWhiteSpace(Path) || !Height.HasValue ||
                (block.Index != Height.Value && block.Index != Height.Value + 1))
                return;

            var requests = NativeContract.Oracle.GetRequests(snapshot)
                .Select(p => new
                {
                    id = p.Item1,
                    originalTxid = p.Item2.OriginalTxid.ToString(),
                    gasForResponse = p.Item2.GasForResponse
                }).ToArray();
            var observation = new
            {
                time = DateTimeOffset.UtcNow,
                block = block.Index,
                stage,
                txid = transaction?.Hash.ToString(),
                vmState = engine?.State.ToString(),
                feeConsumed = engine?.FeeConsumed,
                fault = engine?.FaultException?.ToString(),
                oracleGasBalance = NativeContract.GAS.BalanceOf(snapshot, NativeContract.Oracle.Hash).ToString(),
                requests
            };
            File.AppendAllText(Path, System.Text.Json.JsonSerializer.Serialize(observation) + Environment.NewLine);
        }
    }
}
