// Copyright (C) 2015-2026 The Neo Project.
//
// UT_TrimmedBlock.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Extensions;
using Neo.IO;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace Neo.UnitTests.Ledger
{
    [TestClass]
    public class UT_TrimmedBlock
    {
        public static TrimmedBlock GetTrimmedBlockWithNoTransaction()
        {
            return new TrimmedBlock
            {
                Header = new Header
                {
                    MerkleRoot = UInt256.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff02"),
                    PrevHash = UInt256.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff01"),
                    Timestamp = new DateTime(1988, 06, 01, 0, 0, 0, DateTimeKind.Utc).ToTimestamp(),
                    Index = 1,
                    NextConsensus = UInt160.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff01"),
                    Witness = new Witness
                    {
                        InvocationScript = ReadOnlyMemory<byte>.Empty,
                        VerificationScript = new[] { (byte)OpCode.PUSH1 }
                    },
                },
                Hashes = []
            };
        }

        [TestMethod]
        [DataRow(0, 0u, 247)]
        [DataRow(1, 1u, 0)]
        [DataRow(252, 1u, 252)]
        [DataRow(253, 0u, 253)]
        [DataRow(512, 1u, 0)]
        public void ToArray_MatchesTrimmedBlockAfterStreamDisposal(int count, uint version, int verificationSize)
        {
            var header = GetTrimmedBlockWithNoTransaction().Header;
            header.Version = version;
            header.Witness = new Witness
            {
                InvocationScript = new byte[330],
                VerificationScript = new byte[verificationSize]
            };
            var block = new Block { Header = header, Transactions = new Transaction[count] };
            for (int i = 0; i < count; i++)
            {
                var tx = TestUtils.GetTransaction(UInt160.Zero);
                tx.Nonce = (uint)i;
                block.Transactions[i] = tx;
            }

            var item = new StorageItem { Value = TrimmedBlock.ToArray(block) };
            byte[] expected = TrimmedBlock.Create(block).ToArray();
            Assert.IsTrue(item.Value.Span.SequenceEqual(expected));
        }

        private sealed class VariableSizeWitness : Witness, ISerializable
        {
            void ISerializable.Serialize(BinaryWriter writer)
            {
                writer.WriteVarBytes([1, 2, 3]);
                writer.WriteVarBytes([]);
            }
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(10)]
        public void ToArray_UsesWrittenLengthWhenWitnessSizeDiffers(int estimatedLength)
        {
            var header = GetTrimmedBlockWithNoTransaction().Header;
            header.Witness = new VariableSizeWitness { InvocationScript = new byte[estimatedLength] };
            var block = new Block { Header = header, Transactions = [] };

            ReadOnlyMemory<byte> actual = TrimmedBlock.ToArray(block);
            byte[] expected = TrimmedBlock.Create(block).ToArray();
            Assert.IsTrue(actual.Span.SequenceEqual(expected));
        }

        [TestMethod]
        public void TestGetBlock()
        {
            var snapshotCache = TestBlockchain.GetTestSnapshotCache();
            var tx1 = TestUtils.GetTransaction(UInt160.Zero);
            tx1.Script = new byte[] { 0x01,0x01,0x01,0x01,
                                      0x01,0x01,0x01,0x01,
                                      0x01,0x01,0x01,0x01,
                                      0x01,0x01,0x01,0x01 };
            var state1 = new TransactionState
            {
                Transaction = tx1,
                BlockIndex = 1
            };
            var tx2 = TestUtils.GetTransaction(UInt160.Zero);
            tx2.Script = new byte[] { 0x01,0x01,0x01,0x01,
                                      0x01,0x01,0x01,0x01,
                                      0x01,0x01,0x01,0x01,
                                      0x01,0x01,0x01,0x02 };
            var state2 = new TransactionState
            {
                Transaction = tx2,
                BlockIndex = 1
            };
            TestUtils.TransactionAdd(snapshotCache, state1, state2);

            TrimmedBlock tblock = GetTrimmedBlockWithNoTransaction();
            tblock.Hashes = new UInt256[] { tx1.Hash, tx2.Hash };
            TestUtils.BlocksAdd(snapshotCache, tblock.Hash, tblock);

            Block block = NativeContract.Ledger.GetBlock(snapshotCache, tblock.Hash);

            Assert.AreEqual((uint)1, block.Index);
            Assert.AreEqual(UInt256.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff02"), block.MerkleRoot);
            Assert.HasCount(2, block.Transactions);
            Assert.AreEqual(tx1.Hash, block.Transactions[0].Hash);
            Assert.AreEqual(tblock.Header.Witness.InvocationScript.Span.ToHexString(), block.Witness.InvocationScript.Span.ToHexString());
            Assert.AreEqual(tblock.Header.Witness.VerificationScript.Span.ToHexString(), block.Witness.VerificationScript.Span.ToHexString());
        }

        [TestMethod]
        public void TestClone()
        {
            var block = GetTrimmedBlockWithNoTransaction();
            var clone = ((IInteroperable)block).Clone() as TrimmedBlock;
            Assert.AreSequenceEqual(
                BinarySerializer.Serialize((clone as IInteroperable).ToStackItem(), ExecutionEngineLimits.Default),
                BinarySerializer.Serialize((block as IInteroperable).ToStackItem(), ExecutionEngineLimits.Default)
                );
            clone.Header.Index++;
            Assert.AreNotEqual(clone.Header.Index, block.Header.Index);
            Assert.AreNotSequenceEqual(
                BinarySerializer.Serialize((clone as IInteroperable).ToStackItem(), ExecutionEngineLimits.Default),
                BinarySerializer.Serialize((block as IInteroperable).ToStackItem(), ExecutionEngineLimits.Default)
                );
        }

        [TestMethod]
        public void TestGetHeader()
        {
            TrimmedBlock tblock = GetTrimmedBlockWithNoTransaction();
            Header header = tblock.Header;
            Assert.AreEqual(UInt256.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff01"), header.PrevHash);
            Assert.AreEqual(UInt256.Parse("0xa400ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff02"), header.MerkleRoot);
        }

        [TestMethod]
        public void TestGetSize()
        {
            TrimmedBlock tblock = GetTrimmedBlockWithNoTransaction();
            tblock.Hashes = new UInt256[] { TestUtils.GetTransaction(UInt160.Zero).Hash };
            Assert.AreEqual(146, tblock.Size); // 138 + 8
        }

        [TestMethod]
        public void TestDeserialize()
        {
            TrimmedBlock tblock = GetTrimmedBlockWithNoTransaction();
            tblock.Hashes = new UInt256[] { TestUtils.GetTransaction(UInt160.Zero).Hash };
            var newBlock = (TrimmedBlock)RuntimeHelpers.GetUninitializedObject(typeof(TrimmedBlock));
            using (MemoryStream ms = new(1024))
            using (BinaryWriter writer = new(ms))
            {
                tblock.Serialize(writer);
                MemoryReader reader = new(ms.ToArray());
                newBlock.Deserialize(ref reader);
            }
            Assert.AreEqual(newBlock.Hashes.Length, tblock.Hashes.Length);
            Assert.AreEqual(newBlock.Header.ToJson(ProtocolSettings.Default).ToString(), tblock.Header.ToJson(TestProtocolSettings.Default).ToString());
        }
    }
}
