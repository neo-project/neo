// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Algebra.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/algebra.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void QuatAlgAdd(ref QuatAlgElem res, ref QuatAlgElem a, ref QuatAlgElem b)
            {
                QuatAlgElem res_a = default;
                QuatAlgElem res_b = default;
                QuatAlgElemInit(ref res_a);
                QuatAlgElemInit(ref res_b);
                QuatAlgEqualDenom(ref res_a, ref res_b, ref a, ref b);
                IbzCopy(new Span<Ibz>(ref res.denom), ref res_a.denom);
                IbzVec4Add(ref res.coord, ref res_a.coord, ref res_b.coord);
            }

            private void QuatAlgConj(scoped Span<QuatAlgElem> conj, scoped Span<QuatAlgElem> x)
            {
                IbzCopy(new Span<Ibz>(ref conj[0].denom), ref x[0].denom);
                IbzCopy((Span<Ibz>)conj[0].coord.v, ref x[0].coord.v[0]);
                IbzNeg(ref conj[0].coord.v[1], ref x[0].coord.v[1]);
                IbzNeg(ref conj[0].coord.v[2], ref x[0].coord.v[2]);
                IbzNeg(ref conj[0].coord.v[3], ref x[0].coord.v[3]);
            }

            private void QuatAlgCoordMul(ref IbzVec4 res, ref IbzVec4 a, ref IbzVec4 b, ref QuatAlg alg)
            {
                Ibz prod = default;
                IbzVec4 sum = default;
                IbzInit(ref prod);
                IbzVec4Init(ref sum);
                IbzSet(ref prod, 0L, 0);
                for (int i = 0; i < 4; i++)
                {
                    IbzSet(ref sum.v[i], 0L, 0);
                }
                IbzMul(ref prod, ref a.v[2], ref b.v[2]);
                IbzSub(ref sum.v[0], ref sum.v[0], ref prod);
                IbzMul(ref prod, ref a.v[3], ref b.v[3]);
                IbzSub(ref sum.v[0], ref sum.v[0], ref prod);
                IbzMul(ref sum.v[0], ref sum.v[0], ref alg.p);
                IbzMul(ref prod, ref a.v[0], ref b.v[0]);
                IbzAdd(ref sum.v[0], ref sum.v[0], ref prod);
                IbzMul(ref prod, ref a.v[1], ref b.v[1]);
                IbzSub(ref sum.v[0], ref sum.v[0], ref prod);
                IbzMul(ref prod, ref a.v[2], ref b.v[3]);
                IbzAdd(ref sum.v[1], ref sum.v[1], ref prod);
                IbzMul(ref prod, ref a.v[3], ref b.v[2]);
                IbzSub(ref sum.v[1], ref sum.v[1], ref prod);
                IbzMul(ref sum.v[1], ref sum.v[1], ref alg.p);
                IbzMul(ref prod, ref a.v[0], ref b.v[1]);
                IbzAdd(ref sum.v[1], ref sum.v[1], ref prod);
                IbzMul(ref prod, ref a.v[1], ref b.v[0]);
                IbzAdd(ref sum.v[1], ref sum.v[1], ref prod);
                IbzMul(ref prod, ref a.v[0], ref b.v[2]);
                IbzAdd(ref sum.v[2], ref sum.v[2], ref prod);
                IbzMul(ref prod, ref a.v[2], ref b.v[0]);
                IbzAdd(ref sum.v[2], ref sum.v[2], ref prod);
                IbzMul(ref prod, ref a.v[1], ref b.v[3]);
                IbzSub(ref sum.v[2], ref sum.v[2], ref prod);
                IbzMul(ref prod, ref a.v[3], ref b.v[1]);
                IbzAdd(ref sum.v[2], ref sum.v[2], ref prod);
                IbzMul(ref prod, ref a.v[0], ref b.v[3]);
                IbzAdd(ref sum.v[3], ref sum.v[3], ref prod);
                IbzMul(ref prod, ref a.v[3], ref b.v[0]);
                IbzAdd(ref sum.v[3], ref sum.v[3], ref prod);
                IbzMul(ref prod, ref a.v[2], ref b.v[1]);
                IbzSub(ref sum.v[3], ref sum.v[3], ref prod);
                IbzMul(ref prod, ref a.v[1], ref b.v[2]);
                IbzAdd(ref sum.v[3], ref sum.v[3], ref prod);
                IbzCopy((Span<Ibz>)res.v, ref sum.v[0]);
                IbzCopy(((Span<Ibz>)res.v).Slice(1), ref sum.v[1]);
                IbzCopy(((Span<Ibz>)res.v).Slice(2), ref sum.v[2]);
                IbzCopy(((Span<Ibz>)res.v).Slice(3), ref sum.v[3]);
            }

            private void QuatAlgElemCopy(scoped Span<QuatAlgElem> copy, ref QuatAlgElem copied)
            {
                IbzCopy(new Span<Ibz>(ref copy[0].denom), ref copied.denom);
                IbzCopy((Span<Ibz>)copy[0].coord.v, ref copied.coord.v[0]);
                IbzCopy(((Span<Ibz>)copy[0].coord.v).Slice(1), ref copied.coord.v[1]);
                IbzCopy(((Span<Ibz>)copy[0].coord.v).Slice(2), ref copied.coord.v[2]);
                IbzCopy(((Span<Ibz>)copy[0].coord.v).Slice(3), ref copied.coord.v[3]);
            }

            private int QuatAlgElemIsZero(ref QuatAlgElem x)
            {
                int res = IbzVec4IsZero(ref x.coord);
                return res;
            }

            private void QuatAlgElemScalarMul(ref QuatAlgElem prod, ref Ibz scalar, ref QuatAlgElem elem)
            {
                for (int i = 0; i < 4; i++)
                {
                    IbzMul(ref prod.coord.v[i], ref elem.coord.v[i], ref scalar);
                }
                IbzCopy(new Span<Ibz>(ref prod.denom), ref elem.denom);
            }

            private void QuatAlgElemSet(ref QuatAlgElem elem, int denom, int coord0, int coord1, int coord2, int coord3)
            {
                IbzSet(ref elem.coord.v[0], (long)coord0, 32);
                IbzSet(ref elem.coord.v[1], (long)coord1, 32);
                IbzSet(ref elem.coord.v[2], (long)coord2, 32);
                IbzSet(ref elem.coord.v[3], (long)coord3, 32);
                IbzSet(ref elem.denom, (long)denom, 32);
            }

            private void QuatAlgEqualDenom(ref QuatAlgElem res_a, ref QuatAlgElem res_b, ref QuatAlgElem a, ref QuatAlgElem b)
            {
                Ibz gcd = default;
                Ibz r = default;
                IbzInit(ref gcd);
                IbzInit(ref r);
                IbzGcd(ref gcd, ref a.denom, new Span<Ibz>(ref b.denom));
                IbzDiv(ref res_a.denom, ref r, ref a.denom, ref gcd);
                IbzDiv(ref res_b.denom, ref r, ref b.denom, ref gcd);
                for (int i = 0; i < 4; i++)
                {
                    IbzMul(ref res_a.coord.v[i], ref a.coord.v[i], ref res_b.denom);
                    IbzMul(ref res_b.coord.v[i], ref b.coord.v[i], ref res_a.denom);
                }
                IbzMul(ref res_a.denom, ref res_a.denom, ref res_b.denom);
                IbzMul(ref res_b.denom, ref res_a.denom, ref gcd);
                IbzMul(ref res_a.denom, ref res_a.denom, ref gcd);
            }

            private void QuatAlgMakePrimitive(ref IbzVec4 primitive_x, ref Ibz content, ref QuatAlgElem x, ref QuatLattice order)
            {
                int ok = QuatLatticeContains(new Span<IbzVec4>(ref primitive_x), ref order, ref x);
                IbzVec4Content(ref content, ref primitive_x);
                if ((IbzIsZero(new Span<Ibz>(ref content)) == 0))
                {
                    Ibz r = default;
                    IbzInit(ref r);
                    for (int i = 0; i < 4; i++)
                    {
                        IbzDiv(ref primitive_x.v[i], ref r, ref primitive_x.v[i], ref content);
                    }
                }
            }

            private void QuatAlgMul(scoped Span<QuatAlgElem> res, scoped Span<QuatAlgElem> a, scoped Span<QuatAlgElem> b, ref QuatAlg alg)
            {
                IbzMul(ref res[0].denom, ref a[0].denom, ref b[0].denom);
                QuatAlgCoordMul(ref res[0].coord, ref a[0].coord, ref b[0].coord, ref alg);
            }

            private void QuatAlgNorm(ref Ibz res_num, ref Ibz res_denom, ref QuatAlgElem a, ref QuatAlg alg)
            {
                Ibz r = default;
                Ibz g = default;
                Ibz norm = default;
                Ibz nd = default;
                IbzInit(ref r);
                IbzInit(ref g);
                IbzInit(ref norm);
                IbzInit(ref nd);
                IbzMul(ref nd, ref a.coord.v[2], ref a.coord.v[2]);
                IbzMul(ref norm, ref a.coord.v[3], ref a.coord.v[3]);
                IbzAdd(ref norm, ref norm, ref nd);
                IbzMul(ref norm, ref norm, ref alg.p);
                IbzMul(ref nd, ref a.coord.v[0], ref a.coord.v[0]);
                IbzAdd(ref norm, ref norm, ref nd);
                IbzMul(ref nd, ref a.coord.v[1], ref a.coord.v[1]);
                IbzAdd(ref norm, ref norm, ref nd);
                IbzMul(ref nd, ref a.denom, ref a.denom);
                IbzGcd(ref g, ref norm, new Span<Ibz>(ref nd));
                IbzDiv(ref res_num, ref r, ref norm, ref g);
                IbzDiv(ref res_denom, ref r, ref nd, ref g);
                IbzAbs(ref res_denom, ref res_denom);
                IbzAbs(ref res_num, ref res_num);
            }

            private void QuatAlgNormalize(scoped Span<QuatAlgElem> x)
            {
                Ibz gcd = default;
                Ibz sign = default;
                Ibz r = default;
                IbzInit(ref gcd);
                IbzInit(ref sign);
                IbzInit(ref r);
                IbzVec4Content(ref gcd, ref x[0].coord);
                IbzGcd(ref gcd, ref gcd, new Span<Ibz>(ref x[0].denom));
                IbzDiv(ref x[0].denom, ref r, ref x[0].denom, ref gcd);
                IbzVec4ScalarDiv(ref x[0].coord, ref gcd, ref x[0].coord);
                IbzSet(ref sign, (long)(2 * (0 > IbzCmp(new Span<Ibz>(ref _ibzConstZero), ref x[0].denom) ? 1 : 0) - 1), 2);
                IbzVec4ScalarMul(ref x[0].coord, ref sign, ref x[0].coord);
                IbzMul(ref x[0].denom, ref sign, ref x[0].denom);
            }
        }
    }
}
