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
using System.Runtime.CompilerServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void FpSelect(ref FieldElement d, ref FieldElement a0, ref FieldElement a1, uint ctl)
            {
                ulong cw = (ulong)(int)ctl;
                d.fp[0] = a0.fp[0] ^ (cw & (a0.fp[0] ^ a1.fp[0]));
                d.fp[1] = a0.fp[1] ^ (cw & (a0.fp[1] ^ a1.fp[1]));
                d.fp[2] = a0.fp[2] ^ (cw & (a0.fp[2] ^ a1.fp[2]));
                d.fp[3] = a0.fp[3] ^ (cw & (a0.fp[3] ^ a1.fp[3]));
                d.fp[4] = a0.fp[4] ^ (cw & (a0.fp[4] ^ a1.fp[4]));
                d.fp[5] = a0.fp[5] ^ (cw & (a0.fp[5] ^ a1.fp[5]));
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
                FieldElement ySum = FpUnreducedSum(in y.re, in y.im);
                FieldElement zSum = FpUnreducedSum(in z.re, in z.im);
                FieldElement t0 = default;
                FieldElement t1 = default;
                FpMul(ref t0, ref ySum, ref zSum);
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
                FieldElement diff = FpUnreducedDiff3p(in y.re, in y.im);
                FieldElement sum = FpUnreducedSum(in y.re, in y.im);
                FieldElement twoRe = FpUnreducedSum(in y.re, in y.re);
                FieldElement im = y.im;
                FpMul(ref x.im, ref twoRe, ref im);
                FpMul(ref x.re, ref diff, ref sum);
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

            private int FieldModfsb(scoped Span<ulong> n)
            {
                n[0] += (ulong)1U;
                n[5] -= 0x6000000000000UL;
                return FieldFlatten(n);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static FieldElement FpUnreducedSum(in FieldElement a, in FieldElement b)
            {
                Unsafe.SkipInit(out FieldElement r);
                r.fp[0] = a.fp[0] + b.fp[0];
                r.fp[1] = a.fp[1] + b.fp[1];
                r.fp[2] = a.fp[2] + b.fp[2];
                r.fp[3] = a.fp[3] + b.fp[3];
                r.fp[4] = a.fp[4] + b.fp[4];
                r.fp[5] = a.fp[5] + b.fp[5];
                return r;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static FieldElement FpUnreducedDiff3p(in FieldElement a, in FieldElement b)
            {
                Unsafe.SkipInit(out FieldElement r);
                r.fp[0] = a.fp[0] + (3 * LimbMask) - b.fp[0];
                r.fp[1] = a.fp[1] + (3 * LimbMask) - b.fp[1];
                r.fp[2] = a.fp[2] + (3 * LimbMask) - b.fp[2];
                r.fp[3] = a.fp[3] + (3 * LimbMask) - b.fp[3];
                r.fp[4] = a.fp[4] + (3 * LimbMask) - b.fp[4];
                r.fp[5] = a.fp[5] + (3 * (ModulusHigh - 1)) - b.fp[5];
                return r;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private ulong FieldProp(scoped Span<ulong> n)
            {
                long carry = (long)n[0];
                n[0] = (ulong)carry & LimbMask;
                carry = (carry >> 55) + (long)n[1];
                n[1] = (ulong)carry & LimbMask;
                carry = (carry >> 55) + (long)n[2];
                n[2] = (ulong)carry & LimbMask;
                carry = (carry >> 55) + (long)n[3];
                n[3] = (ulong)carry & LimbMask;
                carry = (carry >> 55) + (long)n[4];
                n[4] = (ulong)carry & LimbMask;
                ulong n5 = n[5] + (ulong)(carry >> 55);
                n[5] = n5;
                return 0UL - (n5 >> 63);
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

            private static void Modmul(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> c)
            {
                ulong a0 = a[0], a1 = a[1], a2 = a[2], a3 = a[3], a4 = a[4], a5 = a[5];
                ulong b0 = b[0], b1 = b[1], b2 = b[2], b3 = b[3], b4 = b[4], b5 = b[5];
                ulong r0 = 0, r1 = 0, r2 = 0, r3 = 0, r4 = 0, r5 = 0;
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b0);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b1);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b2);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b3);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b4);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b5);
                r1 += r0 >> 55; c[0] = r0 & LimbMask;
                r2 += r1 >> 55; c[1] = r1 & LimbMask;
                r3 += r2 >> 55; c[2] = r2 & LimbMask;
                r4 += r3 >> 55; c[3] = r3 & LimbMask;
                r5 += r4 >> 55; c[4] = r4 & LimbMask;
                c[5] = r5;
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

            private static void FpSquareIter(ref FieldElement x, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    FpMulCore(in x, in x, ref x);
                }
            }

            // Compute w^((p - 3) / 4) = w^(3 * 2^322 - 1) in 322 squarings and 10 multiplications.
            private static void FpPowPMinus3Over4(in FieldElement x, ref FieldElement result)
            {
                FieldElement t = default;
                FieldElement tmp = default;
                FpMulCore(in x, in x, ref t);
                FpMulCore(in t, in x, ref t);          // f(2)
                tmp = t;
                FpSquareIter(ref tmp, 2);
                FpMulCore(in tmp, in t, ref t);        // f(4)
                FpMulCore(in t, in t, ref t);
                FpMulCore(in t, in x, ref t);          // f(5)
                for (int k = 5; k <= 80; k <<= 1)
                {
                    tmp = t;
                    FpSquareIter(ref tmp, k);
                    FpMulCore(in tmp, in t, ref t);    // f(2k)
                }
                FpMulCore(in t, in t, ref t);
                FpMulCore(in t, in x, ref t);          // f(161)
                tmp = t;
                FpSquareIter(ref tmp, 161);
                FpMulCore(in tmp, in t, ref t);        // f(322)
                FpMulCore(in t, in x, ref tmp);
                FpMulCore(in tmp, in tmp, ref tmp);
                FpMulCore(in t, in tmp, ref result);
            }

            private void Modpro(scoped Span<ulong> w, scoped Span<ulong> z)
            {
                FieldElement x = default;
                x.fp[0] = w[0]; x.fp[1] = w[1]; x.fp[2] = w[2];
                x.fp[3] = w[3]; x.fp[4] = w[4]; x.fp[5] = w[5];
                FieldElement r = default;
                FpPowPMinus3Over4(in x, ref r);
                z[0] = r.fp[0]; z[1] = r.fp[1]; z[2] = r.fp[2];
                z[3] = r.fp[3]; z[4] = r.fp[4]; z[5] = r.fp[5];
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

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static void StepField(ref ulong r0, ref ulong r1, ref ulong r2, ref ulong r3, ref ulong r4, ref ulong r5,
                ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong b)
            {
                b <<= 8;
                ulong h0 = Math.BigMul(a0, b, out ulong l0);
                ulong h1 = Math.BigMul(a1, b, out ulong l1);
                ulong h2 = Math.BigMul(a2, b, out ulong l2);
                ulong h3 = Math.BigMul(a3, b, out ulong l3);
                ulong h4 = Math.BigMul(a4, b, out ulong l4);
                ulong h5 = Math.BigMul(a5, b, out ulong l5);
                ulong t = r0 + (l0 >> 8);
                ulong triple = 3UL * (t & LimbMask);
                r0 = r1 + (l1 >> 8) + (h0 << 1) + (t >> 55);
                r1 = r2 + (l2 >> 8) + (h1 << 1);
                r2 = r3 + (l3 >> 8) + (h2 << 1);
                r3 = r4 + (l4 >> 8) + (h3 << 1);
                r4 = r5 + (l5 >> 8) + (h4 << 1) + ((triple & 63UL) << 49);
                r5 = (h5 << 1) + (triple >> 6);
            }

            private static void FpMulCore(in FieldElement a, in FieldElement b, ref FieldElement c)
            {
                ulong a0 = a.fp[0], a1 = a.fp[1], a2 = a.fp[2], a3 = a.fp[3], a4 = a.fp[4], a5 = a.fp[5];
                ulong b0 = b.fp[0], b1 = b.fp[1], b2 = b.fp[2], b3 = b.fp[3], b4 = b.fp[4], b5 = b.fp[5];
                ulong r0 = 0, r1 = 0, r2 = 0, r3 = 0, r4 = 0, r5 = 0;
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b0);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b1);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b2);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b3);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b4);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, b5);
                r1 += r0 >> 55; c.fp[0] = r0 & LimbMask;
                r2 += r1 >> 55; c.fp[1] = r1 & LimbMask;
                r3 += r2 >> 55; c.fp[2] = r2 & LimbMask;
                r4 += r3 >> 55; c.fp[3] = r3 & LimbMask;
                r5 += r4 >> 55; c.fp[4] = r4 & LimbMask;
                c.fp[5] = r5;
            }

            private void Modsqr(scoped Span<ulong> a, scoped Span<ulong> c)
            {
                ulong a0 = a[0], a1 = a[1], a2 = a[2], a3 = a[3], a4 = a[4], a5 = a[5];
                ulong r0 = 0, r1 = 0, r2 = 0, r3 = 0, r4 = 0, r5 = 0;
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, a0);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, a1);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, a2);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, a3);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, a4);
                StepField(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, a0, a1, a2, a3, a4, a5, a5);
                r1 += r0 >> 55; c[0] = r0 & LimbMask;
                r2 += r1 >> 55; c[1] = r1 & LimbMask;
                r3 += r2 >> 55; c[2] = r2 & LimbMask;
                r4 += r3 >> 55; c[3] = r3 & LimbMask;
                r5 += r4 >> 55; c[4] = r4 & LimbMask;
                c[5] = r5;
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
                ulong r0 = n[0], r1 = n[1], r2 = n[2], r3 = n[3], r4 = n[4], r5 = n[5];
                for (int k = 0; k < 6; k++)
                {
                    ulong triple = 3UL * (r0 & LimbMask);
                    r0 = r1 + (r0 >> 55);
                    r1 = r2;
                    r2 = r3;
                    r3 = r4;
                    r4 = r5 + ((triple & 63UL) << 49);
                    r5 = triple >> 6;
                }
                r1 += r0 >> 55; m[0] = r0 & LimbMask;
                r2 += r1 >> 55; m[1] = r1 & LimbMask;
                r3 += r2 >> 55; m[2] = r2 & LimbMask;
                r4 += r3 >> 55; m[3] = r3 & LimbMask;
                r5 += r4 >> 55; m[4] = r4 & LimbMask;
                m[5] = r5;
                FieldModfsb(m);
            }

            private void FpAdd(ref FieldElement @out, ref FieldElement a, ref FieldElement b)
            {
                long c = (long)(a.fp[0] + b.fp[0] + 2UL);
                ulong r0 = (ulong)c & LimbMask;
                c = (c >> 55) + (long)(a.fp[1] + b.fp[1]);
                ulong r1 = (ulong)c & LimbMask;
                c = (c >> 55) + (long)(a.fp[2] + b.fp[2]);
                ulong r2 = (ulong)c & LimbMask;
                c = (c >> 55) + (long)(a.fp[3] + b.fp[3]);
                ulong r3 = (ulong)c & LimbMask;
                c = (c >> 55) + (long)(a.fp[4] + b.fp[4]);
                ulong r4 = (ulong)c & LimbMask;
                ulong r5 = a.fp[5] + b.fp[5] - 0xc000000000000UL + (ulong)(c >> 55);
                ulong borrow = 0UL - (r5 >> 63);
                c = (long)(r0 - (2UL & borrow));
                @out.fp[0] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r1;
                @out.fp[1] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r2;
                @out.fp[2] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r3;
                @out.fp[3] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r4;
                @out.fp[4] = (ulong)c & LimbMask;
                @out.fp[5] = r5 + (0xc000000000000UL & borrow) + (ulong)(c >> 55);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void FpCopy(ref FieldElement @out, ref FieldElement a)
            {
                @out = a;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void FpCswap(ref FieldElement a, ref FieldElement b, uint ctl)
            {
                ulong mask = 0UL - (ctl & 1UL);
                ulong t0 = (a.fp[0] ^ b.fp[0]) & mask; a.fp[0] ^= t0; b.fp[0] ^= t0;
                ulong t1 = (a.fp[1] ^ b.fp[1]) & mask; a.fp[1] ^= t1; b.fp[1] ^= t1;
                ulong t2 = (a.fp[2] ^ b.fp[2]) & mask; a.fp[2] ^= t2; b.fp[2] ^= t2;
                ulong t3 = (a.fp[3] ^ b.fp[3]) & mask; a.fp[3] ^= t3; b.fp[3] ^= t3;
                ulong t4 = (a.fp[4] ^ b.fp[4]) & mask; a.fp[4] ^= t4; b.fp[4] ^= t4;
                ulong t5 = (a.fp[5] ^ b.fp[5]) & mask; a.fp[5] ^= t5; b.fp[5] ^= t5;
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
                FpPowPMinus3Over4(in a, ref @out);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void FpHalf(ref FieldElement @out, ref FieldElement a)
            {
                FpMulCore(in _twoInv, in a, ref @out);
            }

            private void FpInv(ref FieldElement x)
            {
                FieldElement t = default;
                FpPowPMinus3Over4(in x, ref t);
                FpMulCore(in t, in t, ref t);
                FpMulCore(in t, in t, ref t);
                FpMulCore(in x, in t, ref x);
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

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void FpMul(ref FieldElement @out, ref FieldElement a, ref FieldElement b)
            {
                FpMulCore(in a, in b, ref @out);
            }

            private void FpMulSmall(ref FieldElement x, ref FieldElement a, uint val)
            {
                FieldElement t = default;
                Modint((int)val, (Span<ulong>)t.fp);
                Modmul((Span<ulong>)a.fp, (Span<ulong>)t.fp, (Span<ulong>)x.fp);
            }

            private void FpNeg(ref FieldElement @out, ref FieldElement a)
            {
                long c = -(long)a.fp[0];
                ulong r0 = (ulong)c & LimbMask;
                c = (c >> 55) - (long)a.fp[1];
                ulong r1 = (ulong)c & LimbMask;
                c = (c >> 55) - (long)a.fp[2];
                ulong r2 = (ulong)c & LimbMask;
                c = (c >> 55) - (long)a.fp[3];
                ulong r3 = (ulong)c & LimbMask;
                c = (c >> 55) - (long)a.fp[4];
                ulong r4 = (ulong)c & LimbMask;
                ulong r5 = (0UL - a.fp[5]) + (ulong)(c >> 55);
                ulong borrow = 0UL - (r5 >> 63);
                c = (long)(r0 - (2UL & borrow));
                @out.fp[0] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r1;
                @out.fp[1] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r2;
                @out.fp[2] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r3;
                @out.fp[3] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r4;
                @out.fp[4] = (ulong)c & LimbMask;
                @out.fp[5] = r5 + (0xc000000000000UL & borrow) + (ulong)(c >> 55);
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

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void FpSqr(ref FieldElement @out, ref FieldElement a)
            {
                FpMulCore(in a, in a, ref @out);
            }

            private void FpSqrt(ref FieldElement a)
            {
                FieldElement y = default;
                FpPowPMinus3Over4(in a, ref y);
                FpMulCore(in y, in a, ref a);
            }

            private void FpSub(ref FieldElement @out, ref FieldElement a, ref FieldElement b)
            {
                long c = (long)(a.fp[0] - b.fp[0]);
                ulong r0 = (ulong)c & LimbMask;
                c = (c >> 55) + (long)(a.fp[1] - b.fp[1]);
                ulong r1 = (ulong)c & LimbMask;
                c = (c >> 55) + (long)(a.fp[2] - b.fp[2]);
                ulong r2 = (ulong)c & LimbMask;
                c = (c >> 55) + (long)(a.fp[3] - b.fp[3]);
                ulong r3 = (ulong)c & LimbMask;
                c = (c >> 55) + (long)(a.fp[4] - b.fp[4]);
                ulong r4 = (ulong)c & LimbMask;
                ulong r5 = (a.fp[5] - b.fp[5]) + (ulong)(c >> 55);
                ulong borrow = 0UL - (r5 >> 63);
                c = (long)(r0 - (2UL & borrow));
                @out.fp[0] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r1;
                @out.fp[1] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r2;
                @out.fp[2] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r3;
                @out.fp[3] = (ulong)c & LimbMask;
                c = (c >> 55) + (long)r4;
                @out.fp[4] = (ulong)c & LimbMask;
                @out.fp[5] = r5 + (0xc000000000000UL & borrow) + (ulong)(c >> 55);
            }
        }
    }
}
