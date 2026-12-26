// Copyright (C) 2015-2026 The Neo Project.
//
// ShakePool.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Org.BouncyCastle.Crypto.Digests;
using System;

namespace Neo.Cryptography.PostQuantum
{
    internal static class ShakePool
    {
        [ThreadStatic]
        private static ShakeDigest? t_shake256;

        internal static ShakeDigest RentShake256()
        {
            var shake = t_shake256 ??= new ShakeDigest(256);
            shake.Reset();
            return shake;
        }
    }
}
