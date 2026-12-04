// Copyright (C) 2015-2026 The Neo Project.
//
// UT_ProtocolSettings.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.ECC;
using Neo.Wallets;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Neo.UnitTests
{
    [TestClass]
    public class UT_ProtocolSettings
    {
        [TestMethod]
        public void CheckFirstLetterOfAddresses()
        {
            UInt160 min = UInt160.Parse("0x0000000000000000000000000000000000000000");
            Assert.AreEqual('N', min.ToAddress(TestProtocolSettings.Default.AddressVersion)[0]);
            UInt160 max = UInt160.Parse("0xffffffffffffffffffffffffffffffffffffffff");
            Assert.AreEqual('N', max.ToAddress(TestProtocolSettings.Default.AddressVersion)[0]);
        }

        [TestMethod]
        public void Default_Network_should_be_mainnet_Network_value()
        {
            var mainNetNetwork = 0x334F454Eu;
            Assert.AreEqual(mainNetNetwork, TestProtocolSettings.Default.Network);
        }

        [TestMethod]
        public void TestGetMemoryPoolMaxTransactions()
        {
            Assert.AreEqual(50000, TestProtocolSettings.Default.MemoryPoolMaxTransactions);
        }

        [TestMethod]
        public void TestGetMillisecondsPerBlock()
        {
            Assert.AreEqual((uint)15000, (uint)TestProtocolSettings.Default.MillisecondsPerBlock);
        }

        [TestMethod]
        public void HardForkTestBAndNotA()
        {
            string json = CreateHFSettings("\"HF_Basilisk\": 4120000");

            var file = Path.GetTempFileName();
            File.WriteAllText(file, json);
            ProtocolSettings settings = ProtocolSettings.Load(file);
            File.Delete(file);

            Assert.AreEqual((uint)0, settings.Hardforks[Hardfork.HF_Aspidochelone]);
            Assert.AreEqual((uint)4120000, settings.Hardforks[Hardfork.HF_Basilisk]);

            // Check IsHardforkEnabled

            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Aspidochelone, 0));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Aspidochelone, 10));
            Assert.IsFalse(settings.IsHardforkEnabled(Hardfork.HF_Basilisk, 0));
            Assert.IsFalse(settings.IsHardforkEnabled(Hardfork.HF_Basilisk, 10));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Basilisk, 4120000));
        }

        [TestMethod]
        public void HardForkTestAAndNotB()
        {
            string json = CreateHFSettings("\"HF_Aspidochelone\": 0");

            var file = Path.GetTempFileName();
            File.WriteAllText(file, json);
            ProtocolSettings settings = ProtocolSettings.Load(file);
            File.Delete(file);

            Assert.AreEqual((uint)0, settings.Hardforks[Hardfork.HF_Aspidochelone]);
            Assert.IsFalse(settings.Hardforks.ContainsKey(Hardfork.HF_Basilisk));

            // Check IsHardforkEnabled

            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Aspidochelone, 0));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Aspidochelone, 10));
            Assert.IsFalse(settings.IsHardforkEnabled(Hardfork.HF_Basilisk, 0));
            Assert.IsFalse(settings.IsHardforkEnabled(Hardfork.HF_Basilisk, 10));
            Assert.IsFalse(settings.IsHardforkEnabled(Hardfork.HF_Basilisk, 4120000));
        }

        [TestMethod]
        public void HardForkTestNone()
        {
            var json = CreateHFSettings("");
            var file = Path.GetTempFileName();

            File.WriteAllText(file, json);
            var settings = ProtocolSettings.Load(file);
            File.Delete(file);

            Assert.AreEqual((uint)0, settings.Hardforks[Hardfork.HF_Aspidochelone]);
            Assert.AreEqual((uint)0, settings.Hardforks[Hardfork.HF_Basilisk]);

            // Check IsHardforkEnabled

            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Aspidochelone, 0));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Aspidochelone, 10));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Basilisk, 0));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Basilisk, 10));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Faun, 10));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Gorgon, 10));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Huyao, 10));
            Assert.IsTrue(settings.IsHardforkEnabled(Hardfork.HF_Iara, 10));
        }

        [TestMethod]
        public void HardForkTestAMoreThanB()
        {
            string json = CreateHFSettings("\"HF_Aspidochelone\": 4120001, \"HF_Basilisk\": 4120000");
            var file = Path.GetTempFileName();
            File.WriteAllText(file, json);
            Assert.ThrowsExactly<ArgumentException>(() => _ = ProtocolSettings.Load(file));
            File.Delete(file);
        }

        [TestMethod]
        public void StandbyValidators_FollowTheRecordTheyBelongTo()
        {
            // Read the property before deriving: a derived record must never inherit a list that
            // was computed for the committee it just replaced.
            ECPoint[] original = [.. TestProtocolSettings.Default.StandbyValidators];
            ECPoint[] other = Enumerable.Range(41, 7).Select(i => new KeyPair(System.Security.Cryptography.SHA256.HashData([(byte)i])).PublicKey).ToArray();

            ProtocolSettings derived = TestProtocolSettings.Default with { StandbyCommittee = other };

            Assert.IsTrue(original.SequenceEqual(TestProtocolSettings.Default.StandbyValidators));
            Assert.IsTrue(other.SequenceEqual(derived.StandbyValidators));
            Assert.IsTrue(original.SequenceEqual(TestProtocolSettings.Default.StandbyValidators));

            ProtocolSettings fewer = derived with { ValidatorsCount = 4 };
            Assert.AreEqual(4, fewer.StandbyValidators.Count);
            Assert.IsTrue(other.Take(4).SequenceEqual(fewer.StandbyValidators));
        }

        [TestMethod]
        public void HardForkTestImplicitBlockWitness_IsOptIn()
        {
            // A configuration written before the hardfork existed must not activate it ...
            foreach (string hf in new[] { "", "\"HF_Aspidochelone\": 0", "\"HF_Iara\": 4120000" })
            {
                ProtocolSettings settings = LoadHardForkSettings(CreateHFSettings(hf));

                Assert.IsFalse(settings.Hardforks.ContainsKey(Hardfork.HF_ImplicitBlockWitness), hf);
                Assert.IsFalse(settings.IsHardforkEnabled(Hardfork.HF_ImplicitBlockWitness, uint.MaxValue), hf);
            }

            // ... and one that does configure it activates it at exactly that height.
            ProtocolSettings configured = LoadHardForkSettings(CreateHFSettings("\"HF_ImplicitBlockWitness\": 5000000"));
            Assert.AreEqual(5_000_000u, configured.Hardforks[Hardfork.HF_ImplicitBlockWitness]);
            Assert.IsFalse(configured.IsHardforkEnabled(Hardfork.HF_ImplicitBlockWitness, 4_999_999));
            Assert.IsTrue(configured.IsHardforkEnabled(Hardfork.HF_ImplicitBlockWitness, 5_000_000));
        }

        [TestMethod]
        public void HardForkTestImplicitBlockWitness_DoesNotDependOnSmartAccount()
        {
            // The two opt-in hardforks are independent: either may be configured without the other.
            ProtocolSettings implicitOnly = LoadHardForkSettings(CreateHFSettings("\"HF_ImplicitBlockWitness\": 5000000"));
            Assert.IsTrue(implicitOnly.Hardforks.ContainsKey(Hardfork.HF_ImplicitBlockWitness));
            Assert.IsFalse(implicitOnly.Hardforks.ContainsKey(Hardfork.HF_SmartAccountV1));

            ProtocolSettings smartAccountOnly = LoadHardForkSettings(CreateHFSettings("\"HF_SmartAccountV1\": 100"));
            Assert.IsTrue(smartAccountOnly.Hardforks.ContainsKey(Hardfork.HF_SmartAccountV1));
            Assert.IsFalse(smartAccountOnly.Hardforks.ContainsKey(Hardfork.HF_ImplicitBlockWitness));

            ProtocolSettings both = LoadHardForkSettings(CreateHFSettings("\"HF_SmartAccountV1\": 100, \"HF_ImplicitBlockWitness\": 5000000"));
            Assert.AreEqual(100u, both.Hardforks[Hardfork.HF_SmartAccountV1]);
            Assert.AreEqual(5_000_000u, both.Hardforks[Hardfork.HF_ImplicitBlockWitness]);
        }

        [TestMethod]
        public void HardForkTestImplicitBlockWitness_ActivatingBeforeAnOlderHardfork_IsRejected()
        {
            string json = CreateHFSettings("\"HF_ImplicitBlockWitness\": 4120000, \"HF_Iara\": 4120001");

            Assert.ThrowsExactly<ArgumentException>(() => LoadHardForkSettings(json));
        }

        [TestMethod]
        public void HardForkTestMandatoryHardforkSkipped_IsStillRejected()
        {
            // Only an opt-in hardfork may sit unconfigured between two configured ones.
            string json = CreateHFSettings("\"HF_Aspidochelone\": 0, \"HF_Cockatrice\": 10");

            Assert.ThrowsExactly<ArgumentException>(() => LoadHardForkSettings(json));
        }

        private static ProtocolSettings LoadHardForkSettings(string json)
        {
            var file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, json);
                return ProtocolSettings.Load(file);
            }
            finally
            {
                File.Delete(file);
            }
        }

        internal static string CreateHFSettings(string hf)
        {
            return """
            {
                "ProtocolConfiguration": {
                    "Network": 860833102,
                    "AddressVersion": 53,
                    "MillisecondsPerBlock": 15000,
                    "MaxTransactionsPerBlock": 512,
                    "MemoryPoolMaxTransactions": 50000,
                    "MaxTraceableBlocks": 2102400,
                    "Hardforks": {
            """ + hf + """
                },
                "InitialGasDistribution": 5200000000000000,
                "ValidatorsCount": 7,
                "StandbyCommittee": [
                    "03b209fd4f53a7170ea4444e0cb0a6bb6a53c2bd016926989cf85f9b0fba17a70c",
                    "02df48f60e8f3e01c48ff40b9b7f1310d7a8b2a193188befe1c2e3df740e895093",
                    "03b8d9d5771d8f513aa0869b9cc8d50986403b78c6da36890638c3d46a5adce04a",
                    "02ca0e27697b9c248f6f16e085fd0061e26f44da85b58ee835c110caa5ec3ba554",
                    "024c7b7fb6c310fccf1ba33b082519d82964ea93868d676662d4a59ad548df0e7d",
                    "02aaec38470f6aad0042c6e877cfd8087d2676b0f516fddd362801b9bd3936399e",
                    "02486fd15702c4490a26703112a5cc1d0923fd697a33406bd5a1c00e0013b09a70",
                    "023a36c72844610b4d34d1968662424011bf783ca9d984efa19a20babf5582f3fe",
                    "03708b860c1de5d87f5b151a12c2a99feebd2e8b315ee8e7cf8aa19692a9e18379",
                    "03c6aa6e12638b36e88adc1ccdceac4db9929575c3e03576c617c49cce7114a050",
                    "03204223f8c86b8cd5c89ef12e4f0dbb314172e9241e30c9ef2293790793537cf0",
                    "02a62c915cf19c7f19a50ec217e79fac2439bbaad658493de0c7d8ffa92ab0aa62",
                    "03409f31f0d66bdc2f70a9730b66fe186658f84a8018204db01c106edc36553cd0",
                    "0288342b141c30dc8ffcde0204929bb46aed5756b41ef4a56778d15ada8f0c6654",
                    "020f2887f41474cfeb11fd262e982051c1541418137c02a0f4961af911045de639",
                    "0222038884bbd1d8ff109ed3bdef3542e768eef76c1247aea8bc8171f532928c30",
                    "03d281b42002647f0113f36c7b8efb30db66078dfaaa9ab3ff76d043a98d512fde",
                    "02504acbc1f4b3bdad1d86d6e1a08603771db135a73e61c9d565ae06a1938cd2ad",
                    "0226933336f1b75baa42d42b71d9091508b638046d19abd67f4e119bf64a7cfb4d",
                    "03cdcea66032b82f5c30450e381e5295cae85c5e6943af716cc6b646352a6067dc",
                    "02cd5a5547119e24feaa7c2a0f37b8c9366216bab7054de0065c9be42084003c8a"
                ],
                "SeedList": [
                    "seed1.neo.org:10333",
                    "seed2.neo.org:10333",
                    "seed3.neo.org:10333",
                    "seed4.neo.org:10333",
                    "seed5.neo.org:10333"
                ]
            }
        }
        """;
        }

        [TestMethod]
        public void TestGetSeedList()
        {
            Assert.AreSequenceEqual(new string[] {
                "seed1.neo.org:10333",
                "seed2.neo.org:10333",
                "seed3.neo.org:10333",
                "seed4.neo.org:10333",
                "seed5.neo.org:10333"
            }, TestProtocolSettings.Default.SeedList.ToArray());
        }

        [TestMethod]
        public void TestStandbyCommitteeAddressesFormat()
        {
            foreach (var point in TestProtocolSettings.Default.StandbyCommittee)
            {
                Assert.MatchesRegex(new Regex("^[0-9A-Fa-f]{66}$"), point.ToString()); // ECPoint is 66 hex characters
            }
        }

        [TestMethod]
        public void TestValidatorsCount()
        {
            Assert.AreEqual(TestProtocolSettings.Default.ValidatorsCount * 3, TestProtocolSettings.Default.StandbyCommittee.Count);
        }

        [TestMethod]
        public void TestMaxTransactionsPerBlock()
        {
            Assert.IsGreaterThan(0u, TestProtocolSettings.Default.MaxTransactionsPerBlock);
            Assert.IsLessThanOrEqualTo(50000u, TestProtocolSettings.Default.MaxTransactionsPerBlock); // Assuming 50000 as a reasonable upper limit
        }

        [TestMethod]
        public void TestMaxTraceableBlocks()
        {
            Assert.IsGreaterThan(0u, TestProtocolSettings.Default.MaxTraceableBlocks);
        }

        [TestMethod]
        public void TestTemporaryStorageMaxTTL()
        {
            Assert.IsGreaterThan(0u, TestProtocolSettings.Default.TemporaryStorageMaxTTL);
        }

        [TestMethod]
        public void TestMaxValidUntilBlockIncrement()
        {
            Assert.IsGreaterThan(0u, TestProtocolSettings.Default.MaxValidUntilBlockIncrement);
        }

        [TestMethod]
        public void TestInitialGasDistribution()
        {
            Assert.IsGreaterThan(0ul, TestProtocolSettings.Default.InitialGasDistribution);
        }

        [TestMethod]
        public void TestHardforksSettings()
        {
            Assert.IsNotNull(TestProtocolSettings.Default.Hardforks);
        }

        [TestMethod]
        public void TestAddressVersion()
        {
            Assert.IsGreaterThanOrEqualTo(0, TestProtocolSettings.Default.AddressVersion);
            Assert.IsLessThanOrEqualTo(255, TestProtocolSettings.Default.AddressVersion); // Address version is a byte
        }

        [TestMethod]
        public void TestNetworkSettingsConsistency()
        {
            Assert.IsGreaterThan(0u, TestProtocolSettings.Default.Network);
            Assert.IsNotNull(TestProtocolSettings.Default.SeedList);
        }

        [TestMethod]
        public void TestECPointParsing()
        {
            foreach (var point in TestProtocolSettings.Default.StandbyCommittee)
            {
                _ = ECPoint.Parse(point.ToString(), ECCurve.Secp256r1);
            }
        }

        [TestMethod]
        public void TestSeedListFormatAndReachability()
        {
            foreach (var seed in TestProtocolSettings.Default.SeedList)
            {
                Assert.MatchesRegex(new Regex(@"^[\w.-]+:\d+$"), seed); // Format: domain:port
            }
        }

        [TestMethod]
        public void TestDefaultNetworkValue()
        {
            Assert.AreEqual((uint)0, ProtocolSettings.Default.Network);
        }

        [TestMethod]
        public void TestDefaultAddressVersionValue()
        {
            Assert.AreEqual(ProtocolSettings.Default.AddressVersion, TestProtocolSettings.Default.AddressVersion);
        }

        [TestMethod]
        public void TestDefaultValidatorsCountValue()
        {
            Assert.AreEqual(0, ProtocolSettings.Default.ValidatorsCount);
        }

        [TestMethod]
        public void TestDefaultMillisecondsPerBlockValue()
        {
            Assert.AreEqual(ProtocolSettings.Default.MillisecondsPerBlock, TestProtocolSettings.Default.MillisecondsPerBlock);
        }

        [TestMethod]
        public void TestDefaultMaxTransactionsPerBlockValue()
        {
            Assert.AreEqual(ProtocolSettings.Default.MaxTransactionsPerBlock, TestProtocolSettings.Default.MaxTransactionsPerBlock);
        }

        [TestMethod]
        public void TestDefaultMemoryPoolMaxTransactionsValue()
        {
            Assert.AreEqual(ProtocolSettings.Default.MemoryPoolMaxTransactions, TestProtocolSettings.Default.MemoryPoolMaxTransactions);
        }

        [TestMethod]
        public void TestDefaultMaxTraceableBlocksValue()
        {
            Assert.AreEqual(ProtocolSettings.Default.MaxTraceableBlocks, TestProtocolSettings.Default.MaxTraceableBlocks);
        }

        [TestMethod]
        public void TestDefaultTemporaryStorageMaxTTL()
        {
            Assert.AreEqual(ProtocolSettings.Default.TemporaryStorageMaxTTL, TestProtocolSettings.Default.TemporaryStorageMaxTTL);
        }

        [TestMethod]
        public void TestDefaultMaxValidUntilBlockIncrementValue()
        {
            Assert.AreEqual(ProtocolSettings.Default.MaxValidUntilBlockIncrement, TestProtocolSettings.Default.MaxValidUntilBlockIncrement);
        }

        [TestMethod]
        public void TestDefaultInitialGasDistributionValue()
        {
            Assert.AreEqual(ProtocolSettings.Default.InitialGasDistribution, TestProtocolSettings.Default.InitialGasDistribution);
        }

        [TestMethod]
        public void TestDefaultHardforksValue()
        {
            Assert.AreSequenceEqual(ProtocolSettings.Default.Hardforks, TestProtocolSettings.Default.Hardforks);
        }

        [TestMethod]
        public void TestTimePerBlockCalculation()
        {
            var expectedTimeSpan = TimeSpan.FromMilliseconds(TestProtocolSettings.Default.MillisecondsPerBlock);
            Assert.AreEqual(expectedTimeSpan, TestProtocolSettings.Default.TimePerBlock);
        }

        [TestMethod]
        public void TestLoad()
        {
            var loadedSetting = ProtocolSettings.Load("test.config.json");

            // Comparing all properties
            Assert.AreEqual(TestProtocolSettings.Default.Network, loadedSetting.Network);
            Assert.AreEqual(TestProtocolSettings.Default.AddressVersion, loadedSetting.AddressVersion);
            Assert.AreSequenceEqual(TestProtocolSettings.Default.StandbyCommittee.ToList(), loadedSetting.StandbyCommittee.ToList());
            Assert.AreEqual(TestProtocolSettings.Default.ValidatorsCount, loadedSetting.ValidatorsCount);
            Assert.AreSequenceEqual(TestProtocolSettings.Default.SeedList, loadedSetting.SeedList);
            Assert.AreEqual(TestProtocolSettings.Default.MillisecondsPerBlock, loadedSetting.MillisecondsPerBlock);
            Assert.AreEqual(TestProtocolSettings.Default.MaxTransactionsPerBlock, loadedSetting.MaxTransactionsPerBlock);
            Assert.AreEqual(TestProtocolSettings.Default.MemoryPoolMaxTransactions, loadedSetting.MemoryPoolMaxTransactions);
            Assert.AreEqual(TestProtocolSettings.Default.MaxTraceableBlocks, loadedSetting.MaxTraceableBlocks);
            Assert.AreEqual(TestProtocolSettings.Default.TemporaryStorageMaxTTL, loadedSetting.TemporaryStorageMaxTTL);
            Assert.AreEqual(TestProtocolSettings.Default.MaxValidUntilBlockIncrement, loadedSetting.MaxValidUntilBlockIncrement);
            Assert.AreEqual(TestProtocolSettings.Default.InitialGasDistribution, loadedSetting.InitialGasDistribution);
            Assert.AreSequenceEqual(TestProtocolSettings.Default.Hardforks, loadedSetting.Hardforks);

            // If StandbyValidators is a derived property, comparing it as well
            Assert.AreSequenceEqual(TestProtocolSettings.Default.StandbyValidators.ToList(), loadedSetting.StandbyValidators.ToList());
        }
    }
}
