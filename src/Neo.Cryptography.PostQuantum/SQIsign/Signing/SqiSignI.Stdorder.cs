// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Stdorder.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/stdorder.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void QuatChangeToO0Basis(ref IbzVec4 vec, ref QuatAlgElem el)
            {
                Ibz tmp = default;
                IbzInit(ref tmp);
                IbzCopy(((Span<Ibz>)vec.v).Slice(2), ref el.coord.v[2]);
                IbzMul2exp(ref vec.v[2], ref vec.v[2], 1U);
                IbzCopy(((Span<Ibz>)vec.v).Slice(3), ref el.coord.v[3]);
                IbzMul2exp(ref vec.v[3], ref vec.v[3], 1U);
                IbzSub(ref vec.v[0], ref el.coord.v[0], ref el.coord.v[3]);
                IbzSub(ref vec.v[1], ref el.coord.v[1], ref el.coord.v[2]);
                IbzDiv(ref vec.v[0], ref tmp, ref vec.v[0], ref el.denom);
                IbzDiv(ref vec.v[1], ref tmp, ref vec.v[1], ref el.denom);
                IbzDiv(ref vec.v[2], ref tmp, ref vec.v[2], ref el.denom);
                IbzDiv(ref vec.v[3], ref tmp, ref vec.v[3], ref el.denom);
            }

            private void QuatLatticeO0Set(ref QuatLattice O0)
            {
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzSet(ref O0.basis.m[i][j], 0L, 0);
                    }
                }
                IbzSet(ref O0.denom, 2L, 3);
                IbzSet(ref O0.basis.m[0][0], 2L, 3);
                IbzSet(ref O0.basis.m[1][1], 2L, 3);
                IbzSet(ref O0.basis.m[2][2], 1L, 2);
                IbzSet(ref O0.basis.m[1][2], 1L, 2);
                IbzSet(ref O0.basis.m[3][3], 1L, 2);
                IbzSet(ref O0.basis.m[0][3], 1L, 2);
            }

            private void QuatModO0(ref QuatAlgElem red, ref QuatAlgElem x, ref Ibz mod)
            {
                IbzVec4 coords = default;
                IbzVec4Init(ref coords);
                QuatChangeToO0Basis(ref coords, ref x);
                IbzMod(ref coords.v[0], ref coords.v[0], ref mod);
                IbzMod(ref coords.v[1], ref coords.v[1], ref mod);
                IbzMod(ref coords.v[2], ref coords.v[2], ref mod);
                IbzMod(ref coords.v[3], ref coords.v[3], ref mod);
                IbzCopy(new Span<Ibz>(ref red.denom), ref _maxordO0.denom);
                IbzMat4x4Eval(ref red.coord, ref _maxordO0.basis, ref coords);
                int len_N = IbzGetBound(ref mod);
                IbzSetBound((Span<Ibz>)red.coord.v, len_N + 2);
                IbzSetBound(((Span<Ibz>)red.coord.v).Slice(1), len_N + 2);
                IbzSetBound(((Span<Ibz>)red.coord.v).Slice(2), len_N + 2);
                IbzSetBound(((Span<Ibz>)red.coord.v).Slice(3), len_N + 2);
            }

            private int QuatRepresentInteger(ref QuatAlgElem gamma, ref Ibz n_gamma, scoped Span<int> prng_domain)
            {
                int found = default;
                int randret = 0;
                Ibz cornacchia_target = default;
                Ibz bound = default;
                Ibz sq_bound = default;
                Ibz temp = default;
                Ibz test = default;
                IbzVec4 coeffs = default;
                QuatAlgElem quat_temp = default;
                found = 0;
                IbzInit(ref bound);
                IbzInit(ref test);
                IbzInit(ref temp);
                IbzInit(ref sq_bound);
                IbzVec4Init(ref coeffs);
                QuatAlgElemInit(ref quat_temp);
                IbzInit(ref cornacchia_target);
                int bit_bound = IbzBitsize(ref _quatalgPinfty.p);
                Ibz counter = default;
                IbzInit(ref counter);
                IbzMul(ref temp, ref _quatalgPinfty.p, ref _quatalgPinfty.p);
                IbzSqrtFloor(ref temp, ref temp);
                IbzDiv(ref counter, ref temp, ref n_gamma, ref temp);
                IbzSetBound(new Span<Ibz>(ref counter), bit_bound);
                IbzDiv(ref sq_bound, ref bound, ref n_gamma, ref _quatalgPinfty.p);
                IbzSub(ref sq_bound, ref sq_bound, ref _ibzConstOne);
                IbzSetBound(new Span<Ibz>(ref sq_bound), bit_bound);
                IbzSqrtFloor(ref bound, ref sq_bound);
                while ((found == 0) && IbzCmp(new Span<Ibz>(ref counter), ref _ibzConstZero) != 0)
                {
                    IbzSub(ref counter, ref counter, ref _ibzConstOne);
                    IbzSetBound(new Span<Ibz>(ref counter), bit_bound);
                    randret = (IbzRandIntervalWithDomain(ref coeffs.v[2], ref _ibzConstOne, ref bound, prng_domain) == 0) ? 1 : 0;
                    if (randret != 0)
                    {
                        return found;
                    }
                    IbzMul(ref cornacchia_target, ref coeffs.v[2], ref coeffs.v[2]);
                    IbzMul(ref temp, ref cornacchia_target, ref _quatalgPinfty.p);
                    IbzSub(ref temp, ref n_gamma, ref temp);
                    IbzDiv(ref temp, ref sq_bound, ref temp, ref _quatalgPinfty.p);
                    IbzSetBound(new Span<Ibz>(ref temp), bit_bound);
                    IbzSqrtFloor(ref temp, ref temp);
                    if (IbzCmp(new Span<Ibz>(ref temp), ref _ibzConstZero) == 0)
                    {
                        continue;
                    }
                    randret = (IbzRandIntervalWithDomain(ref coeffs.v[3], ref _ibzConstOne, ref temp, prng_domain) == 0) ? 1 : 0;
                    if (randret != 0)
                    {
                        return found;
                    }
                    IbzMul(ref temp, ref coeffs.v[3], ref coeffs.v[3]);
                    IbzAdd(ref cornacchia_target, ref cornacchia_target, ref temp);
                    IbzMul(ref cornacchia_target, ref cornacchia_target, ref _quatalgPinfty.p);
                    IbzSub(ref cornacchia_target, ref n_gamma, ref cornacchia_target);
                    IbzSetBound(new Span<Ibz>(ref cornacchia_target), IbzGetBound(ref n_gamma));
                    if (((IbzGet(ref cornacchia_target) & 3) == 1 ||
                        IbzCmp(new Span<Ibz>(ref cornacchia_target), ref _ibzConstTwo) == 0) &&
                        IbzProbabPrime(ref cornacchia_target, 64) != 0)
                    {
                        found = IbzCornacchiaPrime(ref coeffs.v[0], ref coeffs.v[1], ref cornacchia_target);
                    }
                    else
                    {
                        found = 0;
                    }
                    if (found != 0)
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            IbzSetBound(((Span<Ibz>)coeffs.v).Slice(i), IbzGetBound(ref cornacchia_target) / 2 + 2);
                        }
                    }
                }
                if (found != 0)
                {
                    IbzCopy((Span<Ibz>)gamma.coord.v, ref coeffs.v[0]);
                    IbzCopy(((Span<Ibz>)gamma.coord.v).Slice(1), ref coeffs.v[1]);
                    IbzCopy(((Span<Ibz>)gamma.coord.v).Slice(2), ref coeffs.v[2]);
                    IbzCopy(((Span<Ibz>)gamma.coord.v).Slice(3), ref coeffs.v[3]);
                    IbzSet(ref gamma.denom, 1L, 2);
                }
                else
                {
                }
                return found;
            }
        }
    }
}
