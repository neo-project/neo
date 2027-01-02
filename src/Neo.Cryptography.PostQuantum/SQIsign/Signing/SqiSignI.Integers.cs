// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Integers.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/integers.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private int IbzCornacchiaPrime(ref Ibz x, ref Ibz y, ref Ibz p)
            {
                Ibz x2 = default;
                Ibz y2 = default;
                Ibz root = default;
                IbzInit(ref root);
                IbzInit(ref x2);
                IbzInit(ref y2);
                if ((IbzCmp(new Span<Ibz>(ref p), ref _ibzConstTwo) == 0))
                {
                    IbzSet(ref x, 1L, 2);
                    IbzSet(ref y, 1L, 2);
                    return 1;
                }
                if ((IbzCmp(new Span<Ibz>(ref p), ref _ibzConstOne) == 0))
                {
                    IbzSet(ref x, 0L, 0);
                    IbzSet(ref y, 1L, 2);
                    return 1;
                }
                if ((IbzGet(ref p) & 3) != 1)
                {
                    return 0;
                }
                if (IbzSqrtM1ModVerified(ref root, ref p) == 0)
                {
                    return 0;
                }
                QuatLllDim2Sumofsquares(ref x, ref y, ref p, ref root);
                IbzMul(ref x2, ref x, ref x);
                IbzMul(ref y2, ref y, ref y);
                IbzAdd(ref x2, ref x2, ref y2);
                if (IbzCmp(new Span<Ibz>(ref x), ref y) > 0)
                {
                    IbzSwap(ref x, ref y);
                }
                return IbzCmp(new Span<Ibz>(ref x2), ref p) == 0 ? 1 : 0;
            }

            private void IbzRoundedDiv(ref Ibz q, ref Ibz a, ref Ibz b)
            {
                Ibz r = default;
                Ibz sign_q = default;
                Ibz abs_b = default;
                IbzInit(ref r);
                IbzInit(ref sign_q);
                IbzInit(ref abs_b);
                IbzAbs(ref abs_b, ref b);
                IbzSet(ref sign_q,
                    (long)((2 * (IbzCmp(new Span<Ibz>(ref a), ref _ibzConstZero) >= 0 ? 1 : 0) - 1) * (2 * (IbzCmp(new Span<Ibz>(ref b), ref _ibzConstZero) >= 0 ? 1 : 0) - 1)),
                    2);
                IbzDiv(ref q, ref r, ref a, ref b);
                IbzAbs(ref r, ref r);
                IbzAdd(ref r, ref r, ref r);
                IbzSet(ref sign_q,
                    (long)((1 - 2 * (IbzCmp(new Span<Ibz>(ref sign_q), ref _ibzConstZero) < 0 ? 1 : 0)) * (IbzCmp(new Span<Ibz>(ref r), ref abs_b) > 0 ? 1 : 0)),
                    2);
                IbzAdd(ref q, ref q, ref sign_q);
            }

            private void IbzSumTwoSquares(ref Ibz sum, ref Ibz a, ref Ibz b)
            {
                Ibz prod = default;
                IbzInit(ref prod);
                IbzMul(ref prod, ref b, ref b);
                IbzMul(ref sum, ref a, ref a);
                IbzAdd(ref sum, ref sum, ref prod);
            }
        }
    }
}
