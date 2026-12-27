// Copyright (C) 2015-2026 The Neo Project.
//
// UT_DynamicPriceTable.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract;
using Neo.VM;
using System;
using System.Collections.Generic;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_DynamicPriceTable
    {
        [TestMethod]
        public void TableExposesOnlyReadAccess()
        {
            Assert.IsFalse(typeof(DynamicPriceTable).GetProperty("Item")!.CanWrite);
            Assert.IsNull(typeof(DynamicPriceTable).GetMethod("Clone"));
            Assert.IsNull(new DynamicPriceTable()[OpCode.PUSH1]);
        }

        [TestMethod]
        public void ConstructionCopiesAllOpcodeSlots()
        {
            var prices = new Dictionary<OpCode, DynamicPriceTable.PriceFunc>();
            for (int i = 0; i <= byte.MaxValue; i++)
            {
                int price = i;
                prices[(OpCode)i] = _ => price;
            }

            var table = new DynamicPriceTable(prices);
            prices.Clear();
            for (int i = 0; i <= byte.MaxValue; i++)
                Assert.AreEqual((long)i, table[(OpCode)i](new RunStats()));
        }

        [TestMethod]
        public void OverridesPreserveDefaultsAndAllowStaticFallback()
        {
            var defaults = new DynamicPriceTable(new Dictionary<OpCode, DynamicPriceTable.PriceFunc>
            {
                [OpCode.PUSH1] = _ => 1,
                [OpCode.PUSH2] = _ => 2,
                [OpCode.PUSH3] = _ => 3
            });
            var table = new DynamicPriceTable(new Dictionary<OpCode, DynamicPriceTable.PriceFunc>
            {
                [OpCode.PUSH1] = _ => 10,
                [OpCode.PUSH2] = null
            }, defaults);

            Assert.AreEqual(10L, table[OpCode.PUSH1](new RunStats()));
            Assert.IsNull(table[OpCode.PUSH2]);
            Assert.AreSame(defaults[OpCode.PUSH3], table[OpCode.PUSH3]);
            Assert.AreEqual(1L, defaults[OpCode.PUSH1](new RunStats()));
            Assert.AreEqual(2L, defaults[OpCode.PUSH2](new RunStats()));
        }

        [TestMethod]
        public void NullPricesAreRejected()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => new DynamicPriceTable(null));
        }
    }
}
