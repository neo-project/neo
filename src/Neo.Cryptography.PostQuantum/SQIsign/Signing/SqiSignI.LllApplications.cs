// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.LllApplications.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/lll_applications.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void QuatIdealReduceBasis(ref QuatLattice reduced, ref QuatIdeal ideal)
            {
                QuatLattice ipt = default;
                QuatLatticeInit(ref ipt);
                QuatToLattice(ref ipt, ref ideal);
                int bound = IbzGetBound(ref ideal.norm) + 2;
                QuatLllReduceO0Ideal(ref reduced, ref ipt, ref _quatalgPinfty, bound);
                IbzSet(ref reduced.denom, 2L, 3);
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        int b = 1 + ((i < 2 ? 1 : 0) * IbzBitsize(ref _quatalgPinfty.p) + IbzGetBound(ref ideal.norm)) / 2;
                        IbzSetBoundCt(ref reduced.basis.m[i][j], b);
                    }
                }
                for (int j2 = 0; j2 < 2; j2++)
                {
                    int b2 = 1 + (IbzBitsize(ref _quatalgPinfty.p) / 2 + IbzGetBound(ref ideal.norm)) / 2 + 1;
                    IbzSetBoundCt(ref reduced.basis.m[j2][0], b2);
                }
                for (int j3 = 2; j3 < 4; j3++)
                {
                    int b3 = 1 + (-IbzBitsize(ref _quatalgPinfty.p) / 2 + IbzGetBound(ref ideal.norm)) + 1;
                    if (b3 < 1)
                    {
                        b3 = 1;
                    }
                    IbzSetBoundCt(ref reduced.basis.m[j3][0], b3);
                }
            }

            private int QuatLatticeBoundParallelogram(ref IbzVec4 box, ref IbzMat4x4 U, ref QuatLattice lat, ref Ibz radius)
            {
                QuatLattice reduced = default;
                IbzMat4x4 Ainv = default;
                Span<Ibz> gram_diag = stackalloc Ibz[4];
                gram_diag.Clear();
                Ibz num = default;
                Ibz den = default;
                Ibz rem = default;
                QuatLatticeInit(ref reduced);
                IbzMat4x4Init(ref Ainv);
                for (int i = 0; i < 4; i++)
                {
                    IbzInit(ref gram_diag[i]);
                }
                IbzInit(ref num);
                IbzInit(ref den);
                IbzInit(ref rem);
                QuatLllDualReduceIdeal(ref reduced, gram_diag, ref Ainv, ref lat, ref _quatalgPinfty);
                for (int i2 = 0; i2 < 4; i2++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzCopy(((Span<Ibz>)U.m[i2]).Slice(j), ref Ainv.m[j][i2]);
                    }
                }
                IbzMul(ref den, ref lat.basis.m[0][0], ref _quatalgPinfty.p);
                int trivial = 1;
                for (int i3 = 0; i3 < 4; i3++)
                {
                    IbzMul(ref num, ref gram_diag[i3], ref radius);
                    IbzDiv(ref num, ref rem, ref num, ref den);
                    IbzSqrtFloor(ref box.v[i3], ref num);
                    trivial &= IbzIsZero(((Span<Ibz>)box.v).Slice(i3));
                }
                for (int i4 = 0; i4 < 4; i4++)
                {
                    for (int j2 = 0; j2 < 4; j2++)
                    {
                        IbzSetBound(((Span<Ibz>)U.m[i4]).Slice(j2), IbzBitsize(ref U.m[i4][j2]) + 1);
                    }
                }
                for (int i5 = 0; i5 < 4; i5++)
                {
                    IbzSetBound(((Span<Ibz>)box.v).Slice(i5), IbzBitsize(ref box.v[i5]) + 1);
                }
                return (trivial == 0) ? 1 : 0;
            }
        }
    }
}
