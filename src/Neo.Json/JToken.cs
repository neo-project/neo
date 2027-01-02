// Copyright (C) 2015-2026 The Neo Project.
//
// JToken.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using static Neo.Json.Utility;

namespace Neo.Json
{
    /// <summary>
    /// Represents an abstract JSON token.
    /// </summary>
    public abstract class JToken
    {
        /// <summary>
        /// Represents a <see langword="null"/> token.
        /// </summary>
        public const JToken? Null = null;

        /// <summary>
        /// Gets or sets the child token at the specified index.
        /// </summary>
        /// <param name="index">The zero-based index of the child token to get or set.</param>
        /// <returns>The child token at the specified index.</returns>
        public virtual JToken? this[int index]
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>
        /// Gets or sets the properties of the JSON object.
        /// </summary>
        /// <param name="key">The key of the property to get or set.</param>
        /// <returns>The property with the specified name.</returns>
        public virtual JToken? this[string key]
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>
        /// Converts the current JSON token to a boolean value.
        /// </summary>
        /// <returns>The converted value.</returns>
        public virtual bool AsBoolean()
        {
            return true;
        }

        /// <summary>
        /// Converts the current JSON token to an <see cref="Enum"/>.
        /// </summary>
        /// <typeparam name="T">The type of the <see cref="Enum"/>.</typeparam>
        /// <param name="defaultValue">If the current JSON token cannot be converted to type <typeparamref name="T"/>, then the default value is returned.</param>
        /// <param name="ignoreCase">Indicates whether case should be ignored during conversion.</param>
        /// <returns>The converted value.</returns>
        public virtual T AsEnum<T>(T defaultValue = default, bool ignoreCase = false) where T : unmanaged, Enum
        {
            return defaultValue;
        }

        /// <summary>
        /// Converts the current JSON token to a floating point number.
        /// </summary>
        /// <returns>The converted value.</returns>
        public virtual double AsNumber()
        {
            return double.NaN;
        }

        /// <summary>
        /// Converts the current JSON token to a <see cref="string"/>.
        /// </summary>
        /// <returns>The converted value.</returns>
        public virtual string AsString()
        {
            return ToString();
        }

        /// <summary>
        /// Converts the current JSON token to a boolean value.
        /// </summary>
        /// <returns>The converted value.</returns>
        /// <exception cref="InvalidCastException">The JSON token is not a <see cref="JBoolean"/>.</exception>
        public virtual bool GetBoolean() => throw new InvalidCastException();

        public virtual T GetEnum<T>(bool ignoreCase = false) where T : unmanaged, Enum => throw new InvalidCastException();

        /// <summary>
        /// Converts the current JSON token to a 32-bit signed integer.
        /// </summary>
        /// <returns>The converted value.</returns>
        /// <exception cref="InvalidCastException">The JSON token is not a <see cref="JNumber"/>.</exception>
        /// <exception cref="InvalidCastException">The JSON token cannot be converted to an integer.</exception>
        /// <exception cref="OverflowException">The JSON token cannot be converted to a 32-bit signed integer.</exception>
        public int GetInt32()
        {
            var d = GetNumber();
            if (d % 1 != 0) throw new InvalidCastException();
            return checked((int)d);
        }

        /// <summary>
        /// Converts the current JSON token to a floating point number.
        /// </summary>
        /// <returns>The converted value.</returns>
        /// <exception cref="InvalidCastException">The JSON token is not a <see cref="JNumber"/>.</exception>
        public virtual double GetNumber() => throw new InvalidCastException();

        /// <summary>
        /// Converts the current JSON token to a <see cref="string"/>.
        /// </summary>
        /// <returns>The converted value.</returns>
        /// <exception cref="InvalidCastException">The JSON token is not a <see cref="JString"/>.</exception>
        public virtual string GetString() => throw new InvalidCastException();

