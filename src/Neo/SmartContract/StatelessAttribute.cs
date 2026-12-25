// Copyright (C) 2015-2026 The Neo Project.
//
// StatelessAttribute.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;

namespace Neo.SmartContract
{
    /// <summary>
    /// Marks a syscall whose result and execution cost are independent of chain state
    /// and remaining GAS for the same inputs and protocol rules.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, Inherited = false)]
    internal sealed class StatelessAttribute : Attribute
    {
    }
}
