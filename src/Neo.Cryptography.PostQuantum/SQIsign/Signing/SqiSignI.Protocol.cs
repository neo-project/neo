// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Protocol.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/quaternion/ref/lvlx/protocol.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private bool QuatResponseElement(ref QuatIdeal sk_chall_ideal, ref QuatAlgElem resp_quat, ref Ibz norm,
                scoped Span<QuatAlgElem> sk_chall_quat, ref QuatIdeal sk_ideal, ref QuatIdeal ideal_chall_two, ref QuatAlgElem chall_split,
                ref QuatIdeal ideal_commit, scoped Span<int> prng_domain, int e)
            {
                Ibz lattice_content = default;
                Ibz bound = default;
                QuatLattice prod = default;
                IbzInit(ref lattice_content);
                IbzInit(ref bound);
                QuatLatticeInit(ref prod);
                QuatIdealIntersectO0(ref sk_chall_ideal, ref ideal_chall_two, ref sk_ideal, new Span<QuatAlgElem>(ref chall_split));
                int resp = QuatIdealSmallEquivalentCoprime(sk_chall_quat, ref sk_chall_ideal, ref sk_chall_ideal, ref _ibzConstZero,
                    new Span<int>(ref _defaultDomain));
                if (resp == 0) return false;
                if (!sk_chall_quat.IsEmpty)
                {
                    QuatAlgConj(sk_chall_quat, sk_chall_quat);
                }
                QuatIdealMulO0(ref prod, ref sk_chall_ideal, ref ideal_commit);
                IbzDiv2exp(new Span<Ibz>(ref lattice_content), ref prod.basis.m[0][0], 1U);
                {
                    IbzMul2exp(ref bound, ref _ibzConstOne, (uint)e);
                    IbzSub(ref bound, ref bound, ref _ibzConstOne);
                    IbzSetBound(new Span<Ibz>(ref bound), e + 1);
                    int ok = QuatLatticeSampleFromBall(ref resp_quat, new Span<Ibz>(ref norm), ref prod, ref bound, prng_domain);
                    if (ok == 0) return false;
                    IbzSetBound(new Span<Ibz>(ref norm), e + 1);
                    return true;
                }
            }
        }
    }
}