        /// <summary>
        /// Parses a JSON token from UTF-8 bytes.
        /// </summary>
        /// <param name="value">The UTF-8 bytes that contain the JSON token.</param>
        /// <param name="maxNest">The maximum nesting depth when parsing the JSON token.</param>
        /// <returns>The parsed JSON token.</returns>
        public static JToken? Parse(ReadOnlySpan<byte> value, int maxNest = 64)
        {
            return Parse(value, maxNest, JsonNumberChecks.None);
        }

        /// <summary>
        /// Parses a JSON token from UTF-8 bytes.
        /// </summary>
        /// <param name="value">The UTF-8 bytes that contain the JSON token.</param>
        /// <param name="maxNest">The maximum nesting depth when parsing the JSON token.</param>
        /// <param name="checks">Additional checks to apply to all JSON numbers.</param>
        /// <returns>The parsed JSON token.</returns>
        public static JToken? Parse(ReadOnlySpan<byte> value, int maxNest, JsonNumberChecks checks)
            => Parse(value, maxNest, checks, uint.MaxValue);

        /// <summary>
        /// Parses a JSON token from UTF-8 bytes with a budget for values and object property names.
        /// </summary>
        /// <param name="value">The UTF-8 bytes that contain the JSON token.</param>
        /// <param name="maxNest">The maximum nesting depth when parsing the JSON token.</param>
        /// <param name="checks">Additional checks to apply to all JSON numbers.</param>
        /// <param name="maxItems">The maximum number of values and property names to parse.</param>
        /// <returns>The parsed JSON token.</returns>
        public static JToken? Parse(ReadOnlySpan<byte> value, int maxNest, JsonNumberChecks checks, uint maxItems)
        {
            var reader = new Utf8JsonReader(value, new JsonReaderOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Skip,
                MaxDepth = maxNest
            });
            try
            {
                var json = Read(ref reader, checks, ref maxItems);
                if (reader.Read()) throw new FormatException("Read json token failed");
                return json;
            }
            catch (JsonException ex)
            {
                throw new FormatException(ex.Message, ex);
            }
        }

        /// <summary>
        /// Parses a JSON token from a <see cref="string"/>.
        /// </summary>
        /// <param name="value">The <see cref="string"/> that contains the JSON token.</param>
        /// <param name="maxNest">The maximum nesting depth when parsing the JSON token.</param>
        /// <returns>The parsed JSON token.</returns>
        public static JToken? Parse(string value, int maxNest = 64)
        {
            return Parse(value, maxNest, JsonNumberChecks.None);
        }

        /// <summary>
        /// Parses a JSON token from a <see cref="string"/>.
        /// </summary>
        /// <param name="value">The <see cref="string"/> that contains the JSON token.</param>
        /// <param name="maxNest">The maximum nesting depth when parsing the JSON token.</param>
        /// <param name="checks">Additional checks to apply to all JSON numbers.</param>
        /// <returns>The parsed JSON token.</returns>
        public static JToken? Parse(string value, int maxNest, JsonNumberChecks checks)
        {
            return Parse(StrictUTF8.GetBytes(value), maxNest, checks);
        }

        /// <summary>
        /// Parses a JSON token from a <see cref="string"/> with a budget for values and object property names.
        /// </summary>
        /// <param name="value">The <see cref="string"/> that contains the JSON token.</param>
        /// <param name="maxNest">The maximum nesting depth when parsing the JSON token.</param>
        /// <param name="checks">Additional checks to apply to all JSON numbers.</param>
        /// <param name="maxItems">The maximum number of values and property names to parse.</param>
        /// <returns>The parsed JSON token.</returns>
        public static JToken? Parse(string value, int maxNest, JsonNumberChecks checks, uint maxItems)
            => Parse(StrictUTF8.GetBytes(value), maxNest, checks, maxItems);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ConsumeItem(ref uint maxItems)
        {
            if (maxItems == 0) throw new FormatException("Max stack size reached");
            maxItems--;
        }

