// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.LllLg2.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/lll/lll_lg2.c

using System;
using System.Numerics;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void ApplyMatrix2x2Shift(ref Ibz a, ref Ibz b, ref Ibz c, scoped Span<Buffer2<int>> M, int extra_shift, int wbits)
            {
                int m00 = M[0][0];
                int m01 = M[0][1];
                int m10 = M[1][0];
                int m11 = M[1][1];
                int c_a0 = m00 * m00;
                int c_a1 = 2 * m00 * m10;
                int c_a2 = m10 * m10;
                int c_b0 = m00 * m01;
                int c_b1 = m00 * m11 + m01 * m10;
                int c_b2 = m10 * m11;
                int c_c0 = m01 * m01;
                int c_c1 = 2 * m01 * m11;
                int c_c2 = m11 * m11;
                Ibz na = default;
                Ibz nb = default;
                Ibz nc = default;
                Ibz t = default;
                IbzMulByIntAndSetBound(ref na, ref a, c_a0, wbits);
                IbzMulByIntAndSetBound(ref t, ref b, c_a1, wbits);
                IbzAddAndSetBound(ref na, ref na, ref t, wbits);
                IbzMulByIntAndSetBound(ref t, ref c, c_a2, wbits);
                IbzAddAndSetBound(ref na, ref na, ref t, wbits);
                Ibz a_shifted = default;
                IbzCtShl(ref a_shifted, ref a, extra_shift, (768 - ThresholdParam + 2) / 2, wbits);
                Ibz b_shifted = default;
                IbzCtShl(ref b_shifted, ref b, extra_shift, (768 - ThresholdParam + 2) / 2, wbits);
                IbzMulByIntAndSetBound(ref nb, ref a_shifted, c_b0, wbits);
                IbzMulByIntAndSetBound(ref t, ref b, c_b1, wbits);
                IbzAddAndSetBound(ref nb, ref nb, ref t, wbits);
                IbzMulByIntAndSetBound(ref t, ref c, c_b2, wbits);
                IbzAddAndSetBound(ref nb, ref nb, ref t, wbits);
                IbzCtShl(ref a_shifted, ref a, 2 * extra_shift, 2 * ((768 - ThresholdParam + 2) / 2), wbits);
                IbzMulByIntAndSetBound(ref nc, ref a_shifted, c_c0, wbits);
                IbzMulByIntAndSetBound(ref t, ref b_shifted, c_c1, wbits);
                IbzAddAndSetBound(ref nc, ref nc, ref t, wbits);
                IbzMulByIntAndSetBound(ref t, ref c, c_c2, wbits);
                IbzAddAndSetBound(ref nc, ref nc, ref t, wbits);
                IbzCopy(new Span<Ibz>(ref a), ref na);
                IbzCopy(new Span<Ibz>(ref b), ref nb);
                IbzCopy(new Span<Ibz>(ref c), ref nc);
            }

            private void ApplyMatrixToUShift(scoped Span<Buffer2<Ibz>> U, scoped Span<Buffer2<int>> M, int extra_shift)
            {
                Ibz nu00 = default;
                Ibz nu10 = default;
                Ibz nu01 = default;
                Ibz nu11 = default;
                Ibz t = default;
                IbzMulByIntAndSetBound(ref nu00, ref U[0][0], M[0][0], 256);
                IbzMulByIntAndSetBound(ref t, ref U[0][1], M[1][0], 256);
                IbzAddAndSetBound(ref nu00, ref nu00, ref t, 256);
                IbzMulByIntAndSetBound(ref nu10, ref U[1][0], M[0][0], 256);
                IbzMulByIntAndSetBound(ref t, ref U[1][1], M[1][0], 256);
                IbzAddAndSetBound(ref nu10, ref nu10, ref t, 256);
                Ibz u_shifted = default;
                IbzCtShl(ref u_shifted, ref U[0][0], extra_shift, (768 - ThresholdParam + 2) / 2, 256);
                IbzMulByIntAndSetBound(ref nu01, ref u_shifted, M[0][1], 256);
                IbzMulByIntAndSetBound(ref t, ref U[0][1], M[1][1], 256);
                IbzAddAndSetBound(ref nu01, ref nu01, ref t, 256);
                IbzCtShl(ref u_shifted, ref U[1][0], extra_shift, (768 - ThresholdParam + 2) / 2, 256);
                IbzMulByIntAndSetBound(ref nu11, ref u_shifted, M[0][1], 256);
                IbzMulByIntAndSetBound(ref t, ref U[1][1], M[1][1], 256);
                IbzAddAndSetBound(ref nu11, ref nu11, ref t, 256);
                IbzCopy((Span<Ibz>)U[0], ref nu00);
                IbzCopy((Span<Ibz>)U[1], ref nu10);
                IbzCopy(((Span<Ibz>)U[0]).Slice(1), ref nu01);
                IbzCopy(((Span<Ibz>)U[1]).Slice(1), ref nu11);
            }

            private int FastLog2Ratio(ulong a, ulong b, int clz_b)
            {
                int clz_a = BitOperations.LeadingZeroCount(a | 1UL);
                ulong norm_a = a << clz_a >> 2;
                ulong norm_b = b << clz_b >> 2;
                ulong three_b = 3UL * norm_b;
                int inc = norm_a << 1 >= three_b ? 1 : 0;
                int dec = norm_a << 2 < three_b ? 1 : 0;
                return clz_b - clz_a + inc - dec;
            }

            private int PartialGramMsb(ulong a, long b, ulong c, scoped Span<Buffer2<int>> matrix, ulong swap)
            {
                int u00 = 1;
                int u01 = 0;
                int u10 = 0;
                int u11 = 1;
                ulong valid_mask = 0xffffffffffffffffUL;
                int valid_steps = 0;
                ulong global_swap_mask = CtMask(swap);
                for (int i = 0; i < ThresholdParam / 2 + 2; i++)
                {
                    valid_mask &= ~CtMask((ulong)(((a == 0) ? 1 : 0) | ((c == 0) ? 1 : 0)));
                    ulong negate_mask = CtMask((ulong)(b < 0L ? 1 : 0)) & valid_mask;
                    ulong b_abs = CtAbs64(b);
                    b = (long)b_abs;
                    CtNegateMaskI32Inplace((uint)negate_mask, new Span<int>(ref u00));
                    CtNegateMaskI32Inplace((uint)negate_mask, new Span<int>(ref u10));
                    ulong swap_mask = CtMask((ulong)(c < a ? 1 : 0)) & valid_mask;
                    valid_mask &= ~swap_mask | global_swap_mask;
                    ulong actual_swap = swap_mask & global_swap_mask;
                    CtSwapU64(actual_swap, new Span<ulong>(ref a), new Span<ulong>(ref c));
                    CtSwapI32((uint)actual_swap, new Span<int>(ref u00), new Span<int>(ref u01));
                    CtSwapI32((uint)actual_swap, new Span<int>(ref u10), new Span<int>(ref u11));
                    valid_mask &= ~CtMask((ulong)(2UL * b_abs <= a ? 1 : 0));
                    uint clz_a = (uint)BitOperations.LeadingZeroCount(a | 1UL);
                    uint clz_c = (uint)BitOperations.LeadingZeroCount(c | 1UL);
                    valid_mask &= ~CtMask((ulong)((clz_a >= (uint)(64 - ExtractWParam + ThresholdParam) ? 1 : 0) | (clz_c >= (uint)(64 - ExtractWParam + ThresholdParam) ? 1 : 0)));
                    int k = FastLog2Ratio(b_abs, a, (int)clz_a);
                    k = CtMax(0, k);
                    c -= (ulong)(long)((b_abs << k + 1) - (ulong)(long)(a << 2 * k)) & valid_mask;
                    b -= (long)(a << k & valid_mask);
                    u01 -= (int)((uint)u00 << k & (uint)valid_mask);
                    u11 -= (int)((uint)u10 << k & (uint)valid_mask);
                    valid_steps += (int)(valid_mask & 1UL);
                }
                matrix[0][0] = u00;
                matrix[0][1] = u01;
                matrix[1][0] = u10;
                matrix[1][1] = u11;
                return valid_steps;
            }

            private void QuatLllGramLehmer(ref QuatLllGram2 g, scoped Span<Buffer2<Ibz>> U, int outer_iters)
            {
                Span<Buffer2<int>> M = stackalloc Buffer2<int>[2];
                M.Clear();
                IbzSet(ref U[0][0], 1L, 2);
                IbzSet(ref U[0][1], 0L, 2);
                IbzSet(ref U[1][0], 0L, 2);
                IbzSet(ref U[1][1], 1L, 2);
                IbzSetBoundCt(ref U[0][0], 256);
                IbzSetBoundCt(ref U[0][1], 256);
                IbzSetBoundCt(ref U[1][0], 256);
                IbzSetBoundCt(ref U[1][1], 256);
                IbzSetBoundCt(ref g.a, 800);
                IbzSetBoundCt(ref g.b, 800);
                IbzSetBoundCt(ref g.c, 800);
                for (int i = 0; i < outer_iters; i++)
                {
                    Ibz diff = default;
                    IbzSub(ref diff, ref g.c, ref g.a);
                    ulong borrow = (ulong)~IbzIsPositive(new Span<Ibz>(ref diff));
                    IbzCswap(ref g.a, ref g.c, borrow);
                    IbzCswap(ref U[0][0], ref U[0][1], borrow);
                    IbzCswap(ref U[1][0], ref U[1][1], borrow);
                    int bits_a = IbzBitsizeCt(ref g.a);
                    int bits_c = IbzBitsizeCt(ref g.c);
                    int rho = bits_c - bits_a;
                    int large_diff = rho >= ThresholdParam ? 1 : 0;
                    int bits_from_c = CtMax(bits_c - ExtractWParam, 0);
                    int extra_shift = CtSelect32(large_diff, (rho - ThresholdParam + 2) / 2, 0);
                    int bits_from_a = CtSelect32(large_diff, bits_from_c - 2 * extra_shift, bits_from_c);
                    int bits_from_b = CtSelect32(large_diff, bits_from_c - extra_shift, bits_from_c);
                    ulong pa = IbzExtractU64(ref g.a, bits_from_a);
                    long pb = IbzExtractI64(ref g.b, bits_from_b);
                    ulong pc = IbzExtractU64(ref g.c, bits_from_c);
                    PartialGramMsb(pa, pb, pc, M, (ulong)((large_diff == 0) ? 1 : 0));
                    ApplyMatrix2x2Shift(ref g.a, ref g.b, ref g.c, M, extra_shift, 800);
                    ApplyMatrixToUShift(U, M, extra_shift);
                }
                IbzSetBoundCt(ref U[0][0], 256);
                IbzSetBoundCt(ref U[0][1], 256);
                IbzSetBoundCt(ref U[1][0], 256);
                IbzSetBoundCt(ref U[1][1], 256);
            }

            private void QuatLllMaterialiseBlock(ref QuatLllGram2 @out, ref Ibz Dk, ref Ibz Dkp1, ref Ibz mu, int P)
            {
                Ibz b_full = default;
                IbzCtHighmulP(ref b_full, ref mu, ref Dk, P, 842);
                Ibz mu_bfull = default;
                Ibz c_full = default;
                IbzCtHighmulP(ref mu_bfull, ref mu, ref b_full, P, 842);
                IbzAddAndSetBound(ref c_full, ref Dkp1, ref mu_bfull, 842);
                Ibz sum_ac = default;
                IbzAddAndSetBound(ref sum_ac, ref Dk, ref c_full, 843);
                int bs = IbzBitsizeCt(ref sum_ac);
                int e = CtMax0(bs - 767);
                int max_e = 843;
                IbzCtShift(ref @out.a, ref Dk, -e, max_e, 768);
                IbzCtShift(ref @out.b, ref b_full, -e, max_e, 768);
                IbzCtShift(ref @out.c, ref c_full, -e, max_e, 768);
                @out.e = e;
            }
        }
    }
}
