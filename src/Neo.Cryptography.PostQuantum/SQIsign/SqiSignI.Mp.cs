// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Mp.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/mp/ref/lvlx/mp.c

using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private ulong CtAbs64(long x)
            {
                ulong ux = (ulong)x;
                ulong mask = (ulong)(x >> 63);
                return (ux ^ mask) - mask;
            }

            private void CtAbsSignI64(long scalar, scoped Span<ulong> abs_val, scoped Span<ulong> sign)
            {
                ulong u = (ulong)scalar;
                ulong mask = (ulong)(scalar >> 63);
                abs_val[0] = (u ^ mask) - mask;
                sign[0] = mask & 1UL;
            }

            // Keep the reference barrier calls separate. NoInlining cannot guarantee constant-time JIT output.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private ulong CtBarrierDigit(ulong x)
            {
                return x;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private int CtBarrierI32(int x)
            {
                return x;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private uint CtBarrierU32(uint x)
            {
                return x;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private ulong CtBarrierU64(ulong x)
            {
                return x;
            }

            private ulong CtDiv128By64(ulong xhi, ulong xlo, ulong y)
            {
                ulong Rlo = xhi;
                ulong Q = 0UL;
                for (int i = 63; i >= 0; i--)
                {
                    ulong Rhi = Rlo >> 63;
                    Rlo = Rlo << 1 | xlo >> i & 1UL;
                    ulong ge = CtBarrierU64(Rhi | (ulong)(1U - CtIsU64Lessthan(Rlo, y)));
                    ulong mask = 0UL - ge;
                    Rlo = Rlo - (y & mask);
                    Q = Q << 1 | ge;
                }
                return Q;
            }

            private ulong CtDivUnsignedNonzero(ulong X, ulong Y)
            {
                ulong Q = 0UL;
                ulong R = 0UL;
                for (int i = 63; i >= 0; i--)
                {
                    R = R << 1 | X >> i & 1UL;
                    ulong diff = R - Y;
                    ulong borrow = (~R & Y | (~R | Y) & diff) >> 63;
                    ulong mask = 0UL - (1UL - borrow);
                    R = diff & mask | R & ~mask;
                    Q = Q << 1 | 1UL & mask;
                }
                return Q;
            }

            private uint CtIsDigitNonzero(ulong x)
            {
                return (uint)((x | 0UL - x) >> 63);
            }

            private uint CtIsDigitZero(ulong x)
            {
                return 1U ^ CtIsDigitNonzero(x);
            }

            private uint CtIsU64Lessthan(ulong x, ulong y)
            {
                return (uint)((x ^ (x ^ y | x - y ^ y)) >> 63);
            }

            private ulong CtIsqrt32(uint n)
            {
                uint res = 0U;
                for (int bit = 15; bit >= 0; bit--)
                {
                    uint temp = (uint)((ulong)res | 1UL << bit);
                    uint mask = CtBarrierU32(0U - (uint)(temp * temp <= n ? 1 : 0));
                    res = mask & temp | ~mask & res;
                }
                return (ulong)res;
            }

            private ulong CtLimbBitLength(ulong x)
            {
                ulong safe_x = x | 1UL;
                ulong leading_zeros = (ulong)BitOperations.LeadingZeroCount(safe_x);
                ulong len = 64UL - leading_zeros;
                ulong nonzero_mask = CtBarrierDigit(0UL - (ulong)(x != 0UL ? 1 : 0));
                return len & nonzero_mask;
            }

            private ulong CtMask(ulong condition)
            {
                return CtBarrierU64(0UL - ((condition | 0UL - condition) >> 63));
            }

            private int CtMax(int a, int b)
            {
                return CtSelect32(a > b ? 1 : 0, a, b);
            }

            private int CtMax0(int e)
            {
                uint sign_bit = (uint)e >> 31;
                uint mask_neg = 0U - sign_bit;
                return (int)((uint)e & ~mask_neg);
            }

            private uint CtMaxU32(uint a, uint b)
            {
                return CtSelectU32((uint)(a > b ? 1 : 0), a, b);
            }

            private ulong CtMaxU64(ulong a, ulong b)
            {
                return CtSelectU64((ulong)(a > b ? 1 : 0), a, b);
            }

            private int CtMin(int a, int b)
            {
                return CtSelect32(a < b ? 1 : 0, a, b);
            }

            private uint CtMinU32(uint a, uint b)
            {
                return CtSelectU32((uint)(a < b ? 1 : 0), a, b);
            }

            private long CtMulHigh(long a, long b)
            {
                return (long)((Int128)a * (Int128)b >> 64);
            }

            private void CtNegateMaskI32Inplace(uint mask, scoped Span<int> x)
            {
                uint m = CtBarrierU32(mask);
                uint ux = (uint)x[0];
                x[0] = (int)((ux ^ m) - m);
            }

            private int CtSelect32(int condition, int a, int b)
            {
                int mask = CtBarrierI32(-condition);
                return a & mask | b & ~mask;
            }

            private uint CtSelectU32(uint condition, uint a, uint b)
            {
                uint mask = CtBarrierU32(0U - condition);
                return a & mask | b & ~mask;
            }

            private ulong CtSelectU64(ulong condition, ulong a, ulong b)
            {
                ulong mask = CtBarrierU64(0UL - condition);
                return a & mask | b & ~mask;
            }

            private void CtSelectWords(scoped Span<ulong> c, scoped Span<ulong> a, scoped Span<ulong> b, ulong mask, int nwords)
            {
                for (int i = 0; i < nwords; i++)
                {
                    c[i] = (a[i] ^ b[i]) & mask ^ a[i];
                }
            }

            private ulong CtShrSat64(ulong x, uint s)
            {
                ulong in_range = CtMask((ulong)(s < 64U ? 1 : 0));
                return x >> (int)(s & 63U) & in_range;
            }

            private ulong CtSqrHigh(long a)
            {
                return (ulong)(long)((Int128)a * (Int128)a >> 64);
            }

            private void CtSwapI32(uint mask, scoped Span<int> a, scoped Span<int> b)
            {
                int t = (a[0] ^ b[0]) & CtBarrierI32((int)mask);
                a[0] ^= t;
                b[0] ^= t;
            }

            private void CtSwapI64(ulong mask, scoped Span<long> a, scoped Span<long> b)
            {
                long t = (a[0] ^ b[0]) & (long)CtBarrierU64(mask);
                a[0] ^= t;
                b[0] ^= t;
            }

            private void CtSwapU64(ulong mask, scoped Span<ulong> a, scoped Span<ulong> b)
            {
                ulong t = (a[0] ^ b[0]) & CtBarrierU64(mask);
                a[0] ^= t;
                b[0] ^= t;
            }

            private int DigitBitlen(ulong x)
            {
                int n = 0;
                for (int shift = (int)32UL; shift >= 1; shift >>= 1)
                {
                    ulong hi = x >> shift;
                    ulong mask = 0UL - (ulong)CtIsDigitNonzero(hi);
                    x = (x ^ hi) & mask ^ x;
                    n += (int)((ulong)shift & mask);
                }
                return n + (int)(x & 1UL);
            }

            private ulong DigitRsqrtSeed(ulong a1)
            {
                ulong y = 1UL << 62;
                for (int i = 0; i < 8; i++)
                {
                    ulong p = (ulong)((UInt128)y * (UInt128)y >> (int)64UL);
                    ulong q = (ulong)((UInt128)p * (UInt128)a1 >> (int)64UL);
                    ulong h = (3UL << 60) - q;
                    y = (ulong)((UInt128)y * (UInt128)h >> 61);
                }
                return y - 16UL;
            }

            private int DigitTailzerolen(ulong x)
            {
                int n = 0;
                for (int shift = (int)32UL; shift >= 1; shift >>= 1)
                {
                    ulong low_mask = (1UL << shift) - 1UL;
                    ulong hi = x >> shift;
                    uint low_is_zero = 1U - CtIsDigitNonzero(x & low_mask);
                    ulong mask = 0UL - (ulong)low_is_zero;
                    x = (x ^ hi) & mask ^ x;
                    n += (int)((ulong)shift & mask);
                }
                return n;
            }

            private int IbzBitAt(ref Ibz x, int i)
            {
                return (int)(x.limbs[i / (int)64UL] >> i % (int)64UL & 1UL);
            }

            private void IbzFromModq(ref Ibz x, scoped Span<ulong> a, int numwords)
            {
                int i = default;
                Span<ulong> aa = stackalloc ulong[32];
                aa.Clear();
                ModqxModcpy(a, aa, numwords);
                IbzSet(ref x, 0L, 1);
                for (i = numwords - 1; i >= 0; i--)
                {
                    IbzMul2exp(ref x, ref x, 61U);
                    x.limbs[0] |= aa[i] & (ulong)0x1fffffffffffffffL;
                }
                x.bitlen = numwords * 61 + 1;
            }

            private int IbzInvmod2e(ref Ibz inv, ref Ibz a, int e)
            {
                if (e == 0)
                {
                    IbzSet(ref inv, 0L, 1);
                    return -1;
                }
                int exists = IbzIsOdd(ref a);
                Ibz x = default;
                Ibz t = default;
                IbzCopy(new Span<Ibz>(ref x), ref _ibzConstOne);
                int prec = 1;
                while (prec < e)
                {
                    int next = 2 * prec;
                    if (next > e)
                    {
                        next = e;
                    }
                    IbzMul(ref t, ref a, ref x);
                    IbzSub(ref t, ref _ibzConstTwo, ref t);
                    IbzMul(ref x, ref x, ref t);
                    IbzMod2exp(ref x, ref x, (uint)next);
                    prec = next;
                }
                IbzMod2exp(ref inv, ref x, (uint)e);
                return exists;
            }

            private int IbzSqrtModP1mod4(ref Ibz sqrt, ref Ibz a, ref Ibz p)
            {
                int pbitlen = p.bitlen;
                int numwords = (p.bitlen + 61 + 1) / 61;
                int window = IbzBitsize(ref p) <= 160 ? 4 : 6;
                Ibz pm1 = default;
                Ibz q = default;
                Ibz qp1o2 = default;
                Ibz z = default;
                IbzSub(ref pm1, ref p, ref _ibzConstOne);
                int s = IbzTwoAdic(ref pm1);
                IbzDiv2exp(new Span<Ibz>(ref q), ref pm1, (uint)s);
                IbzAdd(ref qp1o2, ref q, ref _ibzConstOne);
                IbzDiv2exp(new Span<Ibz>(ref qp1o2), ref qp1o2, 1U);
                do
                {
                    IbzRandInterval(ref z, ref _ibzConstOne, ref pm1);
                }
                while (IbzLegendre(ref z, ref p) != -1);
                Span<ulong> pp = stackalloc ulong[32];
                pp.Clear();
                Span<ulong> two_p = stackalloc ulong[32];
                two_p.Clear();
                Span<ulong> one = stackalloc ulong[32];
                one.Clear();
                ulong ndash = default;
                Span<ulong> aa = stackalloc ulong[32];
                aa.Clear();
                Span<ulong> zz = stackalloc ulong[32];
                zz.Clear();
                Span<ulong> cc = stackalloc ulong[32];
                cc.Clear();
                Span<ulong> tt = stackalloc ulong[32];
                tt.Clear();
                Span<ulong> RR = stackalloc ulong[32];
                RR.Clear();
                Span<ulong> bb = stackalloc ulong[32];
                bb.Clear();
                Span<ulong> bsq = stackalloc ulong[32];
                bsq.Clear();
                Span<ulong> tmp = stackalloc ulong[32];
                tmp.Clear();
                IbzToModq(pp, ref p);
                ModqxModcpy(pp, two_p, numwords);
                ModqxModshl(1U, two_p, numwords);
                ndash = ModqxGetndash(pp[0]);
                ModqxModone(one, two_p, numwords);
                IbzToModq(aa, ref a);
                ModqxNresx(aa, aa, two_p, numwords);
                IbzToModq(zz, ref z);
                ModqxNresx(zz, zz, two_p, numwords);
                ModxpoweNonCt(cc, zz, ref q, pp, two_p, ndash, numwords, window);
                ModxpoweNonCt(tt, aa, ref q, pp, two_p, ndash, numwords, window);
                ModxpoweNonCt(RR, aa, ref qp1o2, pp, two_p, ndash, numwords, window);
                int M = s;
                while (ModqxModcmp(tt, one, pp, ndash, numwords) == 0)
                {
                    ModqxModcpy(tt, tmp, numwords);
                    int i = 0;
                    while (ModqxModcmp(tmp, one, pp, ndash, numwords) == 0)
                    {
                        ModqxModsqr(tmp, tmp, pp, ndash, numwords);
                        i++;
                        if (i >= M)
                        {
                            return 0;
                        }
                    }
                    ModqxModcpy(cc, bb, numwords);
                    for (int k = 0; k < M - i - 1; k++)
                    {
                        ModqxModsqr(bb, bb, pp, ndash, numwords);
                    }
                    ModqxModmul(RR, bb, RR, pp, ndash, numwords);
                    ModqxModsqr(bb, bsq, pp, ndash, numwords);
                    ModqxModmul(tt, bsq, tt, pp, ndash, numwords);
                    ModqxModcpy(bsq, cc, numwords);
                    M = i;
                }
                ModqxRedc(RR, RR, pp, ndash, numwords);
                IbzFromModq(ref sqrt, RR, numwords);
                sqrt.bitlen = pbitlen;
                return 1;
            }

            private int IbzSqrtModP3mod4(ref Ibz sqrt, ref Ibz a, ref Ibz p)
            {
                int pbitlen = p.bitlen;
                int numwords = (p.bitlen + 61 + 1) / 61;
                int window = IbzBitsize(ref p) <= 160 ? 4 : 6;
                Ibz e = default;
                IbzAdd(ref e, ref p, ref _ibzConstOne);
                IbzDiv2exp(new Span<Ibz>(ref e), ref e, 2U);
                Span<ulong> pp = stackalloc ulong[32];
                pp.Clear();
                Span<ulong> two_p = stackalloc ulong[32];
                two_p.Clear();
                Span<ulong> aa = stackalloc ulong[32];
                aa.Clear();
                Span<ulong> ss = stackalloc ulong[32];
                ss.Clear();
                ulong ndash = default;
                IbzToModq(pp, ref p);
                ModqxModcpy(pp, two_p, numwords);
                ModqxModshl(1U, two_p, numwords);
                ndash = ModqxGetndash(pp[0]);
                IbzToModq(aa, ref a);
                ModqxNresx(aa, aa, two_p, numwords);
                ModxpoweNonCt(ss, aa, ref e, pp, two_p, ndash, numwords, window);
                ModqxModsqr(ss, two_p, pp, ndash, numwords);
                int result = 1 & ModqxModcmp(two_p, aa, pp, ndash, numwords);
                ModqxRedc(ss, ss, pp, ndash, numwords);
                IbzFromModq(ref sqrt, ss, numwords);
                sqrt.bitlen = pbitlen;
                return -result;
            }

            private void IbzToModq(scoped Span<ulong> a, ref Ibz x)
            {
                int nlimbs = (x.bitlen + 63) / (int)64UL;
                for (int i = 0; i < 32; i++)
                {
                    int bitpos = i * 61;
                    if (bitpos >= x.bitlen)
                    {
                        a[i] = 0UL;
                        continue;
                    }
                    int limb = bitpos / (int)64UL;
                    int offset = bitpos % (int)64UL;
                    UInt128 v = (UInt128)x.limbs[limb] >> offset;
                    if (offset != 0 && offset + 61 > (int)64UL && limb + 1 < nlimbs)
                    {
                        v |= (UInt128)x.limbs[limb + 1] << (int)64UL - offset;
                    }
                    a[i] = (ulong)v & (ulong)0x1fffffffffffffffL;
                }
            }

            private int IntMax(int a, int b)
            {
                return a > b ? a : b;
            }

            private int IntMin(int a, int b)
            {
                return a < b ? a : b;
            }

            private void ModxpoweNonCt(scoped Span<ulong> s, scoped Span<ulong> x, ref Ibz e, scoped Span<ulong> n,
                scoped Span<ulong> two_n, ulong ndash, int numwords, int window)
            {
                int table_size = 1 << window - 1;
                Span<Buffer32<ulong>> table = stackalloc Buffer32<ulong>[32];
                table.Clear();
                ModqxModcpy(x, (Span<ulong>)table[0], numwords);
                if (window > 1)
                {
                    Span<ulong> x2 = stackalloc ulong[32];
                    x2.Clear();
                    ModqxModsqr(x, x2, n, ndash, numwords);
                    for (int i = 1; i < table_size; i++)
                    {
                        ModqxModmul((Span<ulong>)table[i - 1], x2, (Span<ulong>)table[i], n, ndash, numwords);
                    }
                }
                int nb = IbzBitsize(ref e);
                if (nb == 0)
                {
                    ModqxModone(s, two_n, numwords);
                    return;
                }
                int i2 = nb - 1;
                int wlen = i2 + 1 < window ? i2 + 1 : window;
                while (wlen > 1 && (IbzBitAt(ref e, i2 - wlen + 1) == 0))
                {
                    wlen--;
                }
                int wval = 0;
                for (int k = 0; k < wlen; k++)
                {
                    wval = wval << 1 | IbzBitAt(ref e, i2 - k);
                }
                ModqxModcpy((Span<ulong>)table[(wval - 1) / 2], s, numwords);
                i2 -= wlen;
                while (i2 >= 0)
                {
                    if (IbzBitAt(ref e, i2) == 0)
                    {
                        ModqxModsqr(s, s, n, ndash, numwords);
                        i2--;
                        continue;
                    }
                    wlen = i2 + 1 < window ? i2 + 1 : window;
                    while (wlen > 1 && (IbzBitAt(ref e, i2 - wlen + 1) == 0))
                    {
                        wlen--;
                    }
                    wval = 0;
                    for (int k2 = 0; k2 < wlen; k2++)
                    {
                        wval = wval << 1 | IbzBitAt(ref e, i2 - k2);
                    }
                    for (int k3 = 0; k3 < wlen; k3++)
                    {
                        ModqxModsqr(s, s, n, ndash, numwords);
                    }
                    ModqxModmul(s, (Span<ulong>)table[(wval - 1) / 2], s, n, ndash, numwords);
                    i2 -= wlen;
                }
            }

            private void MpAddInplaceAt(scoped Span<ulong> R, int rlen, scoped Span<ulong> X, int xlen, int off)
            {
                UInt128 carry = (UInt128)0;
                int i = 0;
                for (; i < xlen; i++)
                {
                    int idx = off + i;
                    UInt128 s = (UInt128)R[idx] + (UInt128)X[i] + carry;
                    R[idx] = (ulong)s;
                    carry = s >> (int)64UL;
                }
                while (carry != (UInt128)0)
                {
                    int idx2 = off + i;
                    UInt128 s2 = (UInt128)R[idx2] + carry;
                    R[idx2] = (ulong)s2;
                    carry = s2 >> (int)64UL;
                    i++;
                }
            }

            private ulong MpAddRaw(scoped Span<ulong> r, int rlen, scoped Span<ulong> a, int alen, scoped Span<ulong> b, int blen)
            {
                uint carry = 0U;
                for (int i = 0; i < rlen; i++)
                {
                    ulong av = i < alen ? a[i] : 0UL;
                    ulong bv = i < blen ? b[i] : 0UL;
                    {
                        ulong addcTmp = av + (ulong)carry;
                        r[i] = bv + addcTmp;
                        carry = (uint)((addcTmp < (ulong)carry ? 1 : 0) | (r[i] < addcTmp ? 1 : 0));
                    }
                }
                return (ulong)carry;
            }

            private ulong MpAddmul1Raw(scoped Span<ulong> dst, scoped Span<ulong> src, int n, ulong limb)
            {
                UInt128 carry = (UInt128)0;
                int j = 0;
                for (; j + 4 <= n; j += 4)
                {
                    UInt128 t0 = (UInt128)limb * (UInt128)src[j] + (UInt128)dst[j] + carry;
                    dst[j + 0] = (ulong)t0;
                    carry = t0 >> (int)64UL;
                    UInt128 t1 = (UInt128)limb * (UInt128)src[j + 1] + (UInt128)dst[j + 1] + carry;
                    dst[j + 1] = (ulong)t1;
                    carry = t1 >> (int)64UL;
                    UInt128 t2 = (UInt128)limb * (UInt128)src[j + 2] + (UInt128)dst[j + 2] + carry;
                    dst[j + 2] = (ulong)t2;
                    carry = t2 >> (int)64UL;
                    UInt128 t3 = (UInt128)limb * (UInt128)src[j + 3] + (UInt128)dst[j + 3] + carry;
                    dst[j + 3] = (ulong)t3;
                    carry = t3 >> (int)64UL;
                }
                for (; j < n; j++)
                {
                    UInt128 t = (UInt128)limb * (UInt128)src[j] + (UInt128)dst[j] + carry;
                    dst[j] = (ulong)t;
                    carry = t >> (int)64UL;
                }
                return (ulong)carry;
            }

            private void MpAshrBits(scoped Span<ulong> @out, scoped Span<ulong> x, int nwords, int k)
            {
                ulong sign = nwords > 0 ? 0UL - (x[nwords - 1] >> 63) : 0UL;
                int word_shift = k / (int)64UL;
                int bit_shift = k % (int)64UL;
                for (int i = 0; i < nwords; i++)
                {
                    int src = i + word_shift;
                    ulong lo = src < nwords ? x[src] : sign;
                    ulong hi = src + 1 < nwords ? x[src + 1] : sign;
                    @out[i] = bit_shift == 0 ? lo : lo >> bit_shift | hi << (int)64UL - bit_shift;
                }
            }

            private int MpBitlenNonCt(scoped Span<ulong> x, int nwords)
            {
                for (int i = nwords - 1; i >= 0; i--)
                {
                    if (x[i] != 0UL)
                    {
                        return i * (int)64UL + DigitBitlen(x[i]);
                    }
                }
                return 0;
            }

            private uint MpClzDigit(ulong x)
            {
                uint c = 0U;
                for (int bit = 63; bit >= 0; bit--)
                {
                    if ((x >> bit & 1UL) != 0)
                    {
                        break;
                    }
                    c++;
                }
                return c;
            }

            private int MpCompare(scoped Span<ulong> a, scoped Span<ulong> b, uint nwords)
            {
                for (int i = (int)(nwords - 1U); i >= 0; i--)
                {
                    if (a[i] > b[i])
                    {
                        return 1;
                    }
                    else
                    {
                        if (a[i] < b[i])
                        {
                            return -1;
                        }
                    }
                }
                return 0;
            }

            private void MpDec1Raw(scoped Span<ulong> a, int len)
            {
                for (int i = 0; i < len; i++)
                {
                    if (a[i] != 0UL)
                    {
                        a[i]--;
                        return;
                    }
                    a[i] = ulong.MaxValue;
                }
            }

            private void MpDivD2n1n(scoped Span<ulong> Q, scoped Span<ulong> R, scoped Span<ulong> A, scoped Span<ulong> B, int n)
            {
                if (!(n % 2 == 0 && n >= 2))
                {
                    MpDivmodSchoolbook(Q, R, A, 2 * n, B, n);
                    return;
                }
                int n2 = n / 2;
                Span<ulong> A0 = A;
                Span<ulong> A1 = A.Slice(n2);
                Span<ulong> Q1 = stackalloc ulong[(int)(n2 + 1)];
                Q1.Clear();
                Span<ulong> R1 = stackalloc ulong[(int)n];
                R1.Clear();
                MpDivD3n2n(Q1, R1, A1, B, n2);
                Span<ulong> AA = stackalloc ulong[(int)(n + n2)];
                AA.Clear();
                MemoryMarshal.AsBytes(A0).Slice(0, (int)((ulong)n2 * 8UL)).CopyTo(MemoryMarshal.AsBytes(AA));
                MemoryMarshal.AsBytes(R1).Slice(0, (int)((ulong)n * 8UL)).CopyTo(MemoryMarshal.AsBytes(AA.Slice(n2)));
                Span<ulong> Q2 = stackalloc ulong[(int)(n2 + 1)];
                Q2.Clear();
                MpDivD3n2n(Q2, R, AA, B, n2);
                MemoryMarshal.AsBytes(Q).Slice(0, (int)((ulong)(n + 1) * 8UL)).Clear();
                MemoryMarshal.AsBytes(Q2).Slice(0, (int)((ulong)(n2 + 1) * 8UL)).CopyTo(MemoryMarshal.AsBytes(Q));
                MpAddInplaceAt(Q, n + 1, Q1, n2 + 1, n2);
            }

            private void MpDivD3n2n(scoped Span<ulong> Qhat, scoped Span<ulong> R, scoped Span<ulong> A, scoped Span<ulong> B, int n)
            {
                Span<ulong> B0 = B;
                Span<ulong> B1 = B.Slice(n);
                Span<ulong> A0 = A;
                Span<ulong> AH = A.Slice(n);
                Span<ulong> R1 = stackalloc ulong[(int)n];
                R1.Clear();
                MpDivD2n1n(Qhat, R1, AH, B1, n);
                int L = 2 * n + 1;
                Span<ulong> Rbuf = stackalloc ulong[(int)L];
                Rbuf.Clear();
                MemoryMarshal.AsBytes(A0).Slice(0, (int)((ulong)n * 8UL)).CopyTo(MemoryMarshal.AsBytes(Rbuf));
                MemoryMarshal.AsBytes(R1).Slice(0, (int)((ulong)n * 8UL)).CopyTo(MemoryMarshal.AsBytes(Rbuf.Slice(n)));
                Span<ulong> prod = stackalloc ulong[(int)L];
                prod.Clear();
                MpMulRaw(prod, Qhat, n + 1, B0, n);
                ulong borrow = MpSubRaw(Rbuf, L, Rbuf, L, prod, L);
                while (borrow != 0)
                {
                    MpDec1Raw(Qhat, n + 1);
                    ulong addcarry = MpAddRaw(Rbuf, L, Rbuf, L, B, 2 * n);
                    borrow = (ulong)(addcarry != 0 ? 0 : 1);
                }
                MemoryMarshal.AsBytes(Rbuf).Slice(0, (int)((ulong)(2 * n) * 8UL)).CopyTo(MemoryMarshal.AsBytes(R));
            }

            private int MpDivQlen(int ulen, int vlen)
            {
                int n = vlen;
                int un_len = ulen + 1;
                int t = un_len / n;
                if (un_len % n != 0)
                {
                    t++;
                }
                return t * n + 1;
            }

            private void MpDivUnsigned(scoped Span<ulong> q, scoped Span<ulong> r, scoped Span<ulong> u, int ulen, scoped Span<ulong> v, int vlen)
            {
                int n = vlen;
                uint shift = MpClzDigit(v[n - 1]);
                Span<ulong> vn = stackalloc ulong[(int)n];
                vn.Clear();
                MpShlWords(vn, v, n, shift);
                int un_len = ulen + 1;
                Span<ulong> un = stackalloc ulong[(int)un_len];
                un.Clear();
                ulong topcarry = MpShlWords(un, u, ulen, shift);
                un[ulen] = topcarry;
                int t = un_len / n;
                if (un_len % n != 0)
                {
                    t++;
                }
                int qbuf_len = t * n + 1;
                MemoryMarshal.AsBytes(q).Slice(0, (int)((ulong)qbuf_len * 8UL)).Clear();
                Span<ulong> window = stackalloc ulong[2 * n];
                Span<ulong> qi = stackalloc ulong[n + 1];
                Span<ulong> rem = stackalloc ulong[(int)n];
                rem.Clear();
                MemoryMarshal.AsBytes(rem).Slice(0, (int)((ulong)n * 8UL)).Clear();
                for (int i = t - 1; i >= 0; i--)
                {
                    window.Clear();
                    for (int k = 0; k < n; k++)
                    {
                        int j = i * n + k;
                        window[k] = j < un_len ? un[j] : 0UL;
                    }
                    if (i == t - 1)
                    {
                        ulong borrow = MpSubRaw(rem, n, window, n, vn, n);
                        if (borrow != 0)
                        {
                            MemoryMarshal.AsBytes(window).Slice(0, (int)((ulong)n * 8UL)).CopyTo(MemoryMarshal.AsBytes(rem));
                        }
                        else
                        {
                            q[i * n] = 1UL;
                        }
                        continue;
                    }
                    MemoryMarshal.AsBytes(rem).Slice(0, (int)((ulong)n * 8UL)).CopyTo(MemoryMarshal.AsBytes(window.Slice(n)));
                    qi.Clear();
                    MpDivD2n1n(qi, rem, window, vn, n);
                    MpAddInplaceAt(q, qbuf_len, qi, n + 1, i * n);
                }
                MpShrWords(r, rem, n, shift);
            }

            private void MpDivmodSchoolbook(scoped Span<ulong> q, scoped Span<ulong> r, scoped Span<ulong> u, int ulen, scoped Span<ulong> v, int vlen)
            {
                if (vlen == 1)
                {
                    ulong d = v[0];
                    UInt128 rem = (UInt128)0;
                    for (int i = ulen - 1; i >= 0; i--)
                    {
                        UInt128 num = rem << (int)64UL | (UInt128)u[i];
                        q[i] = (ulong)(num / (UInt128)d);
                        rem = num % (UInt128)d;
                    }
                    r[0] = (ulong)rem;
                    return;
                }
                uint shift = MpClzDigit(v[vlen - 1]);
                Span<ulong> vn = stackalloc ulong[(int)vlen];
                vn.Clear();
                MpShlWords(vn, v, vlen, shift);
                Span<ulong> un = stackalloc ulong[(int)(ulen + 1)];
                un.Clear();
                ulong topcarry = MpShlWords(un, u, ulen, shift);
                un[ulen] = topcarry;
                int qlen = ulen - vlen + 1;
                UInt128 @base = (UInt128)1 << (int)64UL;
                for (int j = qlen - 1; j >= 0; j--)
                {
                    UInt128 num2 = (UInt128)un[j + vlen] << (int)64UL | (UInt128)un[j + vlen - 1];
                    UInt128 qhat = num2 / (UInt128)vn[vlen - 1];
                    UInt128 rhat = num2 % (UInt128)vn[vlen - 1];
                    if (qhat >= @base)
                    {
                        qhat = @base - (UInt128)1;
                        rhat = num2 - qhat * (UInt128)vn[vlen - 1];
                    }
                    while (rhat < @base && qhat * (UInt128)vn[vlen - 2] > (rhat << (int)64UL) + (UInt128)un[j + vlen - 2])
                    {
                        qhat -= (UInt128)1;
                        rhat += (UInt128)vn[vlen - 1];
                    }
                    ulong borrow = 0UL;
                    UInt128 carry = (UInt128)0;
                    for (int i2 = 0; i2 < vlen; i2++)
                    {
                        UInt128 prod = qhat * (UInt128)vn[i2] + carry;
                        carry = prod >> (int)64UL;
                        ulong prod_lo = (ulong)prod;
                        ulong t = un[j + i2];
                        ulong sub1 = t - prod_lo;
                        ulong borrow_a = (ulong)(t < prod_lo ? 1 : 0);
                        ulong sub2 = sub1 - borrow;
                        ulong borrow_b = (ulong)(sub1 < borrow ? 1 : 0);
                        un[j + i2] = sub2;
                        borrow = borrow_a + borrow_b;
                    }
                    {
                        ulong t2 = un[j + vlen];
                        ulong c_lo = (ulong)carry;
                        ulong sub12 = t2 - c_lo;
                        ulong borrow_a2 = (ulong)(t2 < c_lo ? 1 : 0);
                        ulong sub22 = sub12 - borrow;
                        ulong borrow_b2 = (ulong)(sub12 < borrow ? 1 : 0);
                        un[j + vlen] = sub22;
                        borrow = borrow_a2 + borrow_b2;
                    }
                    if (borrow != 0UL)
                    {
                        qhat -= (UInt128)1;
                        UInt128 addc = (UInt128)0;
                        for (int i3 = 0; i3 < vlen; i3++)
                        {
                            UInt128 s = (UInt128)un[j + i3] + (UInt128)vn[i3] + addc;
                            un[j + i3] = (ulong)s;
                            addc = s >> (int)64UL;
                        }
                        un[j + vlen] = (ulong)((UInt128)un[j + vlen] + addc);
                    }
                    q[j] = (ulong)qhat;
                }
                MpShrWords(r, un, vlen, shift);
            }

            private void MpLehmerCombine(scoped Span<ulong> result, int reslen, long A, scoped Span<ulong> u, int len1, long B,
                scoped Span<ulong> v, int len2)
            {
                int neg1 = A < 0L ? 1 : 0;
                int neg2 = B < 0L ? 1 : 0;
                ulong abs1 = (ulong)(neg1 != 0 ? -A : A);
                ulong abs2 = (ulong)(neg2 != 0 ? -B : B);
                Span<ulong> term1 = stackalloc ulong[(int)reslen];
                term1.Clear();
                Span<ulong> term2 = stackalloc ulong[(int)reslen];
                term2.Clear();
                MemoryMarshal.AsBytes(term1).Slice(0, (int)((ulong)reslen * 8UL)).Clear();
                MemoryMarshal.AsBytes(term2).Slice(0, (int)((ulong)reslen * 8UL)).Clear();
                Span<ulong> tmp1 = stackalloc ulong[(int)(len1 + 1)];
                tmp1.Clear();
                Span<ulong> tmp2 = stackalloc ulong[(int)(len2 + 1)];
                tmp2.Clear();
                MpMulRaw(tmp1, u, len1, new Span<ulong>(ref abs1), 1);
                MpMulRaw(tmp2, v, len2, new Span<ulong>(ref abs2), 1);
                int c1 = IntMin(len1 + 1, reslen);
                int c2 = IntMin(len2 + 1, reslen);
                MemoryMarshal.AsBytes(tmp1).Slice(0, (int)((ulong)c1 * 8UL)).CopyTo(MemoryMarshal.AsBytes(term1));
                MemoryMarshal.AsBytes(tmp2).Slice(0, (int)((ulong)c2 * 8UL)).CopyTo(MemoryMarshal.AsBytes(term2));
                if (neg1 == neg2)
                {
                    ulong carry = MpAddRaw(result, reslen, term1, reslen, term2, reslen);
                }
                else
                {
                    Span<ulong> pos_term = neg1 != 0 ? term2 : term1;
                    Span<ulong> neg_term = neg1 != 0 ? term1 : term2;
                    ulong borrow = MpSubRaw(result, reslen, pos_term, reslen, neg_term, reslen);
                }
            }

            private int MpLehmerInner(UInt128 x, UInt128 y, scoped Span<long> A_out, scoped Span<long> B_out, scoped Span<long> C_out,
                scoped Span<long> D_out)
            {
                Int128 A = (Int128)1;
                Int128 B = (Int128)0;
                Int128 C = (Int128)0;
                Int128 D = (Int128)1;
                UInt128 xx = x;
                UInt128 yy = y;
                Int128 BOUND = (Int128)1 << 62;
                UInt128 Q_BOUND = (UInt128)1 << (int)64UL;
                int Q_SMALL = 32;
                int steps = 0;
                while (true)
                {
                    if (yy == (UInt128)0)
                    {
                        break;
                    }
                    UInt128 q = default;
                    UInt128 rem = default;
                    {
                        UInt128 r = xx;
                        int cnt = 0;
                        while (cnt < Q_SMALL && r >= yy)
                        {
                            r -= yy;
                            cnt++;
                        }
                        if (r < yy)
                        {
                            q = (UInt128)cnt;
                            rem = r;
                        }
                        else
                        {
                            UInt128 extra_q = r / yy;
                            q = (UInt128)Q_SMALL + extra_q;
                            rem = r - extra_q * yy;
                        }
                    }
                    if (q >= Q_BOUND)
                    {
                        break;
                    }
                    Int128 w = (Int128)q;
                    Int128 nC = A - w * C;
                    Int128 nD = B - w * D;
                    if (nC > BOUND || nC < -BOUND || nD > BOUND || nD < -BOUND)
                    {
                        break;
                    }
                    Int128 nA = C;
                    Int128 nB = D;
                    UInt128 nx = yy;
                    UInt128 ny = rem;
                    Int128 v_diff = nD - D;
                    if (v_diff < (Int128)0)
                    {
                        v_diff = -v_diff;
                    }
                    Int128 abs_nD = nD < (Int128)0 ? -nD : nD;
                    if (!(ny >= (UInt128)abs_nD && nx - ny >= (UInt128)v_diff))
                    {
                        break;
                    }
                    A = nA;
                    B = nB;
                    C = nC;
                    D = nD;
                    xx = nx;
                    yy = ny;
                    steps++;
                    if (B == (Int128)0)
                    {
                        break;
                    }
                }
                A_out[0] = (long)A;
                B_out[0] = (long)B;
                C_out[0] = (long)C;
                D_out[0] = (long)D;
                return steps;
            }

            private void MpMod2exp(scoped Span<ulong> a, uint e, uint nwords)
            {
                uint i = default;
                uint q = e >> 6;
                uint r = e & (uint)63;
                if (q < nwords)
                {
                    a[(int)q] &= (1UL << (int)r) - 1UL;
                    for (i = q + 1U; i < nwords; i++)
                    {
                        a[(int)i] = 0UL;
                    }
                }
            }

            private void MpMulHigh(scoped Span<ulong> r, scoped Span<ulong> a, int la, scoped Span<ulong> b, int lb, uint keep)
            {
                int c0 = (int)((uint)(la + lb) - keep - 2U);
                if (c0 < 0)
                {
                    c0 = 0;
                }
                int next = la + lb - c0;
                Span<ulong> ext = stackalloc ulong[(int)next];
                ext.Clear();
                MemoryMarshal.AsBytes(ext).Slice(0, (int)((ulong)next * 8UL)).Clear();
                for (int i = 0; i < la; i++)
                {
                    int j0 = c0 > i ? c0 - i : 0;
                    if (j0 >= lb)
                    {
                        continue;
                    }
                    UInt128 carry = (UInt128)0;
                    for (int j = j0; j < lb; j++)
                    {
                        UInt128 sum = (UInt128)a[i] * (UInt128)b[j] + (UInt128)ext[i + j - c0] + carry;
                        ext[i + j - c0] = (ulong)sum;
                        carry = sum >> (int)64UL;
                    }
                    ext[i + lb - c0] = (ulong)carry;
                }
                MemoryMarshal.AsBytes(ext.Slice((int)((uint)next - keep))).Slice(0, (int)((ulong)keep * 8UL)).CopyTo(MemoryMarshal.AsBytes(r));
            }

            private void MpMulRaw(scoped Span<ulong> prod, scoped Span<ulong> a, int alen, scoped Span<ulong> b, int blen)
            {
                MemoryMarshal.AsBytes(prod).Slice(0, (int)((ulong)(alen + blen) * 8UL)).Clear();
                scoped Span<ulong> outer = default;
                scoped Span<ulong> inner = default;
                int outer_len = default;
                int inner_len = default;
                int longer_len = IntMax(alen, blen);
                int shorter_len = IntMin(alen, blen);
                int worth_swapping = longer_len >= 4 * shorter_len ? 1 : 0;
                if (worth_swapping != 0 && alen > blen)
                {
                    outer = b;
                    outer_len = blen;
                    inner = a;
                    inner_len = alen;
                }
                else
                {
                    outer = a;
                    outer_len = alen;
                    inner = b;
                    inner_len = blen;
                }
                for (int i = 0; i < outer_len; i++)
                {
                    ulong oi = outer[i];
                    if (oi == 0UL)
                    {
                        continue;
                    }
                    ulong carry = MpAddmul1Raw(prod.Slice(i), inner, inner_len, oi);
                    int k = i + inner_len;
                    while (carry != 0UL)
                    {
                        UInt128 t = (UInt128)prod[k] + (UInt128)carry;
                        prod[k] = (ulong)t;
                        carry = (ulong)(t >> (int)64UL);
                        k++;
                    }
                }
            }

            private void MpMulSmallSigned(ref Ibz prod, long coef, ref Ibz x)
            {
                if (coef == 0L || IbzIsZero(new Span<Ibz>(ref x)) != 0)
                {
                    IbzSet(ref prod, 0L, 1);
                    return;
                }
                ulong x_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref x));
                int result_neg = (int)(((ulong)(coef < 0L ? 1 : 0) ^ x_neg) & 1UL);
                ulong abs_coef = (ulong)(coef < 0L ? -coef : coef);
                Ibz abs_x = default;
                IbzCneg(ref abs_x, new Span<Ibz>(ref x), x_neg);
                int xlen = (abs_x.bitlen + 63) / (int)64UL;
                Span<ulong> result = stackalloc ulong[(int)(xlen + 1)];
                result.Clear();
                MpMulRaw(result, (Span<ulong>)abs_x.limbs, xlen, new Span<ulong>(ref abs_coef), 1);
                int result_bitlen = abs_x.bitlen + DigitBitlen(abs_coef) - 1;
                int max_bitlen = 1919;
                result_bitlen = IntMin(result_bitlen, max_bitlen);
                IbzCopyBits(ref prod, result, result_bitlen);
                if (result_neg != 0)
                {
                    IbzNeg(ref prod, ref prod);
                }
            }

            private void MpMulWide(scoped Span<ulong> @out, scoped Span<ulong> a, int na, scoped Span<ulong> b, int nb)
            {
                for (int i = 0; i < na; i++)
                {
                    UInt128 carry = (UInt128)0;
                    for (int j = 0; j < nb; j++)
                    {
                        UInt128 prod_ij = (UInt128)a[i] * (UInt128)b[j];
                        UInt128 sum = (UInt128)@out[i + j] + prod_ij + carry;
                        @out[i + j] = (ulong)sum;
                        carry = sum >> (int)64UL;
                    }
                    @out[i + nb] = (ulong)carry;
                }
            }

            private void MpShiftCt(scoped Span<ulong> t, scoped Span<ulong> scratch, int nwords, int shift, int max_shift)
            {
                int nw = MpShiftWordStages(max_shift);
                int sgn = shift >> 31;
                int mag = (shift ^ sgn) - sgn;
                ulong dir = (ulong)(long)sgn;
                int ws = mag >> 6;
                int bs = mag & 63;
                Span<ulong> cur = t;
                Span<ulong> nxt = scratch;
                ulong sign = 0UL - (t[nwords - 1] >> 63);
                for (int b = 0; b < nw; b++)
                {
                    int off = 1 << b;
                    ulong m = 0UL - (ulong)(ws >> b & 1);
                    for (int i = 0; i < nwords; i++)
                    {
                        int sl = i - off;
                        int sr = i + off;
                        ulong cl = sl >= 0 ? cur[sl] : 0UL;
                        ulong cr = sr < nwords ? cur[sr] : sign;
                        ulong cand = cl ^ (cl ^ cr) & dir;
                        nxt[i] = cur[i] ^ (cur[i] ^ cand) & m;
                    }
                    Span<ulong> tmp = cur;
                    cur = nxt;
                    nxt = tmp;
                }
                for (int i2 = 0; i2 < nwords; i2++)
                {
                    ulong lo = cur[i2];
                    ulong hl = i2 - 1 >= 0 ? cur[i2 - 1] : 0UL;
                    ulong hr = i2 + 1 < nwords ? cur[i2 + 1] : sign;
                    ulong vl = lo << bs | hl >> 1 >> 63 - bs;
                    ulong vr = lo >> bs | hr << 1 << 63 - bs;
                    nxt[i2] = vl ^ (vl ^ vr) & dir;
                }
                cur = nxt;
                if (cur != t)
                {
                    MemoryMarshal.AsBytes(cur).Slice(0, (int)((ulong)nwords * 8UL)).CopyTo(MemoryMarshal.AsBytes(t));
                }
            }

            private int MpShiftWordStages(int max_shift)
            {
                int max_ws = max_shift >> 6;
                int nw = 0;
                while (max_ws >> nw != 0)
                {
                    nw++;
                }
                return nw;
            }

            private void MpShiftl(scoped Span<ulong> x, uint shift, uint nwords)
            {
                for (int i = (int)(nwords - 1U); i > 0; i--)
                {
                    x[i] = x[i] << (int)shift ^ x[i - 1] >> (int)(64U - shift);
                }
                x[0] <<= (int)shift;
            }

            private ulong MpShiftr(scoped Span<ulong> x, uint shift, uint nwords)
            {
                ulong bit_out = x[0] & 1UL;
                for (uint i = 0U; i < nwords - 1U; i++)
                {
                    x[(int)i] = x[(int)i] >> (int)shift ^ x[(int)(i + 1U)] << (int)((uint)64 - shift);
                }
                x[(int)(nwords - 1U)] >>= (int)shift;
                return bit_out;
            }

            private void MpShl1Bit(scoped Span<ulong> x, int nwords, ulong bit_in)
            {
                ulong carry = bit_in;
                for (int i = 0; i < nwords; i++)
                {
                    ulong v = x[i];
                    x[i] = v << 1 | carry;
                    carry = v >> 63;
                }
            }

            private void MpShlCt(scoped Span<ulong> t, int nwords, int shift, int max_shift)
            {
                int nw = MpShiftWordStages(max_shift);
                int ws = shift >> 6;
                int bs = shift & 63;
                for (int b = 0; b < nw; b++)
                {
                    int off = 1 << b;
                    ulong m = 0UL - (ulong)(ws >> b & 1);
                    for (int i = nwords - 1; i >= 0; i--)
                    {
                        int src = i - off;
                        ulong cand = src >= 0 ? t[src] : 0UL;
                        t[i] ^= (t[i] ^ cand) & m;
                    }
                }
                for (int i2 = nwords - 1; i2 >= 0; i2--)
                {
                    ulong lo = t[i2];
                    ulong hi = i2 - 1 >= 0 ? t[i2 - 1] : 0UL;
                    t[i2] = lo << bs | hi >> 1 >> 63 - bs;
                }
            }

            private ulong MpShlWords(scoped Span<ulong> r, scoped Span<ulong> a, int n, uint shift)
            {
                if (shift == 0U)
                {
                    if (r != a)
                    {
                        MemoryMarshal.AsBytes(a).Slice(0, (int)((ulong)n * 8UL)).CopyTo(MemoryMarshal.AsBytes(r));
                    }
                    return 0UL;
                }
                ulong carry = 0UL;
                for (int i = 0; i < n; i++)
                {
                    ulong w = a[i];
                    r[i] = w << (int)shift | carry;
                    carry = w >> (int)((uint)(int)64UL - shift);
                }
                return carry;
            }

            private void MpShrWords(scoped Span<ulong> r, scoped Span<ulong> a, int n, uint shift)
            {
                if (shift == 0U)
                {
                    if (r != a)
                    {
                        MemoryMarshal.AsBytes(a).Slice(0, (int)((ulong)n * 8UL)).CopyTo(MemoryMarshal.AsBytes(r));
                    }
                    return;
                }
                ulong carry = 0UL;
                for (int i = n - 1; i >= 0; i--)
                {
                    ulong w = a[i];
                    r[i] = w >> (int)shift | carry;
                    carry = w << (int)((uint)(int)64UL - shift);
                }
            }

            private void MpSignedFinish(scoped Span<ulong> @out, scoped Span<ulong> mag, int nwords, ulong sign_prod)
            {
                Span<ulong> negbuf = stackalloc ulong[61];
                negbuf.Clear();
                uint carry = 1U;
                for (int i = 0; i < nwords; i++)
                {
                    {
                        ulong addcTmp = ~mag[i] + (ulong)carry;
                        negbuf[i] = 0UL + addcTmp;
                        carry = (uint)((addcTmp < (ulong)carry ? 1 : 0) | (negbuf[i] < addcTmp ? 1 : 0));
                    }
                }
                CtSelectWords(@out, mag, negbuf, sign_prod, nwords);
            }

            private ulong MpSubRaw(scoped Span<ulong> r, int rlen, scoped Span<ulong> a, int alen, scoped Span<ulong> b, int blen)
            {
                uint borrow = 0U;
                for (int i = 0; i < rlen; i++)
                {
                    ulong av = i < alen ? a[i] : 0UL;
                    ulong bv = i < blen ? b[i] : 0UL;
                    {
                        ulong subcTmp = av - bv;
                        uint subcBorrow = (uint)(av < bv ? 1 : 0) | borrow & (uint)((subcTmp == 0) ? 1 : 0);
                        r[i] = subcTmp - (ulong)borrow;
                        borrow = subcBorrow;
                    }
                }
                return (ulong)borrow;
            }

            private int MpWideSignedMul(scoped Span<ulong> @out, ref Ibz a, ref Ibz b)
            {
                ulong sign_a = ~(ulong)IbzIsPositive(new Span<Ibz>(ref a));
                ulong sign_b = ~(ulong)IbzIsPositive(new Span<Ibz>(ref b));
                ulong sign_prod = (sign_a ^ sign_b) & IbzCtNonzeroMask(ref a) & IbzCtNonzeroMask(ref b);
                Ibz abs_a = default;
                Ibz abs_b = default;
                IbzCneg(ref abs_a, new Span<Ibz>(ref a), sign_a);
                IbzCneg(ref abs_b, new Span<Ibz>(ref b), sign_b);
                int na = (a.bitlen + 63) / (int)64UL;
                int nb = (b.bitlen + 63) / (int)64UL;
                int nwords = na + nb + 1;
                Span<ulong> prodbuf = stackalloc ulong[61];
                prodbuf.Clear();
                MpMulWide(prodbuf, (Span<ulong>)abs_a.limbs, na, (Span<ulong>)abs_b.limbs, nb);
                MpSignedFinish(@out, prodbuf, nwords, sign_prod);
                return nwords;
            }

            private void MpWideToIbzBound(ref Ibz res, scoped Span<ulong> buf, int out_bitlen)
            {
                int nout = (out_bitlen + 63) / (int)64UL;
                Ibz @out = default;
                MemoryMarshal.AsBytes(buf).Slice(0, (int)((ulong)nout * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)@out.limbs));
                @out.bitlen = nout * (int)64UL;
                IbzSetBoundCt(ref @out, out_bitlen);
                IbzCopy(new Span<Ibz>(ref res), ref @out);
            }

            private void MultipleMpShiftl(scoped Span<ulong> x, uint shift, uint nwords)
            {
                int word_shift = (int)(shift / 64U);
                uint bit_shift = shift % 64U;
                for (int i = (int)nwords - 1; i >= 0; i--)
                {
                    int src = i - word_shift;
                    ulong lo = src >= 0 ? x[src] : 0UL;
                    ulong hi = src - 1 >= 0 ? x[src - 1] : 0UL;
                    x[i] = bit_shift == 0U ? lo : lo << (int)bit_shift | hi >> (int)(64U - bit_shift);
                }
            }

            private void MultipleMpShiftr(scoped Span<ulong> x, uint shift, uint nwords)
            {
                uint t = shift;
                while (t > (uint)63)
                {
                    MpShiftr(x, (uint)63, nwords);
                    t -= (uint)63;
                }
                MpShiftr(x, t, nwords);
            }

            private void Normalise(ref Ibz a)
            {
                int n = (a.bitlen + 63) / (int)64UL;
                int b = a.bitlen - (int)64UL * (n - 1);
                a.limbs[n - 1] &= ulong.MaxValue >> (int)64UL - b;
                int i = 0;
                while (i < n - 1 && (a.limbs[i] == 0))
                {
                    ++i;
                }
                if (i == n)
                {
                    a.limbs[0] = 0UL;
                    a.bitlen = 1;
                    return;
                }
                PropagateBit(((Span<ulong>)a.limbs).Slice(n - 1), b - 1);
            }

            private int ProbprimeBpswInternal(ref Ibz n, int reps)
            {
                Span<ulong> normalBuffer = stackalloc ulong[32];
                Span<ulong> witnessBuffer = stackalloc ulong[32];
                if (IbzCmp(new Span<Ibz>(ref n), ref _ibzConstTwo) < 0)
                {
                    return 0;
                }
                if (IbzCmp(new Span<Ibz>(ref n), ref _ibzConstTwo) == 0 || IbzCmp(new Span<Ibz>(ref n), ref _ibzConstThree) == 0)
                {
                    return 1;
                }
                if (IbzIsEven(ref n) != 0)
                {
                    return 0;
                }
                const uint sieve_bound = 509;
                const int window = 6;
                if (ProbprimeSieveInternal(ref n, sieve_bound) == 0)
                {
                    return 0;
                }
                if (IbzBitsize(ref n) <= 32 && n.limbs[0] <= (ulong)sieve_bound)
                {
                    return 1;
                }
                ProbprimeCtx ctx = default;
                if (ProbprimeCtxInitInternal(ref ctx, ref n) == 0)
                {
                    return 0;
                }
                Span<ulong> x = stackalloc ulong[32];
                x.Clear();
                ModqxModadd((Span<ulong>)ctx.one, (Span<ulong>)ctx.one, x, (Span<ulong>)ctx.two_n, ctx.numwords);
                if (ProbprimeMrRoundInternal(ref ctx, x, window) == 0)
                {
                    return 0;
                }
                if (ProbprimeStrongLucasInternal(ref n, ref ctx) == 0)
                {
                    return 0;
                }
                int extra = reps > 24 ? reps - 24 : 0;
                if (extra == 0)
                {
                    return 1;
                }
                Span<ulong> r2 = stackalloc ulong[32];
                r2.Clear();
                ModqxNresx((Span<ulong>)ctx.one, r2, (Span<ulong>)ctx.two_n, ctx.numwords);
                Ibz n_m2 = default;
                IbzSub(ref n_m2, ref n, ref _ibzConstTwo);
                for (int r = 0; r < extra; r++)
                {
                    Ibz a = default;
                    if (IbzRandInterval(ref a, ref _ibzConstTwo, ref n_m2) == 0)
                    {
                        return 0;
                    }
                    Span<ulong> normal = normalBuffer;
                    normal.Clear();
                    Span<ulong> witness = witnessBuffer;
                    witness.Clear();
                    IbzToModq(normal, ref a);
                    ModqxModmul(normal, r2, witness, (Span<ulong>)ctx.n, ctx.ndash, ctx.numwords);
                    if (ProbprimeMrRoundInternal(ref ctx, witness, window) == 0)
                    {
                        return 0;
                    }
                }
                return 1;
            }

            private int ProbprimeCtxInitInternal(ref ProbprimeCtx ctx, ref Ibz n)
            {
                MemoryMarshal.AsBytes(new Span<ProbprimeCtx>(ref ctx)).Slice(0, Unsafe.SizeOf<ProbprimeCtx>()).Clear();
                ctx.numwords = (n.bitlen + 61 + 1) / 61;
                if (ctx.numwords <= 0 || ctx.numwords >= 32)
                {
                    return 0;
                }
                IbzToModq((Span<ulong>)ctx.n, ref n);
                ModqxModcpy((Span<ulong>)ctx.n, (Span<ulong>)ctx.two_n, ctx.numwords);
                ModqxModshl(1U, (Span<ulong>)ctx.two_n, ctx.numwords);
                ctx.ndash = ModqxGetndash(ctx.n[0]);
                ModqxModone((Span<ulong>)ctx.one, (Span<ulong>)ctx.two_n, ctx.numwords);
                Span<ulong> zero = stackalloc ulong[32];
                zero.Clear();
                ModqxModzer(zero, ctx.numwords);
                ModqxModsub(zero, (Span<ulong>)ctx.one, (Span<ulong>)ctx.minus_one, (Span<ulong>)ctx.two_n, ctx.numwords);
                Ibz nm1 = default;
                IbzSub(ref nm1, ref n, ref _ibzConstOne);
                ctx.s = IbzTwoAdic(ref nm1);
                IbzDiv2exp(new Span<Ibz>(ref ctx.d), ref nm1, (uint)ctx.s);
                return 1;
            }

            private void ProbprimeHalfModInternal(scoped Span<ulong> a, ref ProbprimeCtx ctx)
            {
                int ge = 0;
                for (int i = ctx.numwords - 1; i >= 0; i--)
                {
                    ulong ai = a[i] & (ulong)0x1fffffffffffffffL;
                    ulong ni = ctx.n[i] & (ulong)0x1fffffffffffffffL;
                    if (ai > ni)
                    {
                        ge = 1;
                        break;
                    }
                    if (ai < ni)
                    {
                        ge = -1;
                        break;
                    }
                }
                if (ge >= 0)
                {
                    UInt128 @base = (UInt128)1 << 61;
                    ulong borrow = 0UL;
                    for (int i2 = 0; i2 < ctx.numwords; i2++)
                    {
                        UInt128 ai2 = (UInt128)(a[i2] & (ulong)0x1fffffffffffffffL);
                        UInt128 ni2 = (UInt128)(ctx.n[i2] & (ulong)0x1fffffffffffffffL) + (UInt128)borrow;
                        if (ai2 >= ni2)
                        {
                            a[i2] = (ulong)(ai2 - ni2) & (ulong)0x1fffffffffffffffL;
                            borrow = 0UL;
                        }
                        else
                        {
                            a[i2] = (ulong)(@base + ai2 - ni2) & (ulong)0x1fffffffffffffffL;
                            borrow = 1UL;
                        }
                    }
                }
                if ((a[0] & (ulong)1U) != 0)
                {
                    ulong carry = 0UL;
                    for (int i3 = 0; i3 < ctx.numwords; i3++)
                    {
                        UInt128 z = (UInt128)(a[i3] & (ulong)0x1fffffffffffffffL) + (UInt128)(ctx.n[i3] & (ulong)0x1fffffffffffffffL) + (UInt128)carry;
                        a[i3] = (ulong)z & (ulong)0x1fffffffffffffffL;
                        carry = (ulong)(z >> 61);
                    }
                }
                ulong carry2 = 0UL;
                for (int i4 = ctx.numwords - 1; i4 >= 0; i4--)
                {
                    ulong next = a[i4] & (ulong)1U;
                    a[i4] = (a[i4] >> 1 | carry2 << 60) & (ulong)0x1fffffffffffffffL;
                    carry2 = next;
                }
            }

            private int ProbprimeJacobiU64Internal(ulong a, ulong n)
            {
                if (n == 0UL || ((n & (ulong)1U) == 0))
                {
                    return 0;
                }
                a %= n;
                int sign = 1;
                while (a != 0UL)
                {
                    while (((a & (ulong)1U) == 0))
                    {
                        a >>= 1;
                        ulong r = n & (ulong)7U;
                        if (r == 3UL || r == 5UL)
                        {
                            sign = -sign;
                        }
                    }
                    ulong t = a;
                    a = n;
                    n = t;
                    if ((a & (ulong)3U) == 3UL && (n & (ulong)3U) == 3UL)
                    {
                        sign = -sign;
                    }
                    a %= n;
                }
                return n == 1UL ? sign : 0;
            }

            private void ProbprimeLucasDoubleInternal(scoped Span<ulong> V, scoped Span<ulong> Qk, ref ProbprimeCtx ctx)
            {
                Span<ulong> v2 = stackalloc ulong[32];
                v2.Clear();
                Span<ulong> twoq = stackalloc ulong[32];
                twoq.Clear();
                Span<ulong> q2 = stackalloc ulong[32];
                q2.Clear();
                ModqxModsqr(V, v2, (Span<ulong>)ctx.n, ctx.ndash, ctx.numwords);
                ModqxModadd(Qk, Qk, twoq, (Span<ulong>)ctx.two_n, ctx.numwords);
                ModqxModsub(v2, twoq, V, (Span<ulong>)ctx.two_n, ctx.numwords);
                ModqxModsqr(Qk, q2, (Span<ulong>)ctx.n, ctx.ndash, ctx.numwords);
                ModqxModcpy(q2, Qk, ctx.numwords);
            }

            private uint ProbprimeModSplitAInternal(ref Ibz n)
            {
                int nlimbs = (n.bitlen + 63) / (int)64UL;
                ulong r = 0UL;
                for (int i = nlimbs - 1; i >= 0; i--)
                {
                    ulong w = n.limbs[i];
                    r = (r << 32 | w >> 32) % 0xf60059afUL;
                    r = (r << 32 | w & 0xffffffffUL) % 0xf60059afUL;
                }
                return (uint)r;
            }

            private uint ProbprimeModSplitBInternal(ref Ibz n)
            {
                int nlimbs = (n.bitlen + 63) / (int)64UL;
                ulong r = 0UL;
                for (int i = nlimbs - 1; i >= 0; i--)
                {
                    ulong w = n.limbs[i];
                    r = (r << 32 | w >> 32) % 0xeb52e3f3UL;
                    r = (r << 32 | w & 0xffffffffUL) % 0xeb52e3f3UL;
                }
                return (uint)r;
            }

            private ulong ProbprimeModU64PreinvInternal(ref Ibz n, ref ProbprimeSieveBatch b)
            {
                int nlimbs = (n.bitlen + 63) / (int)64UL;
                ulong r = 0UL;
                uint s = b.shift;
                ulong dn = b.d << (int)s;
                for (int i = nlimbs - 1; i >= 0; i--)
                {
                    ulong w = n.limbs[i];
                    ulong nh = default;
                    ulong nl = default;
                    if (s == 0U)
                    {
                        nh = r;
                        nl = w;
                    }
                    else
                    {
                        nh = r << (int)s | w >> (int)((uint)(int)64UL - s);
                        nl = w << (int)s;
                    }
                    ulong rn = ProbprimeRem2by1PreinvInternal(nh, nl, dn, b.di);
                    r = s == 0U ? rn : rn >> (int)s;
                }
                return r;
            }

            private int ProbprimeMontEqualInternal(scoped Span<ulong> a, scoped Span<ulong> b, ref ProbprimeCtx ctx)
            {
                Span<ulong> aa = stackalloc ulong[32];
                aa.Clear();
                Span<ulong> bb = stackalloc ulong[32];
                bb.Clear();
                ModqxModcpy(a, aa, ctx.numwords);
                ModqxModcpy(b, bb, ctx.numwords);



                for (ulong which = 0UL; which < 2UL; which++)
                {
                    Span<ulong> v = which == 0 ? aa : bb;
                    int ge = 0;
                    for (int i = ctx.numwords - 1; i >= 0; i--)
                    {
                        ulong vi = v[i] & (ulong)0x1fffffffffffffffL;
                        ulong ni = ctx.n[i] & (ulong)0x1fffffffffffffffL;
                        if (vi > ni)
                        {
                            ge = 1;
                            break;
                        }
                        if (vi < ni)
                        {
                            ge = -1;
                            break;
                        }
                    }
                    if (ge >= 0)
                    {
                        UInt128 @base = (UInt128)1 << 61;
                        ulong borrow = 0UL;
                        for (int i2 = 0; i2 < ctx.numwords; i2++)
                        {
                            UInt128 vi2 = (UInt128)(v[i2] & (ulong)0x1fffffffffffffffL);
                            UInt128 ni2 = (UInt128)(ctx.n[i2] & (ulong)0x1fffffffffffffffL) + (UInt128)borrow;
                            if (vi2 >= ni2)
                            {
                                v[i2] = (ulong)(vi2 - ni2) & (ulong)0x1fffffffffffffffL;
                                borrow = 0UL;
                            }
                            else
                            {
                                v[i2] = (ulong)(@base + vi2 - ni2) & (ulong)0x1fffffffffffffffL;
                                borrow = 1UL;
                            }
                        }
                    }
                }
                for (int i3 = ctx.numwords - 1; i3 >= 0; i3--)
                {
                    if ((aa[i3] & (ulong)0x1fffffffffffffffL) != (bb[i3] & (ulong)0x1fffffffffffffffL))
                    {
                        return 0;
                    }
                }
                return 1;
            }

            private int ProbprimeMrRoundInternal(ref ProbprimeCtx ctx, scoped Span<ulong> x, int window)
            {
                ModxpoweNonCt(x, x, ref ctx.d, (Span<ulong>)ctx.n, (Span<ulong>)ctx.two_n, ctx.ndash, ctx.numwords, window);
                if (ProbprimeMontEqualInternal(x, (Span<ulong>)ctx.one, ref ctx) != 0 || ProbprimeMontEqualInternal(x,
                    (Span<ulong>)ctx.minus_one, ref ctx) != 0)
                {
                    return 1;
                }
                for (int r = 1; r < ctx.s; r++)
                {
                    ModqxModsqr(x, x, (Span<ulong>)ctx.n, ctx.ndash, ctx.numwords);
                    if (ProbprimeMontEqualInternal(x, (Span<ulong>)ctx.minus_one, ref ctx) != 0)
                    {
                        return 1;
                    }
                    if (ProbprimeMontEqualInternal(x, (Span<ulong>)ctx.one, ref ctx) != 0)
                    {
                        return 0;
                    }
                }
                return 0;
            }

            private int ProbprimePerfectSquareInternal(ref Ibz n)
            {
                Span<uint> mods = stackalloc uint[6];
                mods.Clear();
                mods[0] = 8U;
                mods[1] = 3U;
                mods[2] = 5U;
                mods[3] = 7U;
                mods[4] = 11U;
                mods[5] = 13U;
                for (ulong i = 0UL; i < (ulong)mods.Length * 4UL / 4UL; i++)
                {
                    uint m = mods[(int)i];
                    uint r = (uint)QlapotyModDigit(ref n, (ulong)m);
                    int residue = 0;
                    for (uint x = 0U; x < m; x++)
                    {
                        if (x * x % m == r)
                        {
                            residue = 1;
                            break;
                        }
                    }
                    if (residue == 0)
                    {
                        return 0;
                    }
                }
                Ibz root = default;
                Ibz sq = default;
                IbzSqrtFloor(ref root, ref n);
                IbzMul(ref sq, ref root, ref root);
                return IbzCmp(new Span<Ibz>(ref sq), ref n) == 0 ? 1 : 0;
            }

            private ulong ProbprimeRem2by1PreinvInternal(ulong nh, ulong nl, ulong d, ulong di)
            {
                UInt128 p = (UInt128)nh * (UInt128)di;
                ulong qh = (ulong)(p >> (int)64UL);
                ulong ql = (ulong)p;
                ulong suml = ql + nl;
                ulong carry = (ulong)(suml < ql ? 1 : 0);
                ql = suml;
                qh += nh + 1UL + carry;
                ulong r = nl - qh * d;
                if (r > ql)
                {
                    r += d;
                }
                if (r >= d)
                {
                    r -= d;
                }
                return r;
            }

            private void ProbprimeScaleSmallInternal(scoped Span<ulong> a, long k, scoped Span<ulong> @out, ref ProbprimeCtx ctx)
            {
                Span<ulong> acc = stackalloc ulong[32];
                acc.Clear();
                Span<ulong> @base = stackalloc ulong[32];
                @base.Clear();
                Span<ulong> tmp = stackalloc ulong[32];
                tmp.Clear();
                ModqxModzer(acc, ctx.numwords);
                ModqxModcpy(a, @base, ctx.numwords);
                ulong mag = k < 0L ? (ulong)(-(k + 1L)) + (ulong)1U : (ulong)k;
                while (mag != 0UL)
                {
                    if ((mag & (ulong)1U) != 0)
                    {
                        ModqxModadd(acc, @base, tmp, (Span<ulong>)ctx.two_n, ctx.numwords);
                        ModqxModcpy(tmp, acc, ctx.numwords);
                    }
                    mag >>= 1;
                    if (mag != 0UL)
                    {
                        ModqxModadd(@base, @base, tmp, (Span<ulong>)ctx.two_n, ctx.numwords);
                        ModqxModcpy(tmp, @base, ctx.numwords);
                    }
                }
                if (k < 0L)
                {
                    Span<ulong> zero = stackalloc ulong[32];
                    zero.Clear();
                    ModqxModzer(zero, ctx.numwords);
                    ModqxModsub(zero, acc, @out, (Span<ulong>)ctx.two_n, ctx.numwords);
                }
                else
                {
                    ModqxModcpy(acc, @out, ctx.numwords);
                }
            }

            private int ProbprimeSieveFastInternal(ref Ibz n, uint sieve_bound)
            {
                uint ra = ProbprimeModSplitAInternal(ref n);
                if (ra % 3U == 0U || ra % 5U == 0U || ra % 7U == 0U || ra % 11U == 0U || ra % 13U == 0U || ra % 17U == 0U || ra % 19U == 0U || ra % 23U == 0U || ra % 37U == 0U)
                {
                    return 0;
                }
                uint rb = ProbprimeModSplitBInternal(ref n);
                if (rb % 29U == 0U || rb % 31U == 0U || rb % 41U == 0U || rb % 43U == 0U || rb % 47U == 0U || rb % 53U == 0U)
                {
                    return 0;
                }
                Span<ProbprimeSieveBatch> table0, table1;
                Span<ulong> sizes = stackalloc ulong[2];
                sizes.Clear();
                table0 = (Span<ProbprimeSieveBatch>)_probprimeSieveBatchesCommon;
                sizes[0] = (ulong)Unsafe.SizeOf<Buffer10<ProbprimeSieveBatch>>() / (ulong)Unsafe.SizeOf<ProbprimeSieveBatch>();
                if (sieve_bound == 509U)
                {
                    table1 = (Span<ProbprimeSieveBatch>)_probprimeSieveBatches509;
                    sizes[1] = (ulong)Unsafe.SizeOf<Buffer1<ProbprimeSieveBatch>>() / (ulong)Unsafe.SizeOf<ProbprimeSieveBatch>();
                }
                else
                {
                    table1 = (Span<ProbprimeSieveBatch>)_probprimeSieveBatches1021;
                    sizes[1] = (ulong)Unsafe.SizeOf<Buffer13<ProbprimeSieveBatch>>() / (ulong)Unsafe.SizeOf<ProbprimeSieveBatch>();
                }
                for (ulong t = 0UL; t < 2UL; t++)
                {
                    for (ulong j = 0UL; j < sizes[(int)t]; j++)
                    {
                        Span<ProbprimeSieveBatch> b = (t == 0 ? table0 : table1).Slice((int)j);
                        ulong r = ProbprimeModU64PreinvInternal(ref n, ref b[0]);
                        for (uint k = b[0].first; k < b[0].last; k++)
                        {
                            if (r % (ulong)_qlapotyAggressivePrimes[(int)k] == 0UL)
                            {
                                return 0;
                            }
                        }
                    }
                }
                return 1;
            }

            private int ProbprimeSieveInternal(ref Ibz n, uint sieve_bound)
            {
                if (IbzBitsize(ref n) > 32 && (sieve_bound == 509U || sieve_bound == 1021U))
                {
                    return ProbprimeSieveFastInternal(ref n, sieve_bound);
                }
                ulong max_product = ulong.MaxValue;
                ulong count = (ulong)Unsafe.SizeOf<Buffer171<uint>>() / 4UL;
                ulong i = 0UL;
                while (i < count && _qlapotyAggressivePrimes[(int)i] <= sieve_bound)
                {
                    ulong product = 1UL;
                    ulong j = i;
                    while (j < count && _qlapotyAggressivePrimes[(int)j] <= sieve_bound)
                    {
                        ulong q = (ulong)_qlapotyAggressivePrimes[(int)j];
                        if (product > max_product / q)
                        {
                            break;
                        }
                        product *= q;
                        j++;
                    }
                    ulong r = QlapotyModDigit(ref n, product);
                    for (ulong k = i; k < j; k++)
                    {
                        uint q2 = _qlapotyAggressivePrimes[(int)k];
                        if (r % (ulong)q2 == 0UL)
                        {
                            if (IbzBitsize(ref n) <= 32 && n.limbs[0] == (ulong)q2)
                            {
                                continue;
                            }
                            return 0;
                        }
                    }
                    i = j;
                }
                return 1;
            }

            private int ProbprimeStrongLucasInternal(ref Ibz n, ref ProbprimeCtx ctx)
            {
                Span<ulong> U2Buffer = stackalloc ulong[32];
                Span<ulong> oldUBuffer = stackalloc ulong[32];
                Span<ulong> sumBuffer = stackalloc ulong[32];
                Span<ulong> termBuffer = stackalloc ulong[32];
                Span<ulong> vnewBuffer = stackalloc ulong[32];
                Span<ulong> qnewBuffer = stackalloc ulong[32];
                if (ProbprimePerfectSquareInternal(ref n) != 0)
                {
                    return 0;
                }
                ulong Dabs = 5UL;
                long Q = 0L;
                for (; ; )
                {
                    ulong r = QlapotyModDigit(ref n, Dabs);
                    if (r == 0UL)
                    {
                        return 0;
                    }
                    int j = ProbprimeJacobiU64Internal(r, Dabs);
                    if (j == 0)
                    {
                        return 0;
                    }
                    if (j == -1)
                    {
                        Q = (Dabs & (ulong)2U) != 0 ? (long)(Dabs >> 2) + 1L : -(long)(Dabs >> 2);
                        break;
                    }
                    Dabs += 2UL;
                    if (Dabs > (ulong)0xf4241U)
                    {
                        return 0;
                    }
                }
                Ibz np1 = default;
                Ibz d = default;
                IbzAdd(ref np1, ref n, ref _ibzConstOne);
                int s = IbzTwoAdic(ref np1);
                IbzDiv2exp(new Span<Ibz>(ref d), ref np1, (uint)s);
                Span<ulong> U = stackalloc ulong[32];
                U.Clear();
                Span<ulong> V = stackalloc ulong[32];
                V.Clear();
                Span<ulong> Qk = stackalloc ulong[32];
                Qk.Clear();
                Span<ulong> Qmont = stackalloc ulong[32];
                Qmont.Clear();
                Span<ulong> zero = stackalloc ulong[32];
                zero.Clear();
                ModqxModcpy((Span<ulong>)ctx.one, U, ctx.numwords);
                ModqxModcpy((Span<ulong>)ctx.one, V, ctx.numwords);
                ProbprimeScaleSmallInternal((Span<ulong>)ctx.one, Q, Qk, ref ctx);
                ModqxModcpy(Qk, Qmont, ctx.numwords);
                int nb = IbzBitsize(ref d);
                for (int pos = nb - 2; pos >= 0; pos--)
                {
                    Span<ulong> U2 = U2Buffer;
                    U2.Clear();
                    ModqxModmul(U, V, U2, (Span<ulong>)ctx.n, ctx.ndash, ctx.numwords);
                    ProbprimeLucasDoubleInternal(V, Qk, ref ctx);
                    ModqxModcpy(U2, U, ctx.numwords);
                    if (IbzBitAt(ref d, pos) != 0)
                    {
                        Span<ulong> oldU = oldUBuffer;
                        oldU.Clear();
                        Span<ulong> sum = sumBuffer;
                        sum.Clear();
                        Span<ulong> term = termBuffer;
                        term.Clear();
                        Span<ulong> vnew = vnewBuffer;
                        vnew.Clear();
                        Span<ulong> qnew = qnewBuffer;
                        qnew.Clear();
                        ModqxModcpy(U, oldU, ctx.numwords);
                        ModqxModadd(U, V, sum, (Span<ulong>)ctx.two_n, ctx.numwords);
                        ModqxModcpy(sum, U, ctx.numwords);
                        ProbprimeHalfModInternal(U, ref ctx);
                        ProbprimeScaleSmallInternal(oldU, (long)(-2) * Q, term, ref ctx);
                        ModqxModadd(U, term, vnew, (Span<ulong>)ctx.two_n, ctx.numwords);
                        ModqxModcpy(vnew, V, ctx.numwords);
                        ModqxModmul(Qk, Qmont, qnew, (Span<ulong>)ctx.n, ctx.ndash, ctx.numwords);
                        ModqxModcpy(qnew, Qk, ctx.numwords);
                    }
                }
                if (ProbprimeMontEqualInternal(U, zero, ref ctx) != 0)
                {
                    return 1;
                }
                for (int r2 = 0; r2 < s; r2++)
                {
                    if (ProbprimeMontEqualInternal(V, zero, ref ctx) != 0)
                    {
                        return 1;
                    }
                    if (r2 + 1 < s)
                    {
                        ProbprimeLucasDoubleInternal(V, Qk, ref ctx);
                    }
                }
                return 0;
            }

            private void PropagateBit(scoped Span<ulong> a, int i)
            {
                ulong v = 1UL << i;
                a[0] = (a[0] & v - 1UL) - (a[0] & v);
            }

            private uint QlapotyFindJacobiMinusOne(ref Ibz n)
            {
                for (ulong i = 0UL; i < (ulong)Unsafe.SizeOf<Buffer34<uint>>() / 4UL; i++)
                {
                    uint a = _qlapotyJacobiBases[(int)i];
                    if (a == 2U)
                    {
                        if ((n.limbs[0] & 7UL) == 5UL)
                        {
                            return 2U;
                        }
                        continue;
                    }
                    uint r = (uint)QlapotyModDigit(ref n, (ulong)a);
                    if (r == 0U)
                    {
                        continue;
                    }
                    uint e = a - 1U >> 1;
                    ulong @base = (ulong)r;
                    ulong acc = 1UL;
                    while (e != 0U)
                    {
                        if ((e & 1U) != 0)
                        {
                            acc = acc * @base % (ulong)a;
                        }
                        @base = @base * @base % (ulong)a;
                        e >>= 1;
                    }
                    if (acc == (ulong)(a - 1U))
                    {
                        return a;
                    }
                }
                return 0U;
            }

            private ulong QlapotyModDigit(ref Ibz n, ulong m)
            {
                int nlimbs = (n.bitlen + 63) / (int)64UL;
                ulong r = 0UL;
                for (int i = nlimbs - 1; i >= 0; i--)
                {
                    UInt128 x = ((UInt128)r << (int)64UL) + (UInt128)n.limbs[i];
                    r = (ulong)(x % (UInt128)m);
                }
                return r;
            }

            private void IbzAbs(ref Ibz abs, ref Ibz a)
            {
                IbzCneg(ref abs, new Span<Ibz>(ref a), ~(ulong)IbzIsPositive(new Span<Ibz>(ref a)));
            }

            private void IbzAdd(ref Ibz sum, ref Ibz a, ref Ibz b)
            {
                int la = (a.bitlen + 63) / (int)64UL;
                int lb = (b.bitlen + 63) / (int)64UL;
                ulong a_hi = ~(ulong)IbzIsPositive(new Span<Ibz>(ref a));
                ulong b_hi = ~(ulong)IbzIsPositive(new Span<Ibz>(ref b));
                int n = IntMax(a.bitlen, b.bitlen) + 1;
                n = IntMin(n, 1920);
                sum.bitlen = n;
                uint carry = 0U;
                for (int i = 0; i < (n + 63) / (int)64UL; i++)
                {
                    ulong a_limb = i < la ? a.limbs[i] : a_hi;
                    ulong b_limb = i < lb ? b.limbs[i] : b_hi;
                    {
                        ulong addcTmp = a_limb + (ulong)carry;
                        sum.limbs[i] = b_limb + addcTmp;
                        carry = (uint)((addcTmp < (ulong)carry ? 1 : 0) | (sum.limbs[i] < addcTmp ? 1 : 0));
                    }
                }
            }

            private void IbzAddAndSetBound(ref Ibz sum, ref Ibz a, ref Ibz b, int result_bound)
            {
                IbzAdd(ref sum, ref a, ref b);
                IbzSetBoundCt(ref sum, result_bound);
            }

            private int IbzBitsize(ref Ibz a)
            {
                int n = (a.bitlen + 63) / (int)64UL;
                int i = default;
                ulong sign = 0UL - (a.limbs[n - 1] >> 63);
                for (i = n - 1; i >= 0; --i)
                {
                    if (a.limbs[i] != sign)
                    {
                        break;
                    }
                }
                if (i < 0)
                {
                    return (int)(0UL - sign);
                }
                int l = i * (int)64UL;
                ulong d = a.limbs[i] ^ sign;
                if (sign != 0)
                {
                    int carry = 1;
                    for (int j = i - 1; j >= 0; --j)
                    {
                        if (a.limbs[j] != 0)
                        {
                            carry = 0;
                            break;
                        }
                    }
                    d += (ulong)carry;
                }
                if (d == 0)
                {
                    return l + (int)64UL + 1;
                }
                while (d != 0)
                {
                    d >>= 1;
                    ++l;
                }
                return l;
            }

            private int IbzBitsizeCt(ref Ibz a)
            {
                int nwords = (a.bitlen + 63) / (int)64UL;
                if (nwords == 0)
                {
                    return 0;
                }
                Ibz abs_a = default;
                IbzCneg(ref abs_a, new Span<Ibz>(ref a), ~(ulong)IbzIsPositive(new Span<Ibz>(ref a)));
                ulong top_word = 0UL;
                int top_idx = 0;
                uint found = 0U;
                for (int i = nwords - 1; i >= 0; i--)
                {
                    ulong w = abs_a.limbs[i];
                    uint nz = CtIsDigitNonzero(w);
                    ulong take = CtBarrierDigit(0UL - (ulong)(nz & 1U - found));
                    top_word = top_word & ~take | w & take;
                    top_idx = (int)((ulong)top_idx & ~take | (ulong)i & take);
                    found |= nz;
                }
                return top_idx * (int)64UL + (int)CtLimbBitLength(top_word);
            }

            private int IbzCmp(scoped Span<Ibz> a, ref Ibz b)
            {
                int la = (a[0].bitlen + 63) / (int)64UL;
                int lb = (b.bitlen + 63) / (int)64UL;
                ulong a_hi = 0UL - (a[0].limbs[la - 1] >> 63);
                ulong b_hi = 0UL - (b.limbs[lb - 1] >> 63);
                if ((a_hi == 0) && b_hi != 0)
                {
                    return +1;
                }
                if (a_hi != 0 && (b_hi == 0))
                {
                    return -1;
                }
                for (int i = IntMax(la, lb) - 1; i >= 0; --i)
                {
                    ulong a_limb = i < la ? a[0].limbs[i] : a_hi;
                    ulong b_limb = i < lb ? b.limbs[i] : b_hi;
                    if (a_limb > b_limb)
                    {
                        return +1;
                    }
                    if (a_limb < b_limb)
                    {
                        return -1;
                    }
                }
                return 0;
            }

            private void IbzCneg(ref Ibz @out, scoped Span<Ibz> a, ulong mask)
            {
                int n = (a[0].bitlen + 63) / (int)64UL;
                UInt128 carry = (UInt128)(mask & 1UL);
                for (int i = 0; i < n; i++)
                {
                    UInt128 t = (UInt128)(a[0].limbs[i] ^ mask) + carry;
                    @out.limbs[i] = (ulong)t;
                    carry = t >> (int)64UL;
                }
                @out.bitlen = a[0].bitlen;
            }

            private void IbzCopy(scoped Span<Ibz> target, ref Ibz source)
            {
                MemoryMarshal.AsBytes((Span<ulong>)source.limbs).Slice(0,
                    (int)((ulong)((source.bitlen + 63) / (int)64UL) * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)target[0].limbs));
                target[0].bitlen = source.bitlen;
            }

            private void IbzCopyBits(ref Ibz target, scoped Span<ulong> source, int bitlen)
            {
                int n = (bitlen + 63) / (int)64UL;
                MemoryMarshal.AsBytes(source).Slice(0, (int)((ulong)n * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)target.limbs));
                target.bitlen = bitlen + 1;
                int n1 = (target.bitlen + 63) / (int)64UL;
                if (n1 > n)
                {
                    target.limbs[n1 - 1] = 0UL;
                }
                else
                {
                    int j = bitlen - (int)64UL * (n1 - 1);
                    target.limbs[n1 - 1] &= (1UL << j) - 1UL;
                }
            }

            private void IbzCopyDigits(ref Ibz target, scoped Span<ulong> source, int numwords)
            {
                IbzCopyBits(ref target, source, numwords * (int)64UL);
            }

            private void IbzCrt(ref Ibz x, ref Ibz a1, ref Ibz a2, ref Ibz m1, ref Ibz m2)
            {
                Ibz u = default;
                int ok = IbzInvmod(ref u, ref m1, ref m2);
                Ibz diff_a = default;
                Ibz prod = default;
                Ibz r = default;
                IbzSub(ref diff_a, ref a2, ref a1);
                IbzMul(ref prod, ref diff_a, ref u);
                IbzMod(ref r, ref prod, ref m2);
                Ibz x0 = default;
                IbzMul(ref prod, ref m1, ref r);
                IbzAdd(ref x0, ref a1, ref prod);
                IbzMul(ref prod, ref m1, ref m2);
                IbzMod(ref x, ref x0, ref prod);
            }

            private void IbzCswap(ref Ibz a, ref Ibz b, ulong cond)
            {
                ulong t = default;
                for (int i = 0; i < 30; i++)
                {
                    t = cond & (a.limbs[i] ^ b.limbs[i]);
                    a.limbs[i] ^= t;
                    b.limbs[i] ^= t;
                }
                int t1 = (int)cond & (a.bitlen ^ b.bitlen);
                a.bitlen ^= t1;
                b.bitlen ^= t1;
            }

            private void IbzCtFpRecip(ref Ibz W, scoped Span<int> s_out, ref Ibz D, int P, int nrounds)
            {
                int s = IbzBitsizeCt(ref D);
                s_out[0] = s;
                int shift = P - s;
                int max_shift = P > IbzGetBound(ref D) ? P : IbzGetBound(ref D);
                int WBITS = P + 4;
                Ibz Dn = default;
                IbzCtShift(ref Dn, ref D, shift, max_shift, WBITS);
                ulong top64 = IbzExtractU64(ref Dn, P - 64);
                ulong q64 = CtDiv128By64(0x7fffffffffffffffUL, 0xffffffffffffffffUL, top64);
                Ibz w = default;
                Span<ulong> buf = stackalloc ulong[30];
                buf.Clear();
                for (int j = 0; j * (int)64UL < 64; j++)
                {
                    buf[j] = q64 >> j * (int)64UL;
                }
                IbzCopyDigits(ref w, buf, 1);
                IbzCtShl(ref w, ref w, P - 63, P - 63, WBITS);
                Ibz two_scaled = default;
                IbzSet(ref two_scaled, 1L, 2);
                IbzMul2exp(ref two_scaled, ref two_scaled, (uint)(P + 1));
                IbzSetBoundCt(ref two_scaled, WBITS + 2);
                for (int i = 0; i < nrounds; i++)
                {
                    Ibz t = default;
                    Ibz u = default;
                    IbzCtHighmulP(ref t, ref Dn, ref w, P, WBITS);
                    IbzSetBoundCt(ref t, WBITS + 2);
                    IbzSub(ref u, ref two_scaled, ref t);
                    IbzCtHighmulP(ref w, ref w, ref u, P, WBITS);
                }
                IbzCopy(new Span<Ibz>(ref W), ref w);
                IbzSetBoundCt(ref W, WBITS);
            }

            private void IbzCtHighmulP(ref Ibz res, ref Ibz a, ref Ibz b, int P, int out_bitlen)
            {
                Span<ulong> signed_buf = stackalloc ulong[61];
                signed_buf.Clear();
                int nwords = MpWideSignedMul(signed_buf, ref a, ref b);
                Span<ulong> shifted = stackalloc ulong[61];
                shifted.Clear();
                MpAshrBits(shifted, signed_buf, nwords, P);
                MpWideToIbzBound(ref res, shifted, out_bitlen);
            }

            private void IbzCtHighmulS(ref Ibz res, ref Ibz a, ref Ibz b, int shift, int max_shift, int out_bitlen)
            {
                Span<ulong> t = stackalloc ulong[61];
                t.Clear();
                int nwords = MpWideSignedMul(t, ref a, ref b);
                Span<ulong> scratch = stackalloc ulong[61];
                scratch.Clear();
                MpShiftCt(t, scratch, nwords, shift, max_shift);
                MpWideToIbzBound(ref res, t, out_bitlen);
            }

            private ulong IbzCtLtMask(ref Ibz a, ref Ibz b)
            {
                int La = (a.bitlen + 63) / (int)64UL;
                int Lb = (b.bitlen + 63) / (int)64UL;
                int n = La > Lb ? La : Lb;
                ulong sa = La > 0 ? 0UL - (a.limbs[La - 1] >> 63) : 0UL;
                ulong sb = Lb > 0 ? 0UL - (b.limbs[Lb - 1] >> 63) : 0UL;
                uint borrow = 0U;
                ulong top = 0UL;
                for (int i = 0; i <= n; i++)
                {
                    ulong x = i < La ? a.limbs[i] : sa;
                    ulong y = i < Lb ? b.limbs[i] : sb;
                    {
                        ulong subcTmp = x - y;
                        uint subcBorrow = (uint)(x < y ? 1 : 0) | borrow & (uint)((subcTmp == 0) ? 1 : 0);
                        top = subcTmp - (ulong)borrow;
                        borrow = subcBorrow;
                    }
                }
                return 0UL - (top >> 63);
            }

            private ulong IbzCtNonzeroMask(ref Ibz a)
            {
                ulong acc = 0UL;
                for (int i = 0; i < (a.bitlen + 63) / (int)64UL; i++)
                {
                    acc |= a.limbs[i];
                }
                return CtBarrierDigit(0UL - (ulong)CtIsDigitNonzero(acc));
            }

            private void IbzCtRoundShiftLimb(ref Ibz q, ref Ibz x, int P, int out_bitlen)
            {
                int p_limb = P / (int)64UL;
                int nq = out_bitlen / (int)64UL;
                Ibz xw = default;
                IbzCopy(new Span<Ibz>(ref xw), ref x);
                IbzSetBoundCt(ref xw, (p_limb + nq) * (int)64UL);
                ulong round_bit = 0UL;
                if (p_limb > 0)
                {
                    round_bit = xw.limbs[p_limb - 1] >> 63 & 1UL;
                }
                Ibz res = default;
                uint carry = (uint)round_bit;
                for (int i = 0; i < nq; i++)
                {
                    {
                        ulong addcTmp = xw.limbs[p_limb + i] + (ulong)carry;
                        res.limbs[i] = 0UL + addcTmp;
                        carry = (uint)((addcTmp < (ulong)carry ? 1 : 0) | (res.limbs[i] < addcTmp ? 1 : 0));
                    }
                }
                res.bitlen = out_bitlen;
                IbzCopy(new Span<Ibz>(ref q), ref res);
            }

            private void IbzCtShift(ref Ibz res, ref Ibz a, int shift, int max_shift, int out_bitlen)
            {
                int work_bitlen = a.bitlen > out_bitlen ? a.bitlen : out_bitlen;
                int nwords = (work_bitlen + 63) / (int)64UL;
                Ibz t = default;
                IbzCopy(new Span<Ibz>(ref t), ref a);
                IbzSetBoundCt(ref t, work_bitlen);
                Span<ulong> scratch = stackalloc ulong[30];
                scratch.Clear();
                MpShiftCt((Span<ulong>)t.limbs, scratch, nwords, shift, max_shift);
                t.bitlen = (out_bitlen + 63) / (int)64UL * (int)64UL;
                IbzSetBoundCt(ref t, out_bitlen);
                IbzCopy(new Span<Ibz>(ref res), ref t);
            }

            private void IbzCtShl(ref Ibz res, ref Ibz a, int shift, int max_shift, int out_bitlen)
            {
                int work_bitlen = a.bitlen > out_bitlen ? a.bitlen : out_bitlen;
                int nwords = (work_bitlen + 63) / (int)64UL;
                IbzCopy(new Span<Ibz>(ref res), ref a);
                IbzSetBoundCt(ref res, work_bitlen);
                MpShlCt((Span<ulong>)res.limbs, nwords, shift, max_shift);
                res.bitlen = (out_bitlen + 63) / (int)64UL * (int)64UL;
                IbzSetBoundCt(ref res, out_bitlen);
            }

            private void IbzDiv(ref Ibz quotient, ref Ibz remainder, ref Ibz a, ref Ibz b)
            {
                int n = IntMax(a.bitlen, b.bitlen);
                int L = (n + 63) / (int)64UL;
                ulong a_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref a));
                ulong b_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref b));
                Ibz abs_a = default;
                Ibz abs_b = default;
                IbzCneg(ref abs_a, new Span<Ibz>(ref a), a_neg);
                IbzCneg(ref abs_b, new Span<Ibz>(ref b), b_neg);
                int ulen = L;
                while (ulen > 1 && abs_a.limbs[ulen - 1] == 0UL)
                {
                    ulen--;
                }
                int vlen = L;
                while (vlen > 1 && abs_b.limbs[vlen - 1] == 0UL)
                {
                    vlen--;
                }
                MemoryMarshal.AsBytes((Span<ulong>)quotient.limbs).Slice(0, (int)((ulong)L * 8UL)).Clear();
                MemoryMarshal.AsBytes((Span<ulong>)remainder.limbs).Slice(0, (int)((ulong)L * 8UL)).Clear();
                int a_lt_b = ulen < vlen ? 1 : 0;
                if ((a_lt_b == 0) && ulen == vlen)
                {
                    for (int i = ulen - 1; i >= 0; i--)
                    {
                        if (abs_a.limbs[i] != abs_b.limbs[i])
                        {
                            a_lt_b = abs_a.limbs[i] < abs_b.limbs[i] ? 1 : 0;
                            break;
                        }
                    }
                }
                if (a_lt_b != 0)
                {
                    MemoryMarshal.AsBytes((Span<ulong>)abs_a.limbs).Slice(0,
                        (int)((ulong)ulen * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)remainder.limbs));
                }
                else
                {
                    if (!(vlen % 2 == 0 && vlen >= 2))
                    {
                        MpDivmodSchoolbook((Span<ulong>)quotient.limbs, (Span<ulong>)remainder.limbs, (Span<ulong>)abs_a.limbs, ulen,
                            (Span<ulong>)abs_b.limbs, vlen);
                    }
                    else
                    {
                        int qbuf_len = MpDivQlen(ulen, vlen);
                        Span<ulong> qbuf = stackalloc ulong[(int)qbuf_len];
                        qbuf.Clear();
                        Span<ulong> rbuf = stackalloc ulong[(int)vlen];
                        rbuf.Clear();
                        MpDivUnsigned(qbuf, rbuf, (Span<ulong>)abs_a.limbs, ulen, (Span<ulong>)abs_b.limbs, vlen);
                        int qcopy = IntMin(qbuf_len, L);
                        MemoryMarshal.AsBytes(qbuf).Slice(0, (int)((ulong)qcopy * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)quotient.limbs));
                        MemoryMarshal.AsBytes(rbuf).Slice(0, (int)((ulong)vlen * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)remainder.limbs));
                    }
                }
                quotient.bitlen = a.bitlen;
                remainder.bitlen = b.bitlen;
                if (a_neg != b_neg)
                {
                    IbzNeg(ref quotient, ref quotient);
                }
                if (a_neg != 0)
                {
                    IbzNeg(ref remainder, ref remainder);
                }
            }

            private void IbzDiv2exp(scoped Span<Ibz> quotient, ref Ibz a, uint exp)
            {
                IbzCopy(quotient, ref a);
                if (exp == 0)
                {
                    return;
                }
                int iexp = IntMin((int)exp, 1920);
                MultipleMpShiftr((Span<ulong>)quotient[0].limbs, (uint)iexp, (uint)((a.bitlen + 63) / (int)64UL));
                quotient[0].bitlen = iexp < a.bitlen ? a.bitlen - iexp : 1;
            }

            private int IbzDivides(ref Ibz a, ref Ibz b)
            {
                Ibz r = default;
                IbzMod(ref r, ref a, ref b);
                return IbzIsZero(new Span<Ibz>(ref r));
            }

            private long IbzExtractI64(ref Ibz a, int offset)
            {
                long s = default;
                ulong u = IbzExtractU64(ref a, offset);
                u &= (1UL << 63) - 1UL;
                s = 1L - 2L * (long)(IbzIsPositive(new Span<Ibz>(ref a)) + 1);
                return s * (long)u;
            }

            private ulong IbzExtractU64(ref Ibz a, int offset)
            {
                Ibz abs_a = default;
                IbzCneg(ref abs_a, new Span<Ibz>(ref a), ~(ulong)IbzIsPositive(new Span<Ibz>(ref a)));
                int n = (abs_a.bitlen + 63) / (int)64UL;
                int nlimbs64 = 1;
                int word_off = offset >> 6;
                int bit_off = offset & 63;
                Span<ulong> w = stackalloc ulong[2];
                w.Clear();
                for (int j = 0; j <= nlimbs64; j++)
                {
                    ulong acc = 0UL;
                    for (int idx = 0; idx < n; idx++)
                    {
                        ulong hit = CtBarrierDigit(0UL - (ulong)CtIsDigitZero((ulong)(idx ^ word_off + j)));
                        acc |= abs_a.limbs[idx] & hit;
                    }
                    w[j] = acc;
                }
                ulong ret = 0UL;
                for (int j2 = 0; j2 < nlimbs64; j2++)
                {
                    ulong merged = w[j2] >> bit_off | w[j2 + 1] << 1 << 63 - bit_off;
                    ret |= merged << j2 * (int)64UL;
                }
                return ret;
            }

            private void IbzGcd(ref Ibz gcd, ref Ibz a, scoped Span<Ibz> b)
            {
                Span<ulong> qbufBuffer = stackalloc ulong[64];
                Span<ulong> rbufBuffer = stackalloc ulong[64];
                Span<ulong> new_uBuffer = stackalloc ulong[64];
                Span<ulong> new_vBuffer = stackalloc ulong[64];
                if (IbzIsZero(new Span<Ibz>(ref a)) != 0 && IbzIsZero(b) != 0)
                {
                    IbzSet(ref gcd, 0L, 0);
                    return;
                }
                int n = IntMax(a.bitlen, b[0].bitlen);
                int L = (n + 63) / (int)64UL;
                ulong a_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref a));
                ulong b_neg = ~(ulong)IbzIsPositive(b);
                Ibz abs_a = default;
                Ibz abs_b = default;
                IbzCneg(ref abs_a, new Span<Ibz>(ref a), a_neg);
                IbzCneg(ref abs_b, b, b_neg);
                Span<ulong> u = stackalloc ulong[(int)L];
                u.Clear();
                Span<ulong> v = stackalloc ulong[(int)L];
                v.Clear();
                if (MpCompare((Span<ulong>)abs_a.limbs, (Span<ulong>)abs_b.limbs, (uint)L) >= 0)
                {
                    MemoryMarshal.AsBytes((Span<ulong>)abs_a.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(u));
                    MemoryMarshal.AsBytes((Span<ulong>)abs_b.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(v));
                }
                else
                {
                    MemoryMarshal.AsBytes((Span<ulong>)abs_b.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(u));
                    MemoryMarshal.AsBytes((Span<ulong>)abs_a.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(v));
                }
                int ulen = L;
                while (ulen > 1 && u[ulen - 1] == 0UL)
                {
                    ulen--;
                }
                int vlen = L;
                while (vlen > 1 && v[vlen - 1] == 0UL)
                {
                    vlen--;
                }
                while (true)
                {
                    if (v[vlen - 1] == 0UL)
                    {
                        break;
                    }
                    long A = default;
                    long B = default;
                    long C = default;
                    long D = default;
                    int steps = default;
                    if (ulen - vlen >= 2)
                    {
                        steps = 0;
                    }
                    else
                    {
                        int has_lo = ulen >= 2 ? 1 : 0;
                        UInt128 x = (UInt128)u[ulen - 1] << (int)64UL | (has_lo != 0 ? (UInt128)u[ulen - 2] : (UInt128)0);
                        UInt128 y = (UInt128)v[ulen - 1] << (int)64UL | (has_lo != 0 ? (UInt128)v[ulen - 2] : (UInt128)0);
                        steps = MpLehmerInner(x, y, new Span<long>(ref A), new Span<long>(ref B), new Span<long>(ref C), new Span<long>(ref D));
                    }
                    if (steps == 0)
                    {
                        int qbuf_len = MpDivQlen(ulen, vlen);
                        Span<ulong> qbuf = qbufBuffer[..qbuf_len];
                        qbuf.Clear();
                        Span<ulong> rbuf = rbufBuffer[..vlen];
                        rbuf.Clear();
                        MpDivUnsigned(qbuf, rbuf, u, ulen, v, vlen);
                        MemoryMarshal.AsBytes(v).Slice(0, (int)((ulong)vlen * 8UL)).CopyTo(MemoryMarshal.AsBytes(u));
                        MemoryMarshal.AsBytes(u.Slice(vlen)).Slice(0, (int)((ulong)(L - vlen) * 8UL)).Clear();
                        MemoryMarshal.AsBytes(rbuf).Slice(0, (int)((ulong)vlen * 8UL)).CopyTo(MemoryMarshal.AsBytes(v));
                        MemoryMarshal.AsBytes(v.Slice(vlen)).Slice(0, (int)((ulong)(L - vlen) * 8UL)).Clear();
                    }
                    else
                    {
                        int reslen = (ulen > vlen ? ulen : vlen) + 2;
                        Span<ulong> new_u = new_uBuffer[..reslen];
                        new_u.Clear();
                        Span<ulong> new_v = new_vBuffer[..reslen];
                        new_v.Clear();
                        MpLehmerCombine(new_u, reslen, A, u, ulen, B, v, vlen);
                        MpLehmerCombine(new_v, reslen, C, u, ulen, D, v, vlen);
                        MemoryMarshal.AsBytes(u).Slice(0, (int)((ulong)L * 8UL)).Clear();
                        MemoryMarshal.AsBytes(v).Slice(0, (int)((ulong)L * 8UL)).Clear();
                        int ccount = reslen < L ? reslen : L;
                        MemoryMarshal.AsBytes(new_u).Slice(0, (int)((ulong)ccount * 8UL)).CopyTo(MemoryMarshal.AsBytes(u));
                        MemoryMarshal.AsBytes(new_v).Slice(0, (int)((ulong)ccount * 8UL)).CopyTo(MemoryMarshal.AsBytes(v));
                    }
                    ulen = L;
                    while (ulen > 1 && u[ulen - 1] == 0UL)
                    {
                        ulen--;
                    }
                    vlen = L;
                    while (vlen > 1 && v[vlen - 1] == 0UL)
                    {
                        vlen--;
                    }
                }
                gcd.bitlen = n;
                MemoryMarshal.AsBytes(u).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)gcd.limbs));
            }

            private int IbzGet(ref Ibz i)
            {
                return (int)(i.limbs[0] & (ulong)0xffffffffU);
            }

            private int IbzGetBound(ref Ibz x)
            {
                return x.bitlen;
            }

            private void IbzInit(ref Ibz x)
            {
                IbzSet(ref x, 0L, 0);
            }

            private int IbzInvmat(ref Ibz r1, ref Ibz r2, ref Ibz s1, ref Ibz s2, int e)
            {
                Ibz a = default;
                Ibz b = default;
                Ibz c = default;
                Ibz d = default;
                IbzCopy(new Span<Ibz>(ref a), ref r1);
                IbzCopy(new Span<Ibz>(ref b), ref r2);
                IbzCopy(new Span<Ibz>(ref c), ref s1);
                IbzCopy(new Span<Ibz>(ref d), ref s2);
                if (a.bitlen > e + 1)
                {
                    a.bitlen = e + 1;
                }
                if (b.bitlen > e + 1)
                {
                    b.bitlen = e + 1;
                }
                if (c.bitlen > e + 1)
                {
                    c.bitlen = e + 1;
                }
                if (d.bitlen > e + 1)
                {
                    d.bitlen = e + 1;
                }
                Ibz det = default;
                Ibz tmp = default;
                IbzMul(ref det, ref a, ref d);
                IbzMul(ref tmp, ref b, ref c);
                IbzSub(ref det, ref det, ref tmp);
                int exists = IbzIsOdd(ref det);
                IbzInvmod2e(ref det, ref det, e);
                Ibz neg = default;
                IbzMul(ref tmp, ref d, ref det);
                IbzMod2exp(ref r1, ref tmp, (uint)e);
                IbzNeg(ref neg, ref b);
                IbzMul(ref tmp, ref neg, ref det);
                IbzMod2exp(ref r2, ref tmp, (uint)e);
                IbzNeg(ref neg, ref c);
                IbzMul(ref tmp, ref neg, ref det);
                IbzMod2exp(ref s1, ref tmp, (uint)e);
                IbzMul(ref tmp, ref a, ref det);
                IbzMod2exp(ref s2, ref tmp, (uint)e);
                return exists;
            }

            private int IbzInvmod(ref Ibz inv, ref Ibz a, ref Ibz mod)
            {
                Span<ulong> qbufBuffer = stackalloc ulong[64];
                Span<ulong> rbufBuffer = stackalloc ulong[64];
                Span<ulong> new_uBuffer = stackalloc ulong[64];
                Span<ulong> new_vBuffer = stackalloc ulong[64];
                int n = IntMax(a.bitlen, mod.bitlen);
                int L = (n + 63) / (int)64UL;
                ulong a_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref a));
                Ibz abs_a = default;
                Ibz abs_mod = default;
                IbzCneg(ref abs_a, new Span<Ibz>(ref a), a_neg);
                IbzCopy(new Span<Ibz>(ref abs_mod), ref mod);
                Span<ulong> u = stackalloc ulong[(int)L];
                u.Clear();
                Span<ulong> v = stackalloc ulong[(int)L];
                v.Clear();
                Ibz cu = default;
                Ibz cv = default;
                if (MpCompare((Span<ulong>)abs_a.limbs, (Span<ulong>)abs_mod.limbs, (uint)L) >= 0)
                {
                    MemoryMarshal.AsBytes((Span<ulong>)abs_a.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(u));
                    MemoryMarshal.AsBytes((Span<ulong>)abs_mod.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(v));
                    IbzSet(ref cu, 1L, 2);
                    IbzSet(ref cv, 0L, 2);
                }
                else
                {
                    MemoryMarshal.AsBytes((Span<ulong>)abs_mod.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(u));
                    MemoryMarshal.AsBytes((Span<ulong>)abs_a.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(v));
                    IbzSet(ref cu, 0L, 2);
                    IbzSet(ref cv, 1L, 2);
                }
                int ulen = L;
                while (ulen > 1 && u[ulen - 1] == 0UL)
                {
                    ulen--;
                }
                int vlen = L;
                while (vlen > 1 && v[vlen - 1] == 0UL)
                {
                    vlen--;
                }
                while (true)
                {
                    if (v[vlen - 1] == 0UL)
                    {
                        break;
                    }
                    long A = default;
                    long B = default;
                    long C = default;
                    long D = default;
                    int steps = default;
                    if (ulen - vlen >= 2)
                    {
                        steps = 0;
                    }
                    else
                    {
                        int has_lo = ulen >= 2 ? 1 : 0;
                        UInt128 x = (UInt128)u[ulen - 1] << (int)64UL | (has_lo != 0 ? (UInt128)u[ulen - 2] : (UInt128)0);
                        UInt128 y = (UInt128)v[ulen - 1] << (int)64UL | (has_lo != 0 ? (UInt128)v[ulen - 2] : (UInt128)0);
                        steps = MpLehmerInner(x, y, new Span<long>(ref A), new Span<long>(ref B), new Span<long>(ref C), new Span<long>(ref D));
                    }
                    if (steps == 0)
                    {
                        int qbuf_len = MpDivQlen(ulen, vlen);
                        Span<ulong> qbuf = qbufBuffer[..qbuf_len];
                        qbuf.Clear();
                        Span<ulong> rbuf = rbufBuffer[..vlen];
                        rbuf.Clear();
                        MpDivUnsigned(qbuf, rbuf, u, ulen, v, vlen);
                        int qlen = qbuf_len;
                        while (qlen > 1 && qbuf[qlen - 1] == 0UL)
                        {
                            qlen--;
                        }
                        Ibz qz = default;
                        Ibz q_cv = default;
                        Ibz new_cv = default;
                        IbzCopyDigits(ref qz, qbuf, qlen);
                        IbzMul(ref q_cv, ref qz, ref cv);
                        IbzSub(ref new_cv, ref cu, ref q_cv);
                        IbzCopy(new Span<Ibz>(ref cu), ref cv);
                        IbzCopy(new Span<Ibz>(ref cv), ref new_cv);
                        MemoryMarshal.AsBytes(v).Slice(0, (int)((ulong)vlen * 8UL)).CopyTo(MemoryMarshal.AsBytes(u));
                        MemoryMarshal.AsBytes(u.Slice(vlen)).Slice(0, (int)((ulong)(L - vlen) * 8UL)).Clear();
                        MemoryMarshal.AsBytes(rbuf).Slice(0, (int)((ulong)vlen * 8UL)).CopyTo(MemoryMarshal.AsBytes(v));
                        MemoryMarshal.AsBytes(v.Slice(vlen)).Slice(0, (int)((ulong)(L - vlen) * 8UL)).Clear();
                    }
                    else
                    {
                        int reslen = (ulen > vlen ? ulen : vlen) + 2;
                        Span<ulong> new_u = new_uBuffer[..reslen];
                        new_u.Clear();
                        Span<ulong> new_v = new_vBuffer[..reslen];
                        new_v.Clear();
                        MpLehmerCombine(new_u, reslen, A, u, ulen, B, v, vlen);
                        MpLehmerCombine(new_v, reslen, C, u, ulen, D, v, vlen);
                        Ibz t1 = default;
                        Ibz t2 = default;
                        Ibz new_cu = default;
                        Ibz new_cv2 = default;
                        MpMulSmallSigned(ref t1, A, ref cu);
                        MpMulSmallSigned(ref t2, B, ref cv);
                        IbzAdd(ref new_cu, ref t1, ref t2);
                        MpMulSmallSigned(ref t1, C, ref cu);
                        MpMulSmallSigned(ref t2, D, ref cv);
                        IbzAdd(ref new_cv2, ref t1, ref t2);
                        IbzCopy(new Span<Ibz>(ref cu), ref new_cu);
                        IbzCopy(new Span<Ibz>(ref cv), ref new_cv2);
                        MemoryMarshal.AsBytes(u).Slice(0, (int)((ulong)L * 8UL)).Clear();
                        MemoryMarshal.AsBytes(v).Slice(0, (int)((ulong)L * 8UL)).Clear();
                        int ccount = reslen < L ? reslen : L;
                        MemoryMarshal.AsBytes(new_u).Slice(0, (int)((ulong)ccount * 8UL)).CopyTo(MemoryMarshal.AsBytes(u));
                        MemoryMarshal.AsBytes(new_v).Slice(0, (int)((ulong)ccount * 8UL)).CopyTo(MemoryMarshal.AsBytes(v));
                    }
                    ulen = L;
                    while (ulen > 1 && u[ulen - 1] == 0UL)
                    {
                        ulen--;
                    }
                    vlen = L;
                    while (vlen > 1 && v[vlen - 1] == 0UL)
                    {
                        vlen--;
                    }
                }
                Ibz coeff = default;
                IbzCneg(ref coeff, new Span<Ibz>(ref cu), a_neg);
                IbzMod(ref inv, ref coeff, ref mod);
                return ulen == 1 && u[0] == 1UL ? -1 : 0;
            }

            private int IbzIsEven(ref Ibz x)
            {
                return -(int)(x.limbs[0] & 1UL ^ 1UL);
            }

            private int IbzIsOdd(ref Ibz x)
            {
                return -(int)(x.limbs[0] & 1UL);
            }

            private int IbzIsOne(ref Ibz x)
            {
                if (x.limbs[0] != 1UL)
                {
                    return 0;
                }
                for (int i = 1; i < (x.bitlen + 63) / (int)64UL; ++i)
                {
                    if (x.limbs[i] != 0)
                    {
                        return 0;
                    }
                }
                return -1;
            }

            private int IbzIsPositive(scoped Span<Ibz> x)
            {
                int n = (x[0].bitlen + 63) / (int)64UL;
                return (int)((x[0].limbs[n - 1] >> 63) - 1UL);
            }

            private int IbzIsZero(scoped Span<Ibz> x)
            {
                for (int i = 0; i < (x[0].bitlen + 63) / (int)64UL; ++i)
                {
                    if (x[0].limbs[i] != 0)
                    {
                        return 0;
                    }
                }
                return -1;
            }

            private int IbzLegendre(ref Ibz a, ref Ibz p)
            {
                if (IbzIsZero(new Span<Ibz>(ref a)) != 0)
                {
                    return 0;
                }
                Ibz uu = default;
                Ibz vv = default;
                Span<Ibz> u = new Span<Ibz>(ref uu);
                Span<Ibz> v = new Span<Ibz>(ref vv);
                IbzCopy(u, ref a);
                IbzCopy(v, ref p);
                uint sym = 1U;
                while (IbzIsOne(ref u[0]) == 0)
                {
                    uint u4 = (uint)(u[0].limbs[0] % 4UL);
                    if (u4 == 0U)
                    {
                        IbzDiv2exp(u, ref u[0], 2U);
                        continue;
                    }
                    if (u4 == 2U)
                    {
                        IbzDiv2exp(u, ref u[0], 1U);
                        if (v[0].limbs[0] % 8UL == 3UL || v[0].limbs[0] % 8UL == 5UL)
                        {
                            sym = (uint)((sym == 0) ? 1 : 0);
                        }
                        continue;
                    }
                    if (IbzCmp(u, ref v[0]) >= 0)
                    {
                        IbzSub(ref u[0], ref u[0], ref v[0]);
                        continue;
                    }
                    if (u4 == 3U && v[0].limbs[0] % 4UL == 3UL)
                    {
                        sym = (uint)((sym == 0) ? 1 : 0);
                    }
                    Span<Ibz> w = u;
                    u = v;
                    v = w;
                }
                return sym != 0 ? +1 : -1;
            }

            private void IbzMod(ref Ibz r, ref Ibz a, ref Ibz b)
            {
                int n = IntMax(a.bitlen, b.bitlen);
                int L = (n + 63) / (int)64UL;
                ulong a_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref a));
                ulong b_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref b));
                Ibz abs_a = default;
                Ibz abs_b = default;
                IbzCneg(ref abs_a, new Span<Ibz>(ref a), a_neg);
                IbzCneg(ref abs_b, new Span<Ibz>(ref b), b_neg);
                int ulen = L;
                while (ulen > 1 && abs_a.limbs[ulen - 1] == 0UL)
                {
                    ulen--;
                }
                int vlen = L;
                while (vlen > 1 && abs_b.limbs[vlen - 1] == 0UL)
                {
                    vlen--;
                }
                MemoryMarshal.AsBytes((Span<ulong>)r.limbs).Slice(0, (int)((ulong)L * 8UL)).Clear();
                int a_lt_b = ulen < vlen ? 1 : 0;
                if ((a_lt_b == 0) && ulen == vlen)
                {
                    for (int i = ulen - 1; i >= 0; i--)
                    {
                        if (abs_a.limbs[i] != abs_b.limbs[i])
                        {
                            a_lt_b = abs_a.limbs[i] < abs_b.limbs[i] ? 1 : 0;
                            break;
                        }
                    }
                }
                if (a_lt_b != 0)
                {
                    MemoryMarshal.AsBytes((Span<ulong>)abs_a.limbs).Slice(0,
                        (int)((ulong)ulen * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)r.limbs));
                }
                else
                {
                    if (!(vlen % 2 == 0 && vlen >= 2))
                    {
                        Span<ulong> qscratch = stackalloc ulong[(int)(ulen - vlen + 1)];
                        qscratch.Clear();
                        MpDivmodSchoolbook(qscratch, (Span<ulong>)r.limbs, (Span<ulong>)abs_a.limbs, ulen, (Span<ulong>)abs_b.limbs, vlen);
                    }
                    else
                    {
                        int qbuf_len = MpDivQlen(ulen, vlen);
                        Span<ulong> qbuf = stackalloc ulong[(int)qbuf_len];
                        qbuf.Clear();
                        Span<ulong> rbuf = stackalloc ulong[(int)vlen];
                        rbuf.Clear();
                        MpDivUnsigned(qbuf, rbuf, (Span<ulong>)abs_a.limbs, ulen, (Span<ulong>)abs_b.limbs, vlen);
                        MemoryMarshal.AsBytes(rbuf).Slice(0, (int)((ulong)vlen * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)r.limbs));
                    }
                }
                r.bitlen = b.bitlen;
                if (a_neg != 0)
                {
                    IbzNeg(ref r, ref r);
                }
                if ((IbzIsPositive(new Span<Ibz>(ref r)) == 0))
                {
                    if (b_neg != 0)
                    {
                        IbzSub(ref r, ref r, ref b);
                    }
                    else
                    {
                        IbzAdd(ref r, ref r, ref b);
                    }
                }
            }

            private void IbzMod2exp(ref Ibz r, ref Ibz a, uint exp)
            {
                IbzCopy(new Span<Ibz>(ref r), ref a);
                IbzSetBound(new Span<Ibz>(ref r), (int)exp + 1);
                MpMod2exp((Span<ulong>)r.limbs, exp, (uint)(((int)exp + 1 + 63) / (int)64UL));
            }

            private void IbzMul(ref Ibz prod, ref Ibz a, ref Ibz b)
            {
                ulong m1_is_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref a));
                ulong m2_is_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref b));
                Ibz m1 = default;
                Ibz m2 = default;
                IbzCneg(ref m1, new Span<Ibz>(ref a), m1_is_neg);
                IbzCneg(ref m2, new Span<Ibz>(ref b), m2_is_neg);
                Ibz res = default;
                int n = a.bitlen + b.bitlen - 1;
                n = IntMin(n, 1920);
                res.bitlen = n;
                int n1 = (m1.bitlen + 63) / (int)64UL;
                int n2 = (m2.bitlen + 63) / (int)64UL;
                for (int i = 0; i < n1; i++)
                {
                    ulong carry = 0UL;
                    int n3 = IntMin(n2, 30 - i);
                    for (int j = 0; j < n3; j++)
                    {
                        UInt128 prod_ij = (UInt128)m1.limbs[i] * (UInt128)m2.limbs[j];
                        UInt128 sum = prod_ij + (UInt128)res.limbs[i + j] + (UInt128)carry;
                        res.limbs[i + j] = (ulong)sum;
                        carry = (ulong)(sum >> (int)64UL);
                    }
                    if (i + n2 < 30)
                    {
                        res.limbs[i + n2] = carry;
                    }
                }
                IbzCneg(ref prod, new Span<Ibz>(ref res), m1_is_neg ^ m2_is_neg);
            }

            private void IbzMul2exp(ref Ibz product, ref Ibz a, uint exp)
            {
                IbzCopy(new Span<Ibz>(ref product), ref a);
                if (exp == 0)
                {
                    return;
                }
                int iexp = IntMin((int)exp, 1920);
                int bitlen_out = a.bitlen + iexp;
                bitlen_out = IntMin(bitlen_out, 1920);
                IbzSetBound(new Span<Ibz>(ref product), bitlen_out);
                MultipleMpShiftl((Span<ulong>)product.limbs, (uint)iexp, (uint)((bitlen_out + 63) / (int)64UL));
            }

            private void IbzMulByIntAndSetBound(ref Ibz prod, ref Ibz a, int b, int result_bound)
            {
                ulong xs = 0UL - (ulong)(b < 0 ? 1 : 0);
                ulong xmag = ((ulong)(long)b ^ xs) - xs;
                int La = (a.bitlen + 63) / (int)64UL;
                ulong @as = La > 0 ? 0UL - (a.limbs[La - 1] >> 63) : 0UL;
                IbzCneg(ref prod, new Span<Ibz>(ref a), @as);
                int n = (result_bound + 63) / (int)64UL;
                UInt128 carry = (UInt128)0;
                for (int i = 0; i < n; i++)
                {
                    ulong ai = i < La ? prod.limbs[i] : 0UL;
                    UInt128 t = (UInt128)ai * (UInt128)xmag + carry;
                    prod.limbs[i] = (ulong)t;
                    carry = t >> (int)64UL;
                }
                prod.bitlen = n * (int)64UL;
                IbzCneg(ref prod, new Span<Ibz>(ref prod), @as ^ xs);
                IbzSetBoundCt(ref prod, result_bound);
            }

            private void IbzNeg(ref Ibz neg, ref Ibz a)
            {
                int n = (a.bitlen + 63) / (int)64UL;
                ulong carry = 1UL;
                for (int i = 0; i < n; i++)
                {
                    UInt128 t = (UInt128)~a.limbs[i] + (UInt128)carry;
                    neg.limbs[i] = (ulong)t;
                    carry = (ulong)(t >> (int)64UL);
                }
                neg.bitlen = a.bitlen;
            }

            private int IbzProbabPrime(ref Ibz n, int reps)
            {
                scoped Span<Ibz> arg = new Span<Ibz>(ref n);
                Ibz tight = default;
                if (IbzIsPositive(new Span<Ibz>(ref n)) != 0)
                {
                    int actual_bits = IbzBitsize(ref n);
                    int tight_bound = actual_bits + 1;
                    if (tight_bound < n.bitlen)
                    {
                        IbzCopyBits(ref tight, (Span<ulong>)n.limbs, actual_bits);
                        arg = new Span<Ibz>(ref tight);
                    }
                }
                return ProbprimeBpswInternal(ref arg[0], reps) != 0 ? -1 : 0;
            }

            private int IbzRandInterval(ref Ibz rand, ref Ibz a, ref Ibz b)
            {
                return IbzRandIntervalWithDomain(ref rand, ref a, ref b, new Span<int>(ref _defaultDomain));
            }

            private int IbzRandIntervalMinmMWithDomain(ref Ibz rand, int m, scoped Span<int> domain)
            {
                Ibz mm = default;
                IbzSet(ref mm, (long)m, 32);
                IbzAdd(ref mm, ref mm, ref mm);
                int ret = IbzRandIntervalWithDomain(ref rand, ref _ibzConstZero, ref mm, domain);
                if (ret == 0)
                {
                    return 0;
                }
                IbzSet(ref mm, (long)m, 32);
                IbzSub(ref rand, ref rand, ref mm);
                IbzSetBound(new Span<Ibz>(ref rand), 32);
                return ret;
            }

            private int IbzRandIntervalWithDomain(ref Ibz rand, ref Ibz a, ref Ibz b, scoped Span<int> domain)
            {
                Ibz t = default;
                Ibz bma = default;
                IbzSub(ref bma, ref b, ref a);
                IbzAdd(ref bma, ref bma, ref _ibzConstOne);
                int numbits = b.bitlen + 64;
                int numbytes = (numbits + 7) / 8;
                int numwords = numbits / (int)64UL + 1;
                int padlen = numbits - (numwords - 1) * (int)64UL;
                while (true)
                {
                    if (PrngRandomBytes(domain, MemoryMarshal.AsBytes((Span<ulong>)t.limbs), (ulong)numbytes) != 0)
                    {
                        return 0;
                    }
                    t.limbs[numwords - 1] &= (1UL << padlen) - 1UL;
                    t.bitlen = numbits + 1;
                    IbzAdd(ref t, ref t, ref bma);
                    if (IbzBitsize(ref t) <= numbits)
                    {
                        break;
                    }
                }
                IbzMod(ref t, ref t, ref bma);
                IbzAdd(ref rand, ref a, ref t);
                IbzSetBound(new Span<Ibz>(ref rand), b.bitlen);
                return -1;
            }

            private void IbzSet(ref Ibz a, long x, int bitlen)
            {
                bitlen += (bitlen == 0) ? 1 : 0;
                int flag = bitlen <= 32 ? 1 : 0;
                a.bitlen = flag * bitlen + (1 - flag) * 32;
                a.limbs[0] = (ulong)x;
                Normalise(ref a);
            }

            private void IbzSetBound(scoped Span<Ibz> a, int bitlen)
            {
                bitlen = IntMax(bitlen, 0);
                bitlen = IntMin(bitlen, 1920);
                if (bitlen == a[0].bitlen)
                {
                    return;
                }
                if (bitlen > a[0].bitlen)
                {
                    int n0 = (a[0].bitlen + 63) / (int)64UL;
                    int n1 = (bitlen + 63) / (int)64UL;
                    int bit = (int)(a[0].limbs[n0 - 1] >> 63);
                    for (int i = n0; i < n1; i++)
                    {
                        a[0].limbs[i] = (ulong)(-bit);
                    }
                    a[0].bitlen = bitlen;
                }
                else
                {
                    a[0].bitlen = bitlen + ((bitlen == 0) ? 1 : 0);
                    Normalise(ref a[0]);
                }
            }

            private void IbzSetBoundCt(ref Ibz a, int bitlen)
            {
                bitlen = IntMax(bitlen, 0);
                bitlen = IntMin(bitlen, 1920);
                if (bitlen >= a.bitlen)
                {
                    int n0 = (a.bitlen + 63) / (int)64UL;
                    int n1 = (bitlen + 63) / (int)64UL;
                    int bit = n0 > 0 ? (int)(a.limbs[n0 - 1] >> 63) : 0;
                    for (int i = n0; i < n1; i++)
                    {
                        a.limbs[i] = (ulong)(-bit);
                    }
                    a.bitlen = bitlen;
                }
                else
                {
                    a.bitlen = bitlen + (bitlen == 0 ? 1 : 0);
                    int n = (a.bitlen + 63) / (int)64UL;
                    int b = a.bitlen - (int)64UL * (n - 1);
                    ulong mask_p = b >= (int)64UL ? ulong.MaxValue : (1UL << b) - 1UL;
                    ulong signmask = 0UL - (a.limbs[n - 1] >> b - 1 & 1UL);
                    a.limbs[n - 1] = a.limbs[n - 1] & mask_p | signmask & ~mask_p;
                }
            }

            private void IbzSqrtFloor(ref Ibz sqrt, ref Ibz a)
            {
                int b_eff = MpBitlenNonCt((Span<ulong>)a.limbs, (a.bitlen + 63) / (int)64UL);
                if (b_eff == 0)
                {
                    IbzSet(ref sqrt, 0L, 1);
                }
                else
                {
                    int n_eff = (b_eff + 63) / (int)64UL;
                    uint m = (uint)((n_eff + 1) / 2);
                    int z = (int)((uint)128 * m - (uint)b_eff);
                    int t = z & ~1;
                    int th = z >> 1;
                    int off = (int)(2U * m - (uint)n_eff);
                    int tb = t - (int)64UL * off;
                    Span<ulong> A = stackalloc ulong[(int)(2 * m + 2)];
                    A.Clear();
                    MemoryMarshal.AsBytes(A).Slice(0, (int)((ulong)(off + 2) * 8UL)).Clear();
                    MemoryMarshal.AsBytes((Span<ulong>)a.limbs).Slice(0, (int)((ulong)n_eff * 8UL)).CopyTo(MemoryMarshal.AsBytes(A.Slice(2).Slice(off)));
                    if (tb != 0)
                    {
                        MpShiftl(A.Slice(2), (uint)tb, 2U * m);
                    }
                    Span<ulong> Y = stackalloc ulong[(int)(m + 1)];
                    Y.Clear();
                    Y[0] = 0UL;
                    Y[1] = DigitRsqrtSeed(A[(int)(2U * m + 1U)]);
                    uint L = 2U;
                    Span<ulong> S = stackalloc ulong[(int)(2 * (m + 1))];
                    S.Clear();
                    Span<ulong> T = stackalloc ulong[(int)(2 * (m + 1) + 2)];
                    T.Clear();
                    Span<ulong> h = stackalloc ulong[(int)(2 * (m + 1) + 2)];
                    h.Clear();
                    Span<ulong> U = stackalloc ulong[(int)(3 * (m + 1))];
                    U.Clear();
                    ulong margin = 64UL;
                    uint Lout = 2U;
                    do
                    {
                        MpMulRaw(S, Y, (int)L, Y, (int)L);
                        Span<ulong> A_t = A.Slice((int)(2U * m + 2U - 2U * L));
                        MpMulHigh(T, A_t, (int)(2U * L), S, (int)(2U * L), 2U * L + 2U);
                        MemoryMarshal.AsBytes(h).Slice(0, (int)((ulong)(2U * L + 2U) * 8UL)).Clear();
                        h[(int)(2U * L + 1U)] = 3UL << 60;
                        MpSubRaw(h, (int)(2U * L + 2U), h, (int)(2U * L + 2U), T, (int)(2U * L + 2U));
                        MpMulRaw(U, Y, (int)L, h.Slice(2), (int)(2U * L));
                        Span<ulong> win = U.Slice((int)(3U * L - Lout - 1U));
                        MpShiftr(win, (uint)61, Lout + 1U);
                        MemoryMarshal.AsBytes(win).Slice(0, (int)((ulong)Lout * 8UL)).CopyTo(MemoryMarshal.AsBytes(Y));
                        MpSubRaw(Y, (int)Lout, Y, (int)Lout, new Span<ulong>(ref margin), 1);
                        L = Lout;
                        Lout = 2U * L - 1U < m + 1U ? 2U * L - 1U : m + 1U;
                    }
                    while (L < m + 1U);
                    Span<ulong> A_f = A.Slice((int)(m + 1U));
                    Span<ulong> P = stackalloc ulong[(int)(2 * (m + 1))];
                    P.Clear();
                    MpMulRaw(P, A_f, (int)(m + 1U), Y, (int)(m + 1U));
                    Span<ulong> sh = P.Slice((int)(m + 1U));
                    MpShiftr(sh, (uint)62, m + 1U);
                    Span<ulong> Av = A.Slice(2);
                    Span<ulong> ssq = stackalloc ulong[(int)(2 * m)];
                    ssq.Clear();
                    Span<ulong> d = stackalloc ulong[(int)(2 * m)];
                    d.Clear();
                    ulong one = 1UL;
                    ulong two = 2UL;
                    MpMulRaw(ssq, sh, (int)m, sh, (int)m);
                    MpSubRaw(Av, (int)(2U * m), Av, (int)(2U * m), ssq, (int)(2U * m));
                    MemoryMarshal.AsBytes(sh).Slice(0, (int)((ulong)m * 8UL)).CopyTo(MemoryMarshal.AsBytes(d));
                    MemoryMarshal.AsBytes(d.Slice((int)m)).Slice(0, (int)((ulong)m * 8UL)).Clear();
                    MpShl1Bit(d, (int)(2U * m), 1UL);
                    while (MpCompare(Av, d, 2U * m) >= 0)
                    {
                        MpSubRaw(Av, (int)(2U * m), Av, (int)(2U * m), d, (int)(2U * m));
                        MpAddRaw(sh, (int)m, sh, (int)m, new Span<ulong>(ref one), 1);
                        MpAddRaw(d, (int)(2U * m), d, (int)(2U * m), new Span<ulong>(ref two), 1);
                    }
                    if (th != 0)
                    {
                        MpShiftr(sh, (uint)th, m);
                    }
                    IbzCopyBits(ref sqrt, sh, (b_eff + 1) / 2);
                }
            }

            private int IbzSqrtM1ModVerified(ref Ibz res, ref Ibz n)
            {
                int window = IbzBitsize(ref n) <= 160 ? 4 : 6;
                uint a = QlapotyFindJacobiMinusOne(ref n);
                if (a == 0U)
                {
                    return 0;
                }
                int nbitlen = n.bitlen;
                int numwords = (nbitlen + 61 + 1) / 61;
                Span<ulong> nn = stackalloc ulong[32];
                nn.Clear();
                Span<ulong> two_n = stackalloc ulong[32];
                two_n.Clear();
                Span<ulong> one = stackalloc ulong[32];
                one.Clear();
                Span<ulong> x = stackalloc ulong[32];
                x.Clear();
                Span<ulong> y = stackalloc ulong[32];
                y.Clear();
                Span<ulong> tmp = stackalloc ulong[32];
                tmp.Clear();
                IbzToModq(nn, ref n);
                ModqxModcpy(nn, two_n, numwords);
                ModqxModshl(1U, two_n, numwords);
                ulong ndash = ModqxGetndash(nn[0]);
                ModqxModone(one, two_n, numwords);
                ModqxModcpy(one, x, numwords);
                Span<ulong> acc = stackalloc ulong[32];
                acc.Clear();
                uint aa = a;
                while (aa != 0U)
                {
                    if ((aa & 1U) != 0)
                    {
                        ModqxModadd(acc, x, tmp, two_n, numwords);
                        ModqxModcpy(tmp, acc, numwords);
                    }
                    aa >>= 1;
                    if (aa != 0U)
                    {
                        ModqxModadd(x, x, tmp, two_n, numwords);
                        ModqxModcpy(tmp, x, numwords);
                    }
                }
                ModqxModcpy(acc, x, numwords);
                Ibz e = default;
                IbzDiv2exp(new Span<Ibz>(ref e), ref n, 2U);
                ModxpoweNonCt(x, x, ref e, nn, two_n, ndash, numwords, window);
                ModqxModsqr(x, y, nn, ndash, numwords);
                ModqxModadd(y, one, y, two_n, numwords);
                if (ModqxModis0(y, nn, ndash, numwords) == 0)
                {
                    return 0;
                }
                ModqxRedc(x, x, nn, ndash, numwords);
                IbzFromModq(ref res, x, numwords);
                res.bitlen = nbitlen;
                return -1;
            }

            private int IbzSqrtModP(ref Ibz sqrt, ref Ibz a, ref Ibz p)
            {
                if ((IbzGet(ref p) & 3) == 3)
                {
                    return IbzSqrtModP3mod4(ref sqrt, ref a, ref p);
                }
                else
                {
                    if ((IbzGet(ref p) & 3) == 1)
                    {
                        return IbzSqrtModP1mod4(ref sqrt, ref a, ref p);
                    }
                    else
                    {
                        return 0;
                    }
                }
            }

            private void IbzSub(ref Ibz diff, ref Ibz a, ref Ibz b)
            {
                int la = (a.bitlen + 63) / (int)64UL;
                int lb = (b.bitlen + 63) / (int)64UL;
                ulong a_hi = ~(ulong)IbzIsPositive(new Span<Ibz>(ref a));
                ulong b_hi = ~(ulong)IbzIsPositive(new Span<Ibz>(ref b));
                int n = IntMax(a.bitlen, b.bitlen) + 1;
                n = IntMin(n, 1920);
                diff.bitlen = n;
                uint carry = 0U;
                for (int i = 0; i < (n + 63) / (int)64UL; i++)
                {
                    ulong a_limb = i < la ? a.limbs[i] : a_hi;
                    ulong b_limb = i < lb ? b.limbs[i] : b_hi;
                    {
                        ulong subcTmp = a_limb - b_limb;
                        uint subcBorrow = (uint)(a_limb < b_limb ? 1 : 0) | carry & (uint)((subcTmp == 0) ? 1 : 0);
                        diff.limbs[i] = subcTmp - (ulong)carry;
                        carry = subcBorrow;
                    }
                }
            }

            private void IbzSwap(ref Ibz a, ref Ibz b)
            {
                IbzCswap(ref a, ref b, ulong.MaxValue);
            }

            private void IbzToDigits(scoped Span<ulong> target, ref Ibz source)
            {
                ulong bitlen = (ulong)IbzBitsize(ref source);
                MemoryMarshal.AsBytes((Span<ulong>)source.limbs).Slice(0,
                    (int)((ulong)(int)((bitlen + (ulong)63) / (ulong)(int)64UL) * 8UL)).CopyTo(MemoryMarshal.AsBytes(target));
            }

            private int IbzTwoAdic(ref Ibz pow)
            {
                int nwords = (pow.bitlen + 63) / (int)64UL;
                int result = 0;
                uint found = 0U;
                for (int i = 0; i < nwords; i++)
                {
                    ulong w = pow.limbs[i];
                    uint nz = CtIsDigitNonzero(w);
                    int candidate = (int)((ulong)(i * 8) * 8UL + (ulong)DigitTailzerolen(w));
                    int mask = -(int)(nz & 1U - found);
                    result = (result ^ candidate) & mask ^ result;
                    found |= nz;
                    if (found != 0)
                    {
                        break;
                    }
                }
                return result;
            }

            private void IbzXgcd(ref Ibz gcd, ref Ibz u, ref Ibz v, ref Ibz a, ref Ibz b)
            {
                Span<ulong> qbufBuffer = stackalloc ulong[64];
                Span<ulong> rbufBuffer = stackalloc ulong[64];
                Span<ulong> new_ruBuffer = stackalloc ulong[64];
                Span<ulong> new_rvBuffer = stackalloc ulong[64];
                int n = IntMax(a.bitlen, b.bitlen);
                int L = (n + 63) / (int)64UL;
                ulong a_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref a));
                ulong b_neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref b));
                Ibz abs_a = default;
                Ibz abs_b = default;
                IbzCneg(ref abs_a, new Span<Ibz>(ref a), a_neg);
                IbzCneg(ref abs_b, new Span<Ibz>(ref b), b_neg);
                Span<ulong> ru = stackalloc ulong[(int)L];
                ru.Clear();
                Span<ulong> rv = stackalloc ulong[(int)L];
                rv.Clear();
                Ibz cu_a = default;
                Ibz cu_b = default;
                Ibz cv_a = default;
                Ibz cv_b = default;
                if (MpCompare((Span<ulong>)abs_a.limbs, (Span<ulong>)abs_b.limbs, (uint)L) >= 0)
                {
                    MemoryMarshal.AsBytes((Span<ulong>)abs_a.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(ru));
                    MemoryMarshal.AsBytes((Span<ulong>)abs_b.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(rv));
                    IbzSet(ref cu_a, 1L, 2);
                    IbzSet(ref cu_b, 0L, 2);
                    IbzSet(ref cv_a, 0L, 2);
                    IbzSet(ref cv_b, 1L, 2);
                }
                else
                {
                    MemoryMarshal.AsBytes((Span<ulong>)abs_b.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(ru));
                    MemoryMarshal.AsBytes((Span<ulong>)abs_a.limbs).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes(rv));
                    IbzSet(ref cu_a, 0L, 2);
                    IbzSet(ref cu_b, 1L, 2);
                    IbzSet(ref cv_a, 1L, 2);
                    IbzSet(ref cv_b, 0L, 2);
                }
                int ulen = L;
                while (ulen > 1 && ru[ulen - 1] == 0UL)
                {
                    ulen--;
                }
                int vlen = L;
                while (vlen > 1 && rv[vlen - 1] == 0UL)
                {
                    vlen--;
                }
                while (true)
                {
                    if (rv[vlen - 1] == 0UL)
                    {
                        break;
                    }
                    long A = default;
                    long B = default;
                    long C = default;
                    long D = default;
                    int steps = default;
                    if (ulen - vlen >= 2)
                    {
                        steps = 0;
                    }
                    else
                    {
                        int has_lo = ulen >= 2 ? 1 : 0;
                        UInt128 x = (UInt128)ru[ulen - 1] << (int)64UL | (has_lo != 0 ? (UInt128)ru[ulen - 2] : (UInt128)0);
                        UInt128 y = (UInt128)rv[ulen - 1] << (int)64UL | (has_lo != 0 ? (UInt128)rv[ulen - 2] : (UInt128)0);
                        steps = MpLehmerInner(x, y, new Span<long>(ref A), new Span<long>(ref B), new Span<long>(ref C), new Span<long>(ref D));
                    }
                    if (steps == 0)
                    {
                        int qbuf_len = MpDivQlen(ulen, vlen);
                        Span<ulong> qbuf = qbufBuffer[..qbuf_len];
                        qbuf.Clear();
                        Span<ulong> rbuf = rbufBuffer[..vlen];
                        rbuf.Clear();
                        MpDivUnsigned(qbuf, rbuf, ru, ulen, rv, vlen);
                        int qlen = qbuf_len;
                        while (qlen > 1 && qbuf[qlen - 1] == 0UL)
                        {
                            qlen--;
                        }
                        Ibz qz = default;
                        IbzCopyDigits(ref qz, qbuf, qlen);
                        Ibz q_cv_a = default;
                        Ibz new_cv_a = default;
                        IbzMul(ref q_cv_a, ref qz, ref cv_a);
                        IbzSub(ref new_cv_a, ref cu_a, ref q_cv_a);
                        Ibz q_cv_b = default;
                        Ibz new_cv_b = default;
                        IbzMul(ref q_cv_b, ref qz, ref cv_b);
                        IbzSub(ref new_cv_b, ref cu_b, ref q_cv_b);
                        IbzCopy(new Span<Ibz>(ref cu_a), ref cv_a);
                        IbzCopy(new Span<Ibz>(ref cu_b), ref cv_b);
                        IbzCopy(new Span<Ibz>(ref cv_a), ref new_cv_a);
                        IbzCopy(new Span<Ibz>(ref cv_b), ref new_cv_b);
                        MemoryMarshal.AsBytes(rv).Slice(0, (int)((ulong)vlen * 8UL)).CopyTo(MemoryMarshal.AsBytes(ru));
                        MemoryMarshal.AsBytes(ru.Slice(vlen)).Slice(0, (int)((ulong)(L - vlen) * 8UL)).Clear();
                        MemoryMarshal.AsBytes(rbuf).Slice(0, (int)((ulong)vlen * 8UL)).CopyTo(MemoryMarshal.AsBytes(rv));
                        MemoryMarshal.AsBytes(rv.Slice(vlen)).Slice(0, (int)((ulong)(L - vlen) * 8UL)).Clear();
                    }
                    else
                    {
                        int reslen = (ulen > vlen ? ulen : vlen) + 2;
                        Span<ulong> new_ru = new_ruBuffer[..reslen];
                        new_ru.Clear();
                        Span<ulong> new_rv = new_rvBuffer[..reslen];
                        new_rv.Clear();
                        MpLehmerCombine(new_ru, reslen, A, ru, ulen, B, rv, vlen);
                        MpLehmerCombine(new_rv, reslen, C, ru, ulen, D, rv, vlen);
                        Ibz t1 = default;
                        Ibz t2 = default;
                        Ibz new_cu_a = default;
                        Ibz new_cv_a2 = default;
                        MpMulSmallSigned(ref t1, A, ref cu_a);
                        MpMulSmallSigned(ref t2, B, ref cv_a);
                        IbzAdd(ref new_cu_a, ref t1, ref t2);
                        MpMulSmallSigned(ref t1, C, ref cu_a);
                        MpMulSmallSigned(ref t2, D, ref cv_a);
                        IbzAdd(ref new_cv_a2, ref t1, ref t2);
                        Ibz new_cu_b = default;
                        Ibz new_cv_b2 = default;
                        MpMulSmallSigned(ref t1, A, ref cu_b);
                        MpMulSmallSigned(ref t2, B, ref cv_b);
                        IbzAdd(ref new_cu_b, ref t1, ref t2);
                        MpMulSmallSigned(ref t1, C, ref cu_b);
                        MpMulSmallSigned(ref t2, D, ref cv_b);
                        IbzAdd(ref new_cv_b2, ref t1, ref t2);
                        IbzCopy(new Span<Ibz>(ref cu_a), ref new_cu_a);
                        IbzCopy(new Span<Ibz>(ref cv_a), ref new_cv_a2);
                        IbzCopy(new Span<Ibz>(ref cu_b), ref new_cu_b);
                        IbzCopy(new Span<Ibz>(ref cv_b), ref new_cv_b2);
                        MemoryMarshal.AsBytes(ru).Slice(0, (int)((ulong)L * 8UL)).Clear();
                        MemoryMarshal.AsBytes(rv).Slice(0, (int)((ulong)L * 8UL)).Clear();
                        int ccount = reslen < L ? reslen : L;
                        MemoryMarshal.AsBytes(new_ru).Slice(0, (int)((ulong)ccount * 8UL)).CopyTo(MemoryMarshal.AsBytes(ru));
                        MemoryMarshal.AsBytes(new_rv).Slice(0, (int)((ulong)ccount * 8UL)).CopyTo(MemoryMarshal.AsBytes(rv));
                    }
                    ulen = L;
                    while (ulen > 1 && ru[ulen - 1] == 0UL)
                    {
                        ulen--;
                    }
                    vlen = L;
                    while (vlen > 1 && rv[vlen - 1] == 0UL)
                    {
                        vlen--;
                    }
                }
                gcd.bitlen = n;
                MemoryMarshal.AsBytes(ru).Slice(0, (int)((ulong)L * 8UL)).CopyTo(MemoryMarshal.AsBytes((Span<ulong>)gcd.limbs));
                cu_a.bitlen = IbzBitsize(ref cu_a) + 1;
                cu_b.bitlen = IbzBitsize(ref cu_b) + 1;
                IbzCneg(ref u, new Span<Ibz>(ref cu_a), a_neg);
                IbzCneg(ref v, new Span<Ibz>(ref cu_b), b_neg);
            }
        }
    }
}
