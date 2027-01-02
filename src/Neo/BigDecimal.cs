// Copyright (C) 2015-2026 The Neo Project.
//
// BigDecimal.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;

namespace Neo
{
    /// <summary>
    /// Represents a fixed-point number of arbitrary precision.
    /// </summary>
    public readonly struct BigDecimal : IComparable<BigDecimal>, IEquatable<BigDecimal>
    {
        private readonly BigInteger _value;
        private readonly byte _decimals;

        /// <summary>
        /// The <see cref="BigInteger"/> value of the number.
        /// </summary>
        public readonly BigInteger Value => _value;

        /// <summary>
        /// The number of decimal places for this number.
        /// </summary>
        public readonly byte Decimals => _decimals;

        /// <summary>
        /// The sign of the number.
        /// </summary>
        public readonly int Sign => _value.Sign;

        /// <summary>
        /// Initializes a new instance of the <see cref="BigDecimal"/> struct.
        /// </summary>
        /// <param name="value">The <see cref="BigInteger"/> value of the number.</param>
        /// <param name="decimals">The number of decimal places for this number.</param>
        public BigDecimal(BigInteger value, byte decimals)
        {
            _value = value;
            _decimals = decimals;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="BigDecimal"/> struct with the value of <see cref="decimal"/>.
        /// </summary>
        /// <param name="value">The value of the number.</param>
        public BigDecimal(decimal value)
        {
            (_value, _decimals) = DecomposeDecimal(value);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="BigDecimal"/> struct with the value of <see cref="decimal"/>.
        /// </summary>
        /// <param name="value">The value of the number.</param>
        /// <param name="decimals">The number of decimal places for this number.</param>
        public BigDecimal(decimal value, byte decimals)
        {
            var (unscaled, scale) = DecomposeDecimal(value);
            if (scale > decimals)
                throw new ArgumentException($"Decimal value has {scale} decimal places, which exceeds the maximum allowed precision of {decimals}.", nameof(value));
            if (scale < decimals)
                unscaled *= BigInteger.Pow(10, decimals - scale);

            _value = unscaled;
            _decimals = decimals;
        }

        private static (BigInteger Value, byte Decimals) DecomposeDecimal(decimal value)
        {
            Span<int> bits = stackalloc int[4];
            decimal.GetBits(value, bits);
            Span<byte> mantissa = stackalloc byte[12];
            BinaryPrimitives.WriteInt32LittleEndian(mantissa, bits[0]);
            BinaryPrimitives.WriteInt32LittleEndian(mantissa[4..], bits[1]);
            BinaryPrimitives.WriteInt32LittleEndian(mantissa[8..], bits[2]);
            var unscaled = new BigInteger(mantissa, isUnsigned: true);
            if (bits[3] < 0) unscaled = -unscaled;
            byte scale = (byte)((bits[3] >> 16) & 0xFF);
            return (unscaled, scale);
        }

        /// <summary>
        /// Changes the decimals of the <see cref="BigDecimal"/>.
        /// </summary>
        /// <param name="decimals">The new decimals field.</param>
        /// <returns>The <see cref="BigDecimal"/> that has the new number of decimal places.</returns>
        public readonly BigDecimal ChangeDecimals(byte decimals)
        {
            if (_decimals == decimals) return this;
            BigInteger value;
            if (_decimals < decimals)
            {
                value = _value * BigInteger.Pow(10, decimals - _decimals);
            }
            else
            {
                var divisor = BigInteger.Pow(10, _decimals - decimals);
                value = BigInteger.DivRem(_value, divisor, out var remainder);
                if (!remainder.IsZero)
                    throw new ArgumentOutOfRangeException(nameof(decimals));
            }
            return new BigDecimal(value, decimals);
        }

        /// <summary>
        /// Parses a number using the invariant culture and <see cref="NumberStyles.Float"/>.
        /// </summary>
        /// <param name="s">The number to parse.</param>
        /// <param name="decimals">The number of decimal places in the result.</param>
        /// <returns>The parsed <see cref="BigDecimal"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
        /// <exception cref="FormatException">The input is invalid or would require rounding.</exception>
        public static BigDecimal Parse(string s, byte decimals)
            => Parse(s, decimals, NumberStyles.Float, CultureInfo.InvariantCulture);

        /// <summary>
        /// Parses a number using <see cref="NumberStyles.Float"/> and the specified provider,
        /// or the current culture if <paramref name="provider"/> is <see langword="null"/>.
        /// </summary>
        public static BigDecimal Parse(string s, byte decimals, IFormatProvider? provider)
            => Parse(s, decimals, NumberStyles.Float, provider);

        /// <summary>
        /// Parses a number that can be represented exactly at the specified precision.
        /// </summary>
        /// <param name="s">The number to parse.</param>
        /// <param name="decimals">The number of decimal places in the result.</param>
        /// <param name="style">Any subset of <see cref="NumberStyles.Float"/>. Exponents range from -128 to 127.</param>
        /// <param name="provider">The number format provider, or <see langword="null"/> for the current culture.</param>
        /// <returns>The parsed <see cref="BigDecimal"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="s"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="style"/> contains unsupported flags.</exception>
        /// <exception cref="FormatException">The input is invalid or would require rounding.</exception>
        public static BigDecimal Parse(string s, byte decimals, NumberStyles style, IFormatProvider? provider)
        {
            ArgumentNullException.ThrowIfNull(s);
            if (!TryParse(s, decimals, style, provider, out var result))
                throw new FormatException($"Cannot parse the input as a BigDecimal with {decimals} decimal places.");
            return result;
        }

        /// <summary>
        /// Formats the number using the invariant culture.
        /// </summary>
        public override readonly string ToString()
            => ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Formats the number without grouping or trailing fractional zeros.
        /// </summary>
        /// <param name="provider">The number format provider, or <see langword="null"/> for the current culture.</param>
        public readonly string ToString(IFormatProvider? provider)
        {
            var info = NumberFormatInfo.GetInstance(provider);
            if (_decimals == 0 || _value.IsZero) return _value.ToString(info);

            // Keep at least one digit before the separator, even for values between -1 and 1.
            var digits = _value.ToString($"D{_decimals + 1}", info).AsSpan();
            var integer = digits[..^_decimals];
            var fraction = digits[^_decimals..].TrimEnd('0');
            return fraction.IsEmpty
                ? integer.ToString()
                : string.Concat(integer, info.NumberDecimalSeparator, fraction);
        }

        /// <summary>
        /// Tries to parse a number using the invariant culture and <see cref="NumberStyles.Float"/>.
        /// </summary>
        /// <param name="s">The number to parse.</param>
        /// <param name="decimals">The number of decimal places in the result.</param>
        /// <param name="result">The parsed number on success, or the default value on failure.</param>
        /// <returns><see langword="true"/> if the input represents an exact value at the requested precision.</returns>
        public static bool TryParse(string? s, byte decimals, out BigDecimal result)
            => TryParse(s, decimals, NumberStyles.Float, CultureInfo.InvariantCulture, out result);

        /// <summary>
        /// Tries to parse a number using <see cref="NumberStyles.Float"/> and the specified provider,
        /// or the current culture if <paramref name="provider"/> is <see langword="null"/>.
        /// </summary>
        public static bool TryParse(string? s, byte decimals, IFormatProvider? provider, out BigDecimal result)
            => TryParse(s, decimals, NumberStyles.Float, provider, out result);

        /// <summary>
        /// Tries to parse a number without rounding or discarding significant digits.
        /// </summary>
        /// <remarks>
        /// The number and its exponent use the longest matching sign. Parsing fails if a sign
        /// in the input matches both the positive and negative signs at the same length.
        /// </remarks>
        /// <param name="s">The number to parse.</param>
        /// <param name="decimals">The number of decimal places in the result.</param>
        /// <param name="style">Any subset of <see cref="NumberStyles.Float"/>. Exponents range from -128 to 127.</param>
        /// <param name="provider">The number format provider, or <see langword="null"/> for the current culture.</param>
        /// <param name="result">The parsed number on success, or the default value on failure.</param>
        /// <returns><see langword="true"/> if the input represents an exact value at the requested precision.</returns>
        /// <exception cref="ArgumentException"><paramref name="style"/> contains unsupported flags.</exception>
        public static bool TryParse(string? s, byte decimals, NumberStyles style, IFormatProvider? provider, out BigDecimal result)
        {
            if ((style & ~NumberStyles.Float) != 0)
                throw new ArgumentException("Only flags included in NumberStyles.Float are supported.", nameof(style));

            result = default;
            var info = NumberFormatInfo.GetInstance(provider);
            var text = s.AsSpan();
            const string WhiteSpace = " \t\n\v\f\r";
            if (style.HasFlag(NumberStyles.AllowLeadingWhite)) text = text.TrimStart(WhiteSpace);
            if (style.HasFlag(NumberStyles.AllowTrailingWhite)) text = text.TrimEnd(WhiteSpace);

            bool negative = false;
            if (style.HasFlag(NumberStyles.AllowLeadingSign) && !TryReadSign(ref text, info, out negative))
                return false;
            var integer = ReadDigits(ref text);
            ReadOnlySpan<char> fraction = default;
            if (style.HasFlag(NumberStyles.AllowDecimalPoint) &&
                text.StartsWith(info.NumberDecimalSeparator, StringComparison.Ordinal))
            {
                text = text[info.NumberDecimalSeparator.Length..];
                fraction = ReadDigits(ref text);
            }
            if (integer.IsEmpty && fraction.IsEmpty) return false;

            int exponent = 0;
            if (!text.IsEmpty)
            {
                // Numeric TryParse accepts trailing null characters, which are not part of an amount.
                if (!style.HasFlag(NumberStyles.AllowExponent) || text[0] is not ('e' or 'E') || !char.IsAsciiDigit(text[^1]))
                    return false;
                text = text[1..];
                if (!TryReadSign(ref text, info, out var negativeExponent)) return false;
                if (!byte.TryParse(text, NumberStyles.None, info, out var magnitude)) return false;
                exponent = negativeExponent ? -magnitude : magnitude;
                if (exponent is < sbyte.MinValue or > sbyte.MaxValue) return false;
            }

            // Check precision before converting potentially long digit sequences to BigInteger.
            integer = integer.TrimStart('0');
            fraction = fraction.TrimEnd('0');
            int scale = decimals + exponent;
            if (scale < 0)
            {
                // A negative scale can only remove trailing zeros from the integer part.
                int end = Math.Max(0, integer.Length + scale);
                if (integer[end..].ContainsAnyExcept('0')) return false;
                integer = integer[..end];
                scale = 0;
            }
            if (fraction.Length > scale) return false;

            var value = BigInteger.Zero;
            if (!integer.IsEmpty && !BigInteger.TryParse(integer, NumberStyles.None, info, out value))
                return false;
            if (!value.IsZero && scale > 0)
                value *= BigInteger.Pow(10, scale);
            if (!fraction.IsEmpty)
                value += BigInteger.Parse(fraction, NumberStyles.None, info) * BigInteger.Pow(10, scale - fraction.Length);
            result = new BigDecimal(negative ? -value : value, decimals);
            return true;
        }

        private static bool TryReadSign(ref ReadOnlySpan<char> text, NumberFormatInfo info, out bool negative)
        {
            int positiveLength = text.StartsWith(info.PositiveSign, StringComparison.Ordinal) ? info.PositiveSign.Length : 0;
            int negativeLength = text.StartsWith(info.NegativeSign, StringComparison.Ordinal) ? info.NegativeSign.Length : 0;

            // .NET also accepts ASCII '-' for some localized minus signs, such as U+2212.
            // NumberFormatInfo has no public API for this rule, so parse "-1" and check
            // that the result is negative. A bare "-" is invalid and "-0" loses its sign.
            if (positiveLength == 0 && negativeLength == 0 && text.StartsWith('-') &&
                sbyte.TryParse("-1", NumberStyles.AllowLeadingSign, info, out var sign) && sign < 0)
                negativeLength = 1;

            negative = negativeLength > positiveLength;
            if (positiveLength > 0 && positiveLength == negativeLength) return false;
            text = text[Math.Max(positiveLength, negativeLength)..];
            return true;
        }

        private static ReadOnlySpan<char> ReadDigits(scoped ref ReadOnlySpan<char> text)
        {
            int length = text.IndexOfAnyExceptInRange('0', '9');
            if (length < 0) length = text.Length;
            var digits = text[..length];
            text = text[length..];
            return digits;
        }

        public readonly int CompareTo(BigDecimal other)
        {
            if (_decimals == other._decimals)
                return _value.CompareTo(other._value);
            BigInteger left = _value, right = other._value;
            if (_decimals < other._decimals)
                left *= BigInteger.Pow(10, other._decimals - _decimals);
            else
                right *= BigInteger.Pow(10, _decimals - other._decimals);
            var result = left.CompareTo(right);
            return result != 0 ? result : _decimals.CompareTo(other._decimals);
        }

        public override readonly bool Equals(object? obj)
        {
            if (obj is not BigDecimal @decimal) return false;
            return Equals(@decimal);
        }

        public readonly bool Equals(BigDecimal other)
        {
            return _decimals == other._decimals && _value == other._value;
        }

        /// <summary>
        /// Get the hash code of the decimal value, based on its value and number of decimal places.
        /// </summary>
        /// <returns>hash code</returns>
        public override readonly int GetHashCode()
        {
            return HashCode.Combine(_decimals, _value.GetHashCode());
        }

        public static bool operator ==(BigDecimal left, BigDecimal right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(BigDecimal left, BigDecimal right)
        {
            return !left.Equals(right);
        }

        public static bool operator <(BigDecimal left, BigDecimal right)
        {
            return left.CompareTo(right) < 0;
        }

        public static bool operator <=(BigDecimal left, BigDecimal right)
        {
            return left.CompareTo(right) <= 0;
        }

        public static bool operator >(BigDecimal left, BigDecimal right)
        {
            return left.CompareTo(right) > 0;
        }

        public static bool operator >=(BigDecimal left, BigDecimal right)
        {
            return left.CompareTo(right) >= 0;
        }
    }
}
