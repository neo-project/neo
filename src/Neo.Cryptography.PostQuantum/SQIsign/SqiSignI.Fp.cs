// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Fp.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        // Six radix-B limbs in Montgomery form, B = 2^55, R = B^6.
        // p = K*B^5 - 1, so cancelling a low limb m adds only m*K to limb 5.
        internal readonly record struct Fp(ulong L0, ulong L1, ulong L2, ulong L3, ulong L4, ulong L5)
        {
            private const int Bits = 55;
            private const ulong Mask = (1UL << Bits) - 1;
            private const ulong K = 3UL << (324 - 5 * Bits);

            public static Fp FromInteger(BigInteger value)
            {
                var n = (value << (6 * Bits)) % s_prime;
                if (n.Sign < 0) n += s_prime;
                return new((ulong)(n & Mask), (ulong)((n >> Bits) & Mask),
                    (ulong)((n >> (2 * Bits)) & Mask), (ulong)((n >> (3 * Bits)) & Mask),
                    (ulong)((n >> (4 * Bits)) & Mask), (ulong)(n >> (5 * Bits)));
            }

            internal static Fp FromSmall(int value)
            {
                if (value == 0) return default;
                Fp raw = value > 0
                    ? new Fp((ulong)value, 0, 0, 0, 0, 0)
                    : default(Fp) - new Fp((ulong)(-(long)value), 0, 0, 0, 0, 0);
                return raw * s_rSquared;
            }

            internal static bool TryRead(ReadOnlySpan<byte> input, out Fp value)
            {
                ulong w0 = BinaryPrimitives.ReadUInt64LittleEndian(input);
                ulong w1 = BinaryPrimitives.ReadUInt64LittleEndian(input[8..]);
                ulong w2 = BinaryPrimitives.ReadUInt64LittleEndian(input[16..]);
                ulong w3 = BinaryPrimitives.ReadUInt64LittleEndian(input[24..]);
                ulong w4 = BinaryPrimitives.ReadUInt64LittleEndian(input[32..]);
                ulong l0 = w0 & Mask;
                ulong l1 = ((w0 >> 55) | (w1 << 9)) & Mask;
                ulong l2 = ((w1 >> 46) | (w2 << 18)) & Mask;
                ulong l3 = ((w2 >> 37) | (w3 << 27)) & Mask;
                ulong l4 = ((w3 >> 28) | (w4 << 36)) & Mask;
                ulong l5 = (w4 >> 19) | ((ulong)input[40] << 45);
                if (l5 >= K || (l5 == K - 1 && (l0 & l1 & l2 & l3 & l4) == Mask))
                {
                    value = default;
                    return false;
                }
                value = new Fp(l0, l1, l2, l3, l4, l5) * s_rSquared;
                return true;
            }

            internal void Write(Span<byte> destination)
            {
                var n = FromMontgomery();
                BinaryPrimitives.WriteUInt64LittleEndian(destination, n.L0 | (n.L1 << 55));
                BinaryPrimitives.WriteUInt64LittleEndian(destination[8..], (n.L1 >> 9) | (n.L2 << 46));
                BinaryPrimitives.WriteUInt64LittleEndian(destination[16..], (n.L2 >> 18) | (n.L3 << 37));
                BinaryPrimitives.WriteUInt64LittleEndian(destination[24..], (n.L3 >> 27) | (n.L4 << 28));
                BinaryPrimitives.WriteUInt64LittleEndian(destination[32..], (n.L4 >> 36) | (n.L5 << 19));
                destination[40] = (byte)(n.L5 >> 45);
            }

            // Montgomery multiplication by the ordinary integer 1 removes the factor R.
            private Fp FromMontgomery() => this * new Fp(1, 0, 0, 0, 0, 0);

            public BigInteger Value
            {
                get
                {
                    var n = FromMontgomery();
                    var high = ((BigInteger)n.L5 << Bits) + n.L4;
                    var mid = ((BigInteger)n.L3 << Bits) + n.L2;
                    var low = ((BigInteger)n.L1 << Bits) + n.L0;
                    return (high << (4 * Bits)) + (mid << (2 * Bits)) + low;
                }
            }

            internal int CompareValue(in Fp other)
            {
                var a = FromMontgomery();
                var b = other.FromMontgomery();
                if (a.L5 != b.L5) return a.L5.CompareTo(b.L5);
                if (a.L4 != b.L4) return a.L4.CompareTo(b.L4);
                if (a.L3 != b.L3) return a.L3.CompareTo(b.L3);
                if (a.L2 != b.L2) return a.L2.CompareTo(b.L2);
                if (a.L1 != b.L1) return a.L1.CompareTo(b.L1);
                return a.L0.CompareTo(b.L0);
            }

            // All inputs are below 2p. At most one subtraction of p is required.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private Fp Normalize()
            {
                ulong a = L0, b = L1, c = L2, d = L3, e = L4, f = L5;
                b += a >> Bits;
                c += b >> Bits;
                d += c >> Bits;
                e += d >> Bits;
                f += e >> Bits;

                // Subtracting p adds one to the low limb. Only propagate a second
                // carry if this addition overflows. Handle p itself separately.
                if (f == K - 1 && (a & b & c & d & e & Mask) == Mask) return default;
                ulong subtract = f >= K ? 1UL : 0UL;
                a = (a & Mask) + subtract;
                f -= subtract * K;
                if (a > Mask)
                {
                    b = (b & Mask) + (a >> Bits);
                    c = (c & Mask) + (b >> Bits);
                    d = (d & Mask) + (c >> Bits);
                    e = (e & Mask) + (d >> Bits);
                    f += e >> Bits;
                }
                return new(a & Mask, b & Mask, c & Mask, d & Mask, e & Mask, f);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static Fp operator +(in Fp a, in Fp b) => UnreducedSum(a, b).Normalize();

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static Fp operator -(in Fp a, in Fp b) => UnreducedDifference(a, b).Normalize();

            // Normalize before use unless feeding a product. Each limb fits in
            // 56 bits and the represented integer is below 2p, without propagating carries.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static Fp UnreducedSum(in Fp a, in Fp b) => new(a.L0 + b.L0, a.L1 + b.L1,
                a.L2 + b.L2, a.L3 + b.L3, a.L4 + b.L4, a.L5 + b.L5);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal static Fp UnreducedDifference(in Fp a, in Fp b) => new(a.L0 + Mask - b.L0, a.L1 + Mask - b.L1,
                a.L2 + Mask - b.L2, a.L3 + Mask - b.L3, a.L4 + Mask - b.L4, a.L5 + (K - 1) - b.L5);

            // Compute (this + a*b + m*p) / B. Shifting b by eight splits each product
            // at bit 56. Its high half therefore contributes twice its value in the
            // next radix-2^55 limb. Only the discarded low limb needs a carry now.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private Fp Step(in Fp a, ulong b)
            {
                b <<= 8;
                ulong h0 = Math.BigMul(a.L0, b, out ulong l0);
                ulong h1 = Math.BigMul(a.L1, b, out ulong l1);
                ulong h2 = Math.BigMul(a.L2, b, out ulong l2);
                ulong h3 = Math.BigMul(a.L3, b, out ulong l3);
                ulong h4 = Math.BigMul(a.L4, b, out ulong l4);
                ulong h5 = Math.BigMul(a.L5, b, out ulong l5);
                ulong t = L0 + (l0 >> 8);

                // m = t mod B cancels the low limb. Split m*K = 3*m*2^49 at bit 55.
                ulong triple = 3 * (t & Mask);
                return new(
                    L1 + (l1 >> 8) + (h0 << 1) + (t >> Bits),
                    L2 + (l2 >> 8) + (h1 << 1),
                    L3 + (l3 >> 8) + (h2 << 1),
                    L4 + (l4 >> 8) + (h3 << 1),
                    L5 + (l5 >> 8) + (h4 << 1) + ((triple & 63) << 49),
                    (h5 << 1) + (triple >> 6));
            }

            // Each step adds less than 8B per limb (2B low, 4B high, at most B
            // for m*K plus the low carry). Six steps fit in ulong.
            // R > 4p implies (a*b + m*p)/R < 2p even for unreduced inputs.
            public static Fp operator *(in Fp a, in Fp b)
            {
                var t = default(Fp).Step(a, b.L0);
                t = t.Step(a, b.L1);
                t = t.Step(a, b.L2);
                t = t.Step(a, b.L3);
                t = t.Step(a, b.L4);
                t = t.Step(a, b.L5);
                return t.Normalize();
            }
        }
    }
}
