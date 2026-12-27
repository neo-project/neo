// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Modqx.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/mp/ref/lvlx/modqx.c

using System;
using System.Numerics;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private ulong Flatten(scoped Span<ulong> n, scoped Span<ulong> p, int numwords)
            {
                int i = default;
                ulong carry = Prop(n, numwords);
                for (i = 0; i < numwords; i++)
                {
                    n[i] += p[i] & carry;
                }
                Prop(n, numwords);
                return carry & 1UL;
            }

            private ulong Modfsb(scoped Span<ulong> n, scoped Span<ulong> p, int numwords)
            {
                int i = default;
                for (i = 0; i < numwords; i++)
                {
                    n[i] -= p[i];
                }
                return Flatten(n, p, numwords);
            }

            private void ModoneDiv(scoped Span<ulong> a, scoped Span<ulong> two_p, int numwords, int active)
            {
                ulong mask = (ulong)0x1fffffffffffffffL;
                UInt128 @base = (UInt128)1 << 61;
                for (int i = 0; i < numwords; i++)
                {
                    a[i] = 0UL;
                }
                Span<ulong> v = stackalloc ulong[33];
                v.Clear();
                Span<ulong> u = stackalloc ulong[34];
                u.Clear();
                ulong top = two_p[active - 1] & mask;
                uint shift = (uint)BitOperations.LeadingZeroCount(top) - (uint)3UL;
                ulong carry = 0UL;
                if (shift == 0U)
                {
                    for (int i2 = 0; i2 < active; i2++)
                    {
                        v[i2] = two_p[i2] & mask;
                    }
                }
                else
                {
                    for (int i3 = 0; i3 < active; i3++)
                    {
                        UInt128 z = (UInt128)(two_p[i3] & mask) << (int)shift | (UInt128)carry;
                        v[i3] = (ulong)z & mask;
                        carry = (ulong)(z >> 61);
                    }
                }
                u[numwords] = 1UL << (int)shift;
                int jmax = numwords + 1 - active;
                for (int j = jmax; j >= 0; j--)
                {
                    UInt128 numerator = (UInt128)u[j + active] << 61 | (UInt128)u[j + active - 1];
                    UInt128 vtop = (UInt128)v[active - 1];
                    UInt128 qhat = numerator / vtop;
                    UInt128 rhat = numerator - qhat * vtop;
                    UInt128 cap = (UInt128)(qhat >= @base ? 1 : 0);
                    qhat -= cap;
                    rhat += cap * vtop;
                    for (int correction = 0; correction < 2; correction++)
                    {
                        UInt128 lhs = qhat * (UInt128)v[active - 2];
                        UInt128 rhs = (rhat << 61) + (UInt128)u[j + active - 2];
                        UInt128 decrement = (UInt128)(rhat < @base ? 1 : 0) & (UInt128)(lhs > rhs ? 1 : 0);
                        qhat -= decrement;
                        rhat += decrement * vtop;
                    }
                    UInt128 borrow = (UInt128)0;
                    for (int i4 = 0; i4 < active; i4++)
                    {
                        UInt128 product = qhat * (UInt128)v[i4] + borrow;
                        ulong lo = (ulong)product & mask;
                        ulong hi = (ulong)(product >> 61);
                        ulong ui = u[j + i4] & mask;
                        ulong under = (ulong)(ui < lo ? 1 : 0);
                        u[j + i4] = ui - lo & mask;
                        borrow = (UInt128)hi + (UInt128)under;
                    }
                    ulong top_u = u[j + active] & mask;
                    ulong borrow_digit = (ulong)borrow;
                    ulong negative = (ulong)(top_u < borrow_digit ? 1 : 0);
                    u[j + active] = top_u - borrow_digit & mask;
                    ulong add_mask = 0UL - negative;
                    UInt128 addcarry = (UInt128)0;
                    for (int i5 = 0; i5 < active; i5++)
                    {
                        UInt128 z2 = (UInt128)(u[j + i5] & mask) + (UInt128)(v[i5] & add_mask) + addcarry;
                        u[j + i5] = (ulong)z2 & mask;
                        addcarry = z2 >> 61;
                    }
                    u[j + active] = u[j + active] + (ulong)addcarry & mask;
                }
                if (shift == 0U)
                {
                    for (int i6 = 0; i6 < active; i6++)
                    {
                        a[i6] = u[i6] & mask;
                    }
                }
                else
                {
                    for (int i7 = 0; i7 < active; i7++)
                    {
                        ulong lo2 = (u[i7] & mask) >> (int)shift;
                        ulong hi2 = 0UL;
                        if (i7 + 1 < active)
                        {
                            hi2 = (u[i7 + 1] & mask) << (int)(61U - shift) & mask;
                        }
                        a[i7] = (lo2 | hi2) & mask;
                    }
                }
            }

            private ulong Prop(scoped Span<ulong> n, int numwords)
            {
                int i = default;
                ulong mask = (1UL << 61) - 1UL;
                long carry = (long)n[0];
                carry >>= 61;
                if (numwords == 1)
                {
                    return 0UL - (n[0] >> 1 >> 62);
                }
                n[0] &= mask;
                for (i = 1; i < numwords - 1; i++)
                {
                    carry += (long)n[i];
                    n[i] = (ulong)carry & mask;
                    carry >>= 61;
                }
                n[numwords - 1] += (ulong)carry;
                return 0UL - (n[numwords - 1] >> 1 >> 62);
            }

            private ulong ModqxGetndash(ulong p0)
            {
                ulong x = default;
                ulong a = default;
                ulong t = default;
                ulong q = 1UL << 61;
                ulong mask = q - 1UL;
                a = q - (p0 & mask);
                x = (ulong)1U;
                t = a * x;
                t = 2UL - t;
                x = x * t;
                t = a * x;
                t = 2UL - t;
                x = x * t;
                t = a * x;
                t = 2UL - t;
                x = x * t;
                t = a * x;
                t = 2UL - t;
                x = x * t;
                t = a * x;
                t = 2UL - t;
                x = x * t;
                t = a * x;
                t = 2UL - t;
                x = x * t;
                x &= mask;
                return x;
            }

            private void ModqxModadd(scoped Span<ulong> a, scoped Span<ulong> b, scoped Span<ulong> n, scoped Span<ulong> two_p, int numwords)
            {
                int i = default;
                ulong carry = default;
                for (i = 0; i < numwords; i++)
                {
                    n[i] = a[i] + b[i];
                    n[i] -= two_p[i];
                }
                carry = Prop(n, numwords);
                for (i = 0; i < numwords; i++)
                {
                    n[i] += two_p[i] & carry;
                }
                Prop(n, numwords);
            }

            private int ModqxModcmp(scoped Span<ulong> a, scoped Span<ulong> b, scoped Span<ulong> p, ulong ndash, int numwords)
            {
                Span<ulong> c = stackalloc ulong[32];
                c.Clear();
                Span<ulong> d = stackalloc ulong[32];
                d.Clear();
                int i = default;
                int eq = 1;
                ModqxRedc(a, c, p, ndash, numwords);
                ModqxRedc(b, d, p, ndash, numwords);
                for (i = 0; i < numwords; i++)
                {
                    eq &= (int)((c[i] ^ d[i]) - 1UL >> 61 & 1UL);
                }
                return eq;
            }

            private void ModqxModcpy(scoped Span<ulong> a, scoped Span<ulong> c, int numwords)
            {
                int i = default;
                for (i = 0; i < numwords; i++)
                {
                    c[i] = a[i];
                }
            }

            private int ModqxModis0(scoped Span<ulong> a, scoped Span<ulong> p, ulong ndash, int numwords)
            {
                int i = default;
                Span<ulong> c = stackalloc ulong[32];
                c.Clear();
                ulong d = 0UL;
                ModqxRedc(a, c, p, ndash, numwords);
                for (i = 0; i < numwords; i++)
                {
                    d |= c[i];
                }
                return (int)(1UL & d - 1UL >> 61);
            }

            private void ModqxModmul(scoped Span<ulong> a, scoped Span<ulong> b, scoped Span<ulong> c, scoped Span<ulong> p, ulong ndash, int numwords)
            {
                int i = default;
                int j = default;
                UInt128 t = (UInt128)0;
                ulong mask = (1UL << 61) - 1UL;
                Span<ulong> v = stackalloc ulong[32];
                v.Clear();
                for (i = 0; i < numwords; i++)
                {
                    for (j = 0; j < i; j++)
                    {
                        t += (UInt128)a[j] * (UInt128)b[i - j] + (UInt128)v[j] * (UInt128)p[i - j];
                    }
                    t += (UInt128)a[i] * (UInt128)b[0];
                    v[i] = (ulong)t * ndash & mask;
                    t += (UInt128)v[i] * (UInt128)p[0];
                    t >>= 61;
                }
                for (i = numwords; i < 2 * numwords - 1; i++)
                {
                    int jlo = i - numwords + 1;
                    for (j = jlo; j < numwords; j++)
                    {
                        t += (UInt128)a[j] * (UInt128)b[i - j] + (UInt128)v[j] * (UInt128)p[i - j];
                    }
                    c[i - numwords] = (ulong)t & mask;
                    t >>= 61;
                }
                c[numwords - 1] = (ulong)t;
            }

            private void ModqxModone(scoped Span<ulong> a, scoped Span<ulong> two_p, int numwords)
            {
                if (numwords > 1 && (two_p[numwords - 1] & (ulong)0x1fffffffffffffffL) != 0UL)
                {
                    ModoneDiv(a, two_p, numwords, numwords);
                    return;
                }
                if (numwords > 2 && (two_p[numwords - 2] & (ulong)0x1fffffffffffffffL) != 0UL)
                {
                    ModoneDiv(a, two_p, numwords, numwords - 1);
                    return;
                }
                a[0] = (ulong)1U;
                for (int i = 1; i < numwords; i++)
                {
                    a[i] = 0UL;
                }
                for (int i2 = 0; i2 < numwords * 61; i2++)
                {
                    ModqxModadd(a, a, a, two_p, numwords);
                }
            }

            private void ModqxModshl(uint n, scoped Span<ulong> a, int numwords)
            {
                int i = default;
                if (numwords == 1)
                {
                    a[0] = a[0] << (int)n;
                    return;
                }
                a[numwords - 1] = (a[numwords - 1] << (int)n) + (a[numwords - 2] >> (int)(61U - n));
                for (i = numwords - 2; i > 0; i--)
                {
                    a[i] = (a[i] << (int)n & (ulong)0x1fffffffffffffffL) + (a[i - 1] >> (int)(61U - n));
                }
                a[0] = a[0] << (int)n & (ulong)0x1fffffffffffffffL;
            }

            private void ModqxModsqr(scoped Span<ulong> a, scoped Span<ulong> c, scoped Span<ulong> p, ulong ndash, int numwords)
            {
                int i = default;
                int j = default;
                int mid = default;
                UInt128 t = (UInt128)0;
                UInt128 tot = default;
                ulong mask = (1UL << 61) - 1UL;
                Span<ulong> v = stackalloc ulong[32];
                v.Clear();
                for (i = 0; i < numwords; i++)
                {
                    tot = (UInt128)0;
                    for (j = 0; 2 * j < i; j++)
                    {
                        tot += (UInt128)a[j] * (UInt128)a[i - j];
                    }
                    tot *= (UInt128)2;
                    if ((i & 1) == 0)
                    {
                        mid = i / 2;
                        tot += (UInt128)a[mid] * (UInt128)a[mid];
                    }
                    t += tot;
                    for (j = 0; j < i; j++)
                    {
                        t += (UInt128)v[j] * (UInt128)p[i - j];
                    }
                    v[i] = (ulong)t * ndash & mask;
                    t += (UInt128)v[i] * (UInt128)p[0];
                    t >>= 61;
                }
                for (i = numwords; i < 2 * numwords - 1; i++)
                {
                    int jlo = i - numwords + 1;
                    tot = (UInt128)0;
                    for (j = jlo; 2 * j < i; j++)
                    {
                        tot += (UInt128)a[j] * (UInt128)a[i - j];
                    }
                    tot *= (UInt128)2;
                    if ((i & 1) == 0)
                    {
                        mid = i / 2;
                        tot += (UInt128)a[mid] * (UInt128)a[mid];
                    }
                    t += tot;
                    for (j = jlo; j < numwords; j++)
                    {
                        t += (UInt128)v[j] * (UInt128)p[i - j];
                    }
                    c[i - numwords] = (ulong)t & mask;
                    t >>= 61;
                }
                c[numwords - 1] = (ulong)t;
            }

            private void ModqxModsub(scoped Span<ulong> a, scoped Span<ulong> b, scoped Span<ulong> n, scoped Span<ulong> two_p, int numwords)
            {
                int i = default;
                ulong carry = default;
                for (i = 0; i < numwords; i++)
                {
                    n[i] = a[i] - b[i];
                }
                carry = Prop(n, numwords);
                for (i = 0; i < numwords; i++)
                {
                    n[i] += two_p[i] & carry;
                }
                Prop(n, numwords);
            }

            private void ModqxModzer(scoped Span<ulong> a, int numwords)
            {
                int i = default;
                for (i = 0; i < numwords; i++)
                {
                    a[i] = 0UL;
                }
            }

            private void ModqxNresx(scoped Span<ulong> m, scoped Span<ulong> n, scoped Span<ulong> two_p, int numwords)
            {
                ModqxModadd(m, m, n, two_p, numwords);
                for (int i = 0; i < 61 * numwords - 1; i++)
                {
                    ModqxModadd(n, n, n, two_p, numwords);
                }
            }

            private void ModqxRedc(scoped Span<ulong> n, scoped Span<ulong> m, scoped Span<ulong> p, ulong ndash, int numwords)
            {
                int i = default;
                Span<ulong> c = stackalloc ulong[32];
                c.Clear();
                c[0] = 1UL;
                for (i = 1; i < 32; i++)
                {
                    c[i] = 0UL;
                }
                ModqxModmul(n, c, m, p, ndash, numwords);
                Modfsb(m, p, numwords);
            }
        }
    }
}
