// Copyright (C) 2015-2026 The Neo Project.
//
// JObjectExtensions.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Json;
using System;

namespace Neo.Extensions
{
    internal static class JObjectExtensions
    {
        /// <summary>
        /// Gets a required field of a JSON object.
        /// </summary>
        /// <param name="json">The JSON object to read.</param>
        /// <param name="name">The name of the field.</param>
        /// <param name="type">The name of the type being parsed, used in the error message.</param>
        /// <returns>The value of the field.</returns>
        /// <exception cref="FormatException">The field is missing or null.</exception>
        public static JToken GetRequiredField(this JObject json, string name, string type)
        {
            return json[name] ?? throw new FormatException($"Field '{name}' in {type} is missing or null");
        }
    }
}
