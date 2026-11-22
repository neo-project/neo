// Copyright (C) 2015-2026 The Neo Project.
//
// UT_SmartAccountAuthorization.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.UnitTests.Extensions;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Array = Neo.VM.Types.Array;
using ByteString = Neo.VM.Types.ByteString;

namespace Neo.UnitTests.SmartContract.Native
{
    /// <summary>
    /// Authority of the two administration entrypoints of the minimal core
    /// (spec §7.1/§8): <c>installModule</c>/<c>removeModule</c> and the
    /// simplified <c>unfreezeAccount</c> accept the custody witness OR the
    /// witness of an already installed validator instance, and nothing else.
    /// </summary>
    [TestClass]
    public class UT_SmartAccountAuthorization
    {
        private static readonly UInt160 ForeignCustody = UInt160.Parse("0x0404040404040404040404040404040404040404");

        private static byte[] ProfileBytes(string name, bool isolation, bool hook) =>
            Encoding.UTF8.GetBytes(
                $"{{\"profileVersion\":{SmartAccountModuleProtocol.ModuleProfileVersion}," +
                $"\"moduleType\":\"{(hook ? "hook" : "validator")}\",\"contractName\":\"{name}\"," +
                $"\"capabilities\":{{\"instanceIsolation\":{isolation.ToString().ToLowerInvariant()}}}}}");

        /// <summary>
        /// A deployed module: the profile and lifecycle callbacks every instance
        /// kind must expose, the two routing callbacks when it is a validator,
        /// and a governance surface that re-enters the core so the module's own
        /// contract witness is the only authority those calls present.
        /// </summary>
        private static ContractState DeployModule(DataCache snapshot, int number, bool isolation = true,
            bool hook = false)
        {
            string name = $"Module{number}";
            byte[] profile = ProfileBytes(name, isolation, hook);

            using var script = new ScriptBuilder();
            List<ContractMethodDescriptor> methods = new();
            void Method(string methodName, ContractParameterType result, bool safe,
                Action<ScriptBuilder> body, params ContractParameterType[] parameters)
            {
                methods.Add(new ContractMethodDescriptor
                {
                    Name = methodName,
                    ReturnType = result,
                    Safe = safe,
                    Offset = script.Length,
                    Parameters = parameters.Select((type, index) => new ContractParameterDefinition
                    {
                        Name = $"p{index}",
                        Type = type,
                    }).ToArray(),
                });
                if (parameters.Length != 0)
                    script.Emit(OpCode.INITSLOT, new byte[] { 0, (byte)parameters.Length });
                body(script);
                script.Emit(OpCode.RET);
            }
            static void CoreCall(ScriptBuilder builder, string method, int count)
            {
                builder.EmitPush(count).Emit(OpCode.PACK)
                    .EmitPush((int)CallFlags.All).EmitPush(method)
                    .EmitPush(NativeContract.SmartAccount.Hash)
                    .EmitSysCall(ApplicationEngine.System_Contract_Call);
            }
            // A void core method still answers with the call result on the stack,
            // so the forwarding method has to consume it before returning nothing.
            static void CoreCallVoid(ScriptBuilder builder, string method, int count)
            {
                CoreCall(builder, method, count);
                builder.Emit(OpCode.DROP);
            }

            Method("getModuleProfile", ContractParameterType.String, true, builder => builder.EmitPush(profile));
            foreach (string lifecycle in new[] { "onInstall", "onUninstall" })
                Method(lifecycle, ContractParameterType.Void, false, _ => { },
                    ContractParameterType.Hash160, ContractParameterType.Integer,
                    ContractParameterType.Integer, ContractParameterType.Array);
            if (!hook)
            {
                // The routing callbacks belong to validators only; a hook must
                // install without them (spec §7.1 table 10).
                Method("validateUserOp", ContractParameterType.Boolean, true, builder => builder.EmitPush(true),
                    ContractParameterType.Hash160, ContractParameterType.ByteArray, ContractParameterType.Array);
                Method("onUserOpComplete", ContractParameterType.Void, false, _ => { },
                    ContractParameterType.Hash160, ContractParameterType.Array, ContractParameterType.Any);
            }
            // PACK takes the top of the stack as element 0, so the arguments are
            // pushed in reverse to rebuild the positional call array.
            Method("admin", ContractParameterType.Integer, false, builder =>
            {
                builder.Emit(OpCode.LDARG3).Emit(OpCode.LDARG2).Emit(OpCode.LDARG1).Emit(OpCode.LDARG0);
                CoreCall(builder, "installModule", 4);
            }, ContractParameterType.Hash160, ContractParameterType.Integer,
                ContractParameterType.Hash160, ContractParameterType.Array);
            Method("adminRemove", ContractParameterType.Void, false, builder =>
            {
                builder.Emit(OpCode.LDARG2).Emit(OpCode.LDARG1).Emit(OpCode.LDARG0);
                CoreCallVoid(builder, "removeModule", 3);
            }, ContractParameterType.Hash160, ContractParameterType.Integer, ContractParameterType.Array);
            Method("adminThaw", ContractParameterType.Void, false, builder =>
            {
                builder.Emit(OpCode.LDARG0);
                CoreCallVoid(builder, "unfreezeAccount", 1);
            }, ContractParameterType.Hash160);

            ContractState contract = TestUtils.GetContract(script.ToArray());
            contract.Id = number;
            contract.Manifest.Name = name;
            contract.Manifest.Abi.Methods = methods.ToArray();
            snapshot.AddContract(contract.Hash, contract);
            return contract;
        }

