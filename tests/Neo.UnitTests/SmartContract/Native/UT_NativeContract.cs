// Copyright (C) 2015-2026 The Neo Project.
//
// UT_NativeContract.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Neo.UnitTests.SmartContract.Native
{
    [TestClass]
    public class UT_NativeContract
    {
        private DataCache _snapshotCache;
        /// <summary>
        /// _nativeStates contains a mapping from native contract name to expected native contract state
        /// constructed with all hardforks enabled and marshalled in JSON.
        /// </summary>
        private Dictionary<string, string> _nativeStates;

        [TestInitialize]
        public void TestSetup()
        {
            _snapshotCache = TestBlockchain.GetTestSnapshotCache();
            _nativeStates = new Dictionary<string, string>
            {
                {"ContractManagement", """{"id":-1,"updatecounter":0,"hash":"0xfffdc93764dbaddd97c48f252a53ea4643faa3fd","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dA","checksum":3581846399},"manifest":{"name":"ContractManagement","groups":[],"features":{},"supportedstandards":[],"abi":{"methods":[{"name":"deploy","parameters":[{"name":"nefFile","type":"ByteArray"},{"name":"manifest","type":"ByteArray"}],"returntype":"Array","offset":0,"safe":false},{"name":"deploy","parameters":[{"name":"nefFile","type":"ByteArray"},{"name":"manifest","type":"ByteArray"},{"name":"data","type":"Any"}],"returntype":"Array","offset":7,"safe":false},{"name":"destroy","parameters":[],"returntype":"Void","offset":14,"safe":false},{"name":"getContract","parameters":[{"name":"hash","type":"Hash160"}],"returntype":"Array","offset":21,"safe":true},{"name":"getContractById","parameters":[{"name":"id","type":"Integer"}],"returntype":"Array","offset":28,"safe":true},{"name":"getContractHashes","parameters":[],"returntype":"InteropInterface","offset":35,"safe":true},{"name":"getMinimumDeploymentFee","parameters":[],"returntype":"Integer","offset":42,"safe":true},{"name":"hasMethod","parameters":[{"name":"hash","type":"Hash160"},{"name":"method","type":"String"},{"name":"pcount","type":"Integer"}],"returntype":"Boolean","offset":49,"safe":true},{"name":"isContract","parameters":[{"name":"hash","type":"Hash160"}],"returntype":"Boolean","offset":56,"safe":true},{"name":"setMinimumDeploymentFee","parameters":[{"name":"value","type":"Integer"}],"returntype":"Void","offset":63,"safe":false},{"name":"update","parameters":[{"name":"nefFile","type":"ByteArray"},{"name":"manifest","type":"ByteArray"}],"returntype":"Void","offset":70,"safe":false},{"name":"update","parameters":[{"name":"nefFile","type":"ByteArray"},{"name":"manifest","type":"ByteArray"},{"name":"data","type":"Any"}],"returntype":"Void","offset":77,"safe":false}],"events":[{"name":"Deploy","parameters":[{"name":"Hash","type":"Hash160"}]},{"name":"Update","parameters":[{"name":"Hash","type":"Hash160"}]},{"name":"Destroy","parameters":[{"name":"Hash","type":"Hash160"}]}]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}""" },
                {"StdLib", """{"id":-2,"updatecounter":0,"hash":"0xacce6fd80d44e1796aa0c2c625e9e4e0ce39efc0","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQA==","checksum":2426471238},"manifest":{"name":"StdLib","groups":[],"features":{},"supportedstandards":[],"abi":{"methods":[{"name":"atoi","parameters":[{"name":"value","type":"String"}],"returntype":"Integer","offset":0,"safe":true},{"name":"atoi","parameters":[{"name":"value","type":"String"},{"name":"base","type":"Integer"}],"returntype":"Integer","offset":7,"safe":true},{"name":"base58CheckDecode","parameters":[{"name":"s","type":"String"}],"returntype":"ByteArray","offset":14,"safe":true},{"name":"base58CheckEncode","parameters":[{"name":"data","type":"ByteArray"}],"returntype":"String","offset":21,"safe":true},{"name":"base58Decode","parameters":[{"name":"s","type":"String"}],"returntype":"ByteArray","offset":28,"safe":true},{"name":"base58Encode","parameters":[{"name":"data","type":"ByteArray"}],"returntype":"String","offset":35,"safe":true},{"name":"base64Decode","parameters":[{"name":"s","type":"String"}],"returntype":"ByteArray","offset":42,"safe":true},{"name":"base64Encode","parameters":[{"name":"data","type":"ByteArray"}],"returntype":"String","offset":49,"safe":true},{"name":"base64UrlDecode","parameters":[{"name":"s","type":"String"}],"returntype":"String","offset":56,"safe":true},{"name":"base64UrlEncode","parameters":[{"name":"data","type":"String"}],"returntype":"String","offset":63,"safe":true},{"name":"deserialize","parameters":[{"name":"data","type":"ByteArray"}],"returntype":"Any","offset":70,"safe":true},{"name":"hexDecode","parameters":[{"name":"str","type":"String"}],"returntype":"ByteArray","offset":77,"safe":true},{"name":"hexEncode","parameters":[{"name":"bytes","type":"ByteArray"}],"returntype":"String","offset":84,"safe":true},{"name":"itoa","parameters":[{"name":"value","type":"Integer"}],"returntype":"String","offset":91,"safe":true},{"name":"itoa","parameters":[{"name":"value","type":"Integer"},{"name":"base","type":"Integer"}],"returntype":"String","offset":98,"safe":true},{"name":"jsonDeserialize","parameters":[{"name":"json","type":"ByteArray"}],"returntype":"Any","offset":105,"safe":true},{"name":"jsonSerialize","parameters":[{"name":"item","type":"Any"}],"returntype":"ByteArray","offset":112,"safe":true},{"name":"memoryCompare","parameters":[{"name":"str1","type":"ByteArray"},{"name":"str2","type":"ByteArray"}],"returntype":"Integer","offset":119,"safe":true},{"name":"memorySearch","parameters":[{"name":"mem","type":"ByteArray"},{"name":"value","type":"ByteArray"}],"returntype":"Integer","offset":126,"safe":true},{"name":"memorySearch","parameters":[{"name":"mem","type":"ByteArray"},{"name":"value","type":"ByteArray"},{"name":"start","type":"Integer"}],"returntype":"Integer","offset":133,"safe":true},{"name":"memorySearch","parameters":[{"name":"mem","type":"ByteArray"},{"name":"value","type":"ByteArray"},{"name":"start","type":"Integer"},{"name":"backward","type":"Boolean"}],"returntype":"Integer","offset":140,"safe":true},{"name":"serialize","parameters":[{"name":"item","type":"Any"}],"returntype":"ByteArray","offset":147,"safe":true},{"name":"strLen","parameters":[{"name":"str","type":"String"}],"returntype":"Integer","offset":154,"safe":true},{"name":"stringSplit","parameters":[{"name":"str","type":"String"},{"name":"separator","type":"String"}],"returntype":"Array","offset":161,"safe":true},{"name":"stringSplit","parameters":[{"name":"str","type":"String"},{"name":"separator","type":"String"},{"name":"removeEmptyEntries","type":"Boolean"}],"returntype":"Array","offset":168,"safe":true}],"events":[]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"CryptoLib", """{"id":-3,"updatecounter":0,"hash":"0x726cb6e0cd8628a1350a611384688911ab75f51b","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQA==","checksum":174904780},"manifest":{"name":"CryptoLib","groups":[],"features":{},"supportedstandards":[],"abi":{"methods":[{"name":"bls12381Add","parameters":[{"name":"x","type":"InteropInterface"},{"name":"y","type":"InteropInterface"}],"returntype":"InteropInterface","offset":0,"safe":true},{"name":"bls12381Deserialize","parameters":[{"name":"data","type":"ByteArray"}],"returntype":"InteropInterface","offset":7,"safe":true},{"name":"bls12381Equal","parameters":[{"name":"x","type":"InteropInterface"},{"name":"y","type":"InteropInterface"}],"returntype":"Boolean","offset":14,"safe":true},{"name":"bls12381Mul","parameters":[{"name":"x","type":"InteropInterface"},{"name":"mul","type":"ByteArray"},{"name":"neg","type":"Boolean"}],"returntype":"InteropInterface","offset":21,"safe":true},{"name":"bls12381Pairing","parameters":[{"name":"g1","type":"InteropInterface"},{"name":"g2","type":"InteropInterface"}],"returntype":"InteropInterface","offset":28,"safe":true},{"name":"bls12381Serialize","parameters":[{"name":"g","type":"InteropInterface"}],"returntype":"ByteArray","offset":35,"safe":true},{"name":"keccak256","parameters":[{"name":"data","type":"ByteArray"}],"returntype":"ByteArray","offset":42,"safe":true},{"name":"murmur32","parameters":[{"name":"data","type":"ByteArray"},{"name":"seed","type":"Integer"}],"returntype":"ByteArray","offset":49,"safe":true},{"name":"recoverSecp256K1","parameters":[{"name":"messageHash","type":"ByteArray"},{"name":"signature","type":"ByteArray"}],"returntype":"ByteArray","offset":56,"safe":true},{"name":"ripemd160","parameters":[{"name":"data","type":"ByteArray"}],"returntype":"ByteArray","offset":63,"safe":true},{"name":"sha256","parameters":[{"name":"data","type":"ByteArray"}],"returntype":"ByteArray","offset":70,"safe":true},{"name":"verifyWithECDsa","parameters":[{"name":"message","type":"ByteArray"},{"name":"pubkey","type":"ByteArray"},{"name":"signature","type":"ByteArray"},{"name":"curveHash","type":"Integer"}],"returntype":"Boolean","offset":77,"safe":true},{"name":"verifyWithEd25519","parameters":[{"name":"message","type":"ByteArray"},{"name":"pubkey","type":"ByteArray"},{"name":"signature","type":"ByteArray"}],"returntype":"Boolean","offset":84,"safe":true}],"events":[]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"LedgerContract", """{"id":-4,"updatecounter":0,"hash":"0xda65b600f7124ce6c79950c1772a36403104f2be","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0A=","checksum":1110259869},"manifest":{"name":"LedgerContract","groups":[],"features":{},"supportedstandards":[],"abi":{"methods":[{"name":"currentHash","parameters":[],"returntype":"Hash256","offset":0,"safe":true},{"name":"currentIndex","parameters":[],"returntype":"Integer","offset":7,"safe":true},{"name":"getBlock","parameters":[{"name":"indexOrHash","type":"ByteArray"}],"returntype":"Array","offset":14,"safe":true},{"name":"getTransaction","parameters":[{"name":"hash","type":"Hash256"}],"returntype":"Array","offset":21,"safe":true},{"name":"getTransactionFromBlock","parameters":[{"name":"blockIndexOrHash","type":"ByteArray"},{"name":"txIndex","type":"Integer"}],"returntype":"Array","offset":28,"safe":true},{"name":"getTransactionHeight","parameters":[{"name":"hash","type":"Hash256"}],"returntype":"Integer","offset":35,"safe":true},{"name":"getTransactionSigners","parameters":[{"name":"hash","type":"Hash256"}],"returntype":"Array","offset":42,"safe":true},{"name":"getTransactionVMState","parameters":[{"name":"hash","type":"Hash256"}],"returntype":"Integer","offset":49,"safe":true}],"events":[]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"NeoToken", """{"id":-5,"updatecounter":0,"hash":"0xef4073a0f2b305a38ec4050e4d3d28bc40ea63f5","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dA","checksum":1991619121},"manifest":{"name":"NeoToken","groups":[],"features":{},"supportedstandards":["NEP-17","NEP-27"],"abi":{"methods":[{"name":"balanceOf","parameters":[{"name":"account","type":"Hash160"}],"returntype":"Integer","offset":0,"safe":true},{"name":"decimals","parameters":[],"returntype":"Integer","offset":7,"safe":true},{"name":"getAccountState","parameters":[{"name":"account","type":"Hash160"}],"returntype":"Array","offset":14,"safe":true},{"name":"getAllCandidates","parameters":[],"returntype":"InteropInterface","offset":21,"safe":true},{"name":"getCandidateVote","parameters":[{"name":"pubKey","type":"PublicKey"}],"returntype":"Integer","offset":28,"safe":true},{"name":"getCandidates","parameters":[],"returntype":"Array","offset":35,"safe":true},{"name":"getCommittee","parameters":[],"returntype":"Array","offset":42,"safe":true},{"name":"getCommitteeAddress","parameters":[],"returntype":"Hash160","offset":49,"safe":true},{"name":"getGasPerBlock","parameters":[],"returntype":"Integer","offset":56,"safe":true},{"name":"getNextBlockValidators","parameters":[],"returntype":"Array","offset":63,"safe":true},{"name":"getRegisterPrice","parameters":[],"returntype":"Integer","offset":70,"safe":true},{"name":"onNEP17Payment","parameters":[{"name":"from","type":"Hash160"},{"name":"amount","type":"Integer"},{"name":"data","type":"Any"}],"returntype":"Void","offset":77,"safe":false},{"name":"registerCandidate","parameters":[{"name":"pubkey","type":"PublicKey"}],"returntype":"Boolean","offset":84,"safe":false},{"name":"setGasPerBlock","parameters":[{"name":"gasPerBlock","type":"Integer"}],"returntype":"Void","offset":91,"safe":false},{"name":"setRegisterPrice","parameters":[{"name":"registerPrice","type":"Integer"}],"returntype":"Void","offset":98,"safe":false},{"name":"symbol","parameters":[],"returntype":"String","offset":105,"safe":true},{"name":"totalSupply","parameters":[],"returntype":"Integer","offset":112,"safe":true},{"name":"transfer","parameters":[{"name":"from","type":"Hash160"},{"name":"to","type":"Hash160"},{"name":"amount","type":"Integer"},{"name":"data","type":"Any"}],"returntype":"Boolean","offset":119,"safe":false},{"name":"unclaimedGas","parameters":[{"name":"account","type":"Hash160"},{"name":"end","type":"Integer"}],"returntype":"Integer","offset":126,"safe":true},{"name":"unregisterCandidate","parameters":[{"name":"pubkey","type":"PublicKey"}],"returntype":"Boolean","offset":133,"safe":false},{"name":"vote","parameters":[{"name":"account","type":"Hash160"},{"name":"voteTo","type":"PublicKey"}],"returntype":"Boolean","offset":140,"safe":false}],"events":[{"name":"Transfer","parameters":[{"name":"from","type":"Hash160"},{"name":"to","type":"Hash160"},{"name":"amount","type":"Integer"}]},{"name":"CandidateStateChanged","parameters":[{"name":"pubkey","type":"PublicKey"},{"name":"registered","type":"Boolean"},{"name":"votes","type":"Integer"}]},{"name":"Vote","parameters":[{"name":"account","type":"Hash160"},{"name":"from","type":"PublicKey"},{"name":"to","type":"PublicKey"},{"name":"amount","type":"Integer"}]},{"name":"CommitteeChanged","parameters":[{"name":"old","type":"Array"},{"name":"new","type":"Array"}]}]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"GasToken", """{"id":-6,"updatecounter":0,"hash":"0xd2a4cff31913016155e38e474a2c06d08be276cf","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0A=","checksum":2663858513},"manifest":{"name":"GasToken","groups":[],"features":{},"supportedstandards":["NEP-17"],"abi":{"methods":[{"name":"balanceOf","parameters":[{"name":"account","type":"Hash160"}],"returntype":"Integer","offset":0,"safe":true},{"name":"decimals","parameters":[],"returntype":"Integer","offset":7,"safe":true},{"name":"symbol","parameters":[],"returntype":"String","offset":14,"safe":true},{"name":"totalSupply","parameters":[],"returntype":"Integer","offset":21,"safe":true},{"name":"transfer","parameters":[{"name":"from","type":"Hash160"},{"name":"to","type":"Hash160"},{"name":"amount","type":"Integer"},{"name":"data","type":"Any"}],"returntype":"Boolean","offset":28,"safe":false}],"events":[{"name":"Transfer","parameters":[{"name":"from","type":"Hash160"},{"name":"to","type":"Hash160"},{"name":"amount","type":"Integer"}]}]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"PolicyContract", """{"id":-7,"updatecounter":0,"hash":"0xcc5e4edd9f5f8dba8bb65734541df7a1c081c67b","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dA","checksum":1171474237},"manifest":{"name":"PolicyContract","groups":[],"features":{},"supportedstandards":[],"abi":{"methods":[{"name":"activateHardfork","parameters":[{"name":"hardfork","type":"String"},{"name":"activationDelay","type":"Integer"}],"returntype":"Void","offset":0,"safe":false},{"name":"blockAccount","parameters":[{"name":"account","type":"Hash160"}],"returntype":"Boolean","offset":7,"safe":false},{"name":"getAttributeFee","parameters":[{"name":"attributeType","type":"Integer"}],"returntype":"Integer","offset":14,"safe":true},{"name":"getBlockedAccounts","parameters":[],"returntype":"InteropInterface","offset":21,"safe":true},{"name":"getExecFeeFactor","parameters":[],"returntype":"Integer","offset":28,"safe":true},{"name":"getExecPicoFeeFactor","parameters":[],"returntype":"Integer","offset":35,"safe":true},{"name":"getFeePerByte","parameters":[],"returntype":"Integer","offset":42,"safe":true},{"name":"getHardforkActivationHeight","parameters":[{"name":"hardfork","type":"String"}],"returntype":"Integer","offset":49,"safe":true},{"name":"getMaxTraceableBlocks","parameters":[],"returntype":"Integer","offset":56,"safe":true},{"name":"getMaxValidUntilBlockIncrement","parameters":[],"returntype":"Integer","offset":63,"safe":true},{"name":"getMillisecondsPerBlock","parameters":[],"returntype":"Integer","offset":70,"safe":true},{"name":"getStoragePrice","parameters":[],"returntype":"Integer","offset":77,"safe":true},{"name":"getTemporaryStorageMaxTTL","parameters":[],"returntype":"Integer","offset":84,"safe":true},{"name":"getWhitelistFeeContracts","parameters":[],"returntype":"InteropInterface","offset":91,"safe":true},{"name":"isBlocked","parameters":[{"name":"account","type":"Hash160"}],"returntype":"Boolean","offset":98,"safe":true},{"name":"recoverFund","parameters":[{"name":"account","type":"Hash160"},{"name":"token","type":"Hash160"}],"returntype":"Boolean","offset":105,"safe":false},{"name":"removeWhitelistFeeContract","parameters":[{"name":"contractHash","type":"Hash160"},{"name":"method","type":"String"},{"name":"argCount","type":"Integer"}],"returntype":"Void","offset":112,"safe":false},{"name":"setAttributeFee","parameters":[{"name":"attributeType","type":"Integer"},{"name":"value","type":"Integer"}],"returntype":"Void","offset":119,"safe":false},{"name":"setExecFeeFactor","parameters":[{"name":"value","type":"Integer"}],"returntype":"Void","offset":126,"safe":false},{"name":"setFeePerByte","parameters":[{"name":"value","type":"Integer"}],"returntype":"Void","offset":133,"safe":false},{"name":"setMaxTraceableBlocks","parameters":[{"name":"value","type":"Integer"}],"returntype":"Void","offset":140,"safe":false},{"name":"setMaxValidUntilBlockIncrement","parameters":[{"name":"value","type":"Integer"}],"returntype":"Void","offset":147,"safe":false},{"name":"setMillisecondsPerBlock","parameters":[{"name":"value","type":"Integer"}],"returntype":"Void","offset":154,"safe":false},{"name":"setStoragePrice","parameters":[{"name":"value","type":"Integer"}],"returntype":"Void","offset":161,"safe":false},{"name":"setTemporaryStorageMaxTTL","parameters":[{"name":"value","type":"Integer"}],"returntype":"Void","offset":168,"safe":false},{"name":"setWhitelistFeeContract","parameters":[{"name":"contractHash","type":"Hash160"},{"name":"method","type":"String"},{"name":"argCount","type":"Integer"},{"name":"fixedFee","type":"Integer"}],"returntype":"Void","offset":175,"safe":false},{"name":"unblockAccount","parameters":[{"name":"account","type":"Hash160"}],"returntype":"Boolean","offset":182,"safe":false}],"events":[{"name":"MillisecondsPerBlockChanged","parameters":[{"name":"old","type":"Integer"},{"name":"new","type":"Integer"}]},{"name":"WhitelistFeeChanged","parameters":[{"name":"contract","type":"Hash160"},{"name":"method","type":"String"},{"name":"argCount","type":"Integer"},{"name":"fee","type":"Any"}]},{"name":"RecoveredFund","parameters":[{"name":"account","type":"Hash160"}]},{"name":"HardforkActivationScheduled","parameters":[{"name":"hardfork","type":"String"},{"name":"activationHeight","type":"Integer"}]}]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"RoleManagement", """{"id":-8,"updatecounter":0,"hash":"0x49cf4e5378ffcd4dec034fd98a174c5491e395e2","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0A=","checksum":983638438},"manifest":{"name":"RoleManagement","groups":[],"features":{},"supportedstandards":[],"abi":{"methods":[{"name":"designateAsRole","parameters":[{"name":"role","type":"Integer"},{"name":"nodes","type":"Array"}],"returntype":"Void","offset":0,"safe":false},{"name":"getDesignatedByRole","parameters":[{"name":"role","type":"Integer"},{"name":"index","type":"Integer"}],"returntype":"Array","offset":7,"safe":true}],"events":[{"name":"Designation","parameters":[{"name":"Role","type":"Integer"},{"name":"BlockIndex","type":"Integer"},{"name":"Old","type":"Array"},{"name":"New","type":"Array"}]}]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"OracleContract", """{"id":-9,"updatecounter":0,"hash":"0xfe924b7cfe89ddd271abaf7210a80a7e11178758","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0A=","checksum":2663858513},"manifest":{"name":"OracleContract","groups":[],"features":{},"supportedstandards":["NEP-30"],"abi":{"methods":[{"name":"finish","parameters":[],"returntype":"Void","offset":0,"safe":false},{"name":"getPrice","parameters":[],"returntype":"Integer","offset":7,"safe":true},{"name":"request","parameters":[{"name":"url","type":"String"},{"name":"filter","type":"String"},{"name":"callback","type":"String"},{"name":"userData","type":"Any"},{"name":"gasForResponse","type":"Integer"}],"returntype":"Void","offset":14,"safe":false},{"name":"setPrice","parameters":[{"name":"price","type":"Integer"}],"returntype":"Void","offset":21,"safe":false},{"name":"verify","parameters":[],"returntype":"Boolean","offset":28,"safe":true}],"events":[{"name":"OracleRequest","parameters":[{"name":"Id","type":"Integer"},{"name":"RequestContract","type":"Hash160"},{"name":"Url","type":"String"},{"name":"Filter","type":"String"}]},{"name":"OracleResponse","parameters":[{"name":"Id","type":"Integer"},{"name":"OriginalTx","type":"Hash256"}]}]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"Notary", """{"id":-10,"updatecounter":0,"hash":"0xc1e14f19c3e60d0b9244d06dd7ba9b113135ec3b","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0A=","checksum":1110259869},"manifest":{"name":"Notary","groups":[],"features":{},"supportedstandards":["NEP-27","NEP-30"],"abi":{"methods":[{"name":"balanceOf","parameters":[{"name":"account","type":"Hash160"}],"returntype":"Integer","offset":0,"safe":true},{"name":"expirationOf","parameters":[{"name":"account","type":"Hash160"}],"returntype":"Integer","offset":7,"safe":true},{"name":"getMaxNotValidBeforeDelta","parameters":[],"returntype":"Integer","offset":14,"safe":true},{"name":"lockDepositUntil","parameters":[{"name":"account","type":"Hash160"},{"name":"till","type":"Integer"}],"returntype":"Boolean","offset":21,"safe":false},{"name":"onNEP17Payment","parameters":[{"name":"from","type":"Hash160"},{"name":"amount","type":"Integer"},{"name":"data","type":"Any"}],"returntype":"Void","offset":28,"safe":false},{"name":"setMaxNotValidBeforeDelta","parameters":[{"name":"value","type":"Integer"}],"returntype":"Void","offset":35,"safe":false},{"name":"verify","parameters":[{"name":"signature","type":"ByteArray"}],"returntype":"Boolean","offset":42,"safe":true},{"name":"withdraw","parameters":[{"name":"from","type":"Hash160"},{"name":"to","type":"Hash160"}],"returntype":"Boolean","offset":49,"safe":false}],"events":[]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"Treasury", """{"id":-11,"updatecounter":0,"hash":"0x156326f25b1b5d839a4d326aeaa75383c9563ac1","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dA","checksum":1592866325},"manifest":{"name":"Treasury","groups":[],"features":{},"supportedstandards":["NEP-26","NEP-27","NEP-30"],"abi":{"methods":[{"name":"onNEP11Payment","parameters":[{"name":"from","type":"Hash160"},{"name":"amount","type":"Integer"},{"name":"tokenId","type":"ByteArray"},{"name":"data","type":"Any"}],"returntype":"Void","offset":0,"safe":true},{"name":"onNEP17Payment","parameters":[{"name":"from","type":"Hash160"},{"name":"amount","type":"Integer"},{"name":"data","type":"Any"}],"returntype":"Void","offset":7,"safe":true},{"name":"verify","parameters":[],"returntype":"Boolean","offset":14,"safe":true}],"events":[]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
                {"TemporaryStorage", """{"id":-12,"updatecounter":0,"hash":"0x93463501fc72d6a55ba38ead9c8b1ae91b15c2bb","nef":{"magic":860243278,"compiler":"neo-core-v3.0","source":"","tokens":[],"script":"EEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dAEEEa93tnQBBBGvd7Z0AQQRr3e2dA","checksum":3443651689},"manifest":{"name":"TemporaryStorage","groups":[],"features":{},"supportedstandards":[],"abi":{"methods":[{"name":"delete","parameters":[{"name":"key","type":"ByteArray"}],"returntype":"Void","offset":0,"safe":false},{"name":"find","parameters":[{"name":"prefix","type":"ByteArray"},{"name":"options","type":"Integer"}],"returntype":"InteropInterface","offset":7,"safe":true},{"name":"find","parameters":[{"name":"hash","type":"Hash160"},{"name":"prefix","type":"ByteArray"},{"name":"options","type":"Integer"}],"returntype":"InteropInterface","offset":14,"safe":true},{"name":"get","parameters":[{"name":"key","type":"ByteArray"}],"returntype":"ByteArray","offset":21,"safe":true},{"name":"get","parameters":[{"name":"hash","type":"Hash160"},{"name":"key","type":"ByteArray"}],"returntype":"ByteArray","offset":28,"safe":true},{"name":"getExpiration","parameters":[{"name":"key","type":"ByteArray"}],"returntype":"Integer","offset":35,"safe":true},{"name":"getExpiration","parameters":[{"name":"hash","type":"Hash160"},{"name":"key","type":"ByteArray"}],"returntype":"Integer","offset":42,"safe":true},{"name":"put","parameters":[{"name":"key","type":"ByteArray"},{"name":"value","type":"ByteArray"},{"name":"validTill","type":"Integer"}],"returntype":"Void","offset":49,"safe":false},{"name":"renew","parameters":[{"name":"key","type":"ByteArray"},{"name":"validTill","type":"Integer"}],"returntype":"Void","offset":56,"safe":false}],"events":[]},"permissions":[{"contract":"*","methods":"*"}],"trusts":[],"extra":null}}"""},
            };
        }

        class active : IHardforkActivable
        {
            public Hardfork? ActiveIn { get; init; }
            public Hardfork? DeprecatedIn { get; init; }
        }

        [TestMethod]
        public void TestActiveDeprecatedIn()
        {
            string json = UT_ProtocolSettings.CreateHFSettings("\"HF_Basilisk\": 10,\n\"HF_Cockatrice\": 20");
            var file = Path.GetTempFileName();
            File.WriteAllText(file, json);
            ProtocolSettings settings = ProtocolSettings.Load(file);
            File.Delete(file);

            Assert.IsFalse(NativeContract.IsActive(new active() { ActiveIn = Hardfork.HF_Cockatrice, DeprecatedIn = null }, PolicyContract.IsHardforkEnabled, settings, null, 1));
            Assert.IsTrue(NativeContract.IsActive(new active() { ActiveIn = Hardfork.HF_Cockatrice, DeprecatedIn = null }, PolicyContract.IsHardforkEnabled, settings, null, 20));

            Assert.IsTrue(NativeContract.IsActive(new active() { ActiveIn = null, DeprecatedIn = Hardfork.HF_Cockatrice }, PolicyContract.IsHardforkEnabled, settings, null, 1));
            Assert.IsFalse(NativeContract.IsActive(new active() { ActiveIn = null, DeprecatedIn = Hardfork.HF_Cockatrice }, PolicyContract.IsHardforkEnabled, settings, null, 20));

            Assert.IsFalse(NativeContract.IsActive(new active() { ActiveIn = Hardfork.HF_Basilisk, DeprecatedIn = Hardfork.HF_Cockatrice }, PolicyContract.IsHardforkEnabled, settings, null, 9));
            Assert.IsTrue(NativeContract.IsActive(new active() { ActiveIn = Hardfork.HF_Basilisk, DeprecatedIn = Hardfork.HF_Cockatrice }, PolicyContract.IsHardforkEnabled, settings, null, 10));
            Assert.IsTrue(NativeContract.IsActive(new active() { ActiveIn = Hardfork.HF_Basilisk, DeprecatedIn = Hardfork.HF_Cockatrice }, PolicyContract.IsHardforkEnabled, settings, null, 19));
            Assert.IsFalse(NativeContract.IsActive(new active() { ActiveIn = Hardfork.HF_Basilisk, DeprecatedIn = Hardfork.HF_Cockatrice }, PolicyContract.IsHardforkEnabled, settings, null, 20));
        }

        [TestMethod]
        public void TestActiveDeprecatedInRoleManagement()
        {
            string json = UT_ProtocolSettings.CreateHFSettings("\"HF_Echidna\": 20");
            var file = Path.GetTempFileName();
            File.WriteAllText(file, json);
            ProtocolSettings settings = ProtocolSettings.Load(file);
            File.Delete(file);

            var snapshot = TestBlockchain.GetTestSnapshotCache();
            var before = NativeContract.RoleManagement.GetContractState(PolicyContract.IsHardforkEnabled, settings, snapshot, 19);
            var after = NativeContract.RoleManagement.GetContractState(PolicyContract.IsHardforkEnabled, settings, snapshot, 20);

            Assert.HasCount(2, before.Manifest.Abi.Events[0].Parameters);
            Assert.HasCount(1, before.Manifest.Abi.Events);
            Assert.HasCount(4, after.Manifest.Abi.Events[0].Parameters);
            Assert.HasCount(1, after.Manifest.Abi.Events);
        }

        [TestMethod]
        public void TestGetContract()
        {
            Assert.AreEqual(NativeContract.GetContract(NativeContract.NEO.Hash), NativeContract.NEO);
        }

        [TestMethod]
        public void TestGetContractStateOffsetIsolation()
        {
            var policyHuyao = NativeContract.Policy.GetContractState(static (_, _, hf, _) => hf <= Hardfork.HF_Huyao, TestProtocolSettings.Default, _snapshotCache, uint.MaxValue);
            var policyHuyaoOffset = policyHuyao.Manifest.Abi.GetMethod("isBlocked", 1)!.Offset;
            var policyIara = NativeContract.Policy.GetContractState(static (_, _, hf, _) => hf <= Hardfork.HF_Iara, TestProtocolSettings.Default, _snapshotCache, uint.MaxValue);
            var policyIaraOffset = policyIara.Manifest.Abi.GetMethod("isBlocked", 1)!.Offset;
            Assert.AreNotEqual(policyHuyaoOffset, policyIaraOffset);
            Assert.AreEqual(policyHuyaoOffset, policyHuyao.Manifest.Abi.GetMethod("isBlocked", 1)!.Offset);

            foreach (var contract in NativeContract.Contracts)
            {
                var stateHuyao = contract.GetContractState(static (_, _, hf, _) => hf <= Hardfork.HF_Huyao, TestProtocolSettings.Default, _snapshotCache, uint.MaxValue);
                var beforeJson = stateHuyao.ToJson().ToString();
                var beforeOffsets = stateHuyao.Manifest.Abi.Methods.Select(m => m.Offset).ToArray();

                var stateIara = contract.GetContractState(static (_, _, hf, _) => hf <= Hardfork.HF_Iara, TestProtocolSettings.Default, _snapshotCache, uint.MaxValue);
                _ = contract.GetContractState(static (_, _, hf, _) => hf <= Hardfork.HF_Echidna, TestProtocolSettings.Default, _snapshotCache, uint.MaxValue);

                Assert.AreEqual(beforeJson, stateHuyao.ToJson().ToString(), contract.Name);
                Assert.AreSequenceEqual(beforeOffsets, stateHuyao.Manifest.Abi.Methods.Select(m => m.Offset).ToArray(), contract.Name);

                var iaraMethods = stateIara.Manifest.Abi.Methods.ToDictionary(m => (m.Name, m.Parameters.Length));
                foreach (var method in stateHuyao.Manifest.Abi.Methods)
                {
                    if (iaraMethods.TryGetValue((method.Name, method.Parameters.Length), out var iaraMethod))
                        Assert.IsFalse(ReferenceEquals(method, iaraMethod), $"{contract.Name}.{method.Name}");
                }
            }
        }

        [TestMethod]
        public void ContractState_ReusesGeneratedScript()
        {
            var state = NativeContract.NEO.GetContractState(TestProtocolSettings.Default, _snapshotCache, 0);
            Assert.AreSame(state.Nef.Script, state.Script);
            using var engine = new ExecutionEngine();
            Assert.AreSame(state.Script, engine.LoadScript(state.Script).Script);
        }

        [TestMethod]
        public void Activations_ReuseImmutableSetsAndPreserveFirstEntry()
        {
            foreach (var contract in NativeContract.Contracts)
            {
                var activations = contract.Activations;
                Assert.AreSame(activations, contract.Activations, contract.Name);
                Assert.AreEqual(activations.FirstOrDefault(), contract.ActiveIn, contract.Name);
            }
        }

        [TestMethod]
        public void IsInitializeBlock_CryptoLibReturnsMethodHardforksEvenAtGenesis()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks
                    .SetItem(Hardfork.HF_Faun, 10)
                    .SetItem(Hardfork.HF_Gorgon, 20)
                    .SetItem(Hardfork.HF_Huyao, 20)
            };
            var crypto = NativeContract.CryptoLib;
            Assert.IsNull(crypto.ActiveIn);
            Assert.IsTrue(crypto.IsActive(settings, _snapshotCache, 0));

            // Method changes take precedence over the empty genesis initialization.
            Assert.IsTrue(crypto.IsInitializeBlock(settings, _snapshotCache, 0, out var genesis));
            Assert.AreSequenceEqual(new[] { Hardfork.HF_Cockatrice, Hardfork.HF_Echidna }, genesis);

            // Faun does not change CryptoLib. The contract stays active without reinitializing.
            Assert.IsTrue(crypto.IsActive(settings, _snapshotCache, 10));
            Assert.IsFalse(crypto.IsInitializeBlock(settings, _snapshotCache, 10, out var unrelated));
            Assert.IsNull(unrelated);

            Assert.IsTrue(crypto.IsInitializeBlock(settings, _snapshotCache, 20, out var updates));
            Assert.AreSequenceEqual(new[] { Hardfork.HF_Gorgon, Hardfork.HF_Huyao }, updates);
            Assert.IsFalse(crypto.IsInitializeBlock(settings, _snapshotCache, 21, out var ordinary));
            Assert.IsNull(ordinary);
        }

        [TestMethod]
        public void IsInitializeBlock_DistinguishesContractActivationFromLaterUpdates()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks
                    .SetItem(Hardfork.HF_Echidna, 10)
                    .SetItem(Hardfork.HF_Faun, 20)
                    .SetItem(Hardfork.HF_Gorgon, 30)
                    .SetItem(Hardfork.HF_Huyao, 40)
            };

            AssertActivation(NativeContract.Notary, Hardfork.HF_Echidna, 10);
            AssertActivation(NativeContract.Treasury, Hardfork.HF_Faun, 20);
            AssertActivation(NativeContract.TemporaryStorage, Hardfork.HF_Huyao, 40);

            Assert.IsNull(NativeContract.Oracle.ActiveIn);
            foreach (var contract in new NativeContract[] { NativeContract.Oracle, NativeContract.Notary })
            {
                Assert.IsTrue(contract.IsActive(settings, _snapshotCache, 19), contract.Name);
                Assert.IsTrue(contract.IsInitializeBlock(settings, _snapshotCache, 20, out var updates), contract.Name);
                Assert.AreSequenceEqual(new[] { Hardfork.HF_Faun }, updates, contract.Name);
            }

            void AssertActivation(NativeContract contract, Hardfork fork, uint height)
            {
                Assert.AreEqual(fork, contract.ActiveIn, contract.Name);
                Assert.IsFalse(contract.IsInitializeBlock(settings, _snapshotCache, 0, out var genesis), contract.Name);
                Assert.IsNull(genesis, contract.Name);
                Assert.IsFalse(contract.IsActive(settings, _snapshotCache, height - 1), contract.Name);
                Assert.IsTrue(contract.IsActive(settings, _snapshotCache, height), contract.Name);
                Assert.IsTrue(contract.IsInitializeBlock(settings, _snapshotCache, height, out var activations), contract.Name);
                Assert.AreSequenceEqual(new[] { fork }, activations, contract.Name);
            }
        }

        [TestMethod]
        public void IsInitializeBlock_PreservesSimultaneousActivations()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = TestProtocolSettings.Default.Hardforks
                    .SetItem(Hardfork.HF_Echidna, 10)
                    .SetItem(Hardfork.HF_Faun, 10)
                    .SetItem(Hardfork.HF_Gorgon, 20)
                    .SetItem(Hardfork.HF_Huyao, 30)
            };

            var oracle = NativeContract.Oracle;
            Assert.IsTrue(oracle.IsActive(settings, _snapshotCache, 0));
            Assert.IsTrue(oracle.IsInitializeBlock(settings, _snapshotCache, 0, out var genesis));
            Assert.IsEmpty(genesis);

            var notary = NativeContract.Notary;
            Assert.IsFalse(notary.IsActive(settings, _snapshotCache, 9));
            Assert.IsTrue(notary.IsActive(settings, _snapshotCache, 10));
            Assert.IsTrue(notary.IsInitializeBlock(settings, _snapshotCache, 10, out var hardforks));
            Assert.AreSequenceEqual(new[] { Hardfork.HF_Echidna, Hardfork.HF_Faun }, hardforks);
            Assert.IsFalse(notary.IsInitializeBlock(settings, _snapshotCache, 11, out hardforks));
            Assert.IsNull(hardforks);
        }

        [TestMethod]
        public void TestIsInitializeBlock()
        {
            string json = UT_ProtocolSettings.CreateHFSettings("\"HF_Cockatrice\": 20,\n\"HF_Domovoi\": 30,\n\"HF_Echidna\": 40");

            var file = Path.GetTempFileName();
            File.WriteAllText(file, json);
            ProtocolSettings settings = ProtocolSettings.Load(file);
            File.Delete(file);

            var snapshot = TestBlockchain.GetTestSnapshotCache();

            Assert.IsTrue(NativeContract.CryptoLib.IsInitializeBlock(settings, snapshot, 0, out var hf));
            Assert.IsNotNull(hf);
            Assert.IsEmpty(hf);

            Assert.IsFalse(NativeContract.CryptoLib.IsInitializeBlock(settings, snapshot, 1, out hf));
            Assert.IsNull(hf);

            Assert.IsTrue(NativeContract.CryptoLib.IsInitializeBlock(settings, snapshot, 20, out hf));
            Assert.HasCount(1, hf);
            Assert.AreEqual(Hardfork.HF_Cockatrice, hf[0]);
        }

        [TestMethod]
        public void TestIsInitializeBlock_UsesTryGetActivationHeight()
        {
            // Config-managed hardforks still initialize via PolicyContract.TryGetActivationHeight.
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = new Dictionary<Hardfork, uint>
                {
                    { Hardfork.HF_Aspidochelone, 0 },
                    { Hardfork.HF_Basilisk, 0 },
                    { Hardfork.HF_Cockatrice, 0 },
                    { Hardfork.HF_Domovoi, 0 },
                    { Hardfork.HF_Echidna, 0 },
                    { Hardfork.HF_Faun, 0 },
                    { Hardfork.HF_Gorgon, 0 },
                    { Hardfork.HF_Huyao, 55 },
                }.ToImmutableDictionary()
            };
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            // Drop the test-chain Huyao copy so config height 55 is used (pre-Policy-copy path).
            foreach (Hardfork hf in Enum.GetValues<Hardfork>())
            {
                if (hf > ProtocolSettings.LastConfigManagedHardfork)
                    continue;
                snapshot.Delete(StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, Encoding.UTF8.GetBytes(Hardforks.GetName(hf))));
            }

            Assert.IsTrue(NativeContract.Policy.IsInitializeBlock(settings, snapshot, 55, out var hfs));
            Assert.IsTrue(hfs!.Contains(Hardfork.HF_Huyao));
            Assert.IsFalse(NativeContract.Policy.IsInitializeBlock(settings, snapshot, 56, out _));

            Assert.IsTrue(NativeContract.CryptoLib.IsInitializeBlock(settings, snapshot, 55, out var cryptoHfs));
            Assert.IsNull(NativeContract.CryptoLib.ActiveIn);
            Assert.HasCount(1, cryptoHfs!);
            Assert.AreEqual(Hardfork.HF_Huyao, cryptoHfs![0]);
            Assert.IsFalse(NativeContract.CryptoLib.IsInitializeBlock(settings, snapshot, 56, out _));

            snapshot.Add(
                StorageKey.Create(NativeContract.Policy.Id, 25 /* Prefix_Hardfork */, System.Text.Encoding.UTF8.GetBytes("Iara")),
                new StorageItem(77u));
            // Policy has Iara-gated events, so the committee-activated Iara height is an initialization block.
            Assert.IsTrue(NativeContract.Policy.IsInitializeBlock(settings, snapshot, 77, out var iaraHfs));
            Assert.IsTrue(iaraHfs!.Contains(Hardfork.HF_Iara));
            Assert.IsFalse(NativeContract.Policy.IsInitializeBlock(settings, snapshot, 78, out _));
            Assert.IsTrue(PolicyContract.TryGetActivationHeight(settings, snapshot, Hardfork.HF_Iara, 77, out var height));
            Assert.AreEqual(77u, height);

            // The Huyao activation must still update CryptoLib's persisted counter.
            var before = NativeContract.ContractManagement.GetContract(snapshot, NativeContract.CryptoLib.Hash);
            Assert.IsNotNull(before);
            var counterBefore = before.UpdateCounter;
            var block = new Block
            {
                Header = new Header
                {
                    Index = 55,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    PrevHash = UInt256.Zero,
                    Witness = Witness.Empty,
                },
                Transactions = []
            };
            using var script = new ScriptBuilder();
            script.EmitSysCall(ApplicationEngine.System_Contract_NativeOnPersist);
            using var engine = ApplicationEngine.Create(TriggerType.OnPersist, null, snapshot, block, settings);
            engine.LoadScript(script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            var after = NativeContract.ContractManagement.GetContract(engine.SnapshotCache, NativeContract.CryptoLib.Hash);
            Assert.IsNotNull(after);
            Assert.AreEqual(counterBefore + 1, after.UpdateCounter);
        }

        [TestMethod]
        public void TestIsActive_WithSnapshot_ConfigManagedAndAlwaysActive()
        {
            var settings = TestProtocolSettings.Default with
            {
                Hardforks = new Dictionary<Hardfork, uint>
                {
                    { Hardfork.HF_Aspidochelone, 0 },
                    { Hardfork.HF_Basilisk, 0 },
                    { Hardfork.HF_Cockatrice, 0 },
                    { Hardfork.HF_Domovoi, 0 },
                    { Hardfork.HF_Echidna, 0 },
                    { Hardfork.HF_Faun, 0 },
                    { Hardfork.HF_Gorgon, 0 },
                    { Hardfork.HF_Huyao, 0 },
                }.ToImmutableDictionary()
            };
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();

            // Policy ActiveIn is null → always active.
            Assert.IsTrue(NativeContract.Policy.IsActive(settings, snapshot, 0));

            // Config-managed: honor Hardforks; omit => treated as active from genesis.
            Assert.IsTrue(NativeContract.CryptoLib.IsActive(settings, snapshot, 0));
            var omitLater = settings with
            {
                Hardforks = new Dictionary<Hardfork, uint>
                {
                    { Hardfork.HF_Aspidochelone, 0 },
                    { Hardfork.HF_Basilisk, 0 },
                }.ToImmutableDictionary()
            };
            Assert.IsTrue(NativeContract.CryptoLib.IsActive(omitLater, snapshot, 0));
        }

        [TestMethod]
        public void TestGetContractState_WithSnapshot()
        {
            var settings = TestProtocolSettings.Default;
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();
            var state = NativeContract.Policy.GetContractState(settings, snapshot, 0);
            Assert.AreEqual(NativeContract.Policy.Hash, state.Hash);
            Assert.IsTrue(state.Manifest.Abi.Methods.Any(m => m.Name == "getHardforkActivationHeight"));
        }

        [TestMethod]
        public void TestIsActiveUnconfiguredHardfork()
        {
            // Leading omitted hardforks are filled with height 0. HF_Huyao is left unscheduled.
            string json = UT_ProtocolSettings.CreateHFSettings("\"HF_Echidna\": 40,\n\"HF_Faun\": 50");
            var file = Path.GetTempFileName();
            File.WriteAllText(file, json);
            ProtocolSettings settings = ProtocolSettings.Load(file);
            File.Delete(file);
            var snapshot = TestBlockchain.GetTestSnapshotCache().CloneCache();

            Assert.IsFalse(settings.Hardforks.ContainsKey(Hardfork.HF_Huyao));
            Assert.IsTrue(NativeContract.GAS.IsActive(settings, snapshot, 0));

            Assert.IsFalse(NativeContract.Treasury.IsActive(settings, null, 49));
            Assert.IsTrue(NativeContract.Treasury.IsActive(settings, null, 50));

            Assert.IsFalse(NativeContract.TemporaryStorage.IsActive(settings, null, 0));
            Assert.IsFalse(NativeContract.TemporaryStorage.IsActive(settings, null, uint.MaxValue));
        }

        [TestMethod]
        public void TestGenesisNEP17Manifest()
        {
            var persistingBlock = new Block
            {
                Header = new Header
                {
                    Index = 1,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    PrevHash = UInt256.Zero,
                    Witness = Witness.Empty,
                },
                Transactions = []
            };
            var snapshot = _snapshotCache.CloneCache();

            // Ensure that native NEP17 contracts contain proper supported standards and events declared
            // in the manifest constructed for all hardforks enabled. Ref. https://github.com/neo-project/neo/pull/3195.
            foreach (var h in new List<UInt160>() { NativeContract.GAS.Hash, NativeContract.NEO.Hash })
            {
                var state = Call_GetContract(snapshot, h, persistingBlock);
                Assert.IsTrue(state.Manifest.SupportedStandards.Contains("NEP-17"));
                Assert.AreEqual(1, state.Manifest.Abi.Events.Where(e => e.Name == "Transfer").Count());
            }
        }

        [TestMethod]
        public void TestNativeContractId()
        {
            // native contract id is implicitly defined in NativeContract.cs(the defined order)
            Assert.AreEqual(-1, NativeContract.ContractManagement.Id);
            Assert.AreEqual(-2, NativeContract.StdLib.Id);
            Assert.AreEqual(-3, NativeContract.CryptoLib.Id);
            Assert.AreEqual(-4, NativeContract.Ledger.Id);
            Assert.AreEqual(-5, NativeContract.NEO.Id);
            Assert.AreEqual(-6, NativeContract.GAS.Id);
            Assert.AreEqual(-7, NativeContract.Policy.Id);
            Assert.AreEqual(-8, NativeContract.RoleManagement.Id);
            Assert.AreEqual(-9, NativeContract.Oracle.Id);
            Assert.AreEqual(-10, NativeContract.Notary.Id);
            Assert.AreEqual(-11, NativeContract.Treasury.Id);
        }

        class TestSpecialParameter
        {
            [ContractMethod]
            public void TestReadOnlyStoreView(UInt160 address, IReadOnlyStore view) { }

            [ContractMethod]
            public void TestDataCache(UInt160 address, DataCache cache) { }

            [ContractMethod]
            public void TestApplicationEngine(ApplicationEngine engine, IReadOnlyStore view) { }

            [ContractMethod]
            public void TestSnapshot(DataCache cache, ApplicationEngine engine) { }
        }

        [TestMethod]
        public void TestContractMethodWithSpecialParameter()
        {
            // If a contract method has ApplicationEngine, IReadOnlyStoreView or DataCache as a parameter,
            // it should be the first parameter.
            var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            foreach (var contract in NativeContract.Contracts)
            {
                foreach (var member in typeof(Contract).GetMembers(flags))
                {
                    if (member.GetCustomAttributes<ContractMethodAttribute>().Any())
                        CheckSpecialParameter(member);
                }
            }

            var test = new TestSpecialParameter();
            foreach (var method in typeof(TestSpecialParameter).GetMethods(flags))
            {
                if (method.GetCustomAttributes<ContractMethodAttribute>().Any())
                {
                    // should be failed
                    var action = () => CheckSpecialParameter(method);
                    Assert.ThrowsExactly<AssertFailedException>(() => action());
                }
            }
        }

        private void CheckSpecialParameter(MemberInfo member)
        {
            var handler = member switch
            {
                MethodInfo m => m,
                PropertyInfo p => p.GetMethod,
                _ => null,
            };
            Assert.IsNotNull(handler, $"handler is null, {member.Name}");

            var parameters = handler.GetParameters();
            foreach (var param in parameters)
            {
                // ApplicationEngine or it's subclass
                // Implementations of IReadOnlyStoreView
                // DataCache or it's subclass
                if (typeof(ApplicationEngine).IsAssignableFrom(param.ParameterType) ||
                    typeof(IReadOnlyStore).IsAssignableFrom(param.ParameterType) ||
                    typeof(DataCache).IsAssignableFrom(param.ParameterType))
                {
                    Assert.AreEqual(0, param.Position);
                }
            }
        }

        [TestMethod]
        public void InvokePreservesNativeArgumentOrder()
        {
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.GAS.Hash, "symbol");
            script.EmitDynamicCall(NativeContract.GAS.Hash, "balanceOf", UInt160.Zero);
            script.EmitDynamicCall(NativeContract.Ledger.Hash, "getTransactionHeight", UInt256.Zero);
            script.EmitDynamicCall(NativeContract.StdLib.Hash, "memorySearch", "abcabc", "bc", 2, false);

            using var engine = TestEngineRunner.CreateWithScript(_snapshotCache, script.ToArray());
            Assert.AreEqual(VMState.HALT, engine.Execute(), engine.FaultException?.ToString());
            Assert.AreEqual(4, engine.ResultStack.Count);
            Assert.AreEqual(4, (int)engine.ResultStack.Pop().GetInteger());
            Assert.AreEqual(-1, (int)engine.ResultStack.Pop().GetInteger());
            Assert.IsTrue(engine.ResultStack.Pop().GetInteger().IsZero);
            Assert.AreEqual("GAS", engine.ResultStack.Pop().GetString());
        }

        [TestMethod]
        public void TestGenesisNativeState()
        {
            var persistingBlock = new Block
            {
                Header = new Header
                {
                    Index = 1,
                    MerkleRoot = UInt256.Zero,
                    NextConsensus = UInt160.Zero,
                    PrevHash = UInt256.Zero,
                    Witness = Witness.Empty,
                },
                Transactions = []
            };
            var snapshot = _snapshotCache.CloneCache();

            // Ensure that all native contracts have proper state generated with an assumption that
            // all hardforks enabled.
            foreach (var ctr in NativeContract.Contracts)
            {
                if (ctr == NativeContract.SmartAccount)
                {
                    Assert.IsNull(NativeContract.ContractManagement.GetContract(snapshot, ctr.Hash));
                    continue;
                }
                var state = Call_GetContract(snapshot, ctr.Hash, persistingBlock);
                Assert.AreEqual(_nativeStates[ctr.Name], state.ToJson().ToString(), message: $"{ctr.Name} is wrong: {state.ToJson().ToString()}");
            }
        }

        internal static ContractState Call_GetContract(DataCache snapshot, UInt160 address, Block persistingBlock)
        {
            using var engine = ApplicationEngine.Create(TriggerType.Application, null, snapshot, persistingBlock, settings: TestProtocolSettings.Default);

            using var script = new ScriptBuilder();
            script.EmitDynamicCall(NativeContract.ContractManagement.Hash, "getContract", address);
            engine.LoadScript(script.ToArray());

            Assert.AreEqual(VMState.HALT, engine.Execute());
            var result = engine.ResultStack.Pop();
            Assert.IsInstanceOfType(result, typeof(VM.Types.Array));

            var cs = (ContractState)RuntimeHelpers.GetUninitializedObject(typeof(ContractState));
            ((IInteroperable)cs).FromStackItem(result);

            return cs;
        }
    }
}
