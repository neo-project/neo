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

            public BigInteger Value
            {
                get
                {
                    var n = this * new Fp(1, 0, 0, 0, 0, 0);
                    var high = ((BigInteger)n.L5 << Bits) + n.L4;
                    var mid = ((BigInteger)n.L3 << Bits) + n.L2;
                    var low = ((BigInteger)n.L1 << Bits) + n.L0;
                    return (high << (4 * Bits)) + (mid << (2 * Bits)) + low;
                }
            }

            // All inputs are below 2p. At most one subtraction of p is required.
            private static Fp Reduce(ulong a, ulong b, ulong c, ulong d, ulong e, ulong f)
            {
                b += a >> Bits;
                c += b >> Bits;
                d += c >> Bits;
                e += d >> Bits;
                f += e >> Bits;
                if (f >= K || (f == K - 1 && (a & b & c & d & e & Mask) == Mask))
                {
                    a = (a & Mask) + 1;
                    b = (b & Mask) + (a >> Bits);
                    c = (c & Mask) + (b >> Bits);
                    d = (d & Mask) + (c >> Bits);
                    e = (e & Mask) + (d >> Bits);
                    f = f + (e >> Bits) - K;
                }
                return new(a & Mask, b & Mask, c & Mask, d & Mask, e & Mask, f);
            }

            public static Fp operator +(in Fp a, in Fp b) => Reduce(a.L0 + b.L0, a.L1 + b.L1,
                a.L2 + b.L2, a.L3 + b.L3, a.L4 + b.L4, a.L5 + b.L5);

            public static Fp operator -(in Fp a, in Fp b) => Reduce(a.L0 + Mask - b.L0, a.L1 + Mask - b.L1,
                a.L2 + Mask - b.L2, a.L3 + Mask - b.L3, a.L4 + Mask - b.L4, a.L5 + (K - 1) - b.L5);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static UInt128 Product(ulong x, ulong y) => (UInt128)x * y;

            // One integrated Montgomery step: (t + a*b + m*p) / B.
            // A product is below 2^110 and the carry fits in 56 bits.
            private Fp Step(in Fp a, ulong b)
            {
                var s0 = Product(a.L0, b) + L0;
                var m = (ulong)s0 & Mask;
                var s1 = Product(a.L1, b) + L1 + (s0 >> Bits);
                var s2 = Product(a.L2, b) + L2 + (s1 >> Bits);
                var s3 = Product(a.L3, b) + L3 + (s2 >> Bits);
                var s4 = Product(a.L4, b) + L4 + (s3 >> Bits);
                var s5 = Product(a.L5, b) + L5 + (s4 >> Bits) + Product(m, K);
                return new((ulong)s1 & Mask, (ulong)s2 & Mask, (ulong)s3 & Mask,
                    (ulong)s4 & Mask, (ulong)s5 & Mask, (ulong)(s5 >> Bits));
            }

            public static Fp operator *(in Fp a, in Fp b)
            {
                var t = default(Fp).Step(a, b.L0);
                t = t.Step(a, b.L1);
                t = t.Step(a, b.L2);
                t = t.Step(a, b.L3);
                t = t.Step(a, b.L4);
                t = t.Step(a, b.L5);
                return Reduce(t.L0, t.L1, t.L2, t.L3, t.L4, t.L5);
            }
        }
    }
}
