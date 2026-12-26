// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ContractPermission.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.ECC;
using Neo.Extensions.Factories;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using Neo.VM.Types;

namespace Neo.UnitTests.SmartContract.Manifest
{
    [TestClass]
    public class UT_ContractPermission
    {
        [TestMethod]
        public void TestDeserialize()
        {
            // null
            ContractPermission contractPermission = ContractPermission.DefaultPermission;
            Struct s = (Struct)contractPermission.ToStackItem();

            contractPermission = s.ToInteroperable<ContractPermission>();
            Assert.IsTrue(contractPermission.Contract.IsWildcard);
            Assert.IsTrue(contractPermission.Methods.IsWildcard);

            // not null
            contractPermission = new ContractPermission()
            {
                Contract = ContractPermissionDescriptor.Create(UInt160.Zero),
                Methods = WildcardContainer<string>.Create("test")
            };
            s = (Struct)contractPermission.ToStackItem();

            contractPermission = s.ToInteroperable<ContractPermission>();
            Assert.IsFalse(contractPermission.Contract.IsWildcard);
            Assert.IsFalse(contractPermission.Methods.IsWildcard);
            Assert.AreEqual(UInt160.Zero, contractPermission.Contract.Hash);
            Assert.AreEqual("test", contractPermission.Methods[0]);
        }

        [TestMethod]
        public void TestIsAllowed()
        {
            ContractManifest contractManifest1 = TestUtils.CreateDefaultManifest();
            ContractPermission contractPermission1 = new()
            {
                Contract = ContractPermissionDescriptor.Create(UInt160.Zero),
                Methods = WildcardContainer<string>.CreateWildcard()
            };
            Assert.IsTrue(contractPermission1.IsAllowed(new() { Hash = UInt160.Zero, Nef = null!, Manifest = contractManifest1 }, "AAA"));

            ContractManifest contractManifest2 = TestUtils.CreateDefaultManifest();
            ContractPermission contractPermission2 = new()
            {
                Contract = ContractPermissionDescriptor.Create(UInt160.Parse("0x0000000000000000000000000000000000000001")),
                Methods = WildcardContainer<string>.CreateWildcard()
            };
            Assert.IsFalse(contractPermission2.IsAllowed(new() { Hash = UInt160.Zero, Nef = null!, Manifest = contractManifest2 }, "AAA"));

            byte[] privateKey3 = RandomNumberFactory.NextBytes(32);
            ECPoint publicKey3 = ECCurve.Secp256r1.G * privateKey3;
            ContractManifest contractManifest3 = TestUtils.CreateDefaultManifest();
            contractManifest3.Groups = [new ContractGroup() { PubKey = publicKey3, Signature = null! }];
            ContractPermission contractPermission3 = new()
            {
                Contract = ContractPermissionDescriptor.Create(publicKey3),
                Methods = WildcardContainer<string>.CreateWildcard()
            };
            Assert.IsTrue(contractPermission3.IsAllowed(new() { Hash = UInt160.Zero, Nef = null!, Manifest = contractManifest3 }, "AAA"));

            byte[] privateKey41 = RandomNumberFactory.NextBytes(32);
            ECPoint publicKey41 = ECCurve.Secp256r1.G * privateKey41;
            byte[] privateKey42 = RandomNumberFactory.NextBytes(32);
            ECPoint publicKey42 = ECCurve.Secp256r1.G * privateKey42;
            ContractManifest contractManifest4 = TestUtils.CreateDefaultManifest();
            contractManifest4.Groups = [new ContractGroup() { PubKey = publicKey42, Signature = null! }];
            ContractPermission contractPermission4 = new()
            {
                Contract = ContractPermissionDescriptor.Create(publicKey41),
                Methods = WildcardContainer<string>.CreateWildcard()
            };
            Assert.IsFalse(contractPermission4.IsAllowed(new() { Hash = UInt160.Zero, Nef = null!, Manifest = contractManifest4 }, "AAA"));
        }
    }
}
