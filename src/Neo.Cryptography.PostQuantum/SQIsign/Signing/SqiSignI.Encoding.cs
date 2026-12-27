// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Encoding.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/verification/ref/lvlx/common.c
// src/verification/ref/lvlx/encode_public.c

using System;
using System.Runtime.InteropServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void HashToChallenge(scoped Span<Buffer6<ulong>> scalar, scoped Span<PublicKeyData> pk, scoped Span<EcCurve> com_curve,
                scoped ReadOnlySpan<byte> message)
            {
                Span<byte> encoded = stackalloc byte[PublicKeyBytes + CurveBytes];
                PublicKeyToBytes(encoded, pk);
                Fp2Encode(encoded[PublicKeyBytes..], new Span<ExtensionElement>(ref com_curve[0].A));
                ChallengeHash(encoded, message, MemoryMarshal.AsBytes(scalar));
            }

            private Span<byte> EcCurveFromBytes(scoped ref EcCurve curve, Span<byte> enc)
            {
                curve = default;
                return ProjFromBytes(ref curve.A, ref curve.C, enc);
            }

            private Span<byte> EcCurveToBytes(Span<byte> enc, scoped ref EcCurve curve)
            {
                return ProjToBytes(enc, ref curve.A, ref curve.C);
            }

            private Span<byte> Fp2FromBytes(scoped ref ExtensionElement x, Span<byte> enc)
            {
                Fp2Decode(ref x, enc);
                return enc[CurveBytes..];
            }

            private Span<byte> Fp2ToBytes(Span<byte> enc, scoped ref ExtensionElement x)
            {
                Fp2Encode(enc, new Span<ExtensionElement>(ref x));
                return enc[CurveBytes..];
            }

            private Span<byte> ProjFromBytes(scoped ref ExtensionElement x, scoped ref ExtensionElement z, Span<byte> enc)
            {
                enc = Fp2FromBytes(ref x, enc);
                Fp2SetOne(ref z);
                return enc;
            }

            private Span<byte> ProjToBytes(Span<byte> enc, scoped ref ExtensionElement x, scoped ref ExtensionElement z)
            {
                ExtensionElement tmp = z;
                Fp2Inv(ref tmp);
                Fp2Mul(ref tmp, ref x, ref tmp);
                enc = Fp2ToBytes(enc, ref tmp);
                return enc;
            }

            private Span<byte> PublicKeyFromBytes(scoped ref PublicKeyData pk, Span<byte> enc)
            {
                enc = EcCurveFromBytes(ref pk.curve, enc);
                pk.hint_pk = Advance(ref enc);
                return enc;
            }

            private Span<byte> PublicKeyToBytes(Span<byte> enc, scoped Span<PublicKeyData> pk)
            {
                enc = EcCurveToBytes(enc, ref pk[0].curve);
                Advance(ref enc) = pk[0].hint_pk;
                return enc;
            }

            private void SignatureToBytes(scoped Span<byte> enc, scoped Span<SignatureData> sig)
            {
                enc = Fp2ToBytes(enc, ref sig[0].E_aux_A);
                EncodeDigits(enc, (Span<ulong>)sig[0].mat_Bchall_can_to_B_chall[0][0], 25UL);
                enc = enc.Slice(25);
                EncodeDigits(enc, (Span<ulong>)sig[0].mat_Bchall_can_to_B_chall[0][1], 25UL);
                enc = enc.Slice(25);
                EncodeDigits(enc, (Span<ulong>)sig[0].mat_Bchall_can_to_B_chall[1][0], 25UL);
                enc = enc.Slice(25);
                EncodeDigits(enc, (Span<ulong>)sig[0].mat_Bchall_can_to_B_chall[1][1], 25UL);
                enc = enc.Slice(25);
                EncodeDigits(enc, (Span<ulong>)sig[0].chall_coeff, 16UL);
                enc = enc.Slice(16);
                Advance(ref enc) = sig[0].hint_aux;
                Advance(ref enc) = sig[0].hint_chall;
            }
        }
    }
}
