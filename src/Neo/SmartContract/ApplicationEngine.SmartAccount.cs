// Copyright (C) 2015-2026 The Neo Project.
//
// ApplicationEngine.SmartAccount.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Numerics;
using Boolean = Neo.VM.Types.Boolean;

namespace Neo.SmartContract
{
    public partial class ApplicationEngine
    {
        internal bool IsDryRun { get; set; }
        internal int ControllerVerifyDepth { get; private set; }
        internal UInt160? VerifyingAccountId { get; private set; }
        internal ulong VerifyingAccountVersion { get; private set; }

        /// <summary>
        /// Executes a SmartAccount controller verification script in an isolated read-only
        /// <see cref="TriggerType.Verification"/> sub-engine, enforcing strict stack isolation,
        /// nesting depth bounds, single Boolean <see langword="true"/> return, and exact femtoGAS metering.
        /// </summary>
        internal bool VerifyControllerScript(
            UInt160 accountId,
            ulong accountVersion,
            ReadOnlyMemory<byte> scriptBytes,
            ReadOnlyMemory<byte> proof,
            bool freeLive = false,
            IVerifiable? containerOverride = null)
        {
            if (ControllerVerifyDepth >= SmartAccountProtocol.MaxControllerVerifyDepth)
                return false;
            if (scriptBytes.IsEmpty || scriptBytes.Length > SmartAccountProtocol.ControllerScriptMaxBytes)
                return false;
            IVerifiable? container = containerOverride ?? ScriptContainer;
            if (container is null)
                return false;

            // Meter script loading bytes before parsing to prevent free 96 KiB parsing DoS.
            if (!freeLive)
            {
                if (IsHardforkEnabled(Hardfork.HF_Huyao))
                    AddFemtoGas((LoadScriptBasePrice + LoadScriptPricePerByte * scriptBytes.Length) * _execFeeFactor, false);
                else
                    AddFee((1L << 15) * ExecFeePicoFactor, false);
            }

            Script parsedScript;
            try
            {
                parsedScript = new Script(scriptBytes, true);
            }
            catch (BadScriptException)
            {
                return false;
            }

            long childGasBudget;
            if (freeLive)
            {
                childGasBudget = Helper.MaxVerificationGas;
            }
            else
            {
                BigInteger remainingFemto = _feeAmount - _feeConsumed;
                if (remainingFemto <= 0)
                    return false;
                BigInteger unit = FeeFactor * OpcodePriceMultiplier;
                BigInteger remainingDatoshi = (remainingFemto + unit - 1) / unit;
                childGasBudget = (long)BigInteger.Min(remainingDatoshi, Helper.MaxVerificationGas);
            }

            // Snapshot is cloned read-only and never committed. PersistingBlock is null to guarantee Verification semantics.
            using ApplicationEngine child = Create(
                TriggerType.Verification,
                container,
                SnapshotCache.CloneCache(),
                persistingBlock: null,
                settings: ProtocolSettings,
                gas: childGasBudget);

            child.ControllerVerifyDepth = ControllerVerifyDepth + 1;
            child.VerifyingAccountId = accountId;
            child.VerifyingAccountVersion = accountVersion;

            try
            {
                child.LoadScript(parsedScript, configureState: p =>
                {
                    p.CallFlags = CallFlags.ReadOnly;
                    p.CallType = ExecutionContextCallType.LoadedScript;
                });
                child.Push(proof);
                child.Execute();
            }
            finally
            {
                if (!freeLive && child._feeConsumed > 0)
                    AddFemtoGas(child._feeConsumed, false);
            }

            return child.State == VMState.HALT
                && child.ResultStack.Count == 1
                && child.ResultStack.Peek() is Boolean b
                && b.GetBoolean();
        }
    }
}