        private static JToken? Read(ref Utf8JsonReader reader, JsonNumberChecks checks, ref uint maxItems, bool skipReading = false)
        {
            if (!skipReading && !reader.Read()) throw new FormatException("Read json token failed");
            ConsumeItem(ref maxItems);
            return reader.TokenType switch
            {
                JsonTokenType.False => false,
                JsonTokenType.Null => Null,
                JsonTokenType.Number => ReadNumber(ref reader, checks),
                JsonTokenType.StartArray => ReadArray(ref reader, checks, ref maxItems),
                JsonTokenType.StartObject => ReadObject(ref reader, checks, ref maxItems),
                JsonTokenType.String => ReadString(ref reader),
                JsonTokenType.True => true,
                _ => throw new FormatException($"Unexpected token {reader.TokenType}"),
            };
        }

        private static JNumber ReadNumber(ref Utf8JsonReader reader, JsonNumberChecks checks)
        {
            double value = reader.GetDouble();
            if (checks.HasFlag(JsonNumberChecks.SafeIntegerRange))
            {
                double magnitude = Math.Abs(value);
                if (magnitude > JNumber.MAX_SAFE_INTEGER ||
                    (magnitude == JNumber.MAX_SAFE_INTEGER && ExceedsSafeIntegerBoundary(reader.ValueSpan)))
                    throw new FormatException("JSON number is outside the safe integer range");
            }

            if (value == 0 && checks.HasFlag(JsonNumberChecks.RejectUnderflow))
            {
                foreach (byte digit in reader.ValueSpan)
                {
                    if (digit == 'e' || digit == 'E') break;
                    if (digit >= '1' && digit <= '9')
                        throw new FormatException("JSON number underflows to zero");
                }
            }
            return new JNumber(value);
        }

        /// <summary>
        /// Checks whether the exact magnitude exceeds the safe integer limit.
        /// </summary>
        /// <param name="number">A valid UTF-8 JSON number whose absolute value rounds to
        /// <see cref="JNumber.MAX_SAFE_INTEGER"/> as a <see cref="double"/>.</param>
        internal static bool ExceedsSafeIntegerBoundary(ReadOnlySpan<byte> number)
        {
            // Both magnitudes have the same decimal order, so only the significant digits matter.
            ReadOnlySpan<byte> limit = "9007199254740991"u8;
            int index = 0;
            foreach (byte digit in number)
            {
                if (digit == 'e' || digit == 'E') break;
                if (digit == '-' || digit == '.' || (index == 0 && digit == '0')) continue;

                if (index < limit.Length)
                {
                    if (digit != limit[index]) return digit > limit[index];
                    index++;
                }
                else if (digit != '0')
                {
                    return true;
                }
            }
            return false;
        }

