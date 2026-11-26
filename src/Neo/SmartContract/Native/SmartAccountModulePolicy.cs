// Copyright (C) 2015-2026 The Neo Project.
//
// SmartAccountModulePolicy.cs file belongs to the neo project and is free software distributed under the MIT software
// license, see the accompanying file LICENSE in the main directory of the repository or
// http://www.opensource.org/licenses/mit-license.php for more details.
//
// Redistribution and use in source and binary forms with or without modifications are permitted.

// GENERATED from neo-os-sa implementations/native/core/SmartAccount/ — do not edit here; regenerate via scripts/sync_native_smartaccount.py

using Neo.Cryptography;
using Neo.Extensions;
using Neo.IO;
using Neo.Json;
using Neo.Persistence;
using Neo.SmartContract.Manifest;
using Neo.VM.Types;
using System;
using System.Linq;
using System.Text;
using Array = Neo.VM.Types.Array;

namespace Neo.SmartContract.Native
{
    /// <summary> Minimal module admission for the native core (spec §7.1/§12): the module must be a deployed
    /// non-protocol contract, it must declare the callback surface the core itself calls, its canonical profile must
    /// be readable and it must retain its code identity for as long as it is installed.
    ///
    /// Admission checks the declared format. Spending and recovery policy remain the responsibility of the installed
    /// modules. </summary>
    internal static class SmartAccountModulePolicy
    {
        /// <summary>A module address must be a deployed, non-protocol contract that the network has not blocked.</summary>
        internal static ContractState RequireDeployed(IReadOnlyStore snapshot, UInt160 module)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            ArgumentNullException.ThrowIfNull(module);
            if (module == UInt160.Zero || module == SmartAccountProtocol.ServiceHash || NativeContract.IsNative(module)
                || NativeContract.Policy.IsBlocked(snapshot, module))
                throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorOperationMalformed} The module is zero, native or blocked.");
            return NativeContract.ContractManagement.GetContract(snapshot, module)
                ?? throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleNotInstalled} The module is not deployed.");
        }

        /// <summary> Deployment code identity: SHA-256 over the deployed NEF bytes only. The manifest is NOT part of
        /// this digest — manifest continuity is carried by the 0x52 profile digest — so the recorded 32 bytes are the
        /// exact code the instance was installed against (spec §3.6/§7.3). </summary>
        internal static UInt256 CodeHash(ContractState contract)
        {
            ArgumentNullException.ThrowIfNull(contract);
            return new UInt256(contract.Nef.ToArray().Sha256());
        }

        private static ContractMethodDescriptor? FindMethod(ContractState contract, string name, int arguments) =>
            contract.Manifest.Abi.GetMethod(name, arguments);

        internal static bool HasMethod(ContractState contract, string name, int arguments) =>
            FindMethod(contract, name, arguments) is not null;

        internal static void RequireMethod(ContractState contract, string name, ContractParameterType result,
            bool? safe, params ContractParameterType[] parameters)
        {
            var method = FindMethod(contract, name, parameters.Length)
                ?? throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The module must expose {name}/{parameters.Length}.");
            if (method.ReturnType != result || (safe.HasValue && method.Safe != safe.Value)
                || method.Offset < 0 || method.Offset >= contract.Script.Length
                || !method.Parameters.Select(p => p.Type).SequenceEqual(parameters))
                throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The module has an invalid {name} callback ABI.");
        }

        /// <summary> The callback surface the core itself calls (spec §7.1 table 10). The profile reader and both
        /// lifecycle callbacks are required of every instance kind. Validators must provide the routing callbacks;
        /// hooks must provide preCheck and postCheck. Recovery seats are not routed. A missing-method fault is not
        /// catchable, so the whole shape is checked before the instance is bound. Validation must be declared safe:
        /// it can then never write, whatever call flags a caller passes. </summary>
        internal static void AssertCallbackAbi(ContractState contract, ModuleInstance module)
        {
            if (!module.IsValidator && !module.IsHook && !module.IsRecovery)
                throw new InvalidOperationException(SmartAccountModuleProtocol.ErrorModuleTypeUnsupported);
            RequireMethod(contract, "onInstall", ContractParameterType.Void, null,
                ContractParameterType.Hash160, ContractParameterType.Integer,
                ContractParameterType.Integer, ContractParameterType.Array);
            RequireMethod(contract, "onUninstall", ContractParameterType.Void, null,
                ContractParameterType.Hash160, ContractParameterType.Integer,
                ContractParameterType.Integer, ContractParameterType.Array);
            if (module.IsHook)
            {
                RequireMethod(contract, "preCheck", ContractParameterType.ByteArray, null,
                    ContractParameterType.Hash160, ContractParameterType.Array);
                RequireMethod(contract, "postCheck", ContractParameterType.Void, null,
                    ContractParameterType.Hash160, ContractParameterType.Array,
                    ContractParameterType.Any, ContractParameterType.ByteArray);
            }
            if (!module.IsValidator) return;
            if (module.MessageCapability)
                RequireMethod(contract, "isValidSignature", ContractParameterType.Boolean, true,
                    ContractParameterType.Hash160, ContractParameterType.Hash160, ContractParameterType.Integer,
                    ContractParameterType.Integer, ContractParameterType.ByteArray, ContractParameterType.Array);
            RequireMethod(contract, "validateUserOp", ContractParameterType.Boolean, true,
                ContractParameterType.Hash160, ContractParameterType.ByteArray, ContractParameterType.Array);
            RequireMethod(contract, "onUserOpComplete", ContractParameterType.Void, null,
                ContractParameterType.Hash160, ContractParameterType.Array, ContractParameterType.Any);
            if (module.HookPlanner)
                RequireMethod(contract, "planHooks", ContractParameterType.Array, true,
                    ContractParameterType.Hash160, ContractParameterType.ByteArray, ContractParameterType.Array);
        }

        /// <summary> Canonical-profile binding (spec §7.3/§12). The module's own read-only <c>getModuleProfile()</c>
        /// is read once; its SHA-256 becomes the recorded profile digest, so the descriptor is derived from the code
        /// that is actually deployed instead of from an installer declaration. The read carries no write permission. </summary>
        internal static async ContractTask BindProfileAsync(ApplicationEngine engine, ModuleInstance module,
            ContractState contract)
        {
            RequireMethod(contract, "getModuleProfile", ContractParameterType.String, true);
            StackItem reply = (await engine.CallFromNativeContractRawAsync(SmartAccountProtocol.ServiceHash,
                contract.Hash, "getModuleProfile", CallFlags.ReadStates))!;
            // The declared ABI is String and the core does not coerce it: the
            // bytes hashed below are the ones the profile call actually returned.
            if (reply is not ByteString profileBytes
                || profileBytes.Size is 0 or > SmartAccountModuleProtocol.ModuleProfileBytesMax)
                throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} getModuleProfile must return a bounded String.");
            byte[] json = profileBytes.GetSpan().ToArray();
            string profileJson;
            try
            {
                profileJson = Utility.StrictUTF8.GetString(json);
            }
            catch (DecoderFallbackException exception)
            {
                // A profile that is not UTF-8 is not the canonical profile (§9.1/§17).
                throw new FormatException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The module profile is not valid UTF-8.",
                    exception);
            }
            JObject profile;
            try
            {
                profile = JObject.Parse(profileJson) as JObject
                    ?? throw new FormatException(
                        $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The module profile is not a JSON object.");
            }
            catch (Exception exception) when (exception is not InvalidOperationException)
            {
                throw new FormatException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The module profile is not canonical JSON.",
                    exception);
            }
            if (profile["profileVersion"] is not JNumber version
                || version.Value != SmartAccountModuleProtocol.ModuleProfileVersion)
                throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The module profile version is not supported.");
            if (profile["moduleType"] is not JString moduleType
                || moduleType.GetString() != SmartAccountModuleProtocol.ModuleTypeName(module.ModuleType))
                throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleTypeUnsupported} The module profile declares a different module type.");
            if (profile["contractName"] is not JString name || string.IsNullOrWhiteSpace(name.Value)
                || name.Value != contract.Manifest.Name)
                throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The module profile names a different contract.");
            if (profile["capabilities"] is not JObject capabilities)
                throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The module profile has no capability object.");
            bool instanceIsolation = RequireCapability(capabilities, "instanceIsolation");
            bool member = RequireCapability(capabilities, "thresholdMemberEligible");
            bool message = RequireCapability(capabilities, "messageCapability");
            bool governance = OptionalCapability(capabilities, "governance");
            bool planner = OptionalCapability(capabilities, "hookPlanner");
            if ((!module.IsValidator && (message || member || governance || planner))
                || capabilities["compositeLayer"] is not JNumber layer
                || (layer.Value != 0 && layer.Value != 1)
                || (!module.IsValidator && layer.Value == 1))
                throw new InvalidOperationException(SmartAccountModuleProtocol.ErrorModuleTypeUnsupported);

            // All profile tokens except the manifest name come from a fixed grammar.
            // Comparing the original text also rejects duplicate keys and alternate spellings.
            bool configure = FindMethod(contract, "configure", 4) is not null;
            string callbacks = module.IsHook ? "\"preCheck\",\"postCheck\"" : module.IsRecovery ? ""
                : "\"validateUserOp\",\"onUserOpComplete\"" + (message ? ",\"isValidSignature\"" : "")
                + (planner ? ",\"planHooks\"" : "");
            static string Flag(bool value) => value ? "true" : "false";
            string canonical = "{\"callbacks\":[" + callbacks + "],\"capabilities\":{\"compositeLayer\":"
                + (layer.Value == 0 ? "0" : "1") + (governance ? ",\"governance\":true" : "")
                + (planner ? ",\"hookPlanner\":true" : "")
                + ",\"instanceIsolation\":" + Flag(instanceIsolation)
                + ",\"messageCapability\":" + Flag(message) + ",\"thresholdMemberEligible\":" + Flag(member)
                + "},\"contractName\":\"" + EscapeProfileName(name.Value)
                + "\",\"lifecycle\":[\"onInstall\",\"onUninstall\"" + (configure ? ",\"configure\"" : "")
                + "],\"moduleType\":\"" + moduleType.Value + "\",\"profileVersion\":1}";
            if (!string.Equals(profileJson, canonical, StringComparison.Ordinal))
                throw new InvalidOperationException(SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch);
            if (configure)
                RequireMethod(contract, "configure", ContractParameterType.Void, null,
                    ContractParameterType.Hash160, ContractParameterType.Integer,
                    ContractParameterType.Integer, ContractParameterType.Array);
            module.ProfileSha256 = json.Sha256();
            module.InstanceIsolation = instanceIsolation;
            module.ThresholdMemberEligible = member;
            module.MessageCapability = message;
            module.CompositeLayer = layer.Value == 1;
            module.Governance = governance;
            module.HookPlanner = planner;
            AssertCallbackAbi(contract, module);
        }

        // Encode only mandatory JSON escapes. In particular a non-ASCII manifest
        // name is encoded as UTF-8, not as a sequence of optional Unicode escapes.
        private static string EscapeProfileName(string name)
        {
            var text = new StringBuilder(name.Length);
            foreach (char c in name)
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\b': text.Append("\\b"); break;
                    case '\f': text.Append("\\f"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    case < ' ': text.Append("\\u").Append(((int)c).ToString("x4")); break;
                    default: text.Append(c); break;
                }
            return text.ToString();
        }

        private static bool RequireCapability(JObject capabilities, string name)
        {
            if (capabilities[name] is not JBoolean value)
                throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The module profile must declare the {name} capability.");
            return value.Value;
        }

        private static bool OptionalCapability(JObject capabilities, string name)
        {
            if (capabilities[name] is null) return false;
            if (capabilities[name] is not JBoolean value || !value.Value)
                throw new InvalidOperationException(
                    $"{SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch} The optional {name} capability is true-only.");
            return true;
        }

        /// <summary> Code-identity continuity (spec §3.6): the deployment id is the global deployment slot (a destroy-and-redeploy
        /// at the same script hash cannot reuse it) and every code or manifest update of that slot bumps the counter, so an equal
        /// pair names exactly the revision whose Nef hash the instance record captured at install. </summary>
        internal static void AssertCodeBinding(ContractState? contract, ModuleInstance module)
        {
            if (contract is null || (ulong)contract.Id != module.ContractId ||
                contract.UpdateCounter != module.UpdateCounter)
                throw new InvalidOperationException(SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch);
        }

        internal static void CaptureCodeBinding(ModuleInstance module, ContractState contract)
        {
            module.ContractHash = contract.Hash;
            module.ContractId = (ulong)contract.Id;
            module.UpdateCounter = contract.UpdateCounter;
            module.NefSha256 = CodeHash(contract).ToArray();
        }
    }
}
