// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.GaussianXgcd.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/lll/gaussian_xgcd.c

using System;
using System.Numerics;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private int LG_gaussian_inner(I64Complex a, I64Complex b, I64Complex c, I64Complex d, scoped Span<Buffer2<I32Complex>> matrix,
                ulong swap, int bits_from_v1, int bits_from_v2)
            {
                I32Complex u00 = default;
                u00.re = 1;
                I32Complex u01 = default;
                I32Complex u10 = default;
                I32Complex u11 = default;
                u11.re = 1;
                ulong valid_mask = 0xffffffffffffffffUL;
                int valid_steps = 0;
                ulong global_swap_mask = CtMask(swap);
                for (int i = 0; i < 28; i++)
                {
                    uint clz_a = (uint)BitOperations.LeadingZeroCount(CtAbs64(a.re) | CtAbs64(a.im) | 1UL);
                    uint clz_b = (uint)BitOperations.LeadingZeroCount(CtAbs64(b.re) | CtAbs64(b.im) | 1UL);
                    uint clz_c = (uint)BitOperations.LeadingZeroCount(CtAbs64(c.re) | CtAbs64(c.im) | 1UL);
                    uint clz_d = (uint)BitOperations.LeadingZeroCount(CtAbs64(d.re) | CtAbs64(d.im) | 1UL);
                    int base_shift_v1 = CtMax0((int)CtMinU32(clz_a, clz_c) - 3);
                    int base_shift_v2 = CtMax0((int)CtMinU32(clz_b, clz_d) - 3);
                    ulong stop_v1 = CtMask((ulong)(base_shift_v1 > 29 ? 1 : 0)) & CtMask((ulong)(bits_from_v1 > 0 ? 1 : 0));
                    ulong stop_v2 = CtMask((ulong)(base_shift_v2 > 29 ? 1 : 0)) & CtMask((ulong)(bits_from_v2 > 0 ? 1 : 0));
                    valid_mask = CtBarrierU64(valid_mask & ~(stop_v1 | stop_v2));
                    I64Complex a_base = CtShiftI64Complex(a, base_shift_v1);
                    I64Complex b_base = CtShiftI64Complex(b, base_shift_v2);
                    I64Complex c_base = CtShiftI64Complex(c, base_shift_v1);
                    I64Complex d_base = CtShiftI64Complex(d, base_shift_v2);
                    ulong na = CtNorm64Approx(a_base) + CtNorm64Approx(c_base);
                    ulong nb = CtNorm64Approx(b_base) + CtNorm64Approx(d_base);
                    int base_shift_rel = base_shift_v2 - base_shift_v1;
                    uint v1_right = (uint)CtSelect32(base_shift_rel < 0 ? 1 : 0, -2 * base_shift_rel, 0);
                    uint v2_right = (uint)CtSelect32(base_shift_rel > 0 ? 1 : 0, 2 * base_shift_rel, 0);
                    ulong lt_mask = 0UL - (CtShrSat64(na, v1_right) - CtShrSat64(nb, v2_right) >> 63);
                    ulong swap_mask = CtBarrierU64(lt_mask & valid_mask);
                    valid_mask = CtBarrierU64(valid_mask & (~swap_mask | global_swap_mask));
                    ulong actual_swap = CtBarrierU64(swap_mask & global_swap_mask);
                    CtSwapU64(actual_swap, new Span<ulong>(ref na), new Span<ulong>(ref nb));
                    CtSwapI64Complex(actual_swap, ref a, ref b);
                    CtSwapI64Complex(actual_swap, ref c, ref d);
                    CtSwapI32Complex((uint)actual_swap, ref u00, ref u10);
                    CtSwapI32Complex((uint)actual_swap, ref u01, ref u11);
                    CtSwapI64Complex(actual_swap, ref a_base, ref b_base);
                    CtSwapI64Complex(actual_swap, ref c_base, ref d_base);
                    CtSwapI32((uint)actual_swap, new Span<int>(ref base_shift_v1), new Span<int>(ref base_shift_v2));
                    CtSwapI32((uint)actual_swap, new Span<int>(ref bits_from_v1), new Span<int>(ref bits_from_v2));
                    base_shift_rel = base_shift_v2 - base_shift_v1;
                    long X = CtMulHigh(a_base.re, b_base.re) + CtMulHigh(a_base.im, b_base.im) + CtMulHigh(c_base.re,
                        d_base.re) + CtMulHigh(c_base.im, d_base.im);
                    long Y = CtMulHigh(a_base.im, b_base.re) - CtMulHigh(a_base.re, b_base.im) + CtMulHigh(c_base.im,
                        d_base.re) - CtMulHigh(c_base.re, d_base.im);
                    ulong X_abs = CtAbs64(X);
                    ulong Y_abs = CtAbs64(Y);
                    int s = CeilLog2DiffU64(CtMaxU64(X_abs, Y_abs), nb) - 1;
                    uint k = CtSelectU32((uint)(base_shift_rel + s < 0 ? 1 : 0), 0U, (uint)(base_shift_rel + s));
                    I64Complex b_shifted = CtShiftI64Complex(b, (int)k);
                    I64Complex d_shifted = CtShiftI64Complex(d, (int)k);
                    int shift_diff = base_shift_rel - (int)k;
                    uint shift_left_X = (uint)(shift_diff & ~(shift_diff >> 31));
                    uint shift_left_nb = (uint)(-shift_diff & ~(-shift_diff >> 31));
                    long X_adj = (long)((ulong)X << (int)shift_left_X);
                    long Y_adj = (long)((ulong)Y << (int)shift_left_X);
                    ulong nb_adj = nb << (int)shift_left_nb;
                    int Xround = RoundRatio62bitCt(X_adj, nb_adj);
                    int Yround = RoundRatio62bitCt(Y_adj, nb_adj);
                    ulong zero_reduction = CtMask((ulong)(Xround == 0 ? 1 : 0)) & CtMask((ulong)(Yround == 0 ? 1 : 0));
                    valid_mask = CtBarrierU64(valid_mask & ~zero_reduction);
                    I64Complex b_final = default;
                    b_final.re = (long)Xround * b_shifted.re - (long)Yround * b_shifted.im;
                    b_final.im = (long)Xround * b_shifted.im + (long)Yround * b_shifted.re;
                    I64Complex d_final = default;
                    d_final.re = (long)Xround * d_shifted.re - (long)Yround * d_shifted.im;
                    d_final.im = (long)Xround * d_shifted.im + (long)Yround * d_shifted.re;
                    a.re -= (long)((ulong)b_final.re & valid_mask);
                    a.im -= (long)((ulong)b_final.im & valid_mask);
                    c.re -= (long)((ulong)d_final.re & valid_mask);
                    c.im -= (long)((ulong)d_final.im & valid_mask);
                    I32Complex u10_shift = CtShiftI32Complex(u10, (int)k);
                    I32Complex u11_shift = CtShiftI32Complex(u11, (int)k);
                    u10_shift = CtMulI32Complex(new I32Complex { re = Xround, im = Yround }, u10_shift);
                    u11_shift = CtMulI32Complex(new I32Complex { re = Xround, im = Yround }, u11_shift);
                    u00.re -= (int)((uint)u10_shift.re & (uint)valid_mask);
                    u00.im -= (int)((uint)u10_shift.im & (uint)valid_mask);
                    u01.re -= (int)((uint)u11_shift.re & (uint)valid_mask);
                    u01.im -= (int)((uint)u11_shift.im & (uint)valid_mask);
                    valid_steps += (int)(valid_mask & 1UL);
                }
                matrix[0][0] = u00;
                matrix[0][1] = u01;
                matrix[1][0] = u10;
                matrix[1][1] = u11;
                return valid_steps;
            }

            private int CeilLog2DiffU64(ulong a, ulong b)
            {
                int clz_a = BitOperations.LeadingZeroCount(a | 1UL);
                int clz_b = BitOperations.LeadingZeroCount(b | 1UL);
                int d = clz_b - clz_a;
                uint sign_bit = (uint)d >> 31;
                uint mask_neg = CtBarrierU32(0U - sign_bit);
                uint shift_b = (uint)d & ~mask_neg;
                uint shift_a = (uint)(-d) & mask_neg;
                ulong shifted_b = b << (int)shift_b;
                ulong shifted_a = a << (int)shift_a;
                int cond = (int)(shifted_b - shifted_a >> 63);
                return d + cond;
            }

            private void CtApplyMatrixGaussian(scoped Span<CtComplex> A, ref CtComplex B, scoped Span<Buffer2<I32Complex>> M,
                int extra_shift, ref CtComplex T1, ref CtComplex T2, int in_bits)
            {
                int wbits = in_bits + 1 + 32;
                int vbits = in_bits + 1;
                CtComplexMulSi(new Span<CtComplex>(ref T1), A, M[1][0], wbits);
                CtComplexShiftLeft(ref T2, ref B, extra_shift, in_bits + 1 - 27 > 0 ? in_bits + 1 - 27 : 0, wbits);
                CtComplexMulSi(new Span<CtComplex>(ref T2), new Span<CtComplex>(ref T2), M[0][1], wbits);
                CtComplexMulSi(A, A, M[0][0], wbits);
                CtComplexAdd(A, A, ref T2, vbits);
                CtComplexMulSi(new Span<CtComplex>(ref B), new Span<CtComplex>(ref B), M[1][1], wbits);
                CtComplexAdd(new Span<CtComplex>(ref B), new Span<CtComplex>(ref B), ref T1, vbits);
            }

            private void CtComplexAdd(scoped Span<CtComplex> res, scoped Span<CtComplex> A, ref CtComplex B, int vbits)
            {
                IbzAddAndSetBound(ref res[0].re, ref A[0].re, ref B.re, vbits);
                IbzAddAndSetBound(ref res[0].im, ref A[0].im, ref B.im, vbits);
            }

            private void CtComplexCondSwap(ulong mask, scoped Span<CtComplex> A, ref CtComplex B)
            {
                IbzCswap(ref A[0].re, ref B.re, mask);
                IbzCswap(ref A[0].im, ref B.im, mask);
            }

            private void CtComplexFromRows(ref CtComplex @out, ref Ibz re, ref Ibz im, int wbits)
            {
                IbzCopy(new Span<Ibz>(ref @out.re), ref re);
                IbzSetBoundCt(ref @out.re, wbits);
                IbzCopy(new Span<Ibz>(ref @out.im), ref im);
                IbzSetBoundCt(ref @out.im, wbits);
            }

            private void CtComplexMulSi(scoped Span<CtComplex> res, scoped Span<CtComplex> A, I32Complex scalar, int wbits)
            {
                Ibz t1 = default;
                Ibz t2 = default;
                Ibz res_re = default;
                IbzMulByIntAndSetBound(ref t1, ref A[0].re, scalar.re, wbits);
                IbzMulByIntAndSetBound(ref t2, ref A[0].im, -scalar.im, wbits);
                IbzAddAndSetBound(ref res_re, ref t1, ref t2, wbits);
                IbzMulByIntAndSetBound(ref t1, ref A[0].re, scalar.im, wbits);
                IbzMulByIntAndSetBound(ref t2, ref A[0].im, scalar.re, wbits);
                IbzAddAndSetBound(ref res[0].im, ref t1, ref t2, wbits);
                res[0].re = res_re;
            }

            private void CtComplexSetBound(ref CtComplex a, int wbits)
            {
                IbzSetBoundCt(ref a.re, wbits);
                IbzSetBoundCt(ref a.im, wbits);
            }

            private void CtComplexShiftLeft(ref CtComplex res, ref CtComplex A, int extra_shift, int max_shift, int wbits)
            {
                IbzCtShl(ref res.re, ref A.re, extra_shift, max_shift, wbits);
                IbzCtShl(ref res.im, ref A.im, extra_shift, max_shift, wbits);
            }

            private uint CtComplexSizeinbase2(ref CtComplex A)
            {
                uint bits_re = (uint)IbzBitsizeCt(ref A.re);
                uint bits_im = (uint)IbzBitsizeCt(ref A.im);
                return CtMaxU32(bits_re, bits_im);
            }

            private I32Complex CtMulI32Complex(I32Complex a, I32Complex b)
            {
                return new I32Complex { re = a.re * b.re - a.im * b.im, im = a.re * b.im + a.im * b.re };
            }

            private ulong CtNorm64Approx(I64Complex a)
            {
                return CtSqrHigh(a.re) + CtSqrHigh(a.im);
            }

            private I32Complex CtShiftI32Complex(I32Complex a, int k)
            {
                return new I32Complex { re = (int)((uint)a.re << k), im = (int)((uint)a.im << k) };
            }

            private I64Complex CtShiftI64Complex(I64Complex a, int k)
            {
                return new I64Complex { re = (long)((ulong)a.re << k), im = (long)((ulong)a.im << k) };
            }

            private void CtSwapI32Complex(uint mask, ref I32Complex a, ref I32Complex b)
            {
                CtSwapI32(mask, new Span<int>(ref a.re), new Span<int>(ref b.re));
                CtSwapI32(mask, new Span<int>(ref a.im), new Span<int>(ref b.im));
            }

            private void CtSwapI64Complex(ulong mask, ref I64Complex a, ref I64Complex b)
            {
                CtSwapI64(mask, new Span<long>(ref a.re), new Span<long>(ref b.re));
                CtSwapI64(mask, new Span<long>(ref a.im), new Span<long>(ref b.im));
            }

            private void CtZiHermitian(ref CtComplex h, ref CtComplex v1, ref CtComplex v2, ref CtComplex w1, ref CtComplex w2, ref Ibz p, int hbits)
            {
                Ibz t1 = default;
                Ibz t2 = default;
                Ibz t3 = default;
                Ibz acc = default;
                IbzMul(ref t1, ref v2.re, ref w2.re);
                IbzSetBoundCt(ref t1, hbits);
                IbzMul(ref t2, ref v2.im, ref w2.im);
                IbzSetBoundCt(ref t2, hbits);
                IbzAddAndSetBound(ref t3, ref t1, ref t2, hbits);
                IbzMul(ref acc, ref t3, ref p);
                IbzSetBoundCt(ref acc, hbits);
                IbzMul(ref t1, ref v1.re, ref w1.re);
                IbzSetBoundCt(ref t1, hbits);
                IbzMul(ref t2, ref v1.im, ref w1.im);
                IbzSetBoundCt(ref t2, hbits);
                IbzAddAndSetBound(ref t3, ref t1, ref t2, hbits);
                IbzAddAndSetBound(ref h.re, ref t3, ref acc, hbits);
                IbzMul(ref t1, ref v2.re, ref w2.im);
                IbzSetBoundCt(ref t1, hbits);
                IbzMul(ref t2, ref v2.im, ref w2.re);
                IbzSetBoundCt(ref t2, hbits);
                IbzSub(ref t3, ref t1, ref t2);
                IbzSetBoundCt(ref t3, hbits);
                IbzMul(ref acc, ref t3, ref p);
                IbzSetBoundCt(ref acc, hbits);
                IbzMul(ref t1, ref v1.re, ref w1.im);
                IbzSetBoundCt(ref t1, hbits);
                IbzMul(ref t2, ref v1.im, ref w1.re);
                IbzSetBoundCt(ref t2, hbits);
                IbzSub(ref t3, ref t1, ref t2);
                IbzSetBoundCt(ref t3, hbits);
                IbzAddAndSetBound(ref h.im, ref t3, ref acc, hbits);
            }

            private void LehmerGaussian(ref CtComplex AA, ref CtComplex BB, ref CtComplex CC, ref CtComplex DD, scoped Span<CtComplex> EE,
                ref CtComplex FF, int outer_iters, int in_bits)
            {
                Span<Buffer2<I32Complex>> M = stackalloc Buffer2<I32Complex>[2];
                M.Clear();
                CtComplex TT1 = default;
                CtComplex TT2 = default;
                for (int i = 0; i < outer_iters; i++)
                {
                    int bits_a = (int)CtComplexSizeinbase2(ref AA);
                    int bits_b = (int)CtComplexSizeinbase2(ref BB);
                    int bits_c = (int)CtComplexSizeinbase2(ref CC);
                    int bits_d = (int)CtComplexSizeinbase2(ref DD);
                    int bits_v1 = CtMax(bits_a, bits_c);
                    int bits_v2 = CtMax(bits_b, bits_d);
                    ulong swap_mask = CtMask((ulong)(bits_v1 < bits_v2 ? 1 : 0));
                    CtComplexCondSwap(swap_mask, new Span<CtComplex>(ref AA), ref BB);
                    CtComplexCondSwap(swap_mask, new Span<CtComplex>(ref CC), ref DD);
                    if (!EE.IsEmpty)
                    {
                        CtComplexCondSwap(swap_mask, EE, ref FF);
                    }
                    CtSwapI32((uint)swap_mask, new Span<int>(ref bits_v1), new Span<int>(ref bits_v2));
                    int rho = bits_v1 - bits_v2 + 1;
                    int bits_from_v1 = CtSelect32(bits_v1 >= 59 ? 1 : 0, bits_v1 - 59, 0);
                    int large_diff = rho >= 27 ? 1 : 0;
                    int bfv2_ideal = bits_v2 - 33;
                    bfv2_ideal = CtMax0(bfv2_ideal);
                    int bits_from_v2 = CtSelect32(large_diff, bfv2_ideal, bits_from_v1);
                    int extra_shift = CtSelect32(large_diff, rho - 27, 0);
                    I64Complex pa = default;
                    pa.re = IbzExtractI64(ref AA.re, bits_from_v1);
                    pa.im = IbzExtractI64(ref AA.im, bits_from_v1);
                    I64Complex pb = default;
                    pb.re = IbzExtractI64(ref BB.re, bits_from_v2);
                    pb.im = IbzExtractI64(ref BB.im, bits_from_v2);
                    I64Complex pc = default;
                    pc.re = IbzExtractI64(ref CC.re, bits_from_v1);
                    pc.im = IbzExtractI64(ref CC.im, bits_from_v1);
                    I64Complex pd = default;
                    pd.re = IbzExtractI64(ref DD.re, bits_from_v2);
                    pd.im = IbzExtractI64(ref DD.im, bits_from_v2);
                    LG_gaussian_inner(pa, pb, pc, pd, M, (ulong)((large_diff == 0) ? 1 : 0), bits_from_v1, bits_from_v2);
                    CtApplyMatrixGaussian(new Span<CtComplex>(ref AA), ref BB, M, extra_shift, ref TT1, ref TT2, in_bits);
                    CtApplyMatrixGaussian(new Span<CtComplex>(ref CC), ref DD, M, extra_shift, ref TT1, ref TT2, in_bits);
                    if (!EE.IsEmpty)
                    {
                        CtApplyMatrixGaussian(EE, ref FF, M, extra_shift, ref TT1, ref TT2, in_bits);
                    }
                }
                CtComplexCondSwap(~0UL, new Span<CtComplex>(ref AA), ref BB);
                CtComplexCondSwap(~0UL, new Span<CtComplex>(ref CC), ref DD);
                if (!EE.IsEmpty)
                {
                    CtComplexCondSwap(~0UL, EE, ref FF);
                }
                OrientCanonical(new Span<CtComplex>(ref AA), new Span<CtComplex>(ref CC), EE, default);
                OrientCanonical(new Span<CtComplex>(ref BB), new Span<CtComplex>(ref DD), new Span<CtComplex>(ref FF), default);
            }

            private void OrientCanonical(scoped Span<CtComplex> key, scoped Span<CtComplex> X, scoped Span<CtComplex> Y, scoped Span<CtComplex> Z)
            {
                ulong neg_re = (ulong)~IbzIsPositive(new Span<Ibz>(ref key[0].re));
                ulong neg_im = (ulong)~IbzIsPositive(new Span<Ibz>(ref key[0].im));
                ulong swap_mask = neg_re ^ neg_im;
                for (int t = 0; t < 4; t++)
                {
                    var target = t == 0 ? key : t == 1 ? X : t == 2 ? Y : Z;
                    if (target.IsEmpty)
                    {
                        continue;
                    }
                    IbzCswap(ref target[0].re, ref target[0].im, swap_mask);
                    IbzCneg(ref target[0].re, new Span<Ibz>(ref target[0].re), swap_mask);
                }
                ulong neg_mask = (ulong)(~IbzIsPositive(new Span<Ibz>(ref key[0].re)) | ~IbzIsPositive(new Span<Ibz>(ref key[0].im)));
                for (int t2 = 0; t2 < 4; t2++)
                {
                    var target = t2 == 0 ? key : t2 == 1 ? X : t2 == 2 ? Y : Z;
                    if (target.IsEmpty)
                    {
                        continue;
                    }
                    IbzCneg(ref target[0].re, new Span<Ibz>(ref target[0].re), neg_mask);
                    IbzCneg(ref target[0].im, new Span<Ibz>(ref target[0].im), neg_mask);
                }
            }

            private void QuatWriteZiColumnPair(ref IbzMat4x4 basis, int c, ref CtComplex z1, ref CtComplex z2, int wbits)
            {
                IbzCopy(((Span<Ibz>)basis.m[0]).Slice(c), ref z1.re);
                IbzCopy(((Span<Ibz>)basis.m[1]).Slice(c), ref z1.im);
                IbzCopy(((Span<Ibz>)basis.m[2]).Slice(c), ref z2.re);
                IbzCopy(((Span<Ibz>)basis.m[3]).Slice(c), ref z2.im);
                IbzNeg(ref basis.m[0][c + 1], ref z1.im);
                IbzCopy(((Span<Ibz>)basis.m[1]).Slice(c + 1), ref z1.re);
                IbzNeg(ref basis.m[2][c + 1], ref z2.im);
                IbzCopy(((Span<Ibz>)basis.m[3]).Slice(c + 1), ref z2.re);
                for (int r = 0; r < 4; r++)
                {
                    IbzSetBoundCt(ref basis.m[r][c], wbits);
                    IbzSetBoundCt(ref basis.m[r][c + 1], wbits);
                }
            }

            private int RoundRatio62bitCt(long A, ulong B)
            {
                ulong max_abs = CtAbs64(A);
                ulong T1 = B >> 1;
                ulong T2 = B + T1;
                uint is_1 = (uint)(max_abs > T1 ? 1 : 0);
                uint is_2 = (uint)(max_abs > T2 ? 1 : 0);
                uint res_abs = is_1 + is_2;
                uint sign_mask = (uint)(A >> 63);
                uint res = (res_abs ^ sign_mask) - sign_mask;
                return (int)res;
            }

            private void QuatLllReduceO0Ideal(ref QuatLattice reduced, ref QuatLattice hnf, ref QuatAlg alg, int bound)
            {
                Ibz s = default;
                s.limbs[0] = 0xe2e0ee249760d331UL; s.limbs[1] = 0x132a9cec95d0b5c1UL; s.limbs[2] = 0x6ed9eba16UL; s.bitlen = 164;
                IbzSetBoundCt(ref s, 164);
                int in_bits = bound > 164 ? bound : 164;
                int wbits = in_bits + 1;
                int hbits = 2 * (in_bits + 1) + 326 + 3;
                CtComplex AA = default;
                CtComplex BB = default;
                CtComplex CC = default;
                CtComplex DD = default;
                CtComplex EE = default;
                CtComplex FF = default;
                CtComplexFromRows(ref AA, ref hnf.basis.m[0][0], ref hnf.basis.m[1][0], wbits);
                CtComplexFromRows(ref EE, ref hnf.basis.m[2][0], ref hnf.basis.m[3][0], wbits);
                CtComplexFromRows(ref BB, ref hnf.basis.m[0][2], ref hnf.basis.m[1][2], wbits);
                CtComplexFromRows(ref FF, ref hnf.basis.m[2][2], ref hnf.basis.m[3][2], wbits);
                IbzMul(ref CC.re, ref EE.re, ref s);
                IbzSetBoundCt(ref CC.re, wbits);
                IbzMul(ref CC.im, ref EE.im, ref s);
                IbzSetBoundCt(ref CC.im, wbits);
                IbzMul(ref DD.re, ref FF.re, ref s);
                IbzSetBoundCt(ref DD.re, wbits);
                IbzMul(ref DD.im, ref FF.im, ref s);
                IbzSetBoundCt(ref DD.im, wbits);
                LehmerGaussian(ref AA, ref BB, ref CC, ref DD, new Span<CtComplex>(ref EE), ref FF,
                    (((in_bits - 163 > 0 ? in_bits - 163 : 0) + 1) / 2 + 1 + 27 - 2) / 26 + 4, in_bits);
                CtComplex H = default;
                CtZiHermitian(ref H, ref AA, ref EE, ref BB, ref FF, ref alg.p, hbits);
                OrientCanonical(new Span<CtComplex>(ref H), new Span<CtComplex>(ref BB), new Span<CtComplex>(ref DD), new Span<CtComplex>(ref FF));
                CtComplexSetBound(ref AA, wbits);
                CtComplexSetBound(ref BB, wbits);
                CtComplexSetBound(ref CC, wbits);
                CtComplexSetBound(ref DD, wbits);
                CtComplexSetBound(ref EE, wbits);
                CtComplexSetBound(ref FF, wbits);
                QuatWriteZiColumnPair(ref reduced.basis, 0, ref AA, ref EE, wbits);
                QuatWriteZiColumnPair(ref reduced.basis, 2, ref BB, ref FF, wbits);
                IbzCopy(new Span<Ibz>(ref reduced.denom), ref hnf.denom);
            }
        }
    }
}