        private static JArray ReadArray(ref Utf8JsonReader reader, JsonNumberChecks checks, ref uint maxItems)
        {
            var array = new JArray();
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.EndArray:
                        return array;
                    default:
                        array.Add(Read(ref reader, checks, ref maxItems, skipReading: true));
                        break;
                }
            }
            throw new FormatException("Unterminated array");
        }

        private static JObject ReadObject(ref Utf8JsonReader reader, JsonNumberChecks checks, ref uint maxItems)
        {
            JObject obj = new();
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.EndObject:
                        return obj;
                    case JsonTokenType.PropertyName:
                        ConsumeItem(ref maxItems);
                        var name = ReadString(ref reader);
                        if (obj.Properties.ContainsKey(name))
                            throw new FormatException($"Duplicate property name: {name}");

                        var value = Read(ref reader, checks, ref maxItems);
                        obj.Properties.Add(name, value);
                        break;
                    default:
                        throw new FormatException($"Unexpected token {reader.TokenType}");
                }
            }
            throw new FormatException("Unterminated object");
        }

        private static string ReadString(ref Utf8JsonReader reader)
        {
            try
            {
                return reader.GetString()!;
            }
            catch (InvalidOperationException ex)
            {
                throw new FormatException(ex.Message, ex);
            }
        }

        /// <summary>
        /// Encode the current JSON token into a byte array.
        /// </summary>
        /// <param name="indented">Indicates whether indentation is required.</param>
        /// <returns>The encoded JSON token.</returns>
        public byte[] ToByteArray(bool indented)
        {
            using var buffer = new PooledByteBufferWriter();
            using Utf8JsonWriter writer = new(buffer, new JsonWriterOptions
            {
                Indented = indented,
                SkipValidation = true
            });
            Write(writer);
            writer.Flush();
            return buffer.WrittenSpan.ToArray();
        }

        private sealed class PooledByteBufferWriter : IBufferWriter<byte>, IDisposable
        {
            private byte[] _buffer = ArrayPool<byte>.Shared.Rent(256);
            private int _written;

            public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _written);

            public void Advance(int count)
            {
                if (count < 0 || count > _buffer.Length - _written)
                    throw new ArgumentOutOfRangeException(nameof(count));
                _written += count;
            }

            public Memory<byte> GetMemory(int sizeHint = 0)
            {
                EnsureCapacity(sizeHint);
                return _buffer.AsMemory(_written);
            }

            public Span<byte> GetSpan(int sizeHint = 0)
            {
                EnsureCapacity(sizeHint);
                return _buffer.AsSpan(_written);
            }

            private void EnsureCapacity(int sizeHint)
            {
                if (sizeHint < 0) throw new ArgumentOutOfRangeException(nameof(sizeHint));
                if (sizeHint < 1) sizeHint = 1;
                if (_buffer.Length - _written >= sizeHint) return;

                int minimumCapacity = checked(_written + sizeHint);
                int capacity = _buffer.Length <= Array.MaxLength / 2
                    ? Math.Max(_buffer.Length * 2, minimumCapacity)
                    : minimumCapacity;
                byte[] next = ArrayPool<byte>.Shared.Rent(capacity);
                _buffer.AsSpan(0, _written).CopyTo(next);
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = next;
            }

            public void Dispose() => ArrayPool<byte>.Shared.Return(_buffer);
        }

        /// <summary>
        /// Encode the current JSON token into a <see cref="string"/>.
        /// </summary>
        /// <returns>The encoded JSON token.</returns>
        public override string ToString()
        {
            return ToString(false);
        }

        /// <summary>
        /// Encode the current JSON token into a <see cref="string"/>.
        /// </summary>
        /// <param name="indented">Indicates whether indentation is required.</param>
        /// <returns>The encoded JSON token.</returns>
        public string ToString(bool indented)
        {
            ArrayBufferWriter<byte> buffer = new();
            using Utf8JsonWriter writer = new(buffer, new JsonWriterOptions
            {
                Indented = indented,
                SkipValidation = true
            });
            Write(writer);
            writer.Flush();
            return StrictUTF8.GetString(buffer.WrittenSpan);
        }

        internal abstract void Write(Utf8JsonWriter writer);

        public abstract JToken Clone();

        public JArray JsonPath(string expr)
        {
            JToken?[] objects = [this];
            if (expr.Length == 0) return objects;

            Queue<JPathToken> tokens = new(JPathToken.Parse(expr));
            var first = tokens.Dequeue();
            if (first.Type != JPathTokenType.Root)
                throw new FormatException($"Unexpected token {first.Type}");

            JPathToken.ProcessJsonPath(ref objects, tokens);
            return objects;
        }

        public static implicit operator JToken(Enum value)
        {
            return (JString)value;
        }

        public static implicit operator JToken(JToken?[] value)
        {
            return (JArray)value;
        }

        public static implicit operator JToken(bool value)
        {
            return (JBoolean)value;
        }

        public static implicit operator JToken(double value)
        {
            return (JNumber)value;
        }

        public static implicit operator JToken(BigInteger value)
        {
            return (JNumber)value;
        }

        [return: NotNullIfNotNull(nameof(value))]
        public static implicit operator JToken?(string? value)
        {
            return (JString?)value;
        }
    }
}
