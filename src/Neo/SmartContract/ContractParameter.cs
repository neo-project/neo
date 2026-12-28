// Copyright (C) 2015-2026 The Neo Project.
//
// ContractParameter.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography.ECC;
using Neo.Extensions;
using Neo.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Neo.SmartContract
{
    /// <summary>
    /// Represents a parameter of a contract method.
    /// </summary>
    public class ContractParameter
    {
        /// <summary>
        /// The type of the parameter.
        /// </summary>
        public ContractParameterType Type;

        /// <summary>
        /// The value of the parameter.
        /// </summary>
        public object? Value;

        /// <summary>
        /// Initializes a new instance of the <see cref="ContractParameter"/> class.
        /// </summary>
        public ContractParameter() { }

        /// <summary>
        /// Initializes a new instance of the <see cref="ContractParameter"/> class with the specified type.
        /// </summary>
        /// <param name="type">The type of the parameter.</param>
        public ContractParameter(ContractParameterType type)
        {
            Type = type;
            Value = type switch
            {
                ContractParameterType.Any => null,
                ContractParameterType.Signature => new byte[64],
                ContractParameterType.Boolean => false,
                ContractParameterType.Integer => 0,
                ContractParameterType.Hash160 => new UInt160(),
                ContractParameterType.Hash256 => new UInt256(),
                ContractParameterType.ByteArray => Array.Empty<byte>(),
                ContractParameterType.PublicKey => ECCurve.Secp256r1.G,
                ContractParameterType.String => "",
                ContractParameterType.Array => new List<ContractParameter>(),
                ContractParameterType.Map => new List<KeyValuePair<ContractParameter, ContractParameter>>(),
                _ => throw new ArgumentException($"Parameter type '{type}' is not supported.", nameof(type)),
            };
        }

        /// <summary>
        /// Converts the parameter from a JSON object.
        /// </summary>
        /// <param name="json">The parameter represented by a JSON object.</param>
        /// <returns>The converted parameter.</returns>
        public static ContractParameter FromJson(JObject json)
        {
            ContractParameter parameter = new()
            {
                Type = Enum.Parse<ContractParameterType>(json["type"]!.GetString())
            };
            if (json["value"] != null)
            {
                parameter.Value = parameter.Type switch
                {
                    ContractParameterType.Signature or ContractParameterType.ByteArray => Convert.FromBase64String(json["value"]!.AsString()),
                    ContractParameterType.Boolean => json["value"]!.AsBoolean(),
                    ContractParameterType.Integer => ParseInteger(json["value"]!.AsString()),
                    ContractParameterType.Hash160 => UInt160.Parse(json["value"]!.AsString()),
                    ContractParameterType.Hash256 => UInt256.Parse(json["value"]!.AsString()),
                    ContractParameterType.PublicKey => ECPoint.Parse(json["value"]!.AsString(), ECCurve.Secp256r1),
                    ContractParameterType.String => json["value"]!.AsString(),
                    ContractParameterType.Array => ((JArray)json["value"]!).Select(p => FromJson((JObject)p!)).ToList(),
                    ContractParameterType.Map => ((JArray)json["value"]!).Select(p => new KeyValuePair<ContractParameter, ContractParameter>(FromJson((JObject)p!["key"]!), FromJson((JObject)p["value"]!))).ToList(),
                    _ => throw new ArgumentException($"Parameter type '{parameter.Type}' is not supported.", nameof(json)),
                };
            }
            return parameter;
        }

        private static BigInteger ParseInteger(string value, bool userInput = false)
        {
            var input = value.AsSpan();
            if (userInput)
                input = input.Trim(" \t\n\v\f\r"); // Match the whitespace accepted by NumberStyles.Integer.

            // Accept localized minus signs from older signing contexts and user input.
            int signLength = input switch
            {
                ['\u200e', '-', '\u200e', ..] => 3,
                ['\u061c' or '\u200e' or '\u200f', '-', ..] or ['\u200e', '\u2212', ..] => 2,
                ['\u2212', ..] => 1,
                _ => 0
            };
            if (signLength == 0)
                return BigInteger.Parse(value, CultureInfo.InvariantCulture);

            var digits = input[signLength..];
            if (digits.IsEmpty || digits.ContainsAnyExceptInRange('0', '9'))
                throw new FormatException("Invalid integer parameter.");
            return -BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Sets the value of the parameter.
        /// </summary>
        /// <param name="text">The <see cref="string"/> form of the value.</param>
        public void SetValue(string text)
        {
            switch (Type)
            {
                case ContractParameterType.Signature:
                    byte[] signature = text.HexToBytes();
                    if (signature.Length != 64) throw new FormatException($"Signature length({signature.Length}) is not 64");
                    Value = signature;
                    break;
                case ContractParameterType.Boolean:
                    Value = string.Equals(text, bool.TrueString, StringComparison.OrdinalIgnoreCase);
                    break;
                case ContractParameterType.Integer:
                    Value = ParseInteger(text, userInput: true);
                    break;
                case ContractParameterType.Hash160:
                    Value = UInt160.Parse(text);
                    break;
                case ContractParameterType.Hash256:
                    Value = UInt256.Parse(text);
                    break;
                case ContractParameterType.ByteArray:
                    Value = text.HexToBytes();
                    break;
                case ContractParameterType.PublicKey:
                    Value = ECPoint.Parse(text, ECCurve.Secp256r1);
                    break;
                case ContractParameterType.String:
                    Value = text;
                    break;
                default:
                    throw new ArgumentException($"Parameter type '{Type}' is not supported for value setting.");
            }
        }

        /// <summary>
        /// Converts the parameter to a JSON object.
        /// </summary>
        /// <returns>The parameter represented by a JSON object.</returns>
        public JObject ToJson()
        {
            return ToJson(this, null);
        }

        private static JObject ToJson(ContractParameter parameter, HashSet<ContractParameter>? context)
        {
            JObject json = new();
            json["type"] = parameter.Type;
            if (parameter.Value != null)
            {
                switch (parameter.Type)
                {
                    case ContractParameterType.Signature:
                    case ContractParameterType.ByteArray:
                        json["value"] = Convert.ToBase64String((byte[])parameter.Value);
                        break;
                    case ContractParameterType.Boolean:
                        json["value"] = (bool)parameter.Value;
                        break;
                    case ContractParameterType.Integer:
                        json["value"] = parameter.Value is IFormattable formattable
                            ? formattable.ToString(null, CultureInfo.InvariantCulture)
                            : parameter.Value.ToString();
                        break;
                    case ContractParameterType.Hash160:
                    case ContractParameterType.Hash256:
                    case ContractParameterType.PublicKey:
                    case ContractParameterType.String:
                        json["value"] = parameter.Value.ToString();
                        break;
                    case ContractParameterType.Array:
                        context ??= [];
                        if (!context.Add(parameter)) throw new InvalidOperationException("Circular reference.");
                        json["value"] = new JArray(((IList<ContractParameter>)parameter.Value).Select(p => ToJson(p, context)));
                        if (!context.Remove(parameter)) throw new InvalidOperationException("Circular reference.");
                        break;
                    case ContractParameterType.Map:
                        context ??= [];
                        if (!context.Add(parameter)) throw new InvalidOperationException("Circular reference.");
                        json["value"] = new JArray(((IList<KeyValuePair<ContractParameter, ContractParameter>>)parameter.Value).Select(p =>
                        {
                            JObject item = new();
                            item["key"] = ToJson(p.Key, context);
                            item["value"] = ToJson(p.Value, context);
                            return item;
                        }));
                        if (!context.Remove(parameter)) throw new InvalidOperationException("Circular reference.");
                        break;
                }
            }
            return json;
        }

        public override string ToString()
        {
            return ToString(this, null);
        }

        private static string ToString(ContractParameter parameter, HashSet<ContractParameter>? context)
        {
            switch (parameter.Value)
            {
                case null:
                    return "(null)";
                case byte[] data:
                    return data.ToHexString();
                case IList<ContractParameter> data:
                    if (context is null) context = new HashSet<ContractParameter>();
                    if (context.Contains(parameter))
                    {
                        return "(array)";
                    }
                    else
                    {
                        context.Add(parameter);
                        StringBuilder sb = new();
                        sb.Append('[');
                        foreach (ContractParameter item in data)
                        {
                            sb.Append(ToString(item, context));
                            sb.Append(", ");
                        }
                        if (data.Count > 0)
                            sb.Length -= 2;
                        sb.Append(']');
                        return sb.ToString();
                    }
                case IList<KeyValuePair<ContractParameter, ContractParameter>> data:
                    if (context is null) context = new HashSet<ContractParameter>();
                    if (context.Contains(parameter))
                    {
                        return "(map)";
                    }
                    else
                    {
                        context.Add(parameter);
                        StringBuilder sb = new();
                        sb.Append('[');
                        foreach (var item in data)
                        {
                            sb.Append('{');
                            sb.Append(ToString(item.Key, context));
                            sb.Append(',');
                            sb.Append(ToString(item.Value, context));
                            sb.Append('}');
                            sb.Append(", ");
                        }
                        if (data.Count > 0)
                            sb.Length -= 2;
                        sb.Append(']');
                        return sb.ToString();
                    }
                default:
                    return parameter.Value is IFormattable formattable
                        ? formattable.ToString(null, CultureInfo.InvariantCulture)
                        : parameter.Value.ToString()!;
            }
        }
    }
}
