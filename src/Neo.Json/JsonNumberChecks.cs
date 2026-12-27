// Copyright (C) 2015-2026 The Neo Project.
//
// JsonNumberChecks.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

namespace Neo.Json
{
    /// <summary>
    /// Optional checks applied to numeric literals during JSON parsing.
    /// </summary>
    [Flags]
    public enum JsonNumberChecks
    {
        /// <summary>Use the default double conversion.</summary>
        None = 0,

        /// <summary>Reject nonzero literals that round to zero.</summary>
        RejectUnderflow = 1,

        /// <summary>Reject literals outside the safe integer range before rounding.</summary>
        SafeIntegerRange = 2
    }
}
