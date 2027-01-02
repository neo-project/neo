// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Dim4.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/dim4.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void IbzMat4x4Copy(ref IbzMat4x4 copy, ref IbzMat4x4 copied)
            {
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzCopy(((Span<Ibz>)copy.m[i]).Slice(j), ref copied.m[i][j]);
                    }
                }
            }

            private void IbzMat4x4Eval(ref IbzVec4 res, ref IbzMat4x4 mat, ref IbzVec4 vec)
            {
                IbzVec4 sum = default;
                Ibz prod = default;
                IbzInit(ref prod);
                IbzVec4Init(ref sum);
                for (int i = 0; i < 4; i++)
                {
                    IbzSet(ref sum.v[i], 0L, 0);
                }
                for (int i2 = 0; i2 < 4; i2++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzMul(ref prod, ref mat.m[i2][j], ref vec.v[j]);
                        IbzAdd(ref sum.v[i2], ref sum.v[i2], ref prod);
                    }
                }
                IbzVec4Copy(new Span<IbzVec4>(ref res), ref sum);
            }

            private void IbzMat4x4EvalT(ref IbzVec4 res, ref IbzVec4 vec, ref IbzMat4x4 mat)
            {
                IbzVec4 sum = default;
                Ibz prod = default;
                IbzInit(ref prod);
                IbzVec4Init(ref sum);
                for (int i = 0; i < 4; i++)
                {
                    IbzSet(ref sum.v[i], 0L, 0);
                }
                for (int i2 = 0; i2 < 4; i2++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzMul(ref prod, ref mat.m[j][i2], ref vec.v[j]);
                        IbzAdd(ref sum.v[i2], ref sum.v[i2], ref prod);
                    }
                }
                IbzVec4Copy(new Span<IbzVec4>(ref res), ref sum);
            }

            private void IbzMat4x4Identity(ref IbzMat4x4 id)
            {
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzSet(ref id.m[i][j], 0L, 0);
                    }
                    IbzSet(ref id.m[i][i], 1L, 2);
                }
            }

            private void IbzMat4x4ScalarMul(ref IbzMat4x4 prod, ref Ibz scalar, ref IbzMat4x4 mat)
            {
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzMul(ref prod.m[i][j], ref mat.m[i][j], ref scalar);
                    }
                }
            }

            private void IbzMat4x4Zero(ref IbzMat4x4 zero)
            {
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++)
                    {
                        IbzSet(ref zero.m[i][j], 0L, 0);
                    }
                }
            }

            private void IbzVec4Add(ref IbzVec4 res, ref IbzVec4 a, ref IbzVec4 b)
            {
                IbzAdd(ref res.v[0], ref a.v[0], ref b.v[0]);
                IbzAdd(ref res.v[1], ref a.v[1], ref b.v[1]);
                IbzAdd(ref res.v[2], ref a.v[2], ref b.v[2]);
                IbzAdd(ref res.v[3], ref a.v[3], ref b.v[3]);
            }

            private void IbzVec4Content(ref Ibz content, ref IbzVec4 v)
            {
                IbzGcd(ref content, ref v.v[0], ((Span<Ibz>)v.v).Slice(1));
                IbzGcd(ref content, ref v.v[2], new Span<Ibz>(ref content));
                IbzGcd(ref content, ref v.v[3], new Span<Ibz>(ref content));
            }

            private void IbzVec4Copy(scoped Span<IbzVec4> copy, ref IbzVec4 copied)
            {
                for (int i = 0; i < 4; i++)
                {
                    IbzCopy(((Span<Ibz>)copy[0].v).Slice(i), ref copied.v[i]);
                }
            }

            private void IbzVec4CopyIbz(ref IbzVec4 res, ref Ibz coord0, ref Ibz coord1, ref Ibz coord2, ref Ibz coord3)
            {
                IbzCopy((Span<Ibz>)res.v, ref coord0);
                IbzCopy(((Span<Ibz>)res.v).Slice(1), ref coord1);
                IbzCopy(((Span<Ibz>)res.v).Slice(2), ref coord2);
                IbzCopy(((Span<Ibz>)res.v).Slice(3), ref coord3);
            }

            private int IbzVec4IsZero(ref IbzVec4 x)
            {
                int res = 1;
                for (int i = 0; i < 4; i++)
                {
                    res &= IbzIsZero(((Span<Ibz>)x.v).Slice(i));
                }
                return res;
            }

            private int IbzVec4ScalarDiv(ref IbzVec4 quot, ref Ibz scalar, ref IbzVec4 vec)
            {
                int res = 1;
                Ibz r = default;
                IbzInit(ref r);
                for (int i = 0; i < 4; i++)
                {
                    IbzDiv(ref quot.v[i], ref r, ref vec.v[i], ref scalar);
                    res = res != 0 && IbzIsZero(new Span<Ibz>(ref r)) != 0 ? 1 : 0;
                }
                return res;
            }

            private void IbzVec4ScalarMul(ref IbzVec4 prod, ref Ibz scalar, ref IbzVec4 vec)
            {
                for (int i = 0; i < 4; i++)
                {
                    IbzMul(ref prod.v[i], ref vec.v[i], ref scalar);
                }
            }

            private void IbzVec4Set(ref IbzVec4 vec, int coord0, int coord1, int coord2, int coord3)
            {
                IbzSet(ref vec.v[0], (long)coord0, 32);
                IbzSet(ref vec.v[1], (long)coord1, 32);
                IbzSet(ref vec.v[2], (long)coord2, 32);
                IbzSet(ref vec.v[3], (long)coord3, 32);
            }

            private void IbzVec4Sub(ref IbzVec4 res, ref IbzVec4 a, ref IbzVec4 b)
            {
                IbzSub(ref res.v[0], ref a.v[0], ref b.v[0]);
                IbzSub(ref res.v[1], ref a.v[1], ref b.v[1]);
                IbzSub(ref res.v[2], ref a.v[2], ref b.v[2]);
                IbzSub(ref res.v[3], ref a.v[3], ref b.v[3]);
            }

            private void QuatQfEval(ref Ibz res, ref IbzMat4x4 qf, ref IbzVec4 coord)
            {
                IbzVec4 sum = default;
                Ibz prod = default;
                IbzInit(ref prod);
                IbzVec4Init(ref sum);
                IbzMat4x4Eval(ref sum, ref qf, ref coord);
                for (int i = 0; i < 4; i++)
                {
                    IbzMul(ref prod, ref sum.v[i], ref coord.v[i]);
                    if (i > 0)
                    {
                        IbzAdd(ref sum.v[0], ref sum.v[0], ref prod);
                    }
                    else
                    {
                        IbzCopy((Span<Ibz>)sum.v, ref prod);
                    }
                }
                IbzCopy(new Span<Ibz>(ref res), ref sum.v[0]);
            }
        }
    }
}