        private static Array Descriptor(DataCache snapshot, UInt160 id, BigInteger moduleId) =>
            (Array)UT_SmartAccount.Success(snapshot, "getModule", [id, moduleId]);

        private static Array Control(DataCache snapshot, UInt160 id) =>
            (Array)UT_SmartAccount.Success(snapshot, "getAccount", [id]);

        [TestMethod]
        public void InstallModuleIsCustodyGatedAndHandsValidationToTheInstance()
        {
            var snapshot = UT_SmartAccount.Snapshot();
            UInt160 id = UT_SmartAccount.Register(snapshot);
            ContractState module = DeployModule(snapshot, 900);
            int validatorType = SmartAccountModuleProtocol.ModuleTypeCodeValidator;

            using (var foreign = UT_SmartAccount.Invoke(snapshot, "installModule",
                [id, validatorType, module.Hash, new object[0]], signers: [ForeignCustody]))
                Assert.AreEqual(VMState.FAULT, foreign.State, "Only the custody witness may install a module.");

            BigInteger moduleId = UT_SmartAccount.Success(snapshot, "installModule",
                [id, validatorType, module.Hash, new object[0]], signers: [UT_SmartAccount.Custody]).GetInteger();
            Assert.AreEqual(BigInteger.One, moduleId);

            Array descriptor = Descriptor(snapshot, id, moduleId);
            Assert.HasCount(12, descriptor);
            Assert.AreEqual(validatorType, descriptor[1].GetInteger());
            Assert.AreEqual(module.Hash, new UInt160(descriptor[2].GetSpan()));
            Assert.AreEqual(new BigInteger(module.Id), descriptor[3].GetInteger(), "contractId");
            Assert.AreEqual(BigInteger.One, descriptor[7].GetInteger(), "moduleRevision");
            Assert.AreEqual(BigInteger.One, descriptor[8].GetInteger(), "credentialGeneration");
            Assert.AreEqual(SHA256.HashData(ProfileBytes("Module900", true, false)).ToHexString(),
                descriptor[6].GetSpan().ToArray().ToHexString(),
                "the recorded profile digest is the digest of the deployed profile");
            Assert.IsTrue(descriptor[9].GetBoolean(), "instanceIsolation comes from the module profile");
            Assert.IsFalse(descriptor[10].GetBoolean(), "the core negotiates no message capability");
            Assert.IsFalse(descriptor[11].GetBoolean(), "the core negotiates no threshold membership");

            var page = (Array)UT_SmartAccount.Success(snapshot, "getModules", [id, "validator", 0, 8]);
            Assert.AreEqual(moduleId, ((Array)page[0])[0].GetInteger());
            Assert.AreEqual(BigInteger.Zero, page[1].GetInteger(), "a single page has no further cursor");
            Assert.AreEqual(BigInteger.One, page[2].GetInteger(), "the install advanced the configuration nonce");
            Assert.IsTrue(UT_SmartAccount.Success(snapshot, "isModuleInstalled",
                [id, "validator", module.Hash, new byte[0]]).GetBoolean());
            Assert.IsFalse(UT_SmartAccount.Success(snapshot, "isModuleInstalled",
                [id, "hook", module.Hash, new byte[0]]).GetBoolean(),
                "the instance is registered under exactly one module type");

            Assert.IsFalse(Control(snapshot, id)[7].GetBoolean(),
                "the first validator closes the built-in custody route");
            using (var builtIn = UT_SmartAccount.Invoke(snapshot, "executeUserOp",
                [id, UT_SmartAccount.Operation(snapshot, id, NativeContract.StdLib.Hash, "serialize", [7])]))
                Assert.AreEqual(VMState.FAULT, builtIn.State,
                    "No operation may still route to the built-in custody signature.");

            BigInteger routedNonce = UT_SmartAccount.Success(snapshot, "getNonce",
                [id, moduleId, new byte[32]]).GetInteger();
            var routed = UT_SmartAccount.Operation(snapshot, id, NativeContract.StdLib.Hash, "serialize", [7],
                nonce: routedNonce, sign: false, validatorId: moduleId);
            Assert.IsInstanceOfType<ByteString>(UT_SmartAccount.Success(snapshot, "executeUserOp", [id, routed]));

            UT_SmartAccount.Success(snapshot, "removeModule", [id, moduleId, new object[0]],
                signers: [UT_SmartAccount.Custody]);
            Assert.HasCount(0, Descriptor(snapshot, id, moduleId));
            Assert.IsTrue(Control(snapshot, id)[7].GetBoolean(),
                "removing the last validator re-opens the built-in custody route");
            Assert.IsInstanceOfType<ByteString>(UT_SmartAccount.Success(snapshot, "executeUserOp",
                [id, UT_SmartAccount.Operation(snapshot, id, NativeContract.StdLib.Hash, "serialize", [7])]));
            using (var twice = UT_SmartAccount.Invoke(snapshot, "removeModule", [id, moduleId, new object[0]],
                signers: [UT_SmartAccount.Custody]))
                Assert.AreEqual(VMState.FAULT, twice.State, "A missing instance cannot be removed twice.");
        }

