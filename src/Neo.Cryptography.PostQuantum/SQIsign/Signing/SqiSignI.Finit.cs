// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Finit.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/finit.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void IbzMat2x2Init(ref IbzMat2x2 mat)
            {
                for (int i = 0; i < 2; i++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        IbzInit(ref mat.m[i][j]);
                    }
                }
            }

            private void IbzMat4x4Init(ref IbzMat4x4 mat)
            {
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzInit(ref mat.m[i][j]);
                    }
                }
            }

            private void IbzVec2Init(ref IbzVec2 vec)
            {
                IbzInit(ref vec.v[0]);
                IbzInit(ref vec.v[1]);
            }

            private void IbzVec4Init(ref IbzVec4 vec)
            {
                for (int i = 0; i < 4; i++)
                {
                    IbzInit(ref vec.v[i]);
                }
            }

            private void QuatAlgElemInit(ref QuatAlgElem elem)
            {
                IbzVec4Init(ref elem.coord);
                IbzInit(ref elem.denom);
                IbzSet(ref elem.denom, 1L, 2);
            }

            private void QuatIdealInit(ref QuatIdeal ideal)
            {
                IbzInit(ref ideal.x);
                IbzInit(ref ideal.y);
                IbzInit(ref ideal.norm);
            }

            private void QuatLatticeInit(ref QuatLattice lat)
            {
                IbzMat4x4Init(ref lat.basis);
                IbzInit(ref lat.denom);
                IbzSet(ref lat.denom, 1L, 2);
            }
        }
    }
}
