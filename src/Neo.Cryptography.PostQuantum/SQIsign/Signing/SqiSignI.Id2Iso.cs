// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Id2Iso.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/id2iso/ref/lvlx/dim2id2iso.c
// src/id2iso/ref/lvlx/id2iso.c

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private int Dim2id2isoArbitraryIsogenyEvaluation(ref EcBasis basis, ref EcCurve codomain, ref QuatIdeal ideal)
            {
                int ret = default;
                QuatAlgElem beta1 = default;
                Ibz d1 = default;
                QuatAlgElemInit(ref beta1);
                IbzInit(ref d1);
                ret = Dim2id2isoIdealToIsogenyQlapoty(ref beta1, ref d1, ref codomain, ref basis, ref ideal);
                return ret;
            }

            private int Dim2id2isoIdealToIsogenyQlapoty(ref QuatAlgElem beta1, ref Ibz d1, ref EcCurve codomain, ref EcBasis basis, ref QuatIdeal ideal)
            {
                QuatAlgElem theta = default;
                QuatAlgElem apply_to_basis = default;
                Ibz d1_inv = default;
                Ibz two_e = default;
                EcBasis basis_temp = default;
                ThetaKernelCouplePoints ker = default;
                ThetaCoupleCurve E0E0 = default;
                ThetaCoupleCurve theta_codomain = default;
                IbzInit(ref two_e);
                QuatAlgElemInit(ref theta);
                IbzInit(ref d1_inv);
                QuatAlgElemInit(ref apply_to_basis);
                int ret = default;
                int used_torsion = 322;
                ret = QuatQlapoty(ref beta1, ref d1, ref theta, ref ideal);
                if (ret == 0)
                {
                    throw new CryptographicException("SQIsign computation failed.");
                }
                if (ret != 0)
                {
                    IbzMul2exp(ref two_e, ref _ibzConstOne, 324U);
                    int invertible = IbzInvmod(ref d1_inv, ref d1, ref two_e);
                    QuatAlgElemScalarMul(ref apply_to_basis, ref d1_inv, ref theta);
                    EcCopyBasis(ref basis_temp, ref _curveWithEndomorphisms.basis_even);
                    Id2isoEndomorphismApplicationEvenBasis(ref basis_temp, ref _curveWithEndomorphisms.curve, ref apply_to_basis, 324, false);
                    ThetaCopyBasesToKernel(ref ker, ref basis_temp, ref _curveWithEndomorphisms.basis_even);
                    EcCopyCurve(ref E0E0.E1, ref _curveWithEndomorphisms.curve);
                    EcCopyCurve(ref E0E0.E2, ref _curveWithEndomorphisms.curve);
                    EcCopyBasis(ref basis_temp, ref _curveWithEndomorphisms.basis_even);
                    {
                        QuatAlgElemScalarMul(ref apply_to_basis, ref d1_inv, ref beta1);
                        Id2isoEndomorphismApplicationEvenBasis(ref basis_temp, ref _curveWithEndomorphisms.curve, ref apply_to_basis, 324, true);
                    }
                    Span<ThetaCouplePoint> push = stackalloc ThetaCouplePoint[3];
                    push.Clear();
                    EcCopyPoint(ref push[0].P1, ref basis_temp.P);
                    EcCopyPoint(ref push[1].P1, ref basis_temp.Q);
                    EcCopyPoint(ref push[2].P1, ref basis_temp.PmQ);
                    EcPointInit(ref push[0].P2);
                    EcPointInit(ref push[1].P2);
                    EcPointInit(ref push[2].P2);
                    ret = ThetaChainComputeAndEvalE2((ushort)used_torsion, ref E0E0, ref ker, ref theta_codomain, push,
                        (byte)((ulong)push.Length * (ulong)Unsafe.SizeOf<ThetaCouplePoint>() / (ulong)Unsafe.SizeOf<ThetaCouplePoint>()));
                    if (ret == 0)
                    {
                        return ret;
                    }
                    EcCopyPoint(ref basis.P, ref push[0].P2);
                    EcCopyPoint(ref basis.Q, ref push[1].P2);
                    EcCopyPoint(ref basis.PmQ, ref push[2].P2);
                    EcCopyCurve(ref codomain, ref theta_codomain.E2);
                }
                return ret;
            }

            private void Id2isoInternalChangeOfBasisMatrixTateImpl(ref IbzMat2x2 mat, ref EcBasis B1, ref EcBasis B2, ref EcCurve E, int f, bool invert)
            {
                Span<ulong> x1 = stackalloc ulong[6];
                x1.Clear();
                Span<ulong> x2 = stackalloc ulong[6];
                x2.Clear();
                Span<ulong> x3 = stackalloc ulong[6];
                x3.Clear();
                Span<ulong> x4 = stackalloc ulong[6];
                x4.Clear();
                if (invert)
                {
                    PairingDlog2Tate(x1, x2, x3, x4, ref B1, ref B2, ref E, f);
                }
                else
                {
                    PairingDlog2Tate(x1, x2, x3, x4, ref B2, ref B1, ref E, f);
                }
                IbzCopyDigits(ref mat.m[0][0], x1, 6);
                IbzCopyDigits(ref mat.m[1][0], x2, 6);
                IbzCopyDigits(ref mat.m[0][1], x3, 6);
                IbzCopyDigits(ref mat.m[1][1], x4, 6);
                if (invert)
                {
                    IbzInvmat(ref mat.m[0][0], ref mat.m[1][0], ref mat.m[0][1], ref mat.m[1][1], f);
                }
            }

            private void Id2isoChangeOfBasisMatrixTate(ref IbzMat2x2 mat, ref EcBasis B1, ref EcBasis B2, ref EcCurve E, int f)
            {
                Id2isoInternalChangeOfBasisMatrixTateImpl(ref mat, ref B1, ref B2, ref E, f, false);
            }

            private void Id2isoChangeOfBasisMatrixTateInvert(ref IbzMat2x2 mat, ref EcBasis B1, ref EcBasis B2, ref EcCurve E, int f)
            {
                Id2isoInternalChangeOfBasisMatrixTateImpl(ref mat, ref B1, ref B2, ref E, f, true);
            }

            private void Id2isoEndomorphismApplicationEvenBasis(ref EcBasis bas, ref EcCurve E, ref QuatAlgElem theta, int f, bool last_point)
            {
                Ibz tmp = default;
                Ibz two_e = default;
                IbzInit(ref tmp);
                IbzVec4 coeffs = default;
                IbzVec4Init(ref coeffs);
                IbzMat2x2 mat = default;
                IbzMat2x2Init(ref mat);
                IbzInit(ref two_e);
                Ibz content = default;
                IbzInit(ref content);
                IbzMul2exp(ref two_e, ref _ibzConstOne, (uint)f);
                QuatAlgMakePrimitive(ref coeffs, ref content, ref theta, ref _maxordO0);
                for (int i = 0; i < 4; i++)
                {
                    IbzMod(ref coeffs.v[i], ref coeffs.v[i], ref two_e);
                }
                IbzMod(ref content, ref content, ref two_e);
                IbzSet(ref mat.m[0][0], 0L, 0);
                IbzSet(ref mat.m[0][1], 0L, 0);
                IbzSet(ref mat.m[1][0], 0L, 0);
                IbzSet(ref mat.m[1][1], 0L, 0);
                for (byte i2 = (byte)0; (int)i2 < 2; ++i2)
                {
                    IbzAdd(ref mat.m[i2][i2], ref mat.m[i2][i2], ref coeffs.v[0]);
                    for (byte j = (byte)0; (int)j < 2; ++j)
                    {
                        IbzMul(ref tmp, ref _curveWithEndomorphisms.action_gen2.m[i2][j], ref coeffs.v[1]);
                        IbzAdd(ref mat.m[i2][j], ref mat.m[i2][j], ref tmp);
                        IbzMod(ref mat.m[i2][j], ref mat.m[i2][j], ref two_e);
                        IbzMul(ref tmp, ref _curveWithEndomorphisms.action_gen3.m[i2][j], ref coeffs.v[2]);
                        IbzAdd(ref mat.m[i2][j], ref mat.m[i2][j], ref tmp);
                        IbzMod(ref mat.m[i2][j], ref mat.m[i2][j], ref two_e);
                        IbzMul(ref tmp, ref _curveWithEndomorphisms.action_gen4.m[i2][j], ref coeffs.v[3]);
                        IbzAdd(ref mat.m[i2][j], ref mat.m[i2][j], ref tmp);
                        IbzMod(ref mat.m[i2][j], ref mat.m[i2][j], ref two_e);
                        IbzMul(ref mat.m[i2][j], ref mat.m[i2][j], ref content);
                        IbzMod(ref mat.m[i2][j], ref mat.m[i2][j], ref two_e);
                    }
                }
                Id2isoMatrixApplicationEvenBasis(ref bas, ref E, ref mat, f, last_point);
            }

            private void Id2isoKernelDlogsToIdealEven(ref QuatIdeal ideal, ref QuatAlgElem split, ref IbzVec2 vec2, int f)
            {
                Ibz two_pow = default;
                IbzInit(ref two_pow);
                IbzVec2 vec = default;
                IbzVec2Init(ref vec);
                if (f == 128)
                {
                    IbzCopy(new Span<Ibz>(ref two_pow), ref _twoToChallengeBits);
                }
                else
                {
                    IbzMul2exp(ref two_pow, ref _ibzConstOne, (uint)f);
                }
                {
                    IbzMat2x2 mat = default;
                    IbzMat2x2Init(ref mat);
                    IbzCopy((Span<Ibz>)mat.m[0], ref vec2.v[0]);
                    IbzCopy((Span<Ibz>)mat.m[1], ref vec2.v[1]);
                    IbzMat2x2Eval(ref vec, ref _curveWithEndomorphisms.action_j, ref vec2);
                    IbzCopy(((Span<Ibz>)mat.m[0]).Slice(1), ref vec.v[0]);
                    IbzCopy(((Span<Ibz>)mat.m[1]).Slice(1), ref vec.v[1]);
                    IbzMat2x2Eval(ref vec, ref _curveWithEndomorphisms.action_gen4, ref vec2);
                    IbzAdd(ref mat.m[0][1], ref mat.m[0][1], ref vec.v[0]);
                    IbzAdd(ref mat.m[1][1], ref mat.m[1][1], ref vec.v[1]);
                    IbzMod(ref mat.m[0][1], ref mat.m[0][1], ref two_pow);
                    IbzMod(ref mat.m[1][1], ref mat.m[1][1], ref two_pow);
                    IbzMat2x2 inv = default;
                    IbzMat2x2Init(ref inv);
                    {
                        int inv_ok = IbzMat2x2InvMod(ref inv, ref mat, ref two_pow);
                    }
                    IbzMat2x2Eval(ref vec, ref _curveWithEndomorphisms.action_i, ref vec2);
                    IbzMat2x2Eval(ref vec, ref inv, ref vec);
                    IbzMod(ref vec.v[0], ref vec.v[0], ref two_pow);
                    IbzMod(ref vec.v[1], ref vec.v[1], ref two_pow);
                }
                Ibz n = default;
                IbzVec4 content = default;
                QuatAlgElem gen = default;
                QuatAlgElem split_test = default;
                QuatAlgElemInit(ref gen);
                QuatAlgElemInit(ref split_test);
                IbzInit(ref n);
                IbzVec4Init(ref content);
                IbzSet(ref gen.denom, 2L, 3);
                IbzAdd(ref gen.coord.v[0], ref vec.v[0], ref vec.v[0]);
                IbzSet(ref gen.coord.v[1], (long)(-2), 3);
                IbzAdd(ref gen.coord.v[2], ref vec.v[1], ref vec.v[1]);
                IbzCopy(((Span<Ibz>)gen.coord.v).Slice(3), ref vec.v[1]);
                IbzAdd(ref gen.coord.v[0], ref gen.coord.v[0], ref vec.v[1]);
                IbzSetBound((Span<Ibz>)gen.coord.v, f + 10);
                IbzSetBound(((Span<Ibz>)gen.coord.v).Slice(1), f + 10);
                IbzSetBound(((Span<Ibz>)gen.coord.v).Slice(2), f + 10);
                IbzSetBound(((Span<Ibz>)gen.coord.v).Slice(3), f + 10);
                QuatAlgElemSet(ref split_test, 1, 1, 1, 0, 0);
                QuatAlgMul(new Span<QuatAlgElem>(ref split_test), new Span<QuatAlgElem>(ref gen), new Span<QuatAlgElem>(ref split_test),
                    ref _quatalgPinfty);
                QuatAlgMakePrimitive(ref content, ref n, ref split_test, ref _maxordO0);
                if (IbzIsOdd(ref n) == 0)
                {
                    IbzVec4ScalarDiv(ref split_test.coord, ref n, ref split_test.coord);
                    QuatAlgElemCopy(new Span<QuatAlgElem>(ref gen), ref split_test);
                    QuatAlgElemSet(ref split, 1, 1, -1, 0, 0);
                    IbzMul2exp(ref two_pow, ref _ibzConstOne, (uint)(f - 1));
                }
                else
                {
                    QuatAlgElemSet(ref split, 1, 1, 0, 0, 0);
                }
                int even_creation = QuatIdealCreateO0PowTwo(ref ideal, ref gen, ref two_pow);
            }

            private int Id2isoMatrixApplicationEvenBasis(ref EcBasis bas, ref EcCurve E, ref IbzMat2x2 mat, int f, bool last_point)
            {
                Span<Buffer6<ulong>> scalars = stackalloc Buffer6<ulong>[2];
                scalars.Clear();
                Ibz tmp = default;
                Ibz pow_two = default;
                IbzInit(ref tmp);
                IbzInit(ref pow_two);
                IbzMul2exp(ref pow_two, ref _ibzConstOne, (uint)f);
                EcBasis tmp_bas = default;
                EcCopyBasis(ref tmp_bas, ref bas);
                IbzMod(ref mat.m[0][0], ref mat.m[0][0], ref pow_two);
                IbzMod(ref mat.m[0][1], ref mat.m[0][1], ref pow_two);
                IbzMod(ref mat.m[1][0], ref mat.m[1][0], ref pow_two);
                IbzMod(ref mat.m[1][1], ref mat.m[1][1], ref pow_two);
                {
                    MemoryMarshal.AsBytes((Span<ulong>)scalars[0]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                    IbzToDigits((Span<ulong>)scalars[0], ref mat.m[0][0]);
                }
                {
                    MemoryMarshal.AsBytes((Span<ulong>)scalars[1]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                    IbzToDigits((Span<ulong>)scalars[1], ref mat.m[1][0]);
                }
                EcBiscalarMul(ref bas.P, (Span<ulong>)scalars[0], (Span<ulong>)scalars[1], f, ref tmp_bas, ref E);
                {
                    MemoryMarshal.AsBytes((Span<ulong>)scalars[0]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                    IbzToDigits((Span<ulong>)scalars[0], ref mat.m[0][1]);
                }
                {
                    MemoryMarshal.AsBytes((Span<ulong>)scalars[1]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                    IbzToDigits((Span<ulong>)scalars[1], ref mat.m[1][1]);
                }
                EcBiscalarMul(ref bas.Q, (Span<ulong>)scalars[0], (Span<ulong>)scalars[1], f, ref tmp_bas, ref E);
                if (last_point)
                {
                    IbzSub(ref tmp, ref mat.m[0][0], ref mat.m[0][1]);
                    IbzMod(ref tmp, ref tmp, ref pow_two);
                    {
                        MemoryMarshal.AsBytes((Span<ulong>)scalars[0]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                        IbzToDigits((Span<ulong>)scalars[0], ref tmp);
                    }
                    IbzSub(ref tmp, ref mat.m[1][0], ref mat.m[1][1]);
                    IbzMod(ref tmp, ref tmp, ref pow_two);
                    {
                        MemoryMarshal.AsBytes((Span<ulong>)scalars[1]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                        IbzToDigits((Span<ulong>)scalars[1], ref tmp);
                    }
                    EcBiscalarMul(ref bas.PmQ, (Span<ulong>)scalars[0], (Span<ulong>)scalars[1], f, ref tmp_bas, ref E);
                }
                return 1;
            }
        }
    }
}
