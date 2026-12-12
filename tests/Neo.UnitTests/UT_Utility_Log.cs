// Copyright (C) 2015-2026 The Neo Project.
//
// UT_Utility_Log.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Text;

namespace Neo.UnitTests
{
    [TestClass]
    public class UT_Utility_Log
    {
        [TestMethod]
        public void StrictUTF8_IsUtf8WithExceptionFallback()
        {
            Assert.AreEqual(Encoding.UTF8.CodePage, Utility.StrictUTF8.CodePage);
            Assert.IsInstanceOfType<DecoderExceptionFallback>(Utility.StrictUTF8.DecoderFallback);
            Assert.IsInstanceOfType<EncoderExceptionFallback>(Utility.StrictUTF8.EncoderFallback);
        }
    }
}
