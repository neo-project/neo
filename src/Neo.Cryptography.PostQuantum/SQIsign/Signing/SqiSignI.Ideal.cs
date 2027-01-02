// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Ideal.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/ideal.c

using System;
using System.Runtime.InteropServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private int QuatIdealCreateO0Inert(ref QuatIdeal ideal, ref QuatAlgElem gen, ref Ibz norm)
            {
                int inert_two = 1;
                Ibz n_odd = default;
                Ibz n_even = default;
                QuatAlgElem split = default;
                QuatAlgElem elem = default;
                IbzVec4 coeffs = default;
                QuatIdeal even = default;
                QuatIdeal odd = default;
                IbzInit(ref n_odd);
                IbzInit(ref n_even);
                QuatIdealInit(ref even);
                QuatIdealInit(ref odd);
                QuatAlgElemInit(ref split);
                QuatAlgElemInit(ref elem);
                IbzVec4Init(ref coeffs);
                int val = IbzTwoAdic(ref norm);
                IbzMul2exp(ref n_even, ref _ibzConstOne, (uint)val);
                IbzDiv2exp(new Span<Ibz>(ref n_odd), ref norm, (uint)val);
                QuatAlgElemCopy(new Span<QuatAlgElem>(ref elem), ref gen);
                QuatIdealCreateO0Odd(ref odd, ref split, ref elem, ref n_odd);
                QuatAlgNorm(ref n_odd, ref n_even, ref split, ref _quatalgPinfty);
                int inert_odd = IbzIsOne(ref n_odd);
                IbzMul2exp(ref n_even, ref _ibzConstOne, (uint)val);
                if (IbzTwoAdic(ref n_even) > 0)
                {
                    QuatModO0(ref elem, ref elem, ref n_even);
                    QuatChangeToO0Basis(ref coeffs, ref elem);
                    QuatAlgElemSet(ref split, 2, 1, -1, 0, 0);
                    while ((IbzIsOne(ref n_even) == 0) && IbzIsOdd(ref coeffs.v[2]) == IbzIsOdd(ref coeffs.v[3]) && (IbzIsEven(ref coeffs.v[1]) == IbzIsEven(ref coeffs.v[0]) || IbzIsEven(ref coeffs.v[3]) != 0))
                    {
                        inert_two = 0;
                        QuatAlgMul(new Span<QuatAlgElem>(ref elem), new Span<QuatAlgElem>(ref split), new Span<QuatAlgElem>(ref elem),
                            ref _quatalgPinfty);
                        QuatModO0(ref elem, ref elem, ref n_even);
                        QuatChangeToO0Basis(ref coeffs, ref elem);
                        IbzDiv2exp(new Span<Ibz>(ref n_even), ref n_even, 1U);
                    }
                }
                int check_inert_two = QuatIdealCreateO0PowTwo(ref even, ref elem, ref n_even);
                QuatIdealIntersectO0(ref ideal, ref odd, ref even, default);
                return inert_odd != 0 && inert_two != 0 ? 1 : 0;
            }

            private int QuatIdealCreateO0InertOdd(ref QuatIdeal ideal, ref QuatAlgElem gen, ref Ibz norm)
            {
                Ibz tmp = default;
                Ibz s = default;
                Ibz t = default;
                Ibz x = default;
                Ibz y = default;
                Ibz r = default;
                Ibz q = default;
                QuatAlgElem tmp_gen = default;
                QuatAlgElem mul_helper = default;
                IbzVec2 tmp_g = default;
                QuatAlgElemInit(ref mul_helper);
                IbzInit(ref tmp);
                IbzInit(ref s);
                IbzInit(ref t);
                IbzInit(ref x);
                IbzInit(ref y);
                IbzInit(ref r);
                IbzInit(ref q);
                IbzVec2Init(ref tmp_g);
                QuatAlgElemInit(ref tmp_gen);
                QuatAlgElemCopy(new Span<QuatAlgElem>(ref tmp_gen), ref gen);
                QuatAlgNormalize(new Span<QuatAlgElem>(ref tmp_gen));
                QuatModO0(ref tmp_gen, ref tmp_gen, ref norm);
                IbzSet(ref tmp_gen.denom, 1L, 2);
                IbzMul(ref tmp, ref tmp_gen.coord.v[2], ref tmp_gen.coord.v[2]);
                IbzMul(ref r, ref tmp_gen.coord.v[3], ref tmp_gen.coord.v[3]);
                IbzAdd(ref tmp, ref tmp, ref r);
                IbzMod(ref s, ref tmp, ref norm);
                IbzGcd(ref tmp, ref norm, new Span<Ibz>(ref s));
                if (IbzIsOne(ref tmp) == 0)
                {
                    {
                        IbzCopy(new Span<Ibz>(ref q), ref norm);
                        while (IbzIsOne(ref tmp) == 0)
                        {
                            IbzDiv(ref q, ref r, ref q, ref tmp);
                            IbzGcd(ref tmp, ref q, new Span<Ibz>(ref s));
                        }
                        QuatAlgElemSet(ref mul_helper, 1, 0, 0, 1, 0);
                        IbzCopy((Span<Ibz>)mul_helper.coord.v, ref q);
                        QuatAlgMul(new Span<QuatAlgElem>(ref tmp_gen), new Span<QuatAlgElem>(ref mul_helper),
                            new Span<QuatAlgElem>(ref tmp_gen), ref _quatalgPinfty);
                        for (int i = 0; i < 4; i++)
                        {
                            IbzMod(ref tmp_gen.coord.v[i], ref tmp_gen.coord.v[i], ref norm);
                        }
                        QuatAlgNormalize(new Span<QuatAlgElem>(ref tmp_gen));
                    }
                    IbzMul(ref tmp, ref tmp_gen.coord.v[2], ref tmp_gen.coord.v[2]);
                    IbzMul(ref r, ref tmp_gen.coord.v[3], ref tmp_gen.coord.v[3]);
                    IbzAdd(ref s, ref tmp, ref r);
                    IbzGcd(ref tmp, ref s, new Span<Ibz>(ref norm));
                }
                if (IbzIsOne(ref tmp) != 0)
                {
                    IbzAdd(ref tmp, ref s, ref s);
                    IbzInvmod(ref t, ref tmp, ref norm);
                    IbzNeg(ref tmp_gen.coord.v[3], ref tmp_gen.coord.v[3]);
                    IbzVec2GaussianMul(ref tmp_g, ref MemoryMarshal.Cast<Ibz, IbzVec2>((Span<Ibz>)tmp_gen.coord.v)[0],
                        ref MemoryMarshal.Cast<Ibz, IbzVec2>(((Span<Ibz>)tmp_gen.coord.v).Slice(2))[0]);
                    IbzNeg(ref tmp_gen.coord.v[3], ref tmp_gen.coord.v[3]);
                    IbzMod(ref tmp_g.v[0], ref tmp_g.v[0], ref norm);
                    IbzMod(ref tmp_g.v[1], ref tmp_g.v[1], ref norm);
                    IbzMul(ref tmp, ref tmp_g.v[0], ref t);
                    IbzMod(ref x, ref tmp, ref norm);
                    IbzSub(ref tmp, ref tmp_g.v[1], ref s);
                    IbzMod(ref tmp, ref tmp, ref norm);
                    IbzMul(ref tmp, ref tmp, ref t);
                    IbzMod(ref y, ref tmp, ref norm);
                    QuatXynToInertIdeal(ref ideal, ref x, ref y, ref norm);
                }
                return 1;
            }

            private void QuatIdealCreateO0Odd(ref QuatIdeal ideal, ref QuatAlgElem split_gen, ref QuatAlgElem gen, ref Ibz norm)
            {
                Ibz tmp = default;
                Ibz n2 = default;
                Ibz n = default;
                IbzVec2 uv = default;
                QuatAlgElem tmp_gen = default;
                QuatAlgElem setter = default;
                QuatLattice O0 = default;
                QuatLatticeInit(ref O0);
                IbzInit(ref tmp);
                IbzInit(ref n);
                IbzInit(ref n2);
                IbzVec2Init(ref uv);
                QuatAlgElemInit(ref tmp_gen);
                QuatAlgElemInit(ref setter);
                QuatLatticeO0Set(ref O0);
                QuatAlgElemSet(ref tmp_gen, 1, 0, 0, 0, 0);
                QuatAlgElemSet(ref setter, 1, 0, 0, 0, 0);
                QuatAlgMakePrimitive(ref tmp_gen.coord, ref tmp, ref gen, ref O0);
                QuatModO0(ref tmp_gen, ref tmp_gen, ref norm);
                IbzGcd(ref tmp, ref tmp, new Span<Ibz>(ref norm));
                QuatAlgElemCopy(new Span<QuatAlgElem>(ref tmp_gen), ref gen);
                QuatModO0(ref tmp_gen, ref tmp_gen, ref norm);
                QuatAlgNormalize(new Span<QuatAlgElem>(ref tmp_gen));
                IbzSet(ref tmp_gen.denom, 1L, 2);
                IbzNeg(ref tmp_gen.coord.v[3], ref tmp_gen.coord.v[3]);
                IbzVec2GaussianGcd(ref uv, ref MemoryMarshal.Cast<Ibz, IbzVec2>((Span<Ibz>)tmp_gen.coord.v)[0], ref MemoryMarshal.Cast<Ibz,
                    IbzVec2>(((Span<Ibz>)tmp_gen.coord.v).Slice(2))[0]);
                IbzNeg(ref tmp_gen.coord.v[3], ref tmp_gen.coord.v[3]);
                QuatAlgElemSet(ref setter, 1, 0, 0, 0, 0);
                IbzCopy((Span<Ibz>)setter.coord.v, ref norm);
                IbzVec2GaussianGcd(ref uv, ref uv, ref MemoryMarshal.Cast<Ibz, IbzVec2>((Span<Ibz>)setter.coord.v)[0]);
                IbzNeg(ref tmp, ref uv.v[1]);
                if (IbzIsZero((Span<Ibz>)uv.v) != 0 && (IbzIsOne(ref tmp) != 0 || IbzIsOne(ref uv.v[1]) != 0))
                {
                    IbzVec2Set(ref uv, 1, 0);
                }
                IbzSumTwoSquares(ref n2, ref uv.v[0], ref uv.v[1]);
                IbzDiv(ref n, ref tmp, ref norm, ref n2);
                QuatAlgElemSet(ref setter, 1, 0, 0, 0, 0);
                IbzCopy((Span<Ibz>)setter.coord.v, ref uv.v[0]);
                IbzNeg(ref setter.coord.v[1], ref uv.v[1]);
                IbzCopy(new Span<Ibz>(ref setter.denom), ref n2);
                QuatAlgMul(new Span<QuatAlgElem>(ref tmp_gen), new Span<QuatAlgElem>(ref tmp_gen), new Span<QuatAlgElem>(ref setter), ref _quatalgPinfty);
                QuatModO0(ref tmp_gen, ref tmp_gen, ref norm);
                QuatAlgNormalize(new Span<QuatAlgElem>(ref tmp_gen));
                int inertfound = QuatIdealCreateO0InertOdd(ref ideal, ref tmp_gen, ref n);
                QuatAlgElemSet(ref split_gen, 1, 1, 0, 0, 0);
                IbzCopy((Span<Ibz>)split_gen.coord.v, ref uv.v[0]);
                IbzCopy(((Span<Ibz>)split_gen.coord.v).Slice(1), ref uv.v[1]);
            }

            private int QuatIdealCreateO0PowTwo(ref QuatIdeal ideal, ref QuatAlgElem gen, ref Ibz norm)
            {
                if (IbzIsOne(ref norm) != 0)
                {
                    IbzSet(ref ideal.norm, 1L, 2);
                    IbzSet(ref ideal.x, 0L, 0);
                    IbzSet(ref ideal.y, 1L, 2);
                }
                else
                {
                    Ibz tmp = default;
                    Ibz s = default;
                    Ibz t = default;
                    Ibz x = default;
                    Ibz y = default;
                    Ibz r = default;
                    Ibz d2 = default;
                    QuatAlgElem tmp_gen = default;
                    QuatAlgElem setter = default;
                    IbzVec4 abcd = default;
                    IbzVec4Init(ref abcd);
                    IbzInit(ref tmp);
                    IbzInit(ref s);
                    IbzInit(ref t);
                    IbzInit(ref x);
                    IbzInit(ref y);
                    IbzInit(ref r);
                    IbzInit(ref d2);
                    QuatAlgElemInit(ref tmp_gen);
                    QuatAlgElemInit(ref setter);
                    QuatAlgElemCopy(new Span<QuatAlgElem>(ref tmp_gen), ref gen);
                    QuatAlgNormalize(new Span<QuatAlgElem>(ref tmp_gen));
                    QuatModO0(ref tmp_gen, ref tmp_gen, ref norm);
                    QuatChangeToO0Basis(ref abcd, ref tmp_gen);
                    if (IbzIsEven(ref abcd.v[2]) == IbzIsEven(ref abcd.v[3]))
                    {
                        if (IbzIsOdd(ref abcd.v[2]) != 0 && IbzIsOdd(ref abcd.v[3]) != 0 && IbzIsEven(ref abcd.v[1]) != IbzIsEven(ref abcd.v[0]))
                        {
                            QuatAlgElemSet(ref setter, 2, 0, 1, 1, 0);
                            QuatAlgMul(new Span<QuatAlgElem>(ref tmp_gen), new Span<QuatAlgElem>(ref setter),
                                new Span<QuatAlgElem>(ref tmp_gen), ref _quatalgPinfty);
                            QuatAlgNormalize(new Span<QuatAlgElem>(ref tmp_gen));
                            QuatModO0(ref tmp_gen, ref tmp_gen, ref norm);
                            QuatChangeToO0Basis(ref abcd, ref tmp_gen);
                        }
                        else
                        {
                            return 0;
                        }
                    }
                    if (IbzIsOdd(ref abcd.v[2]) != 0)
                    {
                        QuatAlgElemSet(ref setter, 1, 0, 1, 0, 0);
                        QuatAlgMul(new Span<QuatAlgElem>(ref tmp_gen), new Span<QuatAlgElem>(ref setter),
                            new Span<QuatAlgElem>(ref tmp_gen), ref _quatalgPinfty);
                        QuatModO0(ref tmp_gen, ref tmp_gen, ref norm);
                        QuatChangeToO0Basis(ref abcd, ref tmp_gen);
                    }
                    IbzMul(ref s, ref abcd.v[2], ref abcd.v[2]);
                    IbzMul(ref d2, ref abcd.v[3], ref abcd.v[3]);
                    IbzAdd(ref s, ref s, ref d2);
                    IbzGcd(ref tmp, ref s, new Span<Ibz>(ref norm));
                    IbzInvmod(ref t, ref s, ref norm);
                    IbzMul(ref x, ref abcd.v[0], ref abcd.v[2]);
                    IbzMul(ref y, ref abcd.v[1], ref abcd.v[3]);
                    IbzAdd(ref x, ref x, ref y);
                    IbzMul(ref y, ref abcd.v[2], ref abcd.v[3]);
                    IbzAdd(ref x, ref x, ref y);
                    IbzMod(ref x, ref x, ref norm);
                    IbzMul(ref x, ref t, ref x);
                    IbzMod(ref x, ref x, ref norm);
                    IbzMul(ref y, ref abcd.v[1], ref abcd.v[2]);
                    IbzMul(ref tmp, ref abcd.v[0], ref abcd.v[3]);
                    IbzSub(ref y, ref y, ref tmp);
                    IbzSub(ref y, ref y, ref d2);
                    IbzMod(ref y, ref y, ref norm);
                    IbzMul(ref y, ref y, ref t);
                    IbzMod(ref y, ref y, ref norm);
                    QuatXynToInertIdeal(ref ideal, ref x, ref y, ref norm);
                }
                return 1;
            }

            private void QuatIdealIntersectO0(ref QuatIdeal intersection, ref QuatIdeal a, ref QuatIdeal b, scoped Span<QuatAlgElem> split_a)
            {
                Ibz x2 = default;
                Ibz y2 = default;
                Ibz x = default;
                Ibz y = default;
                Ibz t = default;
                Ibz r = default;
                Ibz u2 = default;
                Ibz v2 = default;
                IbzVec2 tmp = default;
                IbzVec2 setter = default;
                IbzInit(ref x2);
                IbzInit(ref y2);
                IbzInit(ref x);
                IbzInit(ref y);
                IbzInit(ref t);
                IbzInit(ref r);
                IbzInit(ref u2);
                IbzInit(ref v2);
                IbzVec2Init(ref tmp);
                IbzVec2Init(ref setter);
                if (split_a.IsEmpty)
                {
                    IbzCopy(new Span<Ibz>(ref x), ref b.x);
                    IbzCopy(new Span<Ibz>(ref y), ref b.y);
                }
                else
                {
                    IbzAdd(ref setter.v[0], ref b.x, ref b.x);
                    IbzAdd(ref setter.v[1], ref b.y, ref b.y);
                    IbzAdd(ref setter.v[1], ref setter.v[1], ref _ibzConstOne);
                    IbzCopy((Span<Ibz>)tmp.v, ref split_a[0].coord.v[0]);
                    IbzNeg(ref tmp.v[1], ref split_a[0].coord.v[1]);
                    IbzAdd(ref t, ref b.norm, ref b.norm);
                    IbzVec2GaussianMul(ref tmp, ref tmp, ref tmp);
                    IbzMod(ref tmp.v[0], ref tmp.v[0], ref t);
                    IbzMod(ref tmp.v[1], ref tmp.v[1], ref t);
                    IbzVec2GaussianMul(ref tmp, ref setter, ref tmp);
                    IbzMod(ref tmp.v[0], ref tmp.v[0], ref t);
                    IbzMod(ref tmp.v[1], ref tmp.v[1], ref t);
                    IbzMul(ref u2, ref split_a[0].coord.v[0], ref split_a[0].coord.v[0]);
                    IbzMul(ref v2, ref split_a[0].coord.v[1], ref split_a[0].coord.v[1]);
                    IbzAdd(ref t, ref u2, ref v2);
                    IbzInvmod(ref t, ref t, ref b.norm);
                    IbzDiv2exp(new Span<Ibz>(ref x), ref tmp.v[0], 1U);
                    IbzMul(ref x, ref x, ref t);
                    IbzMod(ref x, ref x, ref b.norm);
                    IbzSub(ref y, ref tmp.v[1], ref u2);
                    IbzSub(ref y, ref y, ref v2);
                    IbzDiv2exp(new Span<Ibz>(ref y), ref y, 1U);
                    IbzMul(ref y, ref y, ref t);
                    IbzMod(ref y, ref y, ref b.norm);
                }
                IbzCopy(new Span<Ibz>(ref x2), ref a.x);
                IbzCopy(new Span<Ibz>(ref y2), ref a.y);
                IbzCrt(ref x, ref x2, ref x, ref a.norm, ref b.norm);
                IbzCrt(ref y, ref y2, ref y, ref a.norm, ref b.norm);
                IbzMul(ref r, ref a.norm, ref b.norm);
                QuatXynToInertIdeal(ref intersection, ref x, ref y, ref r);
            }

            private void QuatIdealMulO0(ref QuatLattice prod, ref QuatIdeal a, ref QuatIdeal b)
            {
                Ibz x1 = default;
                Ibz y1 = default;
                Ibz x2 = default;
                Ibz y2 = default;
                Ibz u = default;
                Ibz v = default;
                Ibz d = default;
                Ibz tmp = default;
                Ibz an2 = default;
                Ibz bn2 = default;
                IbzInit(ref x1);
                IbzInit(ref y1);
                IbzInit(ref x2);
                IbzInit(ref y2);
                IbzInit(ref bn2);
                IbzInit(ref an2);
                IbzInit(ref u);
                IbzInit(ref v);
                IbzInit(ref d);
                IbzInit(ref tmp);
                IbzXgcd(ref d, ref u, ref v, ref a.norm, ref b.norm);
                IbzAdd(ref d, ref a.x, ref a.x);
                IbzMul(ref d, ref v, ref d);
                IbzNeg(ref d, ref d);
                IbzAdd(ref an2, ref a.norm, ref a.norm);
                IbzMod(ref d, ref d, ref an2);
                IbzMul(ref x1, ref d, ref b.norm);
                IbzAdd(ref d, ref b.x, ref b.x);
                IbzMul(ref d, ref u, ref d);
                IbzAdd(ref bn2, ref b.norm, ref b.norm);
                IbzMod(ref d, ref d, ref bn2);
                IbzMul(ref x2, ref d, ref a.norm);
                IbzAdd(ref tmp, ref a.y, ref a.y);
                IbzAdd(ref tmp, ref tmp, ref _ibzConstOne);
                IbzMul(ref d, ref v, ref tmp);
                IbzNeg(ref d, ref d);
                IbzMod(ref d, ref d, ref an2);
                IbzMul(ref y1, ref d, ref b.norm);
                IbzAdd(ref tmp, ref b.y, ref b.y);
                IbzAdd(ref tmp, ref tmp, ref _ibzConstOne);
                IbzMul(ref d, ref u, ref tmp);
                IbzMod(ref d, ref d, ref bn2);
                IbzMul(ref y2, ref d, ref a.norm);
                IbzMul(ref tmp, ref a.norm, ref b.norm);
                IbzSet(ref prod.denom, 2L, 3);
                IbzMat4x4Identity(ref prod.basis);
                IbzAdd(ref prod.basis.m[0][0], ref tmp, ref tmp);
                IbzCopy(((Span<Ibz>)prod.basis.m[1]).Slice(1), ref prod.basis.m[0][0]);
                IbzAdd(ref prod.basis.m[0][2], ref x2, ref x1);
                IbzSub(ref prod.basis.m[1][2], ref y2, ref y1);
                IbzSub(ref prod.basis.m[1][3], ref x2, ref x1);
                IbzAdd(ref prod.basis.m[0][3], ref y2, ref y1);
                IbzNeg(ref prod.basis.m[0][3], ref prod.basis.m[0][3]);
            }

            private void QuatIdealOddInertGen(ref QuatAlgElem gen, ref QuatIdeal ideal)
            {
                QuatAlgElemSet(ref gen, 2, 0, 0, 1, 0);
                IbzAdd(ref gen.coord.v[0], ref ideal.x, ref ideal.x);
                IbzAdd(ref gen.coord.v[1], ref ideal.y, ref ideal.y);
                IbzAdd(ref gen.coord.v[1], ref gen.coord.v[1], ref _ibzConstOne);
            }

            private void QuatIdealProductGramMatrix(ref IbzMat4x4 gram, ref QuatLattice lat)
            {
                Ibz tmp = default;
                Ibz r = default;
                Ibz s = default;
                Ibz t = default;
                Ibz ax2 = default;
                Ibz bx2 = default;
                Ibz nanb = default;
                Ibz ay = default;
                Ibz by = default;
                IbzInit(ref ax2);
                IbzInit(ref bx2);
                IbzInit(ref ay);
                IbzInit(ref by);
                IbzInit(ref tmp);
                IbzInit(ref r);
                IbzInit(ref s);
                IbzInit(ref t);
                IbzInit(ref nanb);
                IbzMat4x4Zero(ref gram);
                IbzSub(ref ax2, ref lat.basis.m[0][2], ref lat.basis.m[1][3]);
                IbzAdd(ref bx2, ref lat.basis.m[0][2], ref lat.basis.m[1][3]);
                IbzDiv2exp(new Span<Ibz>(ref ax2), ref ax2, 1U);
                IbzDiv2exp(new Span<Ibz>(ref bx2), ref bx2, 1U);
                IbzAdd(ref by, ref lat.basis.m[0][3], ref lat.basis.m[1][2]);
                IbzNeg(ref by, ref by);
                IbzSub(ref ay, ref lat.basis.m[1][2], ref lat.basis.m[0][3]);
                IbzDiv2exp(new Span<Ibz>(ref ay), ref ay, 1U);
                IbzDiv2exp(new Span<Ibz>(ref by), ref by, 1U);
                IbzDiv2exp(new Span<Ibz>(ref nanb), ref lat.basis.m[0][0], 1U);
                IbzCopy(((Span<Ibz>)gram.m[1]).Slice(1), ref lat.basis.m[0][0]);
                IbzCopy((Span<Ibz>)gram.m[0], ref gram.m[1][1]);
                IbzAdd(ref tmp, ref ax2, ref bx2);
                IbzMul(ref gram.m[2][2], ref tmp, ref tmp);
                IbzSub(ref tmp, ref ay, ref by);
                IbzMul(ref tmp, ref tmp, ref tmp);
                IbzAdd(ref gram.m[2][2], ref gram.m[2][2], ref tmp);
                IbzAdd(ref gram.m[2][2], ref gram.m[2][2], ref _quatalgPinfty.p);
                IbzDiv(ref gram.m[2][2], ref tmp, ref gram.m[2][2], ref gram.m[0][0]);
                IbzMul(ref r, ref ay, ref by);
                IbzMul(ref s, ref ax2, ref bx2);
                IbzAdd(ref tmp, ref ax2, ref by);
                IbzAdd(ref t, ref bx2, ref ay);
                IbzMul(ref t, ref t, ref tmp);
                IbzSub(ref gram.m[3][3], ref r, ref s);
                IbzDiv(ref gram.m[3][3], ref tmp, ref gram.m[3][3], ref nanb);
                IbzMul2exp(ref gram.m[3][3], ref gram.m[3][3], 1U);
                IbzAdd(ref gram.m[3][3], ref gram.m[3][3], ref gram.m[2][2]);
                IbzAdd(ref gram.m[2][3], ref r, ref s);
                IbzSub(ref gram.m[2][3], ref gram.m[2][3], ref t);
                IbzDiv(ref gram.m[2][3], ref tmp, ref gram.m[2][3], ref nanb);
                IbzAdd(ref gram.m[0][2], ref ax2, ref bx2);
                IbzAdd(ref gram.m[0][3], ref ay, ref by);
                IbzNeg(ref gram.m[0][3], ref gram.m[0][3]);
                IbzSub(ref gram.m[1][2], ref ay, ref by);
                IbzSub(ref gram.m[1][3], ref bx2, ref ax2);
                int norms_bound = IbzGetBound(ref nanb);
                int upper = norms_bound;
                if (IbzBitsize(ref _quatalgPinfty.p) > upper)
                {
                    upper = IbzBitsize(ref _quatalgPinfty.p);
                }
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j <= i; j++)
                    {
                        IbzSetBound(((Span<Ibz>)gram.m[j]).Slice(i), upper + 5);
                        if (i != j)
                        {
                            IbzCopy(((Span<Ibz>)gram.m[i]).Slice(j), ref gram.m[j][i]);
                        }
                    }
                }
            }

            private void QuatIdealShortestEquivalent(scoped Span<QuatAlgElem> gen, scoped Span<QuatAlgElem> equiv, ref QuatIdeal red, ref QuatIdeal ideal)
            {
                IbzVec4 coeffs = default;
                QuatAlgElem elem = default;
                QuatAlgElem tmp = default;
                QuatLattice lat = default;
                QuatIdeal intermediary = default;
                Ibz gcd = default;
                Ibz n = default;
                Ibz d = default;
                Ibz prod = default;
                IbzInit(ref gcd);
                IbzInit(ref n);
                IbzInit(ref d);
                IbzInit(ref prod);
                IbzVec4Init(ref coeffs);
                QuatAlgElemInit(ref elem);
                QuatAlgElemInit(ref tmp);
                QuatLatticeInit(ref lat);
                QuatIdealInit(ref intermediary);
                QuatIdealReduceBasis(ref lat, ref ideal);
                IbzVec4Set(ref coeffs, 1, 0, 0, 0);
                IbzMat4x4Eval(ref elem.coord, ref lat.basis, ref coeffs);
                IbzCopy(new Span<Ibz>(ref elem.denom), ref lat.denom);
                for (int i = 0; i < 2; i++)
                {
                    IbzSetBound(((Span<Ibz>)elem.coord.v).Slice(i), (IbzBitsize(ref _quatalgPinfty.p) / 2 + IbzGetBound(ref ideal.norm)) / 2 + 1);
                }
                for (int i2 = 2; i2 < 4; i2++)
                {
                    int b = (-IbzBitsize(ref _quatalgPinfty.p) / 2 + IbzGetBound(ref ideal.norm)) / 2 + 1;
                    if (b < 1)
                    {
                        b = 1;
                    }
                    IbzSetBound(((Span<Ibz>)elem.coord.v).Slice(i2), b);
                }
                IbzSetBound(new Span<Ibz>(ref elem.denom), 3);
                if (!equiv.IsEmpty)
                {
                    QuatAlgElemCopy(equiv, ref elem);
                }
                QuatAlgNorm(ref n, ref gcd, ref elem, ref _quatalgPinfty);
                IbzDiv(ref n, ref gcd, ref n, ref ideal.norm);
                IbzSetBound(new Span<Ibz>(ref n), IbzBitsize(ref _quatalgPinfty.p) + 1);
                IbzGcd(ref gcd, ref n, new Span<Ibz>(ref ideal.norm));
                IbzCopy(new Span<Ibz>(ref tmp.denom), ref lat.denom);
                QuatAlgConj(new Span<QuatAlgElem>(ref elem), new Span<QuatAlgElem>(ref elem));
                if (IbzIsOne(ref gcd) == 0)
                {
                    IbzMul(ref prod, ref n, ref ideal.norm);
                    QuatIdealSmallEquivalentCoprimeEnumeration(new Span<QuatAlgElem>(ref tmp), ref intermediary, ref lat, ref ideal.norm,
                        new Span<Ibz>(ref prod), new Span<int>(ref _defaultDomain));
                    QuatAlgMul(new Span<QuatAlgElem>(ref elem), new Span<QuatAlgElem>(ref tmp), new Span<QuatAlgElem>(ref elem), ref _quatalgPinfty);
                    IbzMul(ref elem.denom, ref elem.denom, ref ideal.norm);
                    QuatAlgNormalize(new Span<QuatAlgElem>(ref elem));
                    QuatModO0(ref elem, ref elem, ref n);
                }
                QuatIdealCreateO0Inert(ref red, ref elem, ref n);
                if (!gen.IsEmpty)
                {
                    QuatAlgElemCopy(gen, ref elem);
                }
                IbzMul2exp(ref d, ref red.x, 1U);
                if (IbzCmp(new Span<Ibz>(ref d), ref red.norm) > 0)
                {
                    IbzSub(ref red.x, ref red.norm, ref red.x);
                    IbzSub(ref red.y, ref red.norm, ref red.y);
                    IbzSub(ref red.y, ref red.y, ref _ibzConstOne);
                    QuatAlgElemSet(ref elem, 1, 0, 1, 0, 0);
                    if (!equiv.IsEmpty)
                    {
                        QuatAlgMul(equiv, new Span<QuatAlgElem>(ref elem), equiv, ref _quatalgPinfty);
                    }
                    if (!gen.IsEmpty)
                    {
                        QuatAlgMul(gen, gen, new Span<QuatAlgElem>(ref elem), ref _quatalgPinfty);
                    }
                }
            }

            private int QuatIdealSmallEquivalentCoprime(scoped Span<QuatAlgElem> gen, ref QuatIdeal equiv, ref QuatIdeal ideal,
                ref Ibz coprime_to, scoped Span<int> prng_domain)
            {
                int found = 0;
                Ibz n = default;
                Ibz d = default;
                Ibz @in = default;
                QuatLattice red = default;
                QuatAlgElem elem = default;
                QuatLatticeInit(ref red);
                QuatAlgElemInit(ref elem);
                IbzInit(ref n);
                IbzInit(ref @in);
                IbzInit(ref d);
                QuatToLattice(ref red, ref ideal);
                QuatIdealReduceBasis(ref red, ref ideal);
                IbzCopy(new Span<Ibz>(ref @in), ref ideal.norm);
                IbzVec4CopyIbz(ref elem.coord, ref red.basis.m[0][3], ref red.basis.m[1][3], ref red.basis.m[2][3], ref red.basis.m[3][3]);
                IbzCopy(new Span<Ibz>(ref elem.denom), ref red.denom);
                QuatAlgNorm(ref n, ref d, ref elem, ref _quatalgPinfty);
                IbzDiv(ref n, ref d, ref n, ref ideal.norm);
                found = QuatIdealSmallEquivalentCoprimeEnumeration(gen, ref equiv, ref red, ref ideal.norm, new Span<Ibz>(ref coprime_to), prng_domain);
                if (!gen.IsEmpty)
                {
                    QuatAlgNormalize(gen);
                    for (int j = 0; j < 4; j++)
                    {
                        IbzSetBound(((Span<Ibz>)gen[0].coord.v).Slice(j), (IbzGetBound(ref @in) + IbzGetBound(ref equiv.norm)) / 2 + 1);
                    }
                    IbzSetBound(new Span<Ibz>(ref gen[0].denom), 3);
                }
                return found;
            }

            private int QuatIdealSmallEquivalentCoprimeEnumeration(scoped Span<QuatAlgElem> gen, ref QuatIdeal equiv,
                ref QuatLattice ideal, ref Ibz ideal_norm, scoped Span<Ibz> coprime_to, scoped Span<int> prng_domain)
            {
                int ret = 1;
                int found = 0;
                int prime = coprime_to.IsEmpty || IbzIsZero(coprime_to) != 0 ? 1 : 0;
                int add_check = coprime_to.IsEmpty || IbzCmp(coprime_to, ref _ibzConstTwo) != 0 ? 1 : 0;
                Ibz n = default;
                Ibz d = default;
                Ibz gcd = default;
                IbzVec4 coeffs = default;
                QuatAlgElem elem = default;
                QuatAlgElemInit(ref elem);
                IbzInit(ref n);
                IbzInit(ref d);
                IbzInit(ref gcd);
                IbzVec4Init(ref coeffs);
                IbzCopy(new Span<Ibz>(ref elem.denom), ref ideal.denom);
                while (found == 0)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        ret = ret != 0 && IbzRandIntervalMinmMWithDomain(ref coeffs.v[i], 15, prng_domain) != 0 ? 1 : 0;
                        if (ret == 0)
                        {
                            return found;
                        }
                    }
                    if (IbzVec4IsZero(ref coeffs) != 0)
                    {
                        continue;
                    }
                    IbzVec4Content(ref n, ref coeffs);
                    IbzVec4ScalarDiv(ref coeffs, ref n, ref coeffs);
                    IbzMat4x4Eval(ref elem.coord, ref ideal.basis, ref coeffs);
                    int bound = (int)(Math.Log2((double)15) + (double)1);
                    IbzSetBound((Span<Ibz>)elem.coord.v, (IbzGetBound(ref ideal_norm) + bound * 2 + IbzBitsize(ref _quatalgPinfty.p)) / 2);
                    IbzSetBound(((Span<Ibz>)elem.coord.v).Slice(1), (IbzGetBound(ref ideal_norm) + bound * 2 + IbzBitsize(ref _quatalgPinfty.p)) / 2);
                    IbzSetBound(((Span<Ibz>)elem.coord.v).Slice(2), (IbzGetBound(ref ideal_norm) + bound * 2) / 2);
                    IbzSetBound(((Span<Ibz>)elem.coord.v).Slice(3), (IbzGetBound(ref ideal_norm) + bound * 2) / 2);
                    QuatAlgNorm(ref n, ref d, ref elem, ref _quatalgPinfty);
                    IbzDiv(ref n, ref d, ref n, ref ideal_norm);
                    found = IbzIsOdd(ref n);
                    if (found != 0 && add_check != 0)
                    {
                        if (prime != 0)
                        {
                            found = IbzProbabPrime(ref n, 64);
                        }
                        else
                        {
                            IbzGcd(ref gcd, ref n, coprime_to);
                            found = IbzIsOne(ref gcd);
                        }
                    }
                    if (found != 0)
                    {
                        IbzSetBound(new Span<Ibz>(ref n), bound * 2 + IbzBitsize(ref _quatalgPinfty.p) + 2);
                        if (!gen.IsEmpty)
                        {
                            QuatAlgElemCopy(gen, ref elem);
                        }
                        QuatAlgConj(new Span<QuatAlgElem>(ref elem), new Span<QuatAlgElem>(ref elem));
                        QuatIdealCreateO0Odd(ref equiv, ref elem, ref elem, ref n);
                        if (!gen.IsEmpty)
                        {
                            QuatAlgMul(gen, new Span<QuatAlgElem>(ref elem), gen, ref _quatalgPinfty);
                            QuatAlgNorm(ref n, ref d, ref elem, ref _quatalgPinfty);
                            IbzVec4ScalarDiv(ref gen[0].coord, ref n, ref gen[0].coord);
                        }
                    }
                }
                return found;
            }

            private int QuatRandomIdealO0GivenArbitraryOddNorm(ref QuatIdeal ideal, ref QuatAlgElem split_gen, ref Ibz norm,
                ref QuatAlgElem shift_gen, scoped Span<int> prng_domain)
            {
                Ibz n_temp = default;
                Ibz norm_d = default;
                Ibz disc = default;
                QuatAlgElem gen = default;
                QuatAlgElem gen_rerand = default;
                int found = 0;
                IbzInit(ref n_temp);
                IbzInit(ref norm_d);
                IbzInit(ref disc);
                QuatAlgElemInit(ref gen);
                QuatAlgElemInit(ref gen_rerand);
                IbzSet(ref gen.denom, 1L, 2);
                IbzSet(ref gen_rerand.denom, 1L, 2);
                IbzMul(ref n_temp, ref _quatPrimeCofactor, ref norm);
                found = QuatRepresentInteger(ref gen, ref n_temp, prng_domain);
                found = found != 0 && (QuatAlgElemIsZero(ref gen) == 0) ? 1 : 0;
                if (found == 0)
                {
                    return 0;
                }
                found = 0;
                while (found == 0)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        if (IbzRandIntervalWithDomain(ref gen_rerand.coord.v[i], ref _ibzConstOne, ref norm, prng_domain) == 0)
                        {
                            return 0;
                        }
                    }
                    QuatAlgNorm(ref n_temp, ref norm_d, ref gen_rerand, ref _quatalgPinfty);
                    IbzGcd(ref disc, ref n_temp, new Span<Ibz>(ref norm));
                    found = IbzIsOne(ref disc);
                    found = found != 0 && (QuatAlgElemIsZero(ref gen_rerand) == 0) ? 1 : 0;
                }
                QuatAlgMul(new Span<QuatAlgElem>(ref gen), new Span<QuatAlgElem>(ref gen), new Span<QuatAlgElem>(ref gen_rerand), ref _quatalgPinfty);
                QuatModO0(ref gen, ref gen, ref norm);
                QuatAlgElemCopy(new Span<QuatAlgElem>(ref gen_rerand), ref shift_gen);
                QuatModO0(ref gen_rerand, ref gen_rerand, ref norm);
                QuatAlgMul(new Span<QuatAlgElem>(ref gen), new Span<QuatAlgElem>(ref gen), new Span<QuatAlgElem>(ref gen_rerand), ref _quatalgPinfty);
                QuatModO0(ref gen, ref gen, ref norm);
                QuatIdealCreateO0Odd(ref ideal, ref split_gen, ref gen, ref norm);
                return found;
            }

            private int QuatRandomIdealO0GivenPrimeNorm(ref QuatIdeal ideal, ref Ibz norm, scoped Span<int> prng_domain)
            {
                Ibz x = default;
                Ibz y = default;
                Ibz tmp = default;
                Ibz n2 = default;
                Ibz n4 = default;
                Ibz nm1 = default;
                Ibz r4 = default;
                Ibz rp = default;
                int bit = default;
                int found = 0;
                int ret = 1;
                IbzInit(ref x);
                IbzInit(ref y);
                IbzInit(ref tmp);
                IbzInit(ref n2);
                IbzInit(ref n4);
                IbzInit(ref r4);
                IbzInit(ref rp);
                IbzInit(ref nm1);
                IbzAdd(ref n2, ref norm, ref norm);
                IbzAdd(ref n4, ref n2, ref n2);
                IbzSub(ref nm1, ref norm, ref _ibzConstOne);
                while (found == 0)
                {
                    ret = ret != 0 && IbzRandIntervalWithDomain(ref x, ref _ibzConstZero, ref nm1, prng_domain) != 0 ? 1 : 0;
                    if (ret == 0)
                    {
                        return ret;
                    }
                    IbzAdd(ref x, ref x, ref x);
                    IbzMul(ref tmp, ref x, ref x);
                    IbzMod(ref tmp, ref tmp, ref n4);
                    IbzAdd(ref tmp, ref _quatalgPinfty.p, ref tmp);
                    IbzNeg(ref tmp, ref tmp);
                    IbzMod(ref tmp, ref tmp, ref n4);
                    IbzMod(ref rp, ref tmp, ref norm);
                    found = IbzLegendre(ref rp, ref norm) == 1 && (IbzGet(ref tmp) & 3) < 2 ? 1 : 0;
                }
                IbzSqrtModP(ref rp, ref rp, ref norm);
                IbzSet(ref r4, (long)(IbzGet(ref tmp) & 1), 2);
                IbzSet(ref y, 4L, 4);
                IbzCrt(ref y, ref r4, ref rp, ref y, ref norm);
                ret = ret != 0 && IbzRandIntervalWithDomain(ref r4, ref _ibzConstZero, ref _ibzConstOne, prng_domain) != 0 ? 1 : 0;
                if (ret == 0)
                {
                    return ret;
                }
                bit = IbzGet(ref r4) & 1;
                if ((bit & 1) != 0)
                {
                    IbzNeg(ref y, ref y);
                }
                IbzMod(ref y, ref y, ref n2);
                IbzSub(ref y, ref y, ref _ibzConstOne);
                IbzDiv2exp(new Span<Ibz>(ref y), ref y, 1U);
                IbzDiv2exp(new Span<Ibz>(ref x), ref x, 1U);
                QuatXynToInertIdeal(ref ideal, ref x, ref y, ref norm);
                return ret;
            }

            private void QuatToLattice(ref QuatLattice lattice, ref QuatIdeal ideal)
            {
                QuatLatticeO0Set(ref lattice);
                IbzMul2exp(ref lattice.basis.m[0][0], ref ideal.norm, 1U);
                IbzSetBound((Span<Ibz>)lattice.basis.m[0], IbzGetBound(ref ideal.norm) + 1);
                IbzCopy(((Span<Ibz>)lattice.basis.m[1]).Slice(1), ref lattice.basis.m[0][0]);
                IbzSet(ref lattice.basis.m[2][2], 1L, 2);
                IbzSet(ref lattice.basis.m[2][2], 1L, 2);
                IbzMul2exp(ref lattice.basis.m[0][2], ref ideal.x, 1U);
                IbzMul2exp(ref lattice.basis.m[1][2], ref ideal.y, 1U);
                IbzSetBound(((Span<Ibz>)lattice.basis.m[0]).Slice(2), IbzGetBound(ref ideal.norm) + 1);
                IbzSetBound(((Span<Ibz>)lattice.basis.m[1]).Slice(2), IbzGetBound(ref ideal.norm) + 1);
                IbzAdd(ref lattice.basis.m[1][2], ref lattice.basis.m[1][2], ref _ibzConstOne);
                IbzCopy(((Span<Ibz>)lattice.basis.m[1]).Slice(3), ref lattice.basis.m[0][2]);
                IbzSub(ref lattice.basis.m[0][3], ref lattice.basis.m[0][0], ref lattice.basis.m[1][2]);
                IbzSetBound(((Span<Ibz>)lattice.basis.m[0]).Slice(3), IbzGetBound(ref ideal.norm) + 1);
            }

            private void QuatXynToInertIdeal(ref QuatIdeal ideal, ref Ibz x, ref Ibz y, ref Ibz n)
            {
                IbzCopy(new Span<Ibz>(ref ideal.norm), ref n);
                IbzCopy(new Span<Ibz>(ref ideal.x), ref x);
                IbzCopy(new Span<Ibz>(ref ideal.y), ref y);
                IbzSetBound(new Span<Ibz>(ref ideal.x), IbzGetBound(ref ideal.norm));
                IbzSetBound(new Span<Ibz>(ref ideal.y), IbzGetBound(ref ideal.norm));
            }
        }
    }
}
