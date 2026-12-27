// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Qlapoty.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/qlapoty.c

using System;
using System.Runtime.InteropServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void QuatQlapotyDim2CtReduce(ref IbzMat2x2 Li, ref Ibz N)
            {
                Ibz tmp = default;
                IbzInit(ref tmp);
                IbzCopy(new Span<Ibz>(ref tmp), ref Li.m[0][0]);
                IbzCopy((Span<Ibz>)Li.m[0], ref Li.m[0][1]);
                IbzCopy(((Span<Ibz>)Li.m[0]).Slice(1), ref tmp);
                IbzCopy(new Span<Ibz>(ref tmp), ref Li.m[1][0]);
                IbzCopy((Span<Ibz>)Li.m[1], ref Li.m[1][1]);
                IbzCopy(((Span<Ibz>)Li.m[1]).Slice(1), ref tmp);
                int det_bits = IbzGetBound(ref N) + 2;
                QuatLllDim2ShortBasis(ref Li, ref Li, det_bits);
            }

            private int QuatQlapoty(ref QuatAlgElem beta1, ref Ibz d1, ref QuatAlgElem theta, ref QuatIdeal ideal)
            {
                QuatAlgElem mu1 = default;
                QuatAlgElem mu2 = default;
                QuatAlgElem small = default;
                Ibz d = default;
                Ibz n = default;
                IbzInit(ref d);
                IbzInit(ref n);
                QuatAlgElemInit(ref mu1);
                QuatAlgElemInit(ref mu2);
                QuatAlgElemInit(ref small);
                int found = QuatQlapotyNormeq(ref mu1, ref mu2, ref theta, ref small, ref ideal);
                if (found != 0)
                {
                    QuatAlgNormalize(new Span<QuatAlgElem>(ref theta));
                    QuatAlgConj(new Span<QuatAlgElem>(ref theta), new Span<QuatAlgElem>(ref theta));
                    QuatAlgNorm(ref n, ref d, ref small, ref _quatalgPinfty);
                    IbzDiv(ref n, ref d, ref n, ref ideal.norm);
                    IbzSetBound(new Span<Ibz>(ref n), IbzBitsize(ref _quatalgPinfty.p) / 2 + 1);
                    QuatAlgNorm(ref d1, ref d, ref mu1, ref _quatalgPinfty);
                    IbzDiv(ref d1, ref d, ref d1, ref n);
                    IbzSetBound(new Span<Ibz>(ref d1), 324);
                    QuatAlgMul(new Span<QuatAlgElem>(ref beta1), new Span<QuatAlgElem>(ref mu1), new Span<QuatAlgElem>(ref small), ref _quatalgPinfty);
                    IbzMul(ref beta1.denom, ref beta1.denom, ref n);
                    QuatAlgNormalize(new Span<QuatAlgElem>(ref beta1));
                    for (int i = 0; i < 4; i++)
                    {
                        IbzSetBound(((Span<Ibz>)beta1.coord.v).Slice(i), (IbzGetBound(ref ideal.norm) + IbzGetBound(ref d1)) / 2 + 3);
                    }
                    IbzSetBound(new Span<Ibz>(ref beta1.denom), 3);
                    for (int i2 = 0; i2 < 4; i2++)
                    {
                        IbzSetBound(((Span<Ibz>)theta.coord.v).Slice(i2), 2 * (IbzGetBound(ref beta1.coord.v[0]) + 1));
                    }
                    IbzSetBound(new Span<Ibz>(ref theta.denom), 4);
                }
                return found;
            }

            private void QuatQlapotyDim2ReduceLastStep(ref IbzMat2x2 red, ref IbzMat2x2 ipt)
            {
                IbzMat2x2 mat = default;
                Ibz n0 = default;
                Ibz t = default;
                Ibz tmp = default;
                IbzInit(ref n0);
                IbzInit(ref t);
                IbzInit(ref tmp);
                IbzMat2x2Init(ref mat);
                IbzSumTwoSquares(ref n0, ref ipt.m[0][0], ref ipt.m[1][0]);
                IbzMul(ref tmp, ref ipt.m[0][0], ref ipt.m[0][1]);
                IbzMul(ref t, ref ipt.m[1][0], ref ipt.m[1][1]);
                IbzAdd(ref t, ref tmp, ref t);
                IbzRoundedDiv(ref tmp, ref t, ref n0);
                IbzCopy((Span<Ibz>)mat.m[0], ref ipt.m[0][0]);
                IbzCopy((Span<Ibz>)mat.m[1], ref ipt.m[1][0]);
                IbzMul(ref mat.m[0][1], ref tmp, ref ipt.m[0][0]);
                IbzSub(ref mat.m[0][1], ref ipt.m[0][1], ref mat.m[0][1]);
                IbzMul(ref mat.m[1][1], ref tmp, ref ipt.m[1][0]);
                IbzSub(ref mat.m[1][1], ref ipt.m[1][1], ref mat.m[1][1]);
                IbzMat2x2Copy(ref red, ref mat);
            }

            private void QuatQlapotyGenToDim2Lattice(ref IbzMat2x2 lat, scoped Span<IbzVec2> target, ref QuatAlgElem gen, ref Ibz N)
            {
                IbzVec2 uv = default;
                IbzVec2 ab = default;
                IbzVec2 kl = default;
                Ibz c = default;
                Ibz gcd = default;
                Ibz N4div = default;
                Ibz N4 = default;
                Ibz r = default;
                IbzVec2Init(ref ab);
                IbzVec2Init(ref uv);
                IbzVec2Init(ref kl);
                IbzInit(ref c);
                IbzInit(ref gcd);
                IbzInit(ref N4div);
                IbzInit(ref N4);
                IbzInit(ref r);
                IbzCopy((Span<Ibz>)ab.v, ref gen.coord.v[0]);
                IbzCopy(((Span<Ibz>)ab.v).Slice(1), ref gen.coord.v[1]);
                IbzMul2exp(ref N4, ref N, 2U);
                IbzGcd(ref gcd, ref ab.v[0], new Span<Ibz>(ref N4));
                IbzDiv(ref N4div, ref r, ref N4, ref gcd);
                IbzDiv(ref c, ref r, ref ab.v[0], ref gcd);
                IbzInvmod(ref c, ref c, ref N4div);
                IbzMul(ref c, ref c, ref ab.v[1]);
                IbzNeg(ref c, ref c);
                IbzMod(ref c, ref c, ref N4div);
                IbzCopy((Span<Ibz>)lat.m[0], ref c);
                IbzCopy((Span<Ibz>)lat.m[1], ref gcd);
                IbzCopy(((Span<Ibz>)lat.m[0]).Slice(1), ref N4div);
                IbzCopy(((Span<Ibz>)lat.m[1]).Slice(1), ref _ibzConstZero);
                if (!target.IsEmpty)
                {
                    IbzXgcd(ref gcd, ref uv.v[0], ref uv.v[1], ref ab.v[0], ref ab.v[1]);
                    IbzXgcd(ref gcd, ref kl.v[0], ref kl.v[1], ref gcd, ref N4);
                    IbzXgcd(ref gcd, ref uv.v[0], ref uv.v[1], ref ab.v[0], ref ab.v[1]);
                    IbzMul(ref target[0].v[0], ref kl.v[0], ref uv.v[0]);
                    IbzMul(ref target[0].v[1], ref kl.v[0], ref uv.v[1]);
                    IbzMod(ref target[0].v[0], ref target[0].v[0], ref N4);
                    IbzMod(ref target[0].v[1], ref target[0].v[1], ref N4);
                }
            }

            private void QuatQlapotyGetShortBasis(ref IbzMat2x2 basis, ref IbzVec2 target, ref IbzVec2 st, ref QuatAlgElem alpha0, ref Ibz N)
            {
                Ibz gcd = default;
                Ibz N4 = default;
                Ibz tmp = default;
                Ibz r = default;
                Ibz Nmod = default;
                Ibz c = default;
                IbzVec2 uv = default;
                IbzVec2 kl = default;
                IbzVec2 omega = default;
                IbzMat2x2 xy = default;
                IbzVec2Init(ref uv);
                IbzVec2Init(ref kl);
                IbzVec2Init(ref omega);
                IbzInit(ref gcd);
                IbzInit(ref N4);
                IbzInit(ref tmp);
                IbzInit(ref r);
                IbzInit(ref Nmod);
                IbzInit(ref c);
                IbzMat2x2Init(ref xy);
                IbzMul2exp(ref N4, ref N, 2U);
                IbzVec2Copy(new Span<IbzVec2>(ref omega), ref st);
                QuatQlapotyGenToDim2Lattice(ref basis, new Span<IbzVec2>(ref target), ref alpha0, ref N);
                IbzCopy(new Span<Ibz>(ref c), ref basis.m[0][0]);
                IbzCopy(new Span<Ibz>(ref gcd), ref basis.m[1][0]);
                IbzCopy(new Span<Ibz>(ref Nmod), ref basis.m[0][1]);
                IbzVec2Copy(new Span<IbzVec2>(ref omega), ref st);
                IbzDiv(ref xy.m[0][0], ref r, ref omega.v[1], ref gcd);
                IbzMul(ref xy.m[1][0], ref c, ref omega.v[1]);
                IbzMul(ref tmp, ref gcd, ref omega.v[0]);
                IbzSub(ref xy.m[1][0], ref tmp, ref xy.m[1][0]);
                IbzDiv(ref xy.m[1][0], ref r, ref xy.m[1][0], ref N4);
                IbzXgcd(ref r, ref xy.m[1][1], ref xy.m[0][1], ref xy.m[0][0], ref xy.m[1][0]);
                IbzNeg(ref xy.m[0][1], ref xy.m[0][1]);
                IbzMat2x2Mul(ref basis, ref basis, ref xy);
                int N_len = IbzGetBound(ref N);
                IbzSetBound((Span<Ibz>)basis.m[0], N_len + 10);
                IbzSetBound(((Span<Ibz>)basis.m[0]).Slice(1), N_len + 10);
                IbzSetBound((Span<Ibz>)basis.m[1], N_len + 10);
                IbzSetBound(((Span<Ibz>)basis.m[1]).Slice(1), N_len + 10);
                QuatQlapotyDim2ReduceLastStep(ref basis, ref basis);
            }

            private int QuatQlapotyInitializeBounds(ref IbzVec2 ab, ref IbzVec2 omega, ref QuatAlgElem gen,
                scoped Span<uint> f_and_big_interval, ref Ibz N, ref IbzMat2x2 Li, ref Ibz twoe)
            {
                IbzVec2 B = default;
                QuatAlgElem fivevec = default;
                Ibz li = default;
                Ibz Ba = default;
                Ibz tmp = default;
                Ibz gcd = default;
                Ibz fivef = default;
                Ibz r = default;
                Ibz cst = default;
                Ibz cst2 = default;
                IbzVec2Init(ref B);
                QuatAlgElemInit(ref fivevec);
                IbzInit(ref li);
                IbzInit(ref Ba);
                IbzInit(ref gcd);
                IbzInit(ref cst);
                IbzInit(ref cst2);
                IbzInit(ref tmp);
                IbzInit(ref r);
                IbzInit(ref fivef);
                IbzCopy((Span<Ibz>)omega.v, ref Li.m[0][0]);
                IbzCopy(((Span<Ibz>)omega.v).Slice(1), ref Li.m[1][0]);
                IbzSumTwoSquares(ref li, ref omega.v[0], ref omega.v[1]);
                IbzSet(ref tmp, 5L, 4);
                IbzMul(ref B.v[1], ref N, ref tmp);
                IbzDiv2exp(((Span<Ibz>)B.v).Slice(1), ref B.v[1], 1U);
                IbzDiv2exp((Span<Ibz>)B.v, ref N, 1U);
                IbzMul2exp(ref Ba, ref twoe, 3U);
                IbzMul2exp(ref tmp, ref N, 4U);
                IbzSub(ref Ba, ref Ba, ref tmp);
                IbzMul(ref Ba, ref Ba, ref N);
                IbzDiv(ref Ba, ref r, ref Ba, ref _quatalgPinfty.p);
                IbzMul(ref r, ref li, ref Ba);
                IbzMul2exp(ref tmp, ref B.v[0], 1U);
                if (IbzCmp(new Span<Ibz>(ref r), ref tmp) <= 0)
                {
                    return 0;
                }
                IbzDiv(ref ab.v[0], ref r, ref B.v[0], ref li);
                if ((IbzIsZero(new Span<Ibz>(ref r)) == 0))
                {
                    IbzAdd(ref ab.v[0], ref ab.v[0], ref _ibzConstOne);
                }
                IbzDiv(ref ab.v[1], ref r, ref B.v[1], ref li);
                IbzDiv2exp(new Span<Ibz>(ref tmp), ref Ba, 1U);
                if (IbzCmp(((Span<Ibz>)ab.v).Slice(1), ref tmp) > 0)
                {
                    IbzCopy(((Span<Ibz>)ab.v).Slice(1), ref tmp);
                }
                IbzSub(ref tmp, ref ab.v[1], ref ab.v[0]);
                IbzSet(ref cst, (long)IbzBitsize(ref N), 32);
                IbzMul(ref cst, ref cst, ref cst);
                f_and_big_interval[1] = (uint)(IbzCmp(new Span<Ibz>(ref tmp), ref cst) > 0 ? 1 : 0);
                if (f_and_big_interval[1] == 0)
                {
                    IbzGcd(ref gcd, ref omega.v[0], ((Span<Ibz>)omega.v).Slice(1));
                    f_and_big_interval[0] = 0U;
                    IbzSet(ref tmp, 5L, 4);
                    IbzSet(ref fivef, 1L, 2);
                    IbzMul(ref cst2, ref cst, ref cst);
                    while (IbzDivides(ref gcd, ref tmp) != 0 && IbzCmp(new Span<Ibz>(ref fivef), ref cst2) < 0)
                    {
                        IbzDiv(ref gcd, ref r, ref gcd, ref tmp);
                        IbzMul(ref fivef, ref fivef, ref tmp);
                        f_and_big_interval[0] = f_and_big_interval[0] + 1U;
                    }
                    if (f_and_big_interval[0] != 0U)
                    {
                        IbzDiv(ref omega.v[0], ref r, ref omega.v[0], ref fivef);
                        IbzDiv(ref omega.v[1], ref r, ref omega.v[1], ref fivef);
                        IbzMul2exp(ref r, ref omega.v[0], 1U);
                        IbzSub(ref r, ref r, ref omega.v[1]);
                        QuatAlgElemSet(ref fivevec, 1, 2, 1, 0, 0);
                        if (IbzDivides(ref r, ref tmp) != 0)
                        {
                            IbzNeg(ref fivevec.coord.v[1], ref fivevec.coord.v[1]);
                        }
                        for (uint i = 1U; i < f_and_big_interval[0]; i++)
                        {
                            IbzVec2GaussianMul(ref MemoryMarshal.Cast<Ibz, IbzVec2>((Span<Ibz>)fivevec.coord.v)[0],
                                ref MemoryMarshal.Cast<Ibz, IbzVec2>((Span<Ibz>)fivevec.coord.v)[0], ref MemoryMarshal.Cast<Ibz,
                                IbzVec2>((Span<Ibz>)fivevec.coord.v)[0]);
                        }
                        IbzVec2GaussianMul(ref omega, ref MemoryMarshal.Cast<Ibz, IbzVec2>((Span<Ibz>)fivevec.coord.v)[0], ref omega);
                        QuatAlgMul(new Span<QuatAlgElem>(ref gen), new Span<QuatAlgElem>(ref fivevec), new Span<QuatAlgElem>(ref gen),
                            ref _quatalgPinfty);
                    }
                    IbzMul(ref ab.v[0], ref fivef, ref ab.v[0]);
                    IbzMul(ref ab.v[1], ref fivef, ref ab.v[1]);
                    IbzSub(ref tmp, ref ab.v[1], ref ab.v[0]);
                    f_and_big_interval[1] = (uint)(IbzCmp(new Span<Ibz>(ref tmp), ref cst) > 0 ? 1 : 0);
                }
                else
                {
                    f_and_big_interval[0] = 0U;
                }
                return 1;
            }

            private void QuatQlapotyLoopOne(ref QuatAlgElem alpha0, ref IbzVec2 short_solution, ref QuatAlgElem gen, ref Ibz N,
                ref IbzVec2 absq, ref IbzVec2 omega, uint f, int big_interval)
            {
                int size_k = default;
                IbzVec2 k = default;
                IbzVec2 onebounds = default;
                IbzVec2 twobounds = default;
                IbzVec2 gamma = default;
                IbzVec2 st = default;
                Ibz tmp = default;
                Ibz q = default;
                Ibz r = default;
                Ibz sum = default;
                Ibz ksq = default;
                Ibz ngamma = default;
                Ibz gcdomega = default;
                QuatAlgElem work = default;
                IbzInit(ref tmp);
                IbzInit(ref sum);
                IbzInit(ref q);
                IbzInit(ref r);
                IbzInit(ref gcdomega);
                IbzInit(ref ksq);
                IbzInit(ref ngamma);
                IbzVec2Init(ref k);
                IbzVec2Init(ref onebounds);
                IbzVec2Init(ref twobounds);
                IbzVec2Init(ref gamma);
                IbzVec2Init(ref st);
                QuatAlgElemInit(ref work);
                IbzGcd(ref gcdomega, ref omega.v[0], ((Span<Ibz>)omega.v).Slice(1));
                IbzDiv2exp(new Span<Ibz>(ref tmp), ref absq.v[0], 1U);
                IbzSqrtFloor(ref onebounds.v[0], ref tmp);
                IbzMul(ref sum, ref onebounds.v[0], ref onebounds.v[0]);
                if (!(IbzCmp(new Span<Ibz>(ref sum), ref tmp) == 0) && IbzIsEven(ref absq.v[0]) != 0)
                {
                    IbzAdd(ref onebounds.v[0], ref onebounds.v[0], ref _ibzConstOne);
                }
                IbzSqrtFloor(ref onebounds.v[1], ref absq.v[1]);
                int need_random_sampling = 1;
                IbzSet(ref tmp, 11L, 5);
                if (IbzCmp(((Span<Ibz>)onebounds.v).Slice(1), ref tmp) != 1)
                {
                    IbzSet(ref k.v[0], 4L, 4);
                    IbzSet(ref k.v[1], 3L, 4);
                    need_random_sampling = 0;
                }
                IbzSet(ref tmp, 4L, 4);
                if (IbzCmp(((Span<Ibz>)onebounds.v).Slice(1), ref tmp) != 1)
                {
                    IbzSet(ref k.v[0], 2L, 3);
                    IbzSet(ref k.v[1], 1L, 3);
                    need_random_sampling = 0;
                }
                IbzSet(ref tmp, 2L, 3);
                if (IbzCmp(((Span<Ibz>)onebounds.v).Slice(1), ref tmp) != 1)
                {
                    IbzSet(ref k.v[0], 1L, 2);
                    IbzSet(ref k.v[1], 0L, 2);
                    need_random_sampling = 0;
                }
                while (true)
                {
                    if (need_random_sampling != 0)
                    {
                        IbzRandInterval(ref k.v[0], ref onebounds.v[0], ref onebounds.v[1]);
                        IbzMul(ref ksq, ref k.v[0], ref k.v[0]);
                        if (IbzCmp((Span<Ibz>)absq.v, ref ksq) > 0)
                        {
                            IbzSub(ref tmp, ref absq.v[0], ref ksq);
                            IbzSqrtFloor(ref twobounds.v[0], ref tmp);
                            IbzMul(ref sum, ref twobounds.v[0], ref twobounds.v[0]);
                            if (IbzCmp(new Span<Ibz>(ref sum), ref tmp) < 0)
                            {
                                IbzAdd(ref twobounds.v[0], ref twobounds.v[0], ref _ibzConstOne);
                            }
                        }
                        else
                        {
                            IbzSet(ref twobounds.v[0], 0L, 0);
                        }
                        IbzSub(ref tmp, ref absq.v[1], ref ksq);
                        IbzSqrtFloor(ref twobounds.v[1], ref tmp);
                        if (IbzCmp((Span<Ibz>)twobounds.v, ref twobounds.v[1]) > 0)
                        {
                            continue;
                        }
                        IbzRandInterval(ref k.v[1], ref twobounds.v[0], ref twobounds.v[1]);
                    }
                    if (IbzIsEven(ref k.v[0]) == IbzIsEven(ref k.v[1]))
                    {
                        continue;
                    }
                    IbzGcd(ref tmp, ref k.v[1], (Span<Ibz>)k.v);
                    if (IbzIsOne(ref tmp) == 0)
                    {
                        continue;
                    }
                    IbzMul(ref tmp, ref k.v[1], ref k.v[1]);
                    IbzMul(ref ksq, ref k.v[0], ref k.v[0]);
                    IbzAdd(ref tmp, ref ksq, ref tmp);
                    if (big_interval != 0)
                    {
                        IbzGcd(ref tmp, ref tmp, new Span<Ibz>(ref N));
                        if (IbzIsOne(ref tmp) == 0)
                        {
                            continue;
                        }
                    }
                    else
                    {
                        IbzGcd(ref tmp, ref tmp, new Span<Ibz>(ref gcdomega));
                        if (IbzIsOne(ref tmp) == 0)
                        {
                            continue;
                        }
                    }
                    if (IbzIsOdd(ref k.v[0]) != 0)
                    {
                        IbzSwap(ref k.v[0], ref k.v[1]);
                    }
                    if ((f & 1U) != 0)
                    {
                        IbzSwap(ref k.v[0], ref k.v[1]);
                        IbzNeg(ref k.v[0], ref k.v[0]);
                    }
                    IbzNeg(ref k.v[1], ref k.v[1]);
                    IbzVec2GaussianGcd(ref gamma, ref k, ref omega);
                    IbzNeg(ref k.v[1], ref k.v[1]);
                    IbzSumTwoSquares(ref ngamma, ref gamma.v[0], ref gamma.v[1]);
                    size_k = 2 * IbzGetBound(ref k.v[0]);
                    if (size_k < 2 * IbzGetBound(ref k.v[1]))
                    {
                        size_k = 2 * IbzGetBound(ref k.v[1]);
                    }
                    while (IbzIsOne(ref ngamma) == 0)
                    {
                        IbzVec2GaussianMul(ref gamma, ref gamma, ref gamma);
                        IbzVec2GaussianMul(ref k, ref k, ref gamma);
                        IbzDiv(ref k.v[0], ref r, ref k.v[0], ref ngamma);
                        IbzDiv(ref k.v[1], ref r, ref k.v[1], ref ngamma);
                        IbzSetBound((Span<Ibz>)k.v, size_k);
                        IbzSetBound(((Span<Ibz>)k.v).Slice(1), size_k);
                        IbzNeg(ref k.v[1], ref k.v[1]);
                        IbzVec2GaussianGcd(ref gamma, ref k, ref omega);
                        IbzNeg(ref k.v[1], ref k.v[1]);
                        IbzSumTwoSquares(ref ngamma, ref gamma.v[0], ref gamma.v[1]);
                    }
                    IbzVec2GaussianMul(ref gamma, ref gamma, ref gamma);
                    IbzVec2GaussianMul(ref k, ref k, ref gamma);
                    IbzDiv(ref k.v[0], ref r, ref k.v[0], ref ngamma);
                    IbzDiv(ref k.v[1], ref r, ref k.v[1], ref ngamma);
                    IbzSetBound((Span<Ibz>)k.v, (IbzGetBound(ref N) + IbzBitsize(ref _quatalgPinfty.p)) / 2);
                    IbzSetBound(((Span<Ibz>)k.v).Slice(1), (IbzGetBound(ref N) + IbzBitsize(ref _quatalgPinfty.p)) / 2);
                    QuatAlgElemSet(ref work, 1, 0, 0, 0, 0);
                    IbzVec2Copy(MemoryMarshal.Cast<Ibz, IbzVec2>((Span<Ibz>)work.coord.v), ref k);
                    QuatAlgMul(new Span<QuatAlgElem>(ref work), new Span<QuatAlgElem>(ref work), new Span<QuatAlgElem>(ref gen), ref _quatalgPinfty);
                    IbzGcd(ref tmp, ref work.coord.v[0], ((Span<Ibz>)work.coord.v).Slice(1));
                    IbzGcd(ref tmp, ref N, new Span<Ibz>(ref tmp));
                    if (IbzIsOne(ref tmp) == 0)
                    {
                        continue;
                    }
                    break;
                }
                IbzVec2GaussianMul(ref st, ref k, ref omega);
                QuatAlgElemCopy(new Span<QuatAlgElem>(ref alpha0), ref work);
                IbzVec2Copy(new Span<IbzVec2>(ref short_solution), ref st);
            }

            private int QuatQlapotyLoopTwo(ref Ibz l, ref Ibz s, ref Ibz t, ref Ibz sc, ref Ibz tc, ref QuatAlgElem alpha0, ref Ibz r,
                ref IbzVec2 st0, ref Ibz N, ref Ibz twoe)
            {
                int found = 0;
                Ibz lambda = default;
                Ibz lambdainv = default;
                Ibz k = default;
                Ibz tmp = default;
                Ibz rtwo = default;
                Ibz twoemdN = default;
                Ibz quadN = default;
                Ibz sum = default;
                Ibz z = default;
                Ibz bound = default;
                Ibz Rdet = default;
                Ibz deltaN = default;
                IbzVec2 target = default;
                IbzVec2 target0 = default;
                IbzVec2 targetl = default;
                IbzMat2x2 R = default;
                IbzMat2x2 Rinv = default;
                IbzInit(ref k);
                IbzInit(ref Rdet);
                IbzInit(ref tmp);
                IbzInit(ref sum);
                IbzInit(ref rtwo);
                IbzInit(ref quadN);
                IbzInit(ref twoemdN);
                IbzInit(ref lambda);
                IbzInit(ref lambdainv);
                IbzInit(ref z);
                IbzInit(ref deltaN);
                IbzInit(ref bound);
                IbzVec2Init(ref target);
                IbzVec2Init(ref target0);
                IbzVec2Init(ref targetl);
                IbzMat2x2Init(ref R);
                IbzMat2x2Init(ref Rinv);
                IbzSet(ref deltaN, (long)(1 + 2 * (IbzIsOdd(ref r) == 0 ? 1 : 0)), 3);
                IbzMul(ref deltaN, ref deltaN, ref N);
                QuatQlapotyGetShortBasis(ref R, ref target0, ref st0, ref alpha0, ref N);
                IbzMat2x2InvWithDetAsDenom(new Span<IbzMat2x2>(ref Rinv), new Span<Ibz>(ref Rdet), ref R);
                IbzNeg(ref target0.v[0], ref target0.v[0]);
                IbzNeg(ref target0.v[1], ref target0.v[1]);
                int N_len = IbzGetBound(ref N);
                int e = IbzGetBound(ref twoe);
                IbzSetBound((Span<Ibz>)target0.v, 2 * N_len + 10);
                IbzSetBound(((Span<Ibz>)target0.v).Slice(1), 2 * N_len + 10);
                IbzSet(ref lambda, 1L, 2);
                IbzNeg(ref lambda, ref lambda);
                IbzMul2exp(ref rtwo, ref r, 1U);
                IbzSub(ref twoemdN, ref twoe, ref deltaN);
                IbzMul2exp(ref quadN, ref N, 2U);
                IbzDiv(ref bound, ref z, ref twoe, ref r);
                IbzSqrtFloor(ref bound, ref bound);
                while (IbzCmp(new Span<Ibz>(ref lambda), ref bound) <= 0)
                {
                    IbzAdd(ref lambda, ref lambda, ref _ibzConstTwo);
                    IbzSetBound(new Span<Ibz>(ref lambda), 50);
                    IbzGcd(ref tmp, ref lambda, new Span<Ibz>(ref quadN));
                    if (IbzIsOne(ref tmp) == 0)
                    {
                        continue;
                    }
                    IbzMul(ref tmp, ref rtwo, ref lambda);
                    IbzMul(ref tmp, ref tmp, ref lambda);
                    IbzSub(ref sum, ref twoemdN, ref tmp);
                    IbzSetBound(new Span<Ibz>(ref sum), e);
                    IbzInvmod(ref lambdainv, ref lambda, ref quadN);
                    IbzMul(ref tmp, ref sum, ref lambdainv);
                    IbzMod(ref tmp, ref tmp, ref quadN);
                    IbzSetBound(new Span<Ibz>(ref tmp), N_len + 10);
                    IbzMul(ref targetl.v[0], ref target0.v[0], ref tmp);
                    IbzMul(ref targetl.v[1], ref target0.v[1], ref tmp);
                    IbzNeg(ref targetl.v[0], ref targetl.v[0]);
                    IbzNeg(ref targetl.v[1], ref targetl.v[1]);
                    IbzMod(ref targetl.v[0], ref targetl.v[0], ref quadN);
                    IbzMod(ref targetl.v[1], ref targetl.v[1], ref quadN);
                    IbzMat2x2Eval(ref target, ref Rinv, ref targetl);
                    IbzRoundedDiv(ref target.v[0], ref target.v[0], ref Rdet);
                    IbzRoundedDiv(ref target.v[1], ref target.v[1], ref Rdet);
                    IbzMat2x2Eval(ref target, ref R, ref target);
                    IbzSub(ref target.v[0], ref targetl.v[0], ref target.v[0]);
                    IbzSub(ref target.v[1], ref targetl.v[1], ref target.v[1]);
                    IbzSetBound((Span<Ibz>)target.v, 2 * N_len + 10);
                    IbzSetBound(((Span<Ibz>)target.v).Slice(1), 2 * N_len + 10);
                    if (IbzIsEven(ref target.v[0]) == IbzIsEven(ref target.v[1]))
                    {
                        continue;
                    }
                    IbzAdd(ref k, ref sum, ref deltaN);
                    IbzMul(ref tmp, ref target.v[0], ref alpha0.coord.v[0]);
                    IbzMul(ref sum, ref target.v[1], ref alpha0.coord.v[1]);
                    IbzAdd(ref sum, ref tmp, ref sum);
                    IbzMul(ref tmp, ref sum, ref lambda);
                    IbzSetBound(new Span<Ibz>(ref tmp), 2 * N_len + 20);
                    IbzSub(ref k, ref k, ref tmp);
                    IbzDiv(ref k, ref tmp, ref k, ref N);
                    IbzSetBound(new Span<Ibz>(ref k), e);
                    IbzAdd(ref z, ref k, ref k);
                    IbzMul(ref sum, ref target.v[0], ref target.v[0]);
                    IbzMul(ref tmp, ref target.v[1], ref target.v[1]);
                    IbzSub(ref z, ref z, ref tmp);
                    IbzSub(ref z, ref z, ref sum);
                    IbzSetBound(new Span<Ibz>(ref z), 2 * N_len + 10);
                    if (IbzCmp(new Span<Ibz>(ref z), ref _ibzConstZero) < 0)
                    {
                        continue;
                    }
                    if ((IbzGet(ref z) & 3) == 1 && IbzProbabPrime(ref z, 64) != 0)
                    {
                        found = IbzCornacchiaPrime(ref sc, ref tc, ref z);
                    }
                    else
                    {
                        found = 0;
                    }
                    if (found != 0)
                    {
                        break;
                    }
                }
                if (found != 0)
                {
                    IbzCopy(new Span<Ibz>(ref s), ref target.v[0]);
                    IbzCopy(new Span<Ibz>(ref t), ref target.v[1]);
                    IbzSetBound(new Span<Ibz>(ref s), N_len + 10);
                    IbzSetBound(new Span<Ibz>(ref t), N_len + 10);
                    IbzCopy(new Span<Ibz>(ref l), ref lambda);
                }
                return found;
            }

            private int QuatQlapotyNormeq(ref QuatAlgElem mu1, ref QuatAlgElem mu2, ref QuatAlgElem theta, ref QuatAlgElem smallest, ref QuatIdeal ideal)
            {
                int found = 0;
                Ibz s = default;
                Ibz t = default;
                Ibz r = default;
                Ibz sc = default;
                Ibz tc = default;
                Ibz lambda = default;
                Ibz twoe = default;
                QuatAlgElem gen = default;
                QuatAlgElem temp = default;
                QuatAlgElem alpha0 = default;
                QuatIdeal small = default;
                IbzVec2 ab = default;
                IbzVec2 omega = default;
                IbzVec2 st0 = default;
                IbzMat2x2 Li = default;
                Span<uint> f_and_big_interval = stackalloc uint[2];
                f_and_big_interval.Clear();
                IbzInit(ref s);
                IbzInit(ref t);
                IbzInit(ref sc);
                IbzInit(ref tc);
                IbzInit(ref r);
                IbzInit(ref lambda);
                IbzInit(ref twoe);
                QuatAlgElemInit(ref gen);
                QuatAlgElemInit(ref temp);
                QuatAlgElemInit(ref alpha0);
                QuatIdealInit(ref small);
                IbzVec2Init(ref ab);
                IbzVec2Init(ref omega);
                IbzVec2Init(ref st0);
                IbzMat2x2Init(ref Li);
                QuatIdealShortestEquivalent(default, new Span<QuatAlgElem>(ref smallest), ref small, ref ideal);
                IbzSetBound(new Span<Ibz>(ref small.norm), IbzBitsize(ref _quatalgPinfty.p) / 2 + 10);
                QuatIdealOddInertGen(ref gen, ref small);
                IbzSetBound((Span<Ibz>)gen.coord.v, IbzGetBound(ref small.norm));
                IbzSetBound(((Span<Ibz>)gen.coord.v).Slice(1), IbzGetBound(ref small.norm));
                IbzSetBound(((Span<Ibz>)gen.coord.v).Slice(2), 2);
                IbzSetBound(((Span<Ibz>)gen.coord.v).Slice(3), 1);
                IbzSetBound(new Span<Ibz>(ref gen.denom), 3);
                QuatQlapotyGenToDim2Lattice(ref Li, default, ref gen, ref small.norm);
                QuatQlapotyDim2CtReduce(ref Li, ref small.norm);
                IbzMul2exp(ref twoe, ref _ibzConstOne, 322U);
                found = QuatQlapotyInitializeBounds(ref ab, ref omega, ref gen, f_and_big_interval, ref small.norm, ref Li, ref twoe);
                if (found == 0)
                {
                    return found;
                }
                QuatQlapotyLoopOne(ref alpha0, ref st0, ref gen, ref small.norm, ref ab, ref omega, f_and_big_interval[0], (int)f_and_big_interval[1]);
                QuatAlgNorm(ref r, ref t, ref alpha0, ref _quatalgPinfty);
                IbzDiv(ref r, ref t, ref r, ref small.norm);
                found = QuatQlapotyLoopTwo(ref lambda, ref s, ref t, ref sc, ref tc, ref alpha0, ref r, ref st0, ref small.norm, ref twoe);
                if (found == 0)
                {
                    return found;
                }
                if (IbzIsEven(ref s) != IbzIsEven(ref sc))
                {
                    IbzSwap(ref sc, ref tc);
                }
                QuatAlgElemSet(ref mu1, 2, 0, 0, 0, 0);
                QuatAlgElemSet(ref mu2, 2, 0, 0, 0, 0);
                IbzAdd(ref mu1.coord.v[0], ref s, ref sc);
                IbzAdd(ref mu1.coord.v[1], ref t, ref tc);
                IbzSub(ref mu2.coord.v[0], ref s, ref sc);
                IbzSub(ref mu2.coord.v[1], ref t, ref tc);
                QuatAlgElemScalarMul(ref temp, ref lambda, ref alpha0);
                QuatAlgElemScalarMul(ref mu1, ref small.norm, ref mu1);
                QuatAlgElemScalarMul(ref mu2, ref small.norm, ref mu2);
                QuatAlgAdd(ref mu1, ref mu1, ref temp);
                QuatAlgAdd(ref mu2, ref mu2, ref temp);
                QuatAlgConj(new Span<QuatAlgElem>(ref temp), new Span<QuatAlgElem>(ref mu1));
                IbzMul(ref temp.denom, ref temp.denom, ref small.norm);
                QuatAlgMul(new Span<QuatAlgElem>(ref theta), new Span<QuatAlgElem>(ref mu2), new Span<QuatAlgElem>(ref temp), ref _quatalgPinfty);
                return found;
            }
        }
    }
}
