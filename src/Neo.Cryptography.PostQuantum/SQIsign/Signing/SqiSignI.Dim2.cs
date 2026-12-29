// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Dim2.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/dim2.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void IbzMat2x2Copy(ref IbzMat2x2 copy, ref IbzMat2x2 copied)
            {
                IbzCopy((Span<Ibz>)copy.m[0], ref copied.m[0][0]);
                IbzCopy(((Span<Ibz>)copy.m[0]).Slice(1), ref copied.m[0][1]);
                IbzCopy((Span<Ibz>)copy.m[1], ref copied.m[1][0]);
                IbzCopy(((Span<Ibz>)copy.m[1]).Slice(1), ref copied.m[1][1]);
            }

            private void IbzMat2x2Eval(ref IbzVec2 res, ref IbzMat2x2 mat, ref IbzVec2 vec)
            {
                Ibz prod = default;
                IbzVec2 matvec = default;
                IbzInit(ref prod);
                IbzVec2Init(ref matvec);
                IbzMul(ref prod, ref mat.m[0][0], ref vec.v[0]);
                IbzCopy((Span<Ibz>)matvec.v, ref prod);
                IbzMul(ref prod, ref mat.m[0][1], ref vec.v[1]);
                IbzAdd(ref matvec.v[0], ref matvec.v[0], ref prod);
                IbzMul(ref prod, ref mat.m[1][0], ref vec.v[0]);
                IbzCopy(((Span<Ibz>)matvec.v).Slice(1), ref prod);
                IbzMul(ref prod, ref mat.m[1][1], ref vec.v[1]);
                IbzAdd(ref matvec.v[1], ref matvec.v[1], ref prod);
                IbzCopy((Span<Ibz>)res.v, ref matvec.v[0]);
                IbzCopy(((Span<Ibz>)res.v).Slice(1), ref matvec.v[1]);
            }

            private int IbzMat2x2InvMod(ref IbzMat2x2 inv, ref IbzMat2x2 mat, ref Ibz m)
            {
                Ibz det = default;
                Ibz prod = default;
                IbzInit(ref det);
                IbzInit(ref prod);
                IbzMul(ref det, ref mat.m[0][0], ref mat.m[1][1]);
                IbzMod(ref det, ref det, ref m);
                IbzMul(ref prod, ref mat.m[0][1], ref mat.m[1][0]);
                IbzSub(ref det, ref det, ref prod);
                IbzMod(ref det, ref det, ref m);
                int res = IbzInvmod(ref det, ref det, ref m) != 0 ? 1 : 0;
                IbzSet(ref prod, (long)res, 2);
                IbzMul(ref det, ref det, ref prod);
                IbzCopy(new Span<Ibz>(ref prod), ref mat.m[0][0]);
                IbzCopy((Span<Ibz>)inv.m[0], ref mat.m[1][1]);
                IbzCopy(((Span<Ibz>)inv.m[1]).Slice(1), ref prod);
                IbzNeg(ref inv.m[1][0], ref mat.m[1][0]);
                IbzNeg(ref inv.m[0][1], ref mat.m[0][1]);
                for (int i = 0; i < 2; i++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        IbzMul(ref inv.m[i][j], ref inv.m[i][j], ref det);
                        IbzMod(ref inv.m[i][j], ref inv.m[i][j], ref m);
                    }
                }
                return res;
            }

            private int IbzMat2x2InvWithDetAsDenom(scoped Span<IbzMat2x2> inv, scoped Span<Ibz> det, ref IbzMat2x2 mat)
            {
                Ibz deti = default;
                Ibz prod = default;
                IbzInit(ref deti);
                IbzInit(ref prod);
                IbzMul(ref deti, ref mat.m[0][0], ref mat.m[1][1]);
                IbzMul(ref prod, ref mat.m[0][1], ref mat.m[1][0]);
                IbzSub(ref deti, ref deti, ref prod);
                int res = 0 == IbzIsZero(new Span<Ibz>(ref deti)) ? 1 : 0;
                if (res != 0 && !inv.IsEmpty)
                {
                    IbzCopy(new Span<Ibz>(ref prod), ref mat.m[0][0]);
                    IbzCopy((Span<Ibz>)inv[0].m[0], ref mat.m[1][1]);
                    IbzCopy(((Span<Ibz>)inv[0].m[1]).Slice(1), ref prod);
                    IbzNeg(ref inv[0].m[1][0], ref mat.m[1][0]);
                    IbzNeg(ref inv[0].m[0][1], ref mat.m[0][1]);
                }
                if (!det.IsEmpty)
                {
                    IbzCopy(det, ref deti);
                }
                return res;
            }

            private void IbzMat2x2Mul(ref IbzMat2x2 prod, ref IbzMat2x2 mat_a, ref IbzMat2x2 mat_b)
            {
                Ibz mul = default;
                IbzMat2x2 sums = default;
                IbzInit(ref mul);
                IbzMat2x2Init(ref sums);
                for (int i = 0; i < 2; i++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        IbzSet(ref sums.m[i][j], 0L, 0);
                    }
                }
                for (int i2 = 0; i2 < 2; i2++)
                {
                    for (int j2 = 0; j2 < 2; j2++)
                    {
                        for (int k = 0; k < 2; k++)
                        {
                            IbzMul(ref mul, ref mat_a.m[i2][k], ref mat_b.m[k][j2]);
                            IbzAdd(ref sums.m[i2][j2], ref sums.m[i2][j2], ref mul);
                        }
                    }
                }
                for (int i3 = 0; i3 < 2; i3++)
                {
                    for (int j3 = 0; j3 < 2; j3++)
                    {
                        IbzCopy(((Span<Ibz>)prod.m[i3]).Slice(j3), ref sums.m[i3][j3]);
                    }
                }
            }

            private void IbzMat2x2Normalize(ref IbzMat2x2 mat, int e)
            {
                Ibz tmp = default;
                IbzMul2exp(ref tmp, ref _ibzConstOne, (uint)(e - 1));
                for (int i = 0; i < 2; ++i)
                {
                    for (int j = 0; j < 2; ++j)
                    {
                        if (IbzIsZero(((Span<Ibz>)mat.m[i]).Slice(j)) != 0)
                        {
                            continue;
                        }
                        int r = IbzCmp(((Span<Ibz>)mat.m[i]).Slice(j), ref tmp);
                        if (r < 0)
                        {
                            return;
                        }
                        if (r > 0)
                        {
                            IbzMul2exp(ref tmp, ref tmp, 1U);
                            for (int k = 0; k < 2; ++k)
                            {
                                for (int l = 0; l < 2; ++l)
                                {
                                    if (IbzIsZero(((Span<Ibz>)mat.m[k]).Slice(l)) == 0)
                                    {
                                        IbzSub(ref mat.m[k][l], ref tmp, ref mat.m[k][l]);
                                    }
                                }
                            }
                            return;
                        }
                    }
                }
                return;
            }

            private void IbzVec2Copy(scoped Span<IbzVec2> copy, ref IbzVec2 copied)
            {
                IbzCopy((Span<Ibz>)copy[0].v, ref copied.v[0]);
                IbzCopy(((Span<Ibz>)copy[0].v).Slice(1), ref copied.v[1]);
            }

            private void IbzVec2GaussianEuclideanDivision(scoped Span<IbzVec2> q, scoped Span<IbzVec2> r, ref IbzVec2 a, ref IbzVec2 b)
            {
                Ibz n = default;
                Ibz tmp = default;
                Ibz sum = default;
                IbzVec2 tmp_q = default;
                IbzVec2 prod = default;
                IbzVec2 tmp_r = default;
                IbzInit(ref tmp);
                IbzInit(ref sum);
                IbzInit(ref n);
                IbzVec2Init(ref tmp_q);
                IbzVec2Init(ref tmp_r);
                IbzVec2Init(ref prod);
                IbzSumTwoSquares(ref n, ref b.v[0], ref b.v[1]);
                IbzVec2Copy(new Span<IbzVec2>(ref tmp_q), ref b);
                IbzNeg(ref tmp_q.v[1], ref tmp_q.v[1]);
                IbzVec2GaussianMul(ref tmp_q, ref tmp_q, ref a);
                IbzRoundedDiv(ref tmp_q.v[1], ref tmp_q.v[1], ref n);
                IbzRoundedDiv(ref tmp_q.v[0], ref tmp_q.v[0], ref n);
                IbzVec2GaussianMul(ref prod, ref tmp_q, ref b);
                IbzVec2Sub(ref tmp_r, ref a, ref prod);
                int max_a = IbzGetBound(ref a.v[1]);
                if (IbzGetBound(ref a.v[0]) > max_a)
                {
                    max_a = IbzGetBound(ref a.v[0]);
                }
                IbzSetBound((Span<Ibz>)tmp_r.v, IbzGetBound(ref b.v[0]));
                IbzSetBound(((Span<Ibz>)tmp_r.v).Slice(1), IbzGetBound(ref b.v[1]));
                IbzSetBound((Span<Ibz>)tmp_q.v, max_a);
                IbzSetBound(((Span<Ibz>)tmp_q.v).Slice(1), max_a);
                if (!r.IsEmpty)
                {
                    IbzVec2Copy(r, ref tmp_r);
                }
                if (!q.IsEmpty)
                {
                    IbzVec2Copy(q, ref tmp_q);
                }
            }

            private void IbzVec2GaussianGcd(ref IbzVec2 gcd, ref IbzVec2 a, ref IbzVec2 b)
            {
                IbzVec2 q = default;
                IbzVec2 r = default;
                IbzVec2Init(ref q);
                IbzVec2Init(ref r);
                IbzVec2Copy(new Span<IbzVec2>(ref r), ref b);
                IbzVec2Copy(new Span<IbzVec2>(ref q), ref a);
                if (IbzVec2IsZero(ref a) != 0)
                {
                    IbzVec2Copy(new Span<IbzVec2>(ref r), ref a);
                    IbzVec2Copy(new Span<IbzVec2>(ref q), ref b);
                }
                while (IbzVec2IsZero(ref r) == 0)
                {
                    IbzVec2GaussianEuclideanDivision(default, new Span<IbzVec2>(ref q), ref q, ref r);
                    IbzSwap(ref q.v[0], ref r.v[0]);
                    IbzSwap(ref q.v[1], ref r.v[1]);
                }
                IbzVec2Copy(new Span<IbzVec2>(ref gcd), ref q);
            }

            private void IbzVec2GaussianMul(ref IbzVec2 prod, ref IbzVec2 a, ref IbzVec2 b)
            {
                Ibz r = default;
                Ibz s = default;
                Ibz t = default;
                IbzInit(ref r);
                IbzInit(ref s);
                IbzInit(ref t);
                IbzAdd(ref r, ref a.v[0], ref a.v[1]);
                IbzSub(ref s, ref a.v[0], ref a.v[1]);
                IbzAdd(ref t, ref b.v[0], ref b.v[1]);
                IbzMul(ref r, ref r, ref b.v[0]);
                IbzMul(ref s, ref s, ref b.v[1]);
                IbzMul(ref t, ref t, ref a.v[1]);
                IbzSub(ref prod.v[0], ref r, ref t);
                IbzAdd(ref prod.v[1], ref t, ref s);
            }

            private int IbzVec2IsZero(ref IbzVec2 x)
            {
                return IbzIsZero((Span<Ibz>)x.v) != 0 && IbzIsZero(((Span<Ibz>)x.v).Slice(1)) != 0 ? 1 : 0;
            }

            private void IbzVec2Set(ref IbzVec2 vec, int a0, int a1)
            {
                IbzSet(ref vec.v[0], (long)a0, 32);
                IbzSet(ref vec.v[1], (long)a1, 32);
            }

            private void IbzVec2Sub(ref IbzVec2 diff, ref IbzVec2 a, ref IbzVec2 b)
            {
                IbzSub(ref diff.v[0], ref a.v[0], ref b.v[0]);
                IbzSub(ref diff.v[1], ref a.v[1], ref b.v[1]);
            }
        }
    }
}
