// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.LehmerXgcd.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/lll/lehmer_xgcd.c

using System;
using System.Numerics;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void CtApplyMatrix(ref Ibz A, ref Ibz B, scoped Span<Buffer2<int>> M, int extra_shift, ref Ibz T1, ref Ibz T2, int det_bits)
            {
                int wbits = det_bits + 1 + 32;
                int vbits = det_bits + 1;
                IbzMulByIntAndSetBound(ref T1, ref A, M[1][0], wbits);
                IbzCtShl(ref T2, ref B, extra_shift, det_bits + 1 - 30 > 0 ? det_bits + 1 - 30 : 0, wbits);
                IbzMulByIntAndSetBound(ref T2, ref T2, M[0][1], wbits);
                IbzMulByIntAndSetBound(ref A, ref A, M[0][0], wbits);
                IbzAddAndSetBound(ref A, ref A, ref T2, vbits);
                IbzMulByIntAndSetBound(ref B, ref B, M[1][1], wbits);
                IbzAddAndSetBound(ref B, ref B, ref T1, vbits);
            }

            private void CtSizeReduce(ref Ibz A, ref Ibz B, int mu, int extra_shift, ref Ibz T1, int det_bits)
            {
                IbzCtShl(ref T1, ref B, extra_shift, det_bits + 1 - 30 > 0 ? det_bits + 1 - 30 : 0, det_bits + 1 + 32);
                IbzMulByIntAndSetBound(ref T1, ref T1, mu, det_bits + 1 + 32);
                IbzAddAndSetBound(ref A, ref A, ref T1, det_bits + 1);
            }

            private int LgOuterItsForRound(int round)
            {
                int shift = (round > 1 ? round - 1 : 0) / 3;
                int its = 32 >> (shift > 24 ? 24 : shift);
                return its > 4 ? its : 4;
            }

            private long LgWindowI64(ref Ibz x, int off)
            {
                return (long)((ulong)IbzExtractI64(ref x, CtMax0(off)) << CtMax0(-off));
            }

            private ulong LgWindowU64(ref Ibz x, int off)
            {
                return IbzExtractU64(ref x, CtMax0(off)) << CtMax0(-off);
            }

            private void PartialXgcdLehmer(ref Ibz AA, ref Ibz BB, ref Ibz CC, ref Ibz DD, int outer_iters, int det_bits)
            {
                Span<Buffer2<int>> M = stackalloc Buffer2<int>[2];
                M.Clear();
                Ibz TT1 = default;
                Ibz TT2 = default;
                Ibz det = default;
                IbzMul(ref det, ref AA, ref DD);
                IbzSetBoundCt(ref det, det_bits + 1);
                int ba = IbzBitsizeCt(ref det);
                int shift_2k = ba - 30 & ~1;
                int shift_k = shift_2k / 2;
                uint a_trunc = (uint)LgWindowU64(ref det, shift_2k);
                ulong sqrta_trunc = CtIsqrt32(a_trunc);
                for (int i = 0; i < outer_iters; i++)
                {
                    Ibz diff = default;
                    IbzSub(ref diff, ref AA, ref BB);
                    ulong borrow = (ulong)~IbzIsPositive(new Span<Ibz>(ref diff));
                    IbzCswap(ref AA, ref BB, borrow);
                    IbzCswap(ref CC, ref DD, borrow);
                    int bits_a = IbzBitsizeCt(ref AA);
                    int bits_b = IbzBitsizeCt(ref BB);
                    int rho = bits_a - bits_b + 1;
                    int bits_from_a = bits_a - 63;
                    int large_diff = rho >= 30 ? 1 : 0;
                    int bits_from_b = CtSelect32(large_diff, bits_b - 34, bits_from_a);
                    int extra_shift = CtSelect32(large_diff, rho - 30, 0);
                    ulong pa = 0UL;
                    ulong pb = 0UL;
                    pa = LgWindowU64(ref AA, bits_from_a);
                    pb = LgWindowU64(ref BB, bits_from_b);
                    int diff_sh = bits_from_b - shift_k;
                    int shift_right = CtMin(16, CtMax0(diff_sh));
                    long psqrta = (long)(sqrta_trunc >> shift_right);
                    int shift_left = CtSelect32(diff_sh <= -48 ? 1 : 0, 0, CtMax0(-diff_sh));
                    psqrta <<= shift_left;
                    psqrta |= (long)CtMask((ulong)(diff_sh <= -48 ? 1 : 0));
                    PartialXgcdMsb(pa, pb, (ulong)psqrta, M, (ulong)((large_diff == 0) ? 1 : 0));
                    CtApplyMatrix(ref AA, ref BB, M, extra_shift, ref TT1, ref TT2, det_bits);
                    CtApplyMatrix(ref CC, ref DD, M, extra_shift, ref TT1, ref TT2, det_bits);
                    {
                        ulong negAmask = (ulong)~IbzIsPositive(new Span<Ibz>(ref AA));
                        IbzCneg(ref AA, new Span<Ibz>(ref AA), negAmask);
                        IbzCneg(ref CC, new Span<Ibz>(ref CC), negAmask);
                    }
                    {
                        ulong negBmask = (ulong)~IbzIsPositive(new Span<Ibz>(ref BB));
                        IbzCneg(ref BB, new Span<Ibz>(ref BB), negBmask);
                        IbzCneg(ref DD, new Span<Ibz>(ref DD), negBmask);
                    }
                }
            }

            private int PartialXgcdMsb(ulong a, ulong b, ulong sqrta, scoped Span<Buffer2<int>> matrix, ulong swap)
            {
                int u00 = 1;
                int u01 = 0;
                int u10 = 0;
                int u11 = 1;
                ulong valid_mask = 0xffffffffffffffffUL;
                int valid_steps = 0;
                ulong global_swap_mask = CtMask(swap);
                for (int i = 0; i < 31; i++)
                {
                    valid_mask &= ~CtMask((ulong)(((a == 0) ? 1 : 0) | ((b == 0) ? 1 : 0)));
                    ulong swap_mask = CtMask((ulong)(a < b ? 1 : 0)) & valid_mask;
                    valid_mask &= ~swap_mask | global_swap_mask;
                    ulong actual_swap = swap_mask & global_swap_mask;
                    CtSwapU64(actual_swap, new Span<ulong>(ref a), new Span<ulong>(ref b));
                    CtSwapI32((uint)actual_swap, new Span<int>(ref u00), new Span<int>(ref u10));
                    CtSwapI32((uint)actual_swap, new Span<int>(ref u01), new Span<int>(ref u11));
                    valid_mask &= ~CtMask((ulong)(b < sqrta ? 1 : 0));
                    uint lza = (uint)BitOperations.LeadingZeroCount(a | 1UL);
                    uint lzb = (uint)BitOperations.LeadingZeroCount(b | 1UL);
                    valid_mask &= ~CtMask((ulong)((lza > 30U ? 1 : 0) | (lzb > 30U ? 1 : 0)));
                    uint k = lzb - lza & (uint)valid_mask;
                    ulong b_shifted = b << (int)k;
                    k -= (uint)(1UL & CtMask((ulong)(b_shifted > a ? 1 : 0)));
                    k &= (uint)valid_mask;
                    a -= b << (int)k & valid_mask;
                    u00 -= (int)((uint)u10 << (int)k & (uint)valid_mask);
                    u01 -= (int)((uint)u11 << (int)k & (uint)valid_mask);
                    valid_steps += (int)(valid_mask & 1UL);
                }
                matrix[0][0] = u00;
                matrix[0][1] = u01;
                matrix[1][0] = u10;
                matrix[1][1] = u11;
                return valid_steps;
            }

            private void SizeredLehmer(ref Ibz AA, ref Ibz BB, ref Ibz CC, ref Ibz DD, int outer_iters, int det_bits)
            {
                Ibz TT1 = default;
                for (int i = 0; i < outer_iters; i++)
                {
                    int bits_a = IbzBitsizeCt(ref AA);
                    int bits_b = IbzBitsizeCt(ref BB);
                    int bits_c = IbzBitsizeCt(ref CC);
                    int bits_d = IbzBitsizeCt(ref DD);
                    int bits_v1 = CtMax(bits_b, bits_d);
                    int bits_v2 = CtMax(bits_a, bits_c);
                    int bits_max = CtMax(bits_v1, bits_v2);
                    int rho = bits_max - bits_v1 + 1;
                    int bits_from_v2 = bits_max - 63;
                    int large_diff = rho >= 30 ? 1 : 0;
                    int bits_from_v1 = CtSelect32(large_diff, bits_v1 - 34, bits_from_v2);
                    int extra_shift = CtSelect32(large_diff, rho - 30, 0);
                    ulong pa = 0UL;
                    ulong pb = 0UL;
                    long pc = 0L;
                    long pd = 0L;
                    pa = LgWindowU64(ref AA, bits_from_v2);
                    pb = LgWindowU64(ref BB, bits_from_v1);
                    pc = LgWindowI64(ref CC, bits_from_v2);
                    pd = LgWindowI64(ref DD, bits_from_v1);
                    int mu = SizeredMsb(pa, pb, pc, pd);
                    CtSizeReduce(ref AA, ref BB, mu, extra_shift, ref TT1, det_bits);
                    CtSizeReduce(ref CC, ref DD, mu, extra_shift, ref TT1, det_bits);
                    {
                        ulong negAmask = (ulong)~IbzIsPositive(new Span<Ibz>(ref AA));
                        IbzCneg(ref AA, new Span<Ibz>(ref AA), negAmask);
                        IbzCneg(ref CC, new Span<Ibz>(ref CC), negAmask);
                    }
                    {
                        ulong negBmask = (ulong)~IbzIsPositive(new Span<Ibz>(ref BB));
                        IbzCneg(ref BB, new Span<Ibz>(ref BB), negBmask);
                        IbzCneg(ref DD, new Span<Ibz>(ref DD), negBmask);
                    }
                }
            }

            private int SizeredMsb(ulong a, ulong b, long c, long d)
            {
                int v1_shift = CtMin(BitOperations.LeadingZeroCount(b | 1UL) - 1, CountLeadingRedundantSignBits(d | 1L));
                long b_shifted = (long)(b << v1_shift);
                long d_shifted = (long)((ulong)d << v1_shift);
                long num = (CtMulHigh((long)a, b_shifted) >> 1) + (CtMulHigh(c, d_shifted) >> 1);
                long denom = (CtMulHigh((long)b, b_shifted) >> 1) + (CtMulHigh(d, d_shifted) >> 1);
                ulong num_abs = default;
                ulong num_sign = default;
                CtAbsSignI64(num, new Span<ulong>(ref num_abs), new Span<ulong>(ref num_sign));
                ulong k_abs = CtDivUnsignedNonzero(2UL * num_abs + (ulong)denom, (ulong)(2L * denom));
                ulong mask = 0UL - (num_sign & 1UL);
                ulong signed_u = (k_abs ^ mask) + num_sign;
                long k = (long)signed_u;
                return -(int)k;
            }

            private void QuatLllDim2ShortBasis(ref IbzMat2x2 reduced, ref IbzMat2x2 basis, int det_bits)
            {
                int outer_iters = det_bits / 29 + 1;
                for (int i = 0; i < 2; i++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        IbzCopy(((Span<Ibz>)reduced.m[i]).Slice(j), ref basis.m[i][j]);
                        IbzSetBoundCt(ref reduced.m[i][j], det_bits + 1);
                    }
                }
                PartialXgcdLehmer(ref reduced.m[0][0], ref reduced.m[0][1], ref reduced.m[1][0], ref reduced.m[1][1], outer_iters, det_bits);
                SizeredLehmer(ref reduced.m[0][0], ref reduced.m[0][1], ref reduced.m[1][0], ref reduced.m[1][1], outer_iters, det_bits);
                SizeredLehmer(ref reduced.m[0][1], ref reduced.m[0][0], ref reduced.m[1][1], ref reduced.m[1][0], 1, det_bits);
                int bits_a = IbzBitsizeCt(ref reduced.m[0][0]);
                int bits_b = IbzBitsizeCt(ref reduced.m[0][1]);
                int bits_c = IbzBitsizeCt(ref reduced.m[1][0]);
                int bits_d = IbzBitsizeCt(ref reduced.m[1][1]);
                int bits_v1 = CtMax(bits_b, bits_d);
                int bits_v2 = CtMax(bits_a, bits_c);
                int bits_max = CtMax(bits_v1, bits_v2);
                int bits_from_vecs = CtSelect32(bits_max >= 63 ? 1 : 0, bits_max - 63, 0);
                long pa = IbzExtractI64(ref reduced.m[0][0], bits_from_vecs);
                long pb = IbzExtractI64(ref reduced.m[0][1], bits_from_vecs);
                long pc = IbzExtractI64(ref reduced.m[1][0], bits_from_vecs);
                long pd = IbzExtractI64(ref reduced.m[1][1], bits_from_vecs);
                int up = CtMax0(62 - bits_max);
                pa = (long)((ulong)pa << up);
                pb = (long)((ulong)pb << up);
                pc = (long)((ulong)pc << up);
                pd = (long)((ulong)pd << up);
                ulong norm_v1 = CtSqrHigh(pa) + CtSqrHigh(pc);
                ulong norm_v2 = CtSqrHigh(pb) + CtSqrHigh(pd);
                ulong swap_mask = CtMask((ulong)(norm_v1 > norm_v2 ? 1 : 0));
                IbzCswap(ref reduced.m[0][0], ref reduced.m[0][1], swap_mask);
                IbzCswap(ref reduced.m[1][0], ref reduced.m[1][1], swap_mask);
            }

            private void QuatLllDim2Sumofsquares(ref Ibz x, ref Ibz y, ref Ibz p, ref Ibz r)
            {
                int det_bits = IbzGetBound(ref p) > IbzGetBound(ref r) ? IbzGetBound(ref p) : IbzGetBound(ref r);
                int outer_iters = det_bits / 29 + 1;
                IbzMat2x2 basis = default;
                IbzCopy((Span<Ibz>)basis.m[0], ref p);
                IbzCopy(((Span<Ibz>)basis.m[0]).Slice(1), ref r);
                IbzSetBoundCt(ref basis.m[0][0], det_bits + 1);
                IbzSetBoundCt(ref basis.m[0][1], det_bits + 1);
                IbzSet(ref basis.m[1][0], 0L, 2);
                IbzSet(ref basis.m[1][1], 1L, 2);
                IbzSetBoundCt(ref basis.m[1][0], det_bits + 1);
                IbzSetBoundCt(ref basis.m[1][1], det_bits + 1);
                PartialXgcdLehmer(ref basis.m[0][0], ref basis.m[0][1], ref basis.m[1][0], ref basis.m[1][1], outer_iters, det_bits);
                IbzAbs(ref x, ref basis.m[0][1]);
                IbzAbs(ref y, ref basis.m[1][1]);
            }
        }
    }
}