        [TestMethod]
        public void AnInstalledModuleWitnessAdministersTheModuleModelAndTheThaw()
        {
            var snapshot = UT_SmartAccount.Snapshot();
            UInt160 id = UT_SmartAccount.Register(snapshot);
            int validatorType = SmartAccountModuleProtocol.ModuleTypeCodeValidator;
            ContractState governance = DeployModule(snapshot, 901);
            BigInteger governanceId = UT_SmartAccount.Success(snapshot, "installModule",
                [id, validatorType, governance.Hash, new object[0]], signers: [UT_SmartAccount.Custody]).GetInteger();

            ContractState second = DeployModule(snapshot, 902);
            using (var bare = UT_SmartAccount.Invoke(snapshot, "installModule",
                [id, validatorType, second.Hash, new object[0]], signers: []))
                Assert.AreEqual(VMState.FAULT, bare.State, "A caller with no witness installs nothing.");

            // The governance module is the caller, so its contract witness is the
            // only authority presented: no custody signer takes part.
            BigInteger secondId = UT_SmartAccount.Success(snapshot, "admin",
                [id, validatorType, second.Hash, new object[0]], signers: [],
                target: governance.Hash).GetInteger();
            Assert.AreEqual(new BigInteger(2), secondId);
            Assert.IsTrue(UT_SmartAccount.Success(snapshot, "isModuleInstalled",
                [id, "validator", second.Hash, new byte[0]]).GetBoolean());

            // The same witness removes an instance the custody key installed.
            UT_SmartAccount.Success(snapshot, "adminRemove", [id, governanceId, new object[0]],
                signers: [], target: second.Hash);
            Assert.HasCount(0, Descriptor(snapshot, id, governanceId));

            // Freeze under custody, then thaw with the module witness alone: the
            // core holds no thaw timelock of its own.
            UT_SmartAccount.Success(snapshot, "freezeAccount", [id], signers: [UT_SmartAccount.Custody]);
            Assert.AreEqual((int)SmartAccountStatus.Frozen, Control(snapshot, id)[1].GetInteger());
            UT_SmartAccount.Success(snapshot, "adminThaw", [id], signers: [], target: second.Hash);
            Assert.AreEqual((int)SmartAccountStatus.Active, Control(snapshot, id)[1].GetInteger());
            Assert.AreEqual(BigInteger.MinusOne,
                UT_SmartAccount.Success(snapshot, "getAuthorizedModuleId", [id, 1]).GetInteger(),
                "Outside a callback no module instance is authorized.");
        }

