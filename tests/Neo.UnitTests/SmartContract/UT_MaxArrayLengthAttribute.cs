// Copyright (C) 2015-2026 The Neo Project.
//
// UT_MaxArrayLengthAttribute.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract;
using Neo.VM.Types;
using System;
using System.Numerics;
using Array = Neo.VM.Types.Array;

namespace Neo.UnitTests.SmartContract
{
    [TestClass]
    public class UT_MaxArrayLengthAttribute
    {
        [TestMethod]
        public void Validate_ArrayAndLegacyCountWithinLimit()
        {
            var attr = new MaxArrayLengthAttribute(2);
            attr.Validate(new Array { new Integer(1), new Integer(2) });
            attr.Validate(new Integer(2));
            attr.Validate((ByteString)new byte[] { 2 });
        }

        [TestMethod]
        public void Validate_ArrayAndLegacyCountAboveLimit()
        {
            var attr = new MaxArrayLengthAttribute(2);
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                attr.Validate(new Array { new Integer(1), new Integer(2), new Integer(3) }));
            Assert.ThrowsExactly<InvalidOperationException>(() => attr.Validate(new Integer(3)));
            Assert.ThrowsExactly<InvalidOperationException>(() => attr.Validate((ByteString)new byte[] { 3 }));
        }

        [TestMethod]
        public void Validate_RejectsNegativeAndLargeLegacyCounts()
        {
            var attr = new MaxArrayLengthAttribute(2);
            Assert.ThrowsExactly<InvalidOperationException>(() => attr.Validate(new Integer(-1)));
            Assert.ThrowsExactly<InvalidOperationException>(() => attr.Validate(new Integer((BigInteger)int.MaxValue + 1)));
            Assert.ThrowsExactly<InvalidOperationException>(() => attr.Validate(new Integer(BigInteger.Pow(2, 128))));
        }
    }
}
