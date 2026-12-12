// Copyright (C) 2015-2026 The Neo Project.
//
// MaxArrayLengthAttribute.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.VM.Types;
using System;
using Array = Neo.VM.Types.Array;

namespace Neo.SmartContract
{
    class MaxArrayLengthAttribute : ValidatorAttribute
    {
        private readonly int _maxLength;

        public MaxArrayLengthAttribute(int maxLength)
        {
            _maxLength = maxLength;
        }

        public override void Validate(StackItem item)
        {
            // Convert's legacy array path interprets a non-array item as an integer count.
            // Match that conversion here so the limit is checked before it reads stack elements.
            var length = item is Array array ? array.Count : item.GetInteger();
            if (length < 0 || length > _maxLength)
                throw new InvalidOperationException("The input exceeds the maximum array length.");
        }
    }
}