        /// <summary>
        /// Registration installs modules atomically through the pinned action
        /// shape <c>[1, moduleType, contractHash, profileDigest, initData]</c>
        /// (spec §7.1/§11.1). The declared digest must be the digest of the
        /// profile the deployed code actually returns.
        /// </summary>
        [TestMethod]
        public void RegistrationInstallsModulesAtomicallyAgainstTheDeclaredDigest()
        {
            var snapshot = UT_SmartAccount.Snapshot();
            ContractState module = DeployModule(snapshot, 905);
            int validatorType = SmartAccountModuleProtocol.ModuleTypeCodeValidator;
            byte[] digest = SHA256.HashData(ProfileBytes("Module905", true, false));
            object[] action = [SmartAccountModuleProtocol.ActionInstallModule, validatorType,
                module.Hash, digest, new object[0]];

            UInt160 id = SmartAccountProtocol.GetAccountId(UT_SmartAccount.Custody, UT_SmartAccount.Salt);
            UT_SmartAccount.Success(snapshot, "createAccount",
                [id, UT_SmartAccount.Custody, UT_SmartAccount.Salt, 0, new object[] { action }]);

            Assert.AreEqual(BigInteger.One, Descriptor(snapshot, id, BigInteger.One)[7].GetInteger(),
                "the registration action installed the module with revision 1");
            Assert.IsFalse(Control(snapshot, id)[7].GetBoolean(),
                "a validator installed at registration closes the built-in custody route");
            BigInteger packed = UT_SmartAccount.Success(snapshot, "getNonce",
                [id, BigInteger.One, new byte[32]]).GetInteger();
            Assert.AreEqual(BigInteger.Zero, packed & ((BigInteger.One << 64) - 1),
                "the installed validator owns a fresh channel with an empty sequence");

            // A digest that does not match the deployed profile aborts the whole
            // registration: no account, no instance.
            ContractState other = DeployModule(snapshot, 906);
            byte[] salt = new byte[32];
            salt[0] = 1;
            UInt160 otherId = SmartAccountProtocol.GetAccountId(UT_SmartAccount.Custody, salt);
            object[] wrongAction = [SmartAccountModuleProtocol.ActionInstallModule, validatorType,
                other.Hash, new byte[32], new object[0]];
            using (var mismatch = UT_SmartAccount.Invoke(snapshot, "createAccount",
                [otherId, UT_SmartAccount.Custody, salt, 0, new object[] { wrongAction }]))
            {
                Assert.AreEqual(VMState.FAULT, mismatch.State);
                Assert.Contains(SmartAccountModuleProtocol.ErrorModuleCodeBindingMismatch,
                    mismatch.FaultException!.Message);
            }
            Assert.IsFalse(((Array)UT_SmartAccount.Success(snapshot, "getAccount", [otherId]))[0].GetBoolean(),
                "a failed registration action leaves no account behind");
        }

