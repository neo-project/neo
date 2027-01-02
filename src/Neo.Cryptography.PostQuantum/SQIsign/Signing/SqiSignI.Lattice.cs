// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Lattice.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/lattice.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private int QuatLatticeContains(scoped Span<IbzVec4> coords, ref QuatLattice lat, ref QuatAlgElem elem)
            {
                int full_rank = (IbzIsZero((Span<Ibz>)lat.basis.m[0]) == 0) && (IbzIsZero(((Span<Ibz>)lat.basis.m[1]).Slice(1)) == 0) && (IbzIsZero(((Span<Ibz>)lat.basis.m[2]).Slice(2)) == 0) && (IbzIsZero(((Span<Ibz>)lat.basis.m[3]).Slice(3)) == 0) ? 1 : 0;
                int res = 1;
                Ibz r = default;
                IbzVec4 replace_coords = default;
                IbzVec4 elem_vec = default;
                IbzVec4 tmp = default;
                IbzMat4x4 prod = default;
                IbzInit(ref r);
                IbzMat4x4Init(ref prod);
                IbzVec4Init(ref tmp);
                IbzVec4Init(ref elem_vec);
                IbzVec4Init(ref replace_coords);
                IbzVec4ScalarMul(ref elem_vec, ref lat.denom, ref elem.coord);
                IbzMat4x4ScalarMul(ref prod, ref elem.denom, ref lat.basis);
                for (int i = 3; i > -1; i--)
                {
                    IbzDiv(ref replace_coords.v[i], ref r, ref elem_vec.v[i], ref prod.m[i][i]);
                    res = res != 0 && IbzIsZero(new Span<Ibz>(ref r)) != 0 ? 1 : 0;
                    IbzVec4CopyIbz(ref tmp, ref prod.m[0][i], ref prod.m[1][i], ref prod.m[2][i], ref prod.m[3][i]);
                    IbzVec4ScalarMul(ref tmp, ref replace_coords.v[i], ref tmp);
                    IbzVec4Sub(ref elem_vec, ref elem_vec, ref tmp);
                }
                if (!coords.IsEmpty)
                {
                    IbzVec4Copy(coords, ref replace_coords);
                }
                return res;
            }

            private int QuatLatticeSampleFromBall(ref QuatAlgElem res, scoped Span<Ibz> res_ideal_norm, ref QuatLattice lattice,
                ref Ibz radius, scoped Span<int> prng_domain)
            {
                IbzVec4 box = default;
                QuatLattice lat = default;
                QuatLatticeInit(ref lat);
                IbzVec4Init(ref box);
                IbzMat4x4 U = default;
                IbzMat4x4 G = default;
                IbzMat4x4Init(ref U);
                IbzMat4x4Init(ref G);
                IbzVec4 x = default;
                IbzVec4Init(ref x);
                Ibz rad = default;
                Ibz tmp = default;
                Ibz d = default;
                Ibz d2 = default;
                IbzInit(ref rad);
                IbzInit(ref tmp);
                IbzInit(ref d2);
                IbzInit(ref d);
                IbzMat4x4Copy(ref lat.basis, ref lattice.basis);
                IbzCopy(new Span<Ibz>(ref lat.denom), ref lattice.denom);
                IbzMul(ref d2, ref lat.denom, ref lat.denom);
                QuatIdealProductGramMatrix(ref G, ref lat);
                IbzMul2exp(ref rad, ref radius, 1U);
                int ok = QuatLatticeBoundParallelogram(ref box, ref U, ref lat, ref rad);
                if (ok == 0)
                {
                    return ok;
                }
                do
                {
                    for (int i = 0; i < 4; i++)
                    {
                        if (IbzIsZero(((Span<Ibz>)box.v).Slice(i)) != 0)
                        {
                            IbzCopy(((Span<Ibz>)x.v).Slice(i), ref _ibzConstZero);
                        }
                        else
                        {
                            IbzMul2exp(ref tmp, ref box.v[i], 1U);
                            ok &= IbzRandIntervalWithDomain(ref x.v[i], ref _ibzConstZero, ref tmp, prng_domain);
                            IbzSub(ref x.v[i], ref x.v[i], ref box.v[i]);
                            IbzSetBound(((Span<Ibz>)x.v).Slice(i), IbzGetBound(ref box.v[i]));
                            if (ok == 0)
                            {
                                return ok;
                            }
                        }
                    }
                    IbzMat4x4EvalT(ref x, ref x, ref U);
                    QuatQfEval(ref tmp, ref G, ref x);
                }
                while (IbzGet(ref tmp) % 4 == 0 || IbzCmp(new Span<Ibz>(ref tmp), ref rad) > 0);
                if (!res_ideal_norm.IsEmpty)
                {
                    IbzDiv2exp(res_ideal_norm, ref tmp, 1U);
                }
                IbzMat4x4Eval(ref res.coord, ref lat.basis, ref x);
                IbzCopy(new Span<Ibz>(ref res.denom), ref lat.denom);
                QuatAlgNormalize(new Span<QuatAlgElem>(ref res));
                IbzSetBound(new Span<Ibz>(ref res.denom), 3);
                for (int i2 = 0; i2 < 4; i2++)
                {
                    IbzSetBound(((Span<Ibz>)res.coord.v).Slice(i2),
                        (IbzGetBound(ref radius) + IbzGetBound(ref lat.basis.m[0][0])) / 2 + IbzGetBound(ref res.denom) + 3);
                }
                if (!res_ideal_norm.IsEmpty)
                {
                    IbzSetBound(res_ideal_norm, IbzGetBound(ref radius));
                }
                return ok;
            }
        }
    }
}
