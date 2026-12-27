// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Gf.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/gf/ref/lvlx/fp.c
// src/gf/ref/lvlx/fp2.c
// src/gf/ref/p324_3/fp_p324_3.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void FpSelect(ref FieldElement d, ref FieldElement a0, ref FieldElement a1, uint ctl)
            {
                ulong cw = (ulong)(int)ctl;
                for (uint i = 0U; i < 6U; i++)
                {
                    d.fp[(int)i] = a0.fp[(int)i] ^ cw & (a0.fp[(int)i] ^ a1.fp[(int)i]);
                }
            }

            private uint CtEqU8(byte a, byte b)
            {
                uint x = (uint)((int)a ^ (int)b);
                uint nonzero = (x | (uint)(-(int)x)) >> 31;
                return ~(uint)(-(int)nonzero);
            }

            private uint CtLtU8(byte a, byte b)
            {
                uint borrow_bit = (uint)a - (uint)b >> 8 & 1U;
                return (uint)(-(int)borrow_bit);
            }

            private void Fp2Add(ref ExtensionElement x, ref ExtensionElement y, ref ExtensionElement z)
            {
                FpAdd(ref x.re, ref y.re, ref z.re);
                FpAdd(ref x.im, ref y.im, ref z.im);
            }

            private void Fp2AddOne(ref ExtensionElement x, ref ExtensionElement y)
            {
                FpAdd(ref x.re, ref y.re, ref _one);
                FpCopy(ref x.im, ref y.im);
            }

            private void Fp2BatchedInv(scoped Span<ExtensionElement> x, int len)
            {
                Span<ExtensionElement> t1 = stackalloc ExtensionElement[(int)len];
                t1.Clear();
                Span<ExtensionElement> t2 = stackalloc ExtensionElement[(int)len];
                t2.Clear();
                ExtensionElement inverse = default;
                Fp2Copy(ref t1[0], ref x[0]);
                for (int i = 1; i < len; i++)
                {
                    Fp2Mul(ref t1[i], ref t1[i - 1], ref x[i]);
                }
                Fp2Copy(ref inverse, ref t1[len - 1]);
                Fp2Inv(ref inverse);
                Fp2Copy(ref t2[0], ref inverse);
                for (int i2 = 1; i2 < len; i2++)
                {
                    Fp2Mul(ref t2[i2], ref t2[i2 - 1], ref x[len - i2]);
                }
                Fp2Copy(ref x[0], ref t2[len - 1]);
                for (int i3 = 1; i3 < len; i3++)
                {
                    Fp2Mul(ref x[i3], ref t1[i3 - 1], ref t2[len - i3 - 1]);
                }
            }

            private void Fp2Copy(ref ExtensionElement x, ref ExtensionElement y)
            {
                FpCopy(ref x.re, ref y.re);
                FpCopy(ref x.im, ref y.im);
            }

            private void Fp2Cswap(ref ExtensionElement a, ref ExtensionElement b, uint ctl)
            {
                FpCswap(ref a.re, ref b.re, ctl);
                FpCswap(ref a.im, ref b.im, ctl);
            }

            private uint Fp2Decode(ref ExtensionElement d, scoped Span<byte> src)
            {
                Span<byte> buf = src;
                uint re = default;
                uint im = default;
                re = FpDecode(ref d.re, buf);
                im = FpDecode(ref d.im, buf.Slice(41));
                return re & im;
            }

            private void Fp2Encode(scoped Span<byte> dst, scoped Span<ExtensionElement> a)
            {
                Span<byte> buf = dst;
                FpEncode(buf, ref a[0].re);
                FpEncode(buf.Slice(41), ref a[0].im);
            }

            private void Fp2Frob(ref ExtensionElement @out, ref ExtensionElement @in)
            {
                FpCopy(ref @out.re, ref @in.re);
                FpNeg(ref @out.im, ref @in.im);
            }

            private void Fp2Half(ref ExtensionElement x, ref ExtensionElement y)
            {
                FpHalf(ref x.re, ref y.re);
                FpHalf(ref x.im, ref y.im);
            }

            private void Fp2Inv(ref ExtensionElement x)
            {
                FieldElement t0 = default;
                FieldElement t1 = default;
                FpSqr(ref t0, ref x.re);
                FpSqr(ref t1, ref x.im);
                FpAdd(ref t0, ref t0, ref t1);
                FpInv(ref t0);
                FpMul(ref x.re, ref x.re, ref t0);
                FpMul(ref x.im, ref x.im, ref t0);
                FpNeg(ref x.im, ref x.im);
            }

            private uint Fp2IsEqual(ref ExtensionElement a, ref ExtensionElement b)
            {
                return FpIsEqual(ref a.re, ref b.re) & FpIsEqual(ref a.im, ref b.im);
            }

            private uint Fp2IsOne(ref ExtensionElement a)
            {
                return FpIsEqual(ref a.re, ref _one) & FpIsZero(ref a.im);
            }

            private uint Fp2IsSquare(ref ExtensionElement x)
            {
                FieldElement t0 = default;
                FieldElement t1 = default;
                FpSqr(ref t0, ref x.re);
                FpSqr(ref t1, ref x.im);
                FpAdd(ref t0, ref t0, ref t1);
                return FpIsSquare(ref t0);
            }

            private uint Fp2IsZero(ref ExtensionElement a)
            {
                return FpIsZero(ref a.re) & FpIsZero(ref a.im);
            }

            private uint Fp2LessThan(ref ExtensionElement x1, ref ExtensionElement x2)
            {
                Span<byte> buf1 = stackalloc byte[82];
                buf1.Clear();
                Span<byte> buf2 = stackalloc byte[82];
                buf2.Clear();
                Fp2Encode(buf1, new Span<ExtensionElement>(ref x1));
                Fp2Encode(buf2, new Span<ExtensionElement>(ref x2));
                uint result = 0U;
                uint all_equal_so_far = 0xffffffffU;
                for (ulong idx = 82UL; idx-- > 0UL;)
                {
                    uint less = CtLtU8(buf1[(int)idx], buf2[(int)idx]);
                    uint equal = CtEqU8(buf1[(int)idx], buf2[(int)idx]);
                    result |= all_equal_so_far & less;
                    all_equal_so_far &= equal;
                }
                return result;
            }

            private void Fp2Mul(ref ExtensionElement x, ref ExtensionElement y, ref ExtensionElement z)
            {
                FieldElement t0 = default;
                FieldElement t1 = default;
                FpAdd(ref t0, ref y.re, ref y.im);
                FpAdd(ref t1, ref z.re, ref z.im);
                FpMul(ref t0, ref t0, ref t1);
                FpMul(ref t1, ref y.im, ref z.im);
                FpMul(ref x.re, ref y.re, ref z.re);
                FpSub(ref x.im, ref t0, ref t1);
                FpSub(ref x.im, ref x.im, ref x.re);
                FpSub(ref x.re, ref x.re, ref t1);
            }

            private void Fp2MulByI(ref ExtensionElement x, ref ExtensionElement y, uint ctl)
            {
                FieldElement t0 = default;
                FieldElement t1 = default;
                FpNeg(ref t0, ref y.re);
                FpNeg(ref t1, ref y.im);
                FpSelect(ref x.re, ref y.im, ref t1, 0U - ctl);
                FpSelect(ref x.im, ref t0, ref y.re, 0U - ctl);
            }

            private void Fp2MulSmall(ref ExtensionElement x, ref ExtensionElement y, uint n)
            {
                FpMulSmall(ref x.re, ref y.re, n);
                FpMulSmall(ref x.im, ref y.im, n);
            }

            private void Fp2Neg(ref ExtensionElement x, ref ExtensionElement y)
            {
                FpNeg(ref x.re, ref y.re);
                FpNeg(ref x.im, ref y.im);
            }

            private void Fp2PowVartime(ref ExtensionElement @out, ref ExtensionElement x, scoped Span<ulong> exp, int size)
            {
                ExtensionElement acc = default;
                ulong bit = default;
                Fp2Copy(ref acc, ref x);
                Fp2SetOne(ref @out);
                for (int j = 0; j < size; j++)
                {
                    for (int i = 0; i < 64; i++)
                    {
                        bit = exp[j] >> i & 1UL;
                        if (bit == 1UL)
                        {
                            Fp2Mul(ref @out, ref @out, ref acc);
                        }
                        Fp2Sqr(ref acc, ref acc);
                    }
                }
            }

            private void Fp2Select(ref ExtensionElement d, ref ExtensionElement a0, ref ExtensionElement a1, uint ctl)
            {
                FpSelect(ref d.re, ref a0.re, ref a1.re, ctl);
                FpSelect(ref d.im, ref a0.im, ref a1.im, ctl);
            }

            private void Fp2SetOne(ref ExtensionElement x)
            {
                FpSetOne(ref x.re);
                FpSetZero(ref x.im);
            }

            private void Fp2SetZero(ref ExtensionElement x)
            {
                FpSetZero(ref x.re);
                FpSetZero(ref x.im);
            }

            private void Fp2Sqr(ref ExtensionElement x, ref ExtensionElement y)
            {
                FieldElement sum = default;
                FieldElement diff = default;
                FpAdd(ref sum, ref y.re, ref y.im);
                FpSub(ref diff, ref y.re, ref y.im);
                FpMul(ref x.im, ref y.re, ref y.im);
                FpAdd(ref x.im, ref x.im, ref x.im);
                FpMul(ref x.re, ref sum, ref diff);
            }

            private void Fp2Sqrt(ref ExtensionElement a)
            {
                FieldElement x0 = default;
                FieldElement x1 = default;
                FieldElement t0 = default;
                FieldElement t1 = default;
                FpSqr(ref x0, ref a.re);
                FpSqr(ref x1, ref a.im);
                FpAdd(ref x0, ref x0, ref x1);
                FpSqrt(ref x0);
                FpSelect(ref x0, ref x0, ref a.re, FpIsZero(ref a.im));
                FpAdd(ref x0, ref x0, ref a.re);
                FpAdd(ref t0, ref x0, ref x0);
                FpExp3div4(ref x1, ref t0);
                FpMul(ref x0, ref x0, ref x1);
                FpMul(ref x1, ref x1, ref a.im);
                FpAdd(ref t1, ref x0, ref x0);
                FpSqr(ref t1, ref t1);
                FpSub(ref t0, ref t0, ref t1);
                uint f = FpIsZero(ref t0);
                FpNeg(ref t1, ref x0);
                FpCopy(ref t0, ref x1);
                FpSelect(ref a.re, ref t0, ref x0, f);
                FpSelect(ref a.im, ref t1, ref x1, f);
            }

            private uint Fp2SqrtVerify(ref ExtensionElement a)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                Fp2Copy(ref t0, ref a);
                Fp2Sqrt(ref a);
                Fp2Sqr(ref t1, ref a);
                return Fp2IsEqual(ref t0, ref t1);
            }

            private void Fp2Sub(ref ExtensionElement x, ref ExtensionElement y, ref ExtensionElement z)
            {
                FpSub(ref x.re, ref y.re, ref z.re);
                FpSub(ref x.im, ref y.im, ref z.im);
            }

            private int FieldFlatten(scoped Span<ulong> n)
            {
                ulong carry = FieldProp(n);
                n[0] -= (ulong)1U & carry;
                n[5] += 0x6000000000000UL & carry;
                FieldProp(n);
                return (int)(carry & 1UL);
            }

            private void FieldModcsw(int b, scoped Span<ulong> g, scoped Span<ulong> f)
            {
                int i = default;
                ulong c0 = default;
                ulong c1 = default;
                ulong s = default;
                ulong t = default;
                ulong w = default;
                ulong v = default;
                ulong aux = default;
                _swapOffset += 0x3cc3c33c5aa5a55aUL;
                w = _swapOffset;
                c0 = (ulong)~b & w + 1UL;
                c1 = (ulong)b + w;
                for (i = 0; i < 6; i++)
                {
                    s = g[i];
                    t = f[i];
                    v = w * (t + s);
                    f[i] = aux = c0 * t + c1 * s;
                    f[i] = aux - v;
                    g[i] = aux = c0 * s + c1 * t;
                    g[i] = aux - v;
                }
            }

            private int FieldModfsb(scoped Span<ulong> n)
            {
                n[0] += (ulong)1U;
                n[5] -= 0x6000000000000UL;
                return FieldFlatten(n);
            }

            private ulong FieldProp(scoped Span<ulong> n)
            {
                int i = default;
                ulong mask = (1UL << 55) - 1UL;
                long carry = (long)n[0];
                carry >>= 55;
                n[0] &= mask;
                for (i = 1; i < 5; i++)
                {
                    carry += (long)n[i];
                    n[i] = (ulong)carry & mask;
                    carry >>= 55;
                }
                n[5] += (ulong)carry;
                return 0UL - (n[5] >> 1 >> 62);
            }

            private void Modadd(scoped Span<ulong> a, scoped Span<ulong> b, scoped Span<ulong> n)
            {
                ulong carry = default;
                n[0] = a[0] + b[0];
                n[1] = a[1] + b[1];
                n[2] = a[2] + b[2];
                n[3] = a[3] + b[3];
                n[4] = a[4] + b[4];
                n[5] = a[5] + b[5];
                n[0] += (ulong)2U;
                n[5] -= 0xc000000000000UL;
                carry = FieldProp(n);
                n[0] -= (ulong)2U & carry;
                n[5] += 0xc000000000000UL & carry;
                FieldProp(n);
            }

            private int Modcmp(scoped Span<ulong> a, scoped Span<ulong> b)
            {
                Span<ulong> c = stackalloc ulong[6];
                c.Clear();
                Span<ulong> d = stackalloc ulong[6];
                d.Clear();
                int i = default;
                int eq = 1;
                Redc(a, c);
                Redc(b, d);
                for (i = 0; i < 6; i++)
                {
                    eq &= (int)((c[i] ^ d[i]) - 1UL >> 55 & 1UL);
                }
                return eq;
            }

            private void Modcpy(scoped Span<ulong> a, scoped Span<ulong> c)
            {
                int i = default;
                for (i = 0; i < 6; i++)
                {
                    c[i] = a[i];
                }
            }

            private void Modint(int x, scoped Span<ulong> a)
            {
                int i = default;
                a[0] = (ulong)x;
                for (i = 1; i < 6; i++)
                {
                    a[i] = 0UL;
                }
                Nres(a, a);
            }

            private void Modinv(scoped Span<ulong> x, scoped Span<ulong> h, scoped Span<ulong> z)
            {
                Span<ulong> s = stackalloc ulong[6];
                s.Clear();
                Span<ulong> t = stackalloc ulong[6];
                t.Clear();
                if (h.IsEmpty)
                {
                    Modpro(x, t);
                }
                else
                {
                    Modcpy(h, t);
                }
                Modcpy(x, s);
                Modnsqr(t, 2);
                Modmul(s, t, z);
            }

            private int Modis0(scoped Span<ulong> a)
            {
                int i = default;
                Span<ulong> c = stackalloc ulong[6];
                c.Clear();
                ulong d = 0UL;
                Redc(a, c);
                for (i = 0; i < 6; i++)
                {
                    d |= c[i];
                }
                return (int)(1UL & d - 1UL >> 55);
            }

            private int Modis1(scoped Span<ulong> a)
            {
                int i = default;
                Span<ulong> c = stackalloc ulong[6];
                c.Clear();
                ulong c0 = default;
                ulong d = 0UL;
                Redc(a, c);
                for (i = 1; i < 6; i++)
                {
                    d |= c[i];
                }
                c0 = c[0];
                return (int)(1UL & d - 1UL >> 55 & (c0 ^ 1UL) - 1UL >> 55);
            }

            private const ulong LimbMask = (1UL << 55) - 1;
            private const ulong ModulusHigh = 0x6000000000000UL;

            // Splitting the product keeps the UInt128 operations small enough for the JIT to inline.
            // The result may alias either input. Consume each limb before overwriting it.
            private static void Modmul(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> c)
            {
                Buffer6<ulong> v = default;
                UInt128 t = MultiplyLow(a, b, ref v);
                t += Math.BigMul(a[0], b[5]);
                t += Math.BigMul(a[1], b[4]);
                t += Math.BigMul(a[2], b[3]);
                t += Math.BigMul(a[3], b[2]);
                t += Math.BigMul(a[4], b[1]);
                t += Math.BigMul(a[5], b[0]);
                t += Math.BigMul(v[0], ModulusHigh);
                v[5] = (ulong)t & LimbMask;
                MultiplyHigh(a, b, c, in v, t >> 55);
            }

            private static UInt128 MultiplyLow(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, ref Buffer6<ulong> v)
            {
                UInt128 t = Math.BigMul(a[0], b[0]);
                v[0] = (ulong)t & LimbMask;
                t >>= 55;
                t += Math.BigMul(a[0], b[1]);
                t += Math.BigMul(a[1], b[0]);
                v[1] = (ulong)t & LimbMask;
                t >>= 55;
                t += Math.BigMul(a[0], b[2]);
                t += Math.BigMul(a[1], b[1]);
                t += Math.BigMul(a[2], b[0]);
                v[2] = (ulong)t & LimbMask;
                t >>= 55;
                t += Math.BigMul(a[0], b[3]);
                t += Math.BigMul(a[1], b[2]);
                t += Math.BigMul(a[2], b[1]);
                t += Math.BigMul(a[3], b[0]);
                v[3] = (ulong)t & LimbMask;
                t >>= 55;
                t += Math.BigMul(a[0], b[4]);
                t += Math.BigMul(a[1], b[3]);
                t += Math.BigMul(a[2], b[2]);
                t += Math.BigMul(a[3], b[1]);
                t += Math.BigMul(a[4], b[0]);
                v[4] = (ulong)t & LimbMask;
                return t >> 55;
            }

            private static void MultiplyHigh(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> c,
                in Buffer6<ulong> v, UInt128 t)
            {
                t += Math.BigMul(a[1], b[5]);
                t += Math.BigMul(a[2], b[4]);
                t += Math.BigMul(a[3], b[3]);
                t += Math.BigMul(a[4], b[2]);
                t += Math.BigMul(a[5], b[1]);
                t += Math.BigMul(v[1], ModulusHigh);
                c[0] = (ulong)t & LimbMask;
                t >>= 55;
                t += Math.BigMul(a[2], b[5]);
                t += Math.BigMul(a[3], b[4]);
                t += Math.BigMul(a[4], b[3]);
                t += Math.BigMul(a[5], b[2]);
                t += Math.BigMul(v[2], ModulusHigh);
                c[1] = (ulong)t & LimbMask;
                t >>= 55;
                t += Math.BigMul(a[3], b[5]);
                t += Math.BigMul(a[4], b[4]);
                t += Math.BigMul(a[5], b[3]);
                t += Math.BigMul(v[3], ModulusHigh);
                c[2] = (ulong)t & LimbMask;
                t >>= 55;
                t += Math.BigMul(a[4], b[5]);
                t += Math.BigMul(a[5], b[4]);
                t += Math.BigMul(v[4], ModulusHigh);
                c[3] = (ulong)t & LimbMask;
                t >>= 55;
                t += Math.BigMul(a[5], b[5]);
                t += Math.BigMul(v[5], ModulusHigh);
                c[4] = (ulong)t & LimbMask;
                t >>= 55;
                c[5] = (ulong)t;
            }

            private void Modneg(scoped Span<ulong> b, scoped Span<ulong> n)
            {
                ulong carry = default;
                n[0] = 0UL - b[0];
                n[1] = 0UL - b[1];
                n[2] = 0UL - b[2];
                n[3] = 0UL - b[3];
                n[4] = 0UL - b[4];
                n[5] = 0UL - b[5];
                carry = FieldProp(n);
                n[0] -= (ulong)2U & carry;
                n[5] += 0xc000000000000UL & carry;
                FieldProp(n);
            }

            private void Modnsqr(scoped Span<ulong> a, int n)
            {
                int i = default;
                for (i = 0; i < n; i++)
                {
                    Modsqr(a, a);
                }
            }

            private void Modone(scoped Span<ulong> a)
            {
                int i = default;
                a[0] = 1UL;
                for (i = 1; i < 6; i++)
                {
                    a[i] = 0UL;
                }
                Nres(a, a);
            }

            private void Modpro(scoped Span<ulong> w, scoped Span<ulong> z)
            {
                Span<ulong> x = stackalloc ulong[6];
                x.Clear();
                Span<ulong> t0 = stackalloc ulong[6];
                t0.Clear();
                Span<ulong> t1 = stackalloc ulong[6];
                t1.Clear();
                Span<ulong> t2 = stackalloc ulong[6];
                t2.Clear();
                Span<ulong> t3 = stackalloc ulong[6];
                t3.Clear();
                Modcpy(w, x);
                Modsqr(x, z);
                Modmul(x, z, z);
                Modcpy(z, t0);
                Modnsqr(t0, 2);
                Modmul(z, t0, t0);
                Modcpy(t0, t1);
                Modnsqr(t1, 4);
                Modmul(t0, t1, t0);
                Modcpy(t0, t1);
                Modnsqr(t1, 2);
                Modmul(z, t1, z);
                Modcpy(z, t2);
                Modnsqr(t2, 4);
                Modcpy(t2, t1);
                Modnsqr(t1, 4);
                Modcpy(t1, t3);
                Modnsqr(t3, 10);
                Modmul(t1, t3, t1);
                Modcpy(t1, t3);
                Modnsqr(t3, 6);
                Modmul(t2, t3, t2);
                Modnsqr(t2, 24);
                Modmul(t1, t2, t1);
                Modmul(t0, t1, t0);
                Modcpy(t0, t1);
                Modnsqr(t1, 10);
                Modmul(z, t1, z);
                Modcpy(z, t1);
                Modnsqr(t1, 58);
                Modmul(t0, t1, t1);
                Modmul(x, t1, t0);
                Modsqr(t0, t2);
                Modmul(t1, t2, t1);
                Modcpy(t1, t2);
                Modnsqr(t2, 128);
                Modmul(t1, t2, t1);
                Modmul(t0, t1, t0);
                Modnsqr(t0, 68);
                Modmul(z, t0, z);
            }

            private int Modqr(scoped Span<ulong> h, scoped Span<ulong> x)
            {
                Span<ulong> r = stackalloc ulong[6];
                r.Clear();
                if (h.IsEmpty)
                {
                    Modpro(x, r);
                    Modsqr(r, r);
                }
                else
                {
                    Modsqr(h, r);
                }
                Modmul(r, x, r);
                return Modis1(r) | Modis0(x);
            }

            private void Modshl(uint n, scoped Span<ulong> a)
            {
                int i = default;
                a[5] = a[5] << (int)n | a[4] >> (int)(55U - n);
                for (i = 4; i > 0; i--)
                {
                    a[i] = a[i] << (int)n & (ulong)0x7fffffffffffffL | a[i - 1] >> (int)(55U - n);
                }
                a[0] = a[0] << (int)n & (ulong)0x7fffffffffffffL;
            }

            private int Modshr(uint n, scoped Span<ulong> a)
            {
                int i = default;
                ulong r = a[0] & (1UL << (int)n) - 1UL;
                for (i = 0; i < 5; i++)
                {
                    a[i] = a[i] >> (int)n | a[i + 1] << (int)(55U - n) & (ulong)0x7fffffffffffffL;
                }
                a[5] = a[5] >> (int)n;
                return (int)r;
            }

            private void Modsqr(scoped Span<ulong> a, scoped Span<ulong> c)
            {
                UInt128 tot = default;
                UInt128 t = (UInt128)0;
                ulong p5 = 0x6000000000000UL;
                ulong q = 1UL << 55;
                ulong mask = q - 1UL;
                tot = (UInt128)a[0] * (UInt128)a[0];
                t = tot;
                ulong v0 = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[0] * (UInt128)a[1];
                tot *= (UInt128)2;
                t += tot;
                ulong v1 = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[0] * (UInt128)a[2];
                tot *= (UInt128)2;
                tot += (UInt128)a[1] * (UInt128)a[1];
                t += tot;
                ulong v2 = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[0] * (UInt128)a[3];
                tot += (UInt128)a[1] * (UInt128)a[2];
                tot *= (UInt128)2;
                t += tot;
                ulong v3 = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[0] * (UInt128)a[4];
                tot += (UInt128)a[1] * (UInt128)a[3];
                tot *= (UInt128)2;
                tot += (UInt128)a[2] * (UInt128)a[2];
                t += tot;
                ulong v4 = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[0] * (UInt128)a[5];
                tot += (UInt128)a[1] * (UInt128)a[4];
                tot += (UInt128)a[2] * (UInt128)a[3];
                tot *= (UInt128)2;
                t += tot;
                t += (UInt128)v0 * (UInt128)p5;
                ulong v5 = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[1] * (UInt128)a[5];
                tot += (UInt128)a[2] * (UInt128)a[4];
                tot *= (UInt128)2;
                tot += (UInt128)a[3] * (UInt128)a[3];
                t += tot;
                t += (UInt128)v1 * (UInt128)p5;
                c[0] = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[2] * (UInt128)a[5];
                tot += (UInt128)a[3] * (UInt128)a[4];
                tot *= (UInt128)2;
                t += tot;
                t += (UInt128)v2 * (UInt128)p5;
                c[1] = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[3] * (UInt128)a[5];
                tot *= (UInt128)2;
                tot += (UInt128)a[4] * (UInt128)a[4];
                t += tot;
                t += (UInt128)v3 * (UInt128)p5;
                c[2] = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[4] * (UInt128)a[5];
                tot *= (UInt128)2;
                t += tot;
                t += (UInt128)v4 * (UInt128)p5;
                c[3] = (ulong)t & mask;
                t >>= 55;
                tot = (UInt128)a[5] * (UInt128)a[5];
                t += tot;
                t += (UInt128)v5 * (UInt128)p5;
                c[4] = (ulong)t & mask;
                t >>= 55;
                c[5] = (ulong)t;
            }

            private void Modsqrt(scoped Span<ulong> x, scoped Span<ulong> h, scoped Span<ulong> r)
            {
                Span<ulong> s = stackalloc ulong[6];
                s.Clear();
                Span<ulong> y = stackalloc ulong[6];
                y.Clear();
                if (h.IsEmpty)
                {
                    Modpro(x, y);
                }
                else
                {
                    Modcpy(h, y);
                }
                Modmul(y, x, s);
                Modcpy(s, r);
            }

            private void Modsub(scoped Span<ulong> a, scoped Span<ulong> b, scoped Span<ulong> n)
            {
                ulong carry = default;
                n[0] = a[0] - b[0];
                n[1] = a[1] - b[1];
                n[2] = a[2] - b[2];
                n[3] = a[3] - b[3];
                n[4] = a[4] - b[4];
                n[5] = a[5] - b[5];
                carry = FieldProp(n);
                n[0] -= (ulong)2U & carry;
                n[5] += 0xc000000000000UL & carry;
                FieldProp(n);
            }

            private void Modzer(scoped Span<ulong> a)
            {
                int i = default;
                for (i = 0; i < 6; i++)
                {
                    a[i] = 0UL;
                }
            }

            private void Nres(scoped Span<ulong> m, scoped Span<ulong> n)
            {
                Span<ulong> c = stackalloc ulong[6];
                c.Clear();
                c[0] = 0x5555555555571cUL;
                c[1] = 0x2aaaaaaaaaaaaaUL;
                c[2] = 0x55555555555555UL;
                c[3] = 0x2aaaaaaaaaaaaaUL;
                c[4] = 0x55555555555555UL;
                c[5] = 0x2aaaaaaaaaaaaUL;
                Modmul(m, c, n);
            }

            private void Redc(scoped Span<ulong> n, scoped Span<ulong> m)
            {
                int i = default;
                Span<ulong> c = stackalloc ulong[6];
                c.Clear();
                c[0] = 1UL;
                for (i = 1; i < 6; i++)
                {
                    c[i] = 0UL;
                }
                Modmul(n, c, m);
                FieldModfsb(m);
            }

            private void FpAdd(ref FieldElement @out, ref FieldElement a, ref FieldElement b)
            {
                Modadd((Span<ulong>)a.fp, (Span<ulong>)b.fp, (Span<ulong>)@out.fp);
            }

            private void FpCopy(ref FieldElement @out, ref FieldElement a)
            {
                Modcpy((Span<ulong>)a.fp, (Span<ulong>)@out.fp);
            }

            private void FpCswap(ref FieldElement a, ref FieldElement b, uint ctl)
            {
                FieldModcsw((int)(ctl & 1U), (Span<ulong>)a.fp, (Span<ulong>)b.fp);
            }

            private uint FpDecode(ref FieldElement d, scoped Span<byte> src)
            {
                int i = default;
                ulong res = default;
                Span<byte> b = src;
                for (i = 0; i < 6; i++)
                {
                    d.fp[i] = 0UL;
                }
                for (i = 40; i >= 0; i--)
                {
                    Modshl(8U, (Span<ulong>)d.fp);
                    d.fp[0] += (ulong)b[i];
                }
                res = (ulong)(-FieldModfsb((Span<ulong>)d.fp));
                Nres((Span<ulong>)d.fp, (Span<ulong>)d.fp);
                for (i = 0; i < 6; i++)
                {
                    d.fp[i] &= res;
                }
                return (uint)res;
            }

            private void FpEncode(scoped Span<byte> dst, ref FieldElement a)
            {
                int i = default;
                Span<ulong> c = stackalloc ulong[6];
                c.Clear();
                Span<byte> @out = dst;
                Redc((Span<ulong>)a.fp, c);
                for (i = 0; i < 41; i++)
                {
                    @out[i] = (byte)(c[0] & 255UL);
                    Modshr(8U, c);
                }
            }

            private void FpExp3div4(ref FieldElement @out, ref FieldElement a)
            {
                Modpro((Span<ulong>)a.fp, (Span<ulong>)@out.fp);
            }

            private void FpHalf(ref FieldElement @out, ref FieldElement a)
            {
                Modmul((Span<ulong>)_twoInv.fp, (Span<ulong>)a.fp, (Span<ulong>)@out.fp);
            }

            private void FpInv(ref FieldElement x)
            {
                Modinv((Span<ulong>)x.fp, default, (Span<ulong>)x.fp);
            }

            private uint FpIsEqual(ref FieldElement a, ref FieldElement b)
            {
                return 0U - (uint)Modcmp((Span<ulong>)a.fp, (Span<ulong>)b.fp);
            }

            private uint FpIsSquare(ref FieldElement a)
            {
                return 0U - (uint)Modqr(default, (Span<ulong>)a.fp);
            }

            private uint FpIsZero(ref FieldElement a)
            {
                return 0U - (uint)Modis0((Span<ulong>)a.fp);
            }

            private void FpMul(ref FieldElement @out, ref FieldElement a, ref FieldElement b)
            {
                Modmul((Span<ulong>)a.fp, (Span<ulong>)b.fp, (Span<ulong>)@out.fp);
            }

            private void FpMulSmall(ref FieldElement x, ref FieldElement a, uint val)
            {
                FieldElement t = default;
                Modint((int)val, (Span<ulong>)t.fp);
                Modmul((Span<ulong>)a.fp, (Span<ulong>)t.fp, (Span<ulong>)x.fp);
            }

            private void FpNeg(ref FieldElement @out, ref FieldElement a)
            {
                Modneg((Span<ulong>)a.fp, (Span<ulong>)@out.fp);
            }

            private void FpSetOne(ref FieldElement x)
            {
                Modone((Span<ulong>)x.fp);
            }

            private void FpSetSmall(ref FieldElement x, ulong val)
            {
                Modint((int)val, (Span<ulong>)x.fp);
            }

            private void FpSetZero(ref FieldElement x)
            {
                Modzer((Span<ulong>)x.fp);
            }

            private void FpSqr(ref FieldElement @out, ref FieldElement a)
            {
                Modsqr((Span<ulong>)a.fp, (Span<ulong>)@out.fp);
            }

            private void FpSqrt(ref FieldElement a)
            {
                Modsqrt((Span<ulong>)a.fp, default, (Span<ulong>)a.fp);
            }

            private void FpSub(ref FieldElement @out, ref FieldElement a, ref FieldElement b)
            {
                Modsub((Span<ulong>)a.fp, (Span<ulong>)b.fp, (Span<ulong>)@out.fp);
            }
        }
    }
}
