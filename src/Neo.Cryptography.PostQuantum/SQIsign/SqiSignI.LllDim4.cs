// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.LllDim4.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/lll/lll_dim4.c

using System;
using System.Numerics;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void BitonicSort32(scoped Span<Ibz> key, scoped Span<Buffer4<sbyte>> tv)
            {
                for (int idx = 0; idx < 32; idx++)
                {
                    IbzSetBoundCt(ref key[idx], 866);
                }
                for (int k = 2; k <= 32; k <<= 1)
                {
                    for (int j = k >> 1; j > 0; j >>= 1)
                    {
                        for (int i = 0; i < 32; i++)
                        {
                            int l = i ^ j;
                            if (l > i)
                            {
                                int ascending = (i & k) == 0 ? 1 : 0;
                                Cex(key, tv, i, l, ascending);
                            }
                        }
                    }
                }
            }

            private void Cex(scoped Span<Ibz> key, scoped Span<Buffer4<sbyte>> tv, int i, int l, int ascending)
            {
                ulong lt = IbzCtLtMask(ref key[l], ref key[i]);
                ulong swap_mask = ascending != 0 ? lt : ~lt;
                IbzCswap(ref key[i], ref key[l], swap_mask);
                for (int c = 0; c < 4; c++)
                {
                    CtSwapI8(swap_mask, ((Span<sbyte>)tv[i]).Slice(c), ((Span<sbyte>)tv[l]).Slice(c));
                }
            }

            private sbyte CtCnegI8(ulong mask, sbyte v)
            {
                sbyte m = (sbyte)CtBarrierDigit(mask);
                return (sbyte)((int)(sbyte)(-(int)v) & (int)m | (int)v & ~(int)m);
            }

            private void CtLllTour4(ref FpLdl st, int P)
            {
                for (int t = 0; t < 63 - BitOperations.LeadingZeroCount((ulong)582) + 4; t++)
                {
                    CtReduceBlock(ref st, 1, P, 3 * t + 0);
                    CtReduceBlock(ref st, 0, P, 3 * t + 1);
                    CtReduceBlock(ref st, 2, P, 3 * t + 2);
                }
            }

            private void CtMinkowskiReduce(ref CtMkResult @out, ref FpLdl st, int P)
            {
                Span<Ibz> key = stackalloc Ibz[32];
                key.Clear();
                Span<Buffer4<sbyte>> tv = stackalloc Buffer4<sbyte>[32];
                tv.Clear();
                GenCandidates(key, tv, (Span<Buffer4<Ibz>>)@out.G, ref st, P);
                BitonicSort32(key, tv);
                SelectBasis((Span<Buffer4<sbyte>>)@out.T, tv);
                CtMkCanonicalizeT((Span<Buffer4<sbyte>>)@out.T, (Span<Buffer4<Ibz>>)@out.G);
                Span<Buffer4<long>> V = stackalloc Buffer4<long>[4];
                V.Clear();
                CtMkInvertTransposeInt(V, (Span<Buffer4<sbyte>>)@out.T);
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        Ibz acc = default;
                        IbzSet(ref acc, 0L, 2);
                        IbzSetBoundCt(ref acc, 288);
                        for (int c = 0; c < 4; c++)
                        {
                            Ibz term = default;
                            IbzMulByIntAndSetBound(ref term, ref st.Ainv[i][c], (int)V[j][c], 288);
                            IbzAdd(ref acc, ref acc, ref term);
                            IbzSetBoundCt(ref acc, 288);
                        }
                        IbzCopy(((Span<Ibz>)@out.Ainv_total[i]).Slice(j), ref acc);
                    }
                }
            }

            private void CtMkBuildGram(scoped Span<Buffer4<Ibz>> G, ref FpLdl st, int P)
            {
                Span<Buffer4<Ibz>> DL = stackalloc Buffer4<Ibz>[4];
                DL.Clear();
                for (int i = 0; i < 4; i++)
                {
                    for (int k = 0; k < i; k++)
                    {
                        IbzCtHighmulP(ref DL[k][i], ref st.D[k], ref st.L[i][k], P, 866);
                    }
                    IbzCopy(((Span<Ibz>)DL[i]).Slice(i), ref st.D[i]);
                    IbzSetBoundCt(ref DL[i][i], 866);
                }
                for (int i2 = 0; i2 < 4; i2++)
                {
                    for (int j = 0; j <= i2; j++)
                    {
                        Ibz acc = default;
                        IbzCopy(new Span<Ibz>(ref acc), ref DL[j][i2]);
                        IbzSetBoundCt(ref acc, 866);
                        for (int k2 = 0; k2 < j; k2++)
                        {
                            Ibz p = default;
                            IbzCtHighmulP(ref p, ref DL[k2][i2], ref st.L[j][k2], P, 866);
                            IbzAdd(ref acc, ref acc, ref p);
                            IbzSetBoundCt(ref acc, 866);
                        }
                        IbzCopy(((Span<Ibz>)G[i2]).Slice(j), ref acc);
                    }
                }
            }

            private void CtMkCanonicalizeT(scoped Span<Buffer4<sbyte>> T, scoped Span<Buffer4<Ibz>> G)
            {
                for (int i = 1; i < 4; i++)
                {
                    Ibz ip = default;
                    CtMkEvalInner(ref ip, G, (Span<sbyte>)T[0], (Span<sbyte>)T[i]);
                    ulong neg = ~(ulong)IbzIsPositive(new Span<Ibz>(ref ip));
                    for (int c = 0; c < 4; c++)
                    {
                        T[i][c] = CtCnegI8(neg, T[i][c]);
                    }
                }
            }

            private void CtMkEvalInner(ref Ibz ip, scoped Span<Buffer4<Ibz>> G, scoped Span<sbyte> t, scoped Span<sbyte> u)
            {
                Ibz total = default;
                IbzSet(ref total, 0L, 2);
                IbzSetBoundCt(ref total, 866);
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j <= i; j++)
                    {
                        Ibz term = default;
                        int coeff = i == j ? (int)t[i] * (int)u[i] : (int)t[i] * (int)u[j] + (int)t[j] * (int)u[i];
                        IbzMulByIntAndSetBound(ref term, ref G[i][j], coeff, 866);
                        IbzAdd(ref total, ref total, ref term);
                        IbzSetBoundCt(ref total, 866);
                    }
                }
                IbzCopy(new Span<Ibz>(ref ip), ref total);
            }

            private void CtMkEvalNorm(ref Ibz norm, scoped Span<Buffer4<Ibz>> G, scoped Span<sbyte> t)
            {
                Ibz total = default;
                IbzSet(ref total, 0L, 2);
                IbzSetBoundCt(ref total, 866);
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j <= i; j++)
                    {
                        Ibz term = default;
                        int coeff = (int)t[i] * (int)t[j] * (i == j ? 1 : 2);
                        IbzMulByIntAndSetBound(ref term, ref G[i][j], coeff, 866);
                        IbzAdd(ref total, ref total, ref term);
                        IbzSetBoundCt(ref total, 866);
                    }
                }
                IbzCopy(new Span<Ibz>(ref norm), ref total);
            }

            private void CtMkInvertTransposeInt(scoped Span<Buffer4<long>> V, scoped Span<Buffer4<sbyte>> T)
            {
                Span<Buffer4<long>> U = stackalloc Buffer4<long>[4];
                U.Clear();
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        U[i][j] = (long)T[i][j];
                    }
                }
                long m01 = U[0][0] * U[1][1] - U[0][1] * U[1][0];
                long m02 = U[0][0] * U[1][2] - U[0][2] * U[1][0];
                long m03 = U[0][0] * U[1][3] - U[0][3] * U[1][0];
                long m12 = U[0][1] * U[1][2] - U[0][2] * U[1][1];
                long m13 = U[0][1] * U[1][3] - U[0][3] * U[1][1];
                long m23 = U[0][2] * U[1][3] - U[0][3] * U[1][2];
                long n01 = U[2][0] * U[3][1] - U[2][1] * U[3][0];
                long n02 = U[2][0] * U[3][2] - U[2][2] * U[3][0];
                long n03 = U[2][0] * U[3][3] - U[2][3] * U[3][0];
                long n12 = U[2][1] * U[3][2] - U[2][2] * U[3][1];
                long n13 = U[2][1] * U[3][3] - U[2][3] * U[3][1];
                long n23 = U[2][2] * U[3][3] - U[2][3] * U[3][2];
                Span<Buffer4<long>> C = stackalloc Buffer4<long>[4];
                C.Clear();
                C[0][0] = U[1][1] * n23 - U[1][2] * n13 + U[1][3] * n12;
                C[0][1] = -(U[1][0] * n23 - U[1][2] * n03 + U[1][3] * n02);
                C[0][2] = U[1][0] * n13 - U[1][1] * n03 + U[1][3] * n01;
                C[0][3] = -(U[1][0] * n12 - U[1][1] * n02 + U[1][2] * n01);
                C[1][0] = -(U[0][1] * n23 - U[0][2] * n13 + U[0][3] * n12);
                C[1][1] = U[0][0] * n23 - U[0][2] * n03 + U[0][3] * n02;
                C[1][2] = -(U[0][0] * n13 - U[0][1] * n03 + U[0][3] * n01);
                C[1][3] = U[0][0] * n12 - U[0][1] * n02 + U[0][2] * n01;
                C[2][0] = U[3][1] * m23 - U[3][2] * m13 + U[3][3] * m12;
                C[2][1] = -(U[3][0] * m23 - U[3][2] * m03 + U[3][3] * m02);
                C[2][2] = U[3][0] * m13 - U[3][1] * m03 + U[3][3] * m01;
                C[2][3] = -(U[3][0] * m12 - U[3][1] * m02 + U[3][2] * m01);
                C[3][0] = -(U[2][1] * m23 - U[2][2] * m13 + U[2][3] * m12);
                C[3][1] = U[2][0] * m23 - U[2][2] * m03 + U[2][3] * m02;
                C[3][2] = -(U[2][0] * m13 - U[2][1] * m03 + U[2][3] * m01);
                C[3][3] = U[2][0] * m12 - U[2][1] * m02 + U[2][2] * m01;
                long det_U = 0L;
                for (int j2 = 0; j2 < 4; j2++)
                {
                    det_U += U[0][j2] * C[0][j2];
                }
                for (int i2 = 0; i2 < 4; i2++)
                {
                    for (int j3 = 0; j3 < 4; j3++)
                    {
                        V[i2][j3] = C[i2][j3] * det_U;
                    }
                }
            }

            private int CtMkT0Floor(ref FpLdl st, scoped Span<sbyte> t123, int P)
            {
                Ibz shift = default;
                IbzSet(ref shift, 0L, 2);
                IbzSetBoundCt(ref shift, 896);
                for (int j = 1; j <= 3; j++)
                {
                    Ibz term = default;
                    IbzMulByIntAndSetBound(ref term, ref st.L[j][0], (int)t123[j - 1], 896);
                    IbzAdd(ref shift, ref shift, ref term);
                    IbzSetBoundCt(ref shift, 896);
                }
                Ibz neg_shift = default;
                Ibz t0f = default;
                IbzNeg(ref neg_shift, ref shift);
                IbzSetBoundCt(ref neg_shift, 896);
                IbzCtShift(ref t0f, ref neg_shift, -P, 896, 272);
                int t0 = IbzGet(ref t0f);
                return t0;
            }

            private void CtReduceBlock(ref FpLdl st, int k, int P, int round)
            {
                int kp1 = k + 1;
                QuatLllGram2 g = default;
                QuatLllMaterialiseBlock(ref g, ref st.D[k], ref st.D[kp1], ref st.L[kp1][k], P);
                Span<Buffer2<Ibz>> U = stackalloc Buffer2<Ibz>[2];
                U.Clear();
                QuatLllGramLehmer(ref g, U, LgOuterItsForRound(round));
                FpUpdateBlock(ref st, k, U, P);
                FpSizeReduceFrom(ref st, k, P);
            }

            private sbyte CtSel8(int cond, sbyte a, sbyte b)
            {
                sbyte mask = (sbyte)CtBarrierI32(-(cond != 0 ? 1 : 0));
                return (sbyte)((int)a & (int)mask | (int)b & ~(int)mask);
            }

            private void CtSwapI8(ulong mask, scoped Span<sbyte> a, scoped Span<sbyte> b)
            {
                sbyte m = (sbyte)CtBarrierDigit(mask);
                sbyte t = (sbyte)(((int)a[0] ^ (int)b[0]) & (int)m);
                a[0] = (sbyte)((int)a[0] ^ (int)t);
                b[0] = (sbyte)((int)b[0] ^ (int)t);
            }

            private void FpLdlInitDual(ref FpLdl st, ref Ibz twoN, ref Ibz B, ref Ibz C, ref Ibz Dq, ref Ibz E, ref Ibz p, int P)
            {
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzSet(ref st.L[i][j], 0L, 2);
                        IbzSetBoundCt(ref st.L[i][j], 896);
                    }
                }
                for (int i2 = 0; i2 < 4; i2++)
                {
                    IbzSet(ref st.L[i2][i2], 1L, 2);
                    IbzMul2exp(ref st.L[i2][i2], ref st.L[i2][i2], (uint)P);
                    IbzSetBoundCt(ref st.L[i2][i2], 896);
                }
                Ibz twoN_sq = default;
                IbzMul(ref twoN_sq, ref twoN, ref twoN);
                IbzCtShift(ref twoN_sq, ref twoN_sq, -134, 134, 826);
                IbzCopy((Span<Ibz>)st.D, ref twoN_sq);
                IbzCopy(((Span<Ibz>)st.D).Slice(1), ref twoN_sq);
                Ibz p_local = default;
                IbzCopy(new Span<Ibz>(ref p_local), ref p);
                IbzCtShift(ref p_local, ref p_local, -134, 134, 826);
                IbzCopy(((Span<Ibz>)st.D).Slice(2), ref p_local);
                IbzCopy(((Span<Ibz>)st.D).Slice(3), ref p_local);
                Ibz R = default;
                int s2N = 0;
                IbzCtFpRecip(ref R, new Span<int>(ref s2N), ref twoN, P, 5);
                int max_shift = IbzGetBound(ref twoN);
                SetNegRatio(ref st.L[2][0], ref E, ref R, s2N, max_shift);
                SetNegRatio(ref st.L[2][1], ref Dq, ref R, s2N, max_shift);
                SetNegRatio(ref st.L[3][0], ref C, ref R, s2N, max_shift);
                SetNegRatio(ref st.L[3][1], ref B, ref R, s2N, max_shift);
                for (int i3 = 0; i3 < 4; i3++)
                {
                    for (int j2 = 0; j2 < 4; j2++)
                    {
                        IbzSet(ref st.Ainv[i3][j2], (long)(i3 == j2 ? 1 : 0), 2);
                        IbzSetBoundCt(ref st.Ainv[i3][j2], 256);
                    }
                }
                FpSizeReduceFrom(ref st, 0, P);
            }

            private void FpSizeReduceFrom(ref FpLdl st, int k, int P)
            {
                for (int r = k; r < 4; r++)
                {
                    for (int j = r - 1; j >= 0; j--)
                    {
                        Ibz q = default;
                        IbzCtRoundShiftLimb(ref q, ref st.L[r][j], P, 256);
                        for (int m = 0; m < j; m++)
                        {
                            Ibz prod = default;
                            Ibz newv = default;
                            IbzSetBoundCt(ref st.L[j][m], 640);
                            IbzMul(ref prod, ref st.L[j][m], ref q);
                            IbzSetBoundCt(ref prod, 896);
                            IbzSub(ref newv, ref st.L[r][m], ref prod);
                            IbzSetBoundCt(ref newv, 896);
                            IbzCopy(((Span<Ibz>)st.L[r]).Slice(m), ref newv);
                        }
                        {
                            Ibz prod2 = default;
                            Ibz newv2 = default;
                            IbzMul2exp(ref prod2, ref q, (uint)P);
                            IbzSetBoundCt(ref prod2, 896);
                            IbzSub(ref newv2, ref st.L[r][j], ref prod2);
                            IbzSetBoundCt(ref newv2, 896);
                            IbzCopy(((Span<Ibz>)st.L[r]).Slice(j), ref newv2);
                        }
                        for (int i = 0; i < 4; i++)
                        {
                            Ibz prod3 = default;
                            Ibz newv3 = default;
                            IbzMul(ref prod3, ref st.Ainv[i][r], ref q);
                            IbzSetBoundCt(ref prod3, 512);
                            IbzAdd(ref newv3, ref st.Ainv[i][j], ref prod3);
                            IbzSetBoundCt(ref newv3, 256);
                            IbzCopy(((Span<Ibz>)st.Ainv[i]).Slice(j), ref newv3);
                        }
                    }
                }
            }

            private void FpUpdateBlock(ref FpLdl st, int k, scoped Span<Buffer2<Ibz>> U, int P)
            {
                int kp1 = k + 1;
                Ibz mu_old = default;
                IbzCopy(new Span<Ibz>(ref mu_old), ref st.L[kp1][k]);
                IbzSetBoundCt(ref mu_old, 896);
                Ibz u00 = default;
                Ibz u01 = default;
                Ibz u10 = default;
                Ibz u11 = default;
                IbzCopy(new Span<Ibz>(ref u00), ref U[0][0]);
                IbzSetBoundCt(ref u00, 256);
                IbzCopy(new Span<Ibz>(ref u01), ref U[0][1]);
                IbzSetBoundCt(ref u01, 256);
                IbzCopy(new Span<Ibz>(ref u10), ref U[1][0]);
                IbzSetBoundCt(ref u10, 256);
                IbzCopy(new Span<Ibz>(ref u11), ref U[1][1]);
                IbzSetBoundCt(ref u11, 256);
                Ibz t1 = default;
                Ibz t2 = default;
                Ibz det = default;
                IbzMul(ref t1, ref u00, ref u11);
                IbzSetBoundCt(ref t1, 512);
                IbzMul(ref t2, ref u01, ref u10);
                IbzSetBoundCt(ref t2, 512);
                IbzSub(ref det, ref t1, ref t2);
                IbzSetBoundCt(ref det, 32);
                ulong negate_det = IbzCtLtMask(ref det, ref _ibzConstZero);
                Ibz s0 = default;
                Ibz m0 = default;
                Ibz eta0 = default;
                IbzMul2exp(ref s0, ref u00, (uint)P);
                IbzMul(ref m0, ref mu_old, ref u10);
                IbzAdd(ref eta0, ref s0, ref m0);
                IbzSetBoundCt(ref eta0, P + 2);
                Ibz s1 = default;
                Ibz m1 = default;
                Ibz eta1 = default;
                IbzMul2exp(ref s1, ref u01, (uint)P);
                IbzSetBoundCt(ref s1, 896);
                IbzMul(ref m1, ref mu_old, ref u11);
                IbzAdd(ref eta1, ref s1, ref m1);
                IbzSetBoundCt(ref m1, 896);
                IbzSetBoundCt(ref eta1, 896);
                Ibz eta0_sq = default;
                IbzCtHighmulP(ref eta0_sq, ref eta0, ref eta0, P, P + 2);
                Ibz g00 = default;
                Ibz g01 = default;
                {
                    Ibz term1 = default;
                    Ibz term2 = default;
                    IbzCtHighmulP(ref term1, ref eta0_sq, ref st.D[k], P, 826);
                    IbzMul(ref term2, ref st.D[kp1], ref u10);
                    IbzSetBoundCt(ref term2, 826);
                    IbzMul(ref term2, ref term2, ref u10);
                    IbzSetBoundCt(ref term2, 826);
                    IbzAdd(ref g00, ref term1, ref term2);
                    IbzSetBoundCt(ref g00, 826);
                }
                {
                    Ibz eta0_eta1 = default;
                    Ibz term12 = default;
                    Ibz term22 = default;
                    IbzCtHighmulP(ref eta0_eta1, ref eta0, ref eta1, P, 826);
                    IbzCtHighmulP(ref term12, ref eta0_eta1, ref st.D[k], P, 826);
                    IbzMul(ref term22, ref st.D[kp1], ref u10);
                    IbzSetBoundCt(ref term22, 826);
                    IbzMul(ref term22, ref term22, ref u11);
                    IbzSetBoundCt(ref term22, 826);
                    IbzAdd(ref g01, ref term12, ref term22);
                    IbzSetBoundCt(ref g01, 826);
                }
                Ibz inv_g00 = default;
                int s_g00 = 0;
                IbzCtFpRecip(ref inv_g00, new Span<int>(ref s_g00), ref g00, P, 5);
                Ibz new_mu = default;
                IbzCtHighmulS(ref new_mu, ref g01, ref inv_g00, -s_g00, 896, 896);
                Ibz temp_inv = default;
                IbzCtHighmulS(ref temp_inv, ref st.D[k + 1], ref inv_g00, -s_g00, 826, 826);
                IbzCtHighmulP(ref st.D[kp1], ref temp_inv, ref st.D[k], P, 826);
                IbzCopy(((Span<Ibz>)st.D).Slice(k), ref g00);
                IbzSetBoundCt(ref st.D[k], 826);
                IbzCopy(((Span<Ibz>)st.L[kp1]).Slice(k), ref new_mu);
                IbzSetBoundCt(ref st.L[kp1][k], 896);
                for (int j = 0; j < k; j++)
                {
                    Ibz a1 = default;
                    Ibz a2 = default;
                    Ibz newLk = default;
                    IbzMul(ref a1, ref st.L[k][j], ref u00);
                    IbzSetBoundCt(ref a1, 896);
                    IbzMul(ref a2, ref st.L[kp1][j], ref u10);
                    IbzSetBoundCt(ref a2, 896);
                    IbzAdd(ref newLk, ref a1, ref a2);
                    IbzSetBoundCt(ref newLk, 896);
                    Ibz b1 = default;
                    Ibz b2 = default;
                    Ibz newLkp1 = default;
                    IbzMul(ref b1, ref st.L[k][j], ref u01);
                    IbzSetBoundCt(ref b1, 896);
                    IbzMul(ref b2, ref st.L[kp1][j], ref u11);
                    IbzSetBoundCt(ref b2, 896);
                    IbzAdd(ref newLkp1, ref b1, ref b2);
                    IbzSetBoundCt(ref newLkp1, 896);
                    IbzCopy(((Span<Ibz>)st.L[k]).Slice(j), ref newLk);
                    IbzSetBoundCt(ref st.L[k][j], 896);
                    IbzCopy(((Span<Ibz>)st.L[kp1]).Slice(j), ref newLkp1);
                    IbzSetBoundCt(ref st.L[kp1][j], 896);
                }
                for (int i = kp1 + 1; i < 4; i++)
                {
                    Ibz old_Lik = default;
                    Ibz old_Likp1 = default;
                    IbzCopy(new Span<Ibz>(ref old_Lik), ref st.L[i][k]);
                    IbzCopy(new Span<Ibz>(ref old_Likp1), ref st.L[i][kp1]);
                    Ibz M_ikp1 = default;
                    IbzCtHighmulP(ref M_ikp1, ref mu_old, ref old_Likp1, P, 896);
                    Ibz e0a = default;
                    Ibz e0b = default;
                    Ibz eta0_L = default;
                    IbzMul(ref e0a, ref old_Likp1, ref u00);
                    IbzSetBoundCt(ref e0a, 896);
                    IbzMul(ref e0b, ref M_ikp1, ref u10);
                    IbzSetBoundCt(ref e0b, 896);
                    IbzAdd(ref eta0_L, ref e0a, ref e0b);
                    IbzSetBoundCt(ref eta0_L, 896);
                    Ibz e1a = default;
                    Ibz e1b = default;
                    Ibz eta1_L = default;
                    IbzMul(ref e1a, ref old_Likp1, ref u01);
                    IbzSetBoundCt(ref e1a, 896);
                    IbzMul(ref e1b, ref M_ikp1, ref u11);
                    IbzSetBoundCt(ref e1b, 896);
                    IbzAdd(ref eta1_L, ref e1a, ref e1b);
                    IbzSetBoundCt(ref eta1_L, 896);
                    Ibz u10_Lik = default;
                    Ibz term_kp1 = default;
                    IbzMul(ref u10_Lik, ref old_Lik, ref u10);
                    IbzSetBoundCt(ref u10_Lik, 896);
                    IbzSub(ref term_kp1, ref eta0_L, ref u10_Lik);
                    IbzSetBoundCt(ref term_kp1, 896);
                    Ibz new_Likp1 = default;
                    IbzCneg(ref new_Likp1, new Span<Ibz>(ref term_kp1), negate_det);
                    Ibz u11_Lik = default;
                    Ibz term_k = default;
                    IbzMul(ref u11_Lik, ref old_Lik, ref u11);
                    IbzSetBoundCt(ref u11_Lik, 896);
                    IbzSub(ref term_k, ref u11_Lik, ref eta1_L);
                    IbzSetBoundCt(ref term_k, 896);
                    Ibz T_0 = default;
                    IbzCneg(ref T_0, new Span<Ibz>(ref term_k), negate_det);
                    Ibz hm = default;
                    Ibz new_Lik = default;
                    IbzCtHighmulP(ref hm, ref new_mu, ref new_Likp1, P, 896);
                    IbzAdd(ref new_Lik, ref T_0, ref hm);
                    IbzSetBoundCt(ref new_Lik, 896);
                    IbzCopy(((Span<Ibz>)st.L[i]).Slice(k), ref new_Lik);
                    IbzSetBoundCt(ref st.L[i][k], 896);
                    IbzCopy(((Span<Ibz>)st.L[i]).Slice(kp1), ref new_Likp1);
                    IbzSetBoundCt(ref st.L[i][kp1], 896);
                }
                for (int r = 0; r < 4; r++)
                {
                    Ibz x = default;
                    Ibz y = default;
                    IbzCopy(new Span<Ibz>(ref x), ref st.Ainv[r][k]);
                    IbzCopy(new Span<Ibz>(ref y), ref st.Ainv[r][kp1]);
                    Ibz p1 = default;
                    Ibz p2 = default;
                    Ibz newk = default;
                    IbzMul(ref p1, ref u11, ref x);
                    IbzSetBoundCt(ref p1, 512);
                    IbzMul(ref p2, ref u01, ref y);
                    IbzSub(ref newk, ref p1, ref p2);
                    IbzSetBoundCt(ref newk, 256);
                    IbzCneg(ref newk, new Span<Ibz>(ref newk), negate_det);
                    Ibz p3 = default;
                    Ibz p4 = default;
                    Ibz newkp1 = default;
                    IbzMul(ref p3, ref u10, ref x);
                    IbzMul(ref p4, ref u00, ref y);
                    IbzSub(ref newkp1, ref p4, ref p3);
                    IbzSetBoundCt(ref newkp1, 256);
                    IbzCneg(ref newkp1, new Span<Ibz>(ref newkp1), negate_det);
                    IbzCopy(((Span<Ibz>)st.Ainv[r]).Slice(k), ref newk);
                    IbzSetBoundCt(ref st.Ainv[r][k], 256);
                    IbzCopy(((Span<Ibz>)st.Ainv[r]).Slice(kp1), ref newkp1);
                    IbzSetBoundCt(ref st.Ainv[r][kp1], 256);
                }
            }

            private void GenCandidates(scoped Span<Ibz> key, scoped Span<Buffer4<sbyte>> tv, scoped Span<Buffer4<Ibz>> G, ref FpLdl st, int P)
            {
                Span<sbyte> t123Buffer = stackalloc sbyte[3];
                Span<sbyte> t2Buffer = stackalloc sbyte[4];
                int idx = 0;
                CtMkBuildGram(G, ref st, P);
                {
                    Span<sbyte> t = stackalloc sbyte[4];
                    t.Clear();
                    t[0] = (sbyte)1;
                    t[1] = (sbyte)0;
                    t[2] = (sbyte)0;
                    t[3] = (sbyte)0;
                    CtMkEvalNorm(ref key[idx], G, t);
                    for (int c = 0; c < 4; c++)
                    {
                        tv[idx][c] = t[c];
                    }
                    idx++;
                }
                for (int s = 0; s < 13; s++)
                {
                    Span<sbyte> t123 = t123Buffer;
                    t123.Clear();
                    t123[0] = _mkTSub[s][0];
                    t123[1] = _mkTSub[s][1];
                    t123[2] = _mkTSub[s][2];
                    int t0 = CtMkT0Floor(ref st, t123, P);
                    for (int which = 0; which < 2; which++)
                    {
                        Span<sbyte> t2 = t2Buffer;
                        t2.Clear();
                        t2[0] = (sbyte)(t0 + which);
                        t2[1] = t123[0];
                        t2[2] = t123[1];
                        t2[3] = t123[2];
                        CtMkEvalNorm(ref key[idx], G, t2);
                        for (int c2 = 0; c2 < 4; c2++)
                        {
                            tv[idx][c2] = t2[c2];
                        }
                        idx++;
                    }
                }
                Ibz sentinel = default;
                IbzSet(ref sentinel, 1L, 2);
                IbzSetBoundCt(ref sentinel, 866);
                IbzMul2exp(ref sentinel, ref sentinel, (uint)862);
                IbzSetBoundCt(ref sentinel, 866);
                for (int i = 0; i < idx; i++)
                {
                }
                for (; idx < 32; idx++)
                {
                    for (int c3 = 0; c3 < 4; c3++)
                    {
                        tv[idx][c3] = (sbyte)0;
                    }
                    IbzCopy(key.Slice(idx), ref sentinel);
                }
            }

            private void LllDim4QlapotyReduce(ref CtMkResult @out, ref FpLdl st, ref Ibz twoN, ref Ibz B, ref Ibz C, ref Ibz Dq, ref Ibz E,
                ref Ibz p, int P)
            {
                FpLdlInitDual(ref st, ref twoN, ref B, ref C, ref Dq, ref E, ref p, P);
                CtLllTour4(ref st, P);
                CtMinkowskiReduce(ref @out, ref st, P);
            }

            private void SelectBasis(scoped Span<Buffer4<sbyte>> Tout, scoped Span<Buffer4<sbyte>> sorted_t)
            {
                for (int i = 0; i < 4; i++)
                {
                    for (int c = 0; c < 4; c++)
                    {
                        Tout[i][c] = (sbyte)0;
                    }
                }
                int slot_count = 0;
                for (int idx = 0; idx < 32; idx++)
                {
                    int v0 = (int)sorted_t[idx][0];
                    int v1 = (int)sorted_t[idx][1];
                    int v2 = (int)sorted_t[idx][2];
                    int v3 = (int)sorted_t[idx][3];
                    int m1_0 = (int)Tout[0][0];
                    int m1_1 = (int)Tout[0][1];
                    int m1_2 = (int)Tout[0][2];
                    int m1_3 = (int)Tout[0][3];
                    int T01 = m1_0 * v1 - m1_1 * v0;
                    int T02 = m1_0 * v2 - m1_2 * v0;
                    int T03 = m1_0 * v3 - m1_3 * v0;
                    int T12 = m1_1 * v2 - m1_2 * v1;
                    int T13 = m1_1 * v3 - m1_3 * v1;
                    int T23 = m1_2 * v3 - m1_3 * v2;
                    int test1 = (T01 | T02 | T03 | T12 | T13 | T23) != 0 ? 1 : 0;
                    int m2_0 = (int)Tout[1][0];
                    int m2_1 = (int)Tout[1][1];
                    int m2_2 = (int)Tout[1][2];
                    int m2_3 = (int)Tout[1][3];
                    int M01 = m1_0 * m2_1 - m1_1 * m2_0;
                    int M02 = m1_0 * m2_2 - m1_2 * m2_0;
                    int M03 = m1_0 * m2_3 - m1_3 * m2_0;
                    int M12 = m1_1 * m2_2 - m1_2 * m2_1;
                    int M13 = m1_1 * m2_3 - m1_3 * m2_1;
                    int M23 = m1_2 * m2_3 - m1_3 * m2_2;
                    int S012 = v0 * M12 - v1 * M02 + v2 * M01;
                    int S013 = v0 * M13 - v1 * M03 + v3 * M01;
                    int S023 = v0 * M23 - v2 * M03 + v3 * M02;
                    int S123 = v1 * M23 - v2 * M13 + v3 * M12;
                    int test2 = (S012 | S013 | S023 | S123) != 0 ? 1 : 0;
                    int m3_0 = (int)Tout[2][0];
                    int m3_1 = (int)Tout[2][1];
                    int m3_2 = (int)Tout[2][2];
                    int m3_3 = (int)Tout[2][3];
                    int C012 = m3_0 * M12 - m3_1 * M02 + m3_2 * M01;
                    int C013 = m3_0 * M13 - m3_1 * M03 + m3_3 * M01;
                    int C023 = m3_0 * M23 - m3_2 * M03 + m3_3 * M02;
                    int C123 = m3_1 * M23 - m3_2 * M13 + m3_3 * M12;
                    int det4 = v3 * C012 - v2 * C013 + v1 * C023 - v0 * C123;
                    int test3 = det4 != 0 ? 1 : 0;
                    int c_eq0 = CtBarrierI32(slot_count == 0 ? 1 : 0);
                    int c_eq1 = CtBarrierI32(slot_count == 1 ? 1 : 0);
                    int c_eq2 = CtBarrierI32(slot_count == 2 ? 1 : 0);
                    int c_eq3 = CtBarrierI32(slot_count == 3 ? 1 : 0);
                    int cur_test = CtSelect32(c_eq0, 1, CtSelect32(c_eq1, test1, CtSelect32(c_eq2, test2, CtSelect32(c_eq3, test3, 0))));
                    int room = CtBarrierI32(slot_count < 4 ? 1 : 0);
                    int accept = room & cur_test;
                    for (int dest = 0; dest < 4; dest++)
                    {
                        int mask = CtBarrierI32(accept & CtBarrierI32(slot_count == dest ? 1 : 0));
                        for (int c2 = 0; c2 < 4; c2++)
                        {
                            Tout[dest][c2] = CtSel8(mask, sorted_t[idx][c2], Tout[dest][c2]);
                        }
                    }
                    slot_count += accept;
                }
            }

            private void SetNegRatio(ref Ibz @out, ref Ibz X, ref Ibz R, int s2N, int max_shift)
            {
                Ibz ratio = default;
                Ibz neg = default;
                IbzCtHighmulS(ref ratio, ref X, ref R, -s2N, max_shift, 826);
                IbzNeg(ref neg, ref ratio);
                IbzSetBoundCt(ref neg, 826);
                IbzCopy(new Span<Ibz>(ref @out), ref neg);
            }

            private void QuatLllDualReduceIdeal(ref QuatLattice reduced, scoped Span<Ibz> gram_diag, ref IbzMat4x4 Ainv,
                ref QuatLattice hnf, ref QuatAlg alg)
            {
                int P = 640;
                Ibz twoN = default;
                Ibz B = default;
                Ibz C = default;
                Ibz Dq = default;
                Ibz E = default;
                Ibz p = default;
                IbzCopy(new Span<Ibz>(ref twoN), ref hnf.basis.m[0][0]);
                IbzSetBoundCt(ref twoN, 456);
                IbzCopy(new Span<Ibz>(ref p), ref alg.p);
                IbzSetBoundCt(ref p, 456);
                Span<Buffer4<Ibz>> Aout = stackalloc Buffer4<Ibz>[4];
                Aout.Clear();
                FpLdl st = default;
                CtMkResult res = default;
                res.T[0][0] = (sbyte)0;
                {
                    IbzCopy(new Span<Ibz>(ref E), ref hnf.basis.m[0][2]);
                    IbzSetBoundCt(ref E, 456);
                    IbzCopy(new Span<Ibz>(ref Dq), ref hnf.basis.m[0][3]);
                    IbzSetBoundCt(ref Dq, 456);
                    IbzCopy(new Span<Ibz>(ref C), ref hnf.basis.m[1][2]);
                    IbzSetBoundCt(ref C, 456);
                    IbzCopy(new Span<Ibz>(ref B), ref hnf.basis.m[1][3]);
                    IbzSetBoundCt(ref B, 456);
                }
                LllDim4QlapotyReduce(ref res, ref st, ref twoN, ref B, ref C, ref Dq, ref E, ref p, P);
                Span<int> QUAT_SIGMA = stackalloc int[4];
                QUAT_SIGMA.Clear();
                QUAT_SIGMA[0] = 2;
                QUAT_SIGMA[1] = 3;
                QUAT_SIGMA[3] = 1;
                for (int i = 0; i < 4; i++)
                {
                    for (int c = 0; c < 4; c++)
                    {
                        IbzCopy(((Span<Ibz>)Aout[i]).Slice(3 - c), ref res.Ainv_total[QUAT_SIGMA[i]][c]);
                        IbzSetBoundCt(ref Aout[i][3 - c], 288);
                    }
                }
                Span<Buffer4<Ibz>> Bout = stackalloc Buffer4<Ibz>[4];
                Bout.Clear();
                for (int r = 0; r < 4; r++)
                {
                    for (int c2 = 0; c2 < 4; c2++)
                    {
                        Ibz acc = default;
                        IbzSet(ref acc, 0L, 2);
                        IbzSetBoundCt(ref acc, 768);
                        for (int m = 0; m < 4; m++)
                        {
                            Ibz hm = default;
                            Ibz term = default;
                            IbzCopy(new Span<Ibz>(ref hm), ref hnf.basis.m[r][m]);
                            IbzSetBoundCt(ref hm, 456);
                            IbzMul(ref term, ref hm, ref Aout[m][c2]);
                            IbzAdd(ref acc, ref acc, ref term);
                            IbzSetBoundCt(ref acc, 768);
                        }
                        IbzCopy(((Span<Ibz>)Bout[r]).Slice(c2), ref acc);
                    }
                }
                {
                    for (int i2 = 0; i2 < 4; i2++)
                    {
                        Ibz nrm = default;
                        CtMkEvalNorm(ref nrm, (Span<Buffer4<Ibz>>)res.G, (Span<sbyte>)res.T[i2]);
                        IbzSetBoundCt(ref nrm, 866);
                        IbzMul2exp(ref nrm, ref nrm, (uint)134);
                        IbzCopy(gram_diag.Slice(3 - i2), ref nrm);
                    }
                }
                IbzCopy(new Span<Ibz>(ref reduced.denom), ref hnf.denom);
                for (int r2 = 0; r2 < 4; r2++)
                {
                    for (int c3 = 0; c3 < 4; c3++)
                    {
                        IbzCopy(((Span<Ibz>)reduced.basis.m[r2]).Slice(c3), ref Bout[r2][c3]);
                        IbzCopy(((Span<Ibz>)Ainv.m[r2]).Slice(c3), ref Aout[r2][c3]);
                    }
                }
            }
        }
    }
}