        [TestMethod]
        public void ModuleAdministrationAcceptsOnlyTheTwoV4TypesAndKnownAccounts()
        {
            var snapshot = UT_SmartAccount.Snapshot();
            UInt160 id = UT_SmartAccount.Register(snapshot);
            ContractState validator = DeployModule(snapshot, 903);
            ContractState hookModule = DeployModule(snapshot, 904, hook: true);

            // 0 names nothing, 2 is the retired display alias, 3 and 5 never
            // existed as v4 install codes (spec §7.1).
            foreach (int undefinedType in new[] { 0, 2, 3, 5 })
                using (var undefined = UT_SmartAccount.Invoke(snapshot, "installModule",
                    [id, undefinedType, validator.Hash, new object[0]], signers: [UT_SmartAccount.Custody]))
                    Assert.AreEqual(VMState.FAULT, undefined.State,
                        $"type {undefinedType} is not a v4 install code");

            // A hook installs as type 4 and needs no routing callbacks: the core
            // never routes a hook, so it must not demand validateUserOp.
            BigInteger hookId = UT_SmartAccount.Success(snapshot, "installModule",
                [id, SmartAccountModuleProtocol.ModuleTypeCodeHook, hookModule.Hash, new object[0]],
                signers: [UT_SmartAccount.Custody]).GetInteger();
            Assert.AreEqual(SmartAccountModuleProtocol.ModuleTypeCodeHook,
                Descriptor(snapshot, id, hookId)[1].GetInteger());
            Assert.IsTrue(Control(snapshot, id)[7].GetBoolean(),
                "a hook owns no validation, so the built-in custody route stays open");
            using (var hookNonce = UT_SmartAccount.Invoke(snapshot, "getNonce", [id, hookId, new byte[32]]))
                Assert.AreEqual(VMState.FAULT, hookNonce.State, "A hook has no routing credential.");
            using (var routedHook = UT_SmartAccount.Invoke(snapshot, "executeUserOp",
                [id, UT_SmartAccount.Operation(snapshot, id, NativeContract.StdLib.Hash, "serialize", [7],
                    sign: false, validatorId: hookId)]))
                Assert.AreEqual(VMState.FAULT, routedHook.State, "A hook is never a routing target.");

            // Eight hooks per account is the cap; the ninth is refused with the
            // hook limit, not the validator limit.
            for (int i = 1; i < SmartAccountModuleProtocol.MaxHookModuleInstances; i++)
                UT_SmartAccount.Success(snapshot, "installModule",
                    [id, SmartAccountModuleProtocol.ModuleTypeCodeHook, hookModule.Hash, new object[0]],
                    signers: [UT_SmartAccount.Custody]);
            var full = (Array)UT_SmartAccount.Success(snapshot, "getModules", [id, "hook", 0, 8]);
            Assert.HasCount(SmartAccountModuleProtocol.MaxHookModuleInstances, (Array)full[0]);
            var overLimit = UT_SmartAccount.Invoke(snapshot, "installModule",
                [id, SmartAccountModuleProtocol.ModuleTypeCodeHook, hookModule.Hash, new object[0]],
                signers: [UT_SmartAccount.Custody]);
            using (overLimit)
            {
                Assert.AreEqual(VMState.FAULT, overLimit.State);
                Assert.Contains(SmartAccountModuleProtocol.ErrorModuleLimitHook,
                    overLimit.FaultException!.Message);
            }

            using (var native = UT_SmartAccount.Invoke(snapshot, "installModule",
                [id, SmartAccountModuleProtocol.ModuleTypeCodeValidator, NativeContract.Ledger.Hash,
                    new object[0]], signers: [UT_SmartAccount.Custody]))
                Assert.AreEqual(VMState.FAULT, native.State, "A native contract is never a module.");
            using (var missing = UT_SmartAccount.Invoke(snapshot, "removeModule", [id, 77, new object[0]],
                signers: [UT_SmartAccount.Custody]))
                Assert.AreEqual(VMState.FAULT, missing.State, "An unknown module id is not removable.");
            using (var unknown = UT_SmartAccount.Invoke(snapshot, "installModule",
                [ForeignCustody, SmartAccountModuleProtocol.ModuleTypeCodeValidator, validator.Hash,
                    new object[0]], signers: [UT_SmartAccount.Custody]))
                Assert.AreEqual(VMState.FAULT, unknown.State, "An unregistered account has no module model.");

            var emptyPage = (Array)UT_SmartAccount.Success(snapshot, "getModules", [id, "validator", 0, 8]);
            Assert.HasCount(0, (Array)emptyPage[0]);
        }
    }
}
