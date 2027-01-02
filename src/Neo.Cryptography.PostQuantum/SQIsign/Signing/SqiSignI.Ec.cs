// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Ec.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/ec/ref/lvlx/basis.c
// src/ec/ref/lvlx/biextension.c
// src/ec/ref/lvlx/ec.c
// src/ec/ref/lvlx/normalize.c

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private byte PQ_from_nqr(ref EcPoint P, ref EcPoint Q, ref EcCurve curve, byte start)
            {
                byte hint = FindNqrFactor(ref P, ref curve, start);
                Fp2Mul(ref Q.x, ref curve.A, ref P.z);
                Fp2Add(ref Q.x, ref Q.x, ref P.x);
                Fp2Neg(ref Q.x, ref Q.x);
                Fp2Copy(ref Q.z, ref P.z);
                return hint;
            }

            private byte PQ_from_qr(ref EcPoint P, ref EcPoint Q, ref EcCurve curve, byte start)
            {
                byte hint = FindNAXCoord(ref P.x, ref curve, start);
                Fp2SetOne(ref P.z);
                Fp2Add(ref Q.x, ref curve.A, ref P.x);
                Fp2Neg(ref Q.x, ref Q.x);
                Fp2SetOne(ref Q.z);
                return hint;
            }

            private void ClearCofactorForMaximalEvenOrder(ref EcPoint P, ref EcCurve curve, int f)
            {
                EcMul(ref P, (Span<ulong>)_pCofactorFor2f, 2, ref P, ref curve);
                for (int i = 0; i < 324 - f; i++)
                {
                    EcXDBLA24(ref P, ref P, ref curve.A24, curve.is_A24_computed_and_normalized);
                }
            }

            private void DifferencePoint(ref EcPoint PQ, ref EcPoint PmQ, ref EcPoint P, ref EcPoint Q, ref EcCurve curve)
            {
                ExtensionElement Bxx = default;
                ExtensionElement Bxz = default;
                ExtensionElement Bzz = default;
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                Fp2Mul(ref t0, ref P.x, ref Q.x);
                Fp2Mul(ref t1, ref P.z, ref Q.z);
                Fp2Sub(ref Bxx, ref t0, ref t1);
                Fp2Sqr(ref Bxx, ref Bxx);
                Fp2Mul(ref Bxx, ref Bxx, ref curve.C);
                Fp2Add(ref Bxz, ref t0, ref t1);
                Fp2Mul(ref t0, ref P.x, ref Q.z);
                Fp2Mul(ref t1, ref P.z, ref Q.x);
                Fp2Add(ref Bzz, ref t0, ref t1);
                Fp2Mul(ref Bxz, ref Bxz, ref Bzz);
                Fp2Sub(ref Bzz, ref t0, ref t1);
                Fp2Sqr(ref Bzz, ref Bzz);
                Fp2Mul(ref Bzz, ref Bzz, ref curve.C);
                Fp2Mul(ref Bxz, ref Bxz, ref curve.C);
                Fp2Mul(ref t0, ref t0, ref t1);
                Fp2Mul(ref t0, ref t0, ref curve.A);
                Fp2Add(ref t0, ref t0, ref t0);
                Fp2Add(ref Bxz, ref Bxz, ref t0);
                FpCopy(ref t0.re, ref curve.C.re);
                FpNeg(ref t0.im, ref curve.C.im);
                Fp2Mul(ref t0, ref t0, ref curve.C);
                FpCopy(ref t1.re, ref Bzz.re);
                FpNeg(ref t1.im, ref Bzz.im);
                Fp2Mul(ref t0, ref t0, ref t1);
                Fp2Mul(ref Bxx, ref Bxx, ref t0);
                Fp2Mul(ref Bxz, ref Bxz, ref t0);
                Fp2Mul(ref Bzz, ref Bzz, ref t0);
                Fp2Sqr(ref t0, ref Bxz);
                Fp2Mul(ref t1, ref Bxx, ref Bzz);
                Fp2Sub(ref t0, ref t0, ref t1);
                Fp2Sqrt(ref t0);
                Fp2Add(ref PQ.x, ref Bxz, ref t0);
                Fp2Sub(ref PmQ.x, ref Bxz, ref t0);
                Fp2Copy(ref PQ.z, ref Bzz);
                Fp2Copy(ref PmQ.z, ref Bzz);
            }

            private void EcBasisE02f(ref EcBasis PQ2, ref EcCurve curve, int f)
            {
                EcPoint P = default;
                EcPoint Q = default;
                Fp2Copy(ref P.x, ref _basisE0Px);
                Fp2Copy(ref Q.x, ref _basisE0Qx);
                Fp2SetOne(ref P.z);
                Fp2SetOne(ref Q.z);
                for (int i = 0; i < 324 - f; i++)
                {
                    EcXDBLE0(ref P, ref P);
                    EcXDBLE0(ref Q, ref Q);
                }
                EcCopyPoint(ref PQ2.P, ref P);
                EcCopyPoint(ref PQ2.Q, ref Q);
                DifferencePoint(ref P, ref PQ2.PmQ, ref PQ2.P, ref PQ2.Q, ref curve);
            }

            private byte FindNAXCoord(ref ExtensionElement x, ref EcCurve curve, byte start)
            {
                byte n = start;
                if ((int)n == 1)
                {
                    Fp2Copy(ref x, ref curve.A);
                }
                else
                {
                    Fp2MulSmall(ref x, ref curve.A, (uint)n);
                }
                while (true)
                {
                    uint on_curve = IsOnCurve(ref x, ref curve);
                    if (on_curve != 0)
                    {
                        break;
                    }
                    Fp2Add(ref x, ref x, ref curve.A);
                    n++;
                }
                byte hint = (byte)((int)n < 128 ? (int)n : 0);
                return hint;
            }

            private byte FindNqrFactor(ref EcPoint P, ref EcCurve curve, byte start)
            {
                byte hint = default;
                uint found = 0U;
                ushort n = (ushort)start;
                bool qr_b = true;
                FieldElement b = default;
                FieldElement tmp = default;
                ExtensionElement z = default;
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                do
                {
                    while (qr_b)
                    {
                        FpSetSmall(ref tmp, (ulong)((uint)n * (uint)n + 1U));
                        qr_b = FpIsSquare(ref tmp) != 0;
                        n++;
                    }
                    FpSetSmall(ref b, (ulong)((uint)n - 1U));
                    Fp2SetZero(ref t0);
                    Fp2SetOne(ref z);
                    FpCopy(ref z.im, ref b);
                    FpCopy(ref t0.im, ref b);
                    Fp2Sqr(ref t1, ref curve.A);
                    Fp2Mul(ref t0, ref t0, ref t1);
                    Fp2Sqr(ref t1, ref z);
                    Fp2Sub(ref t0, ref t0, ref t1);
                    found = (uint)((Fp2IsSquare(ref t0) == 0) ? 1 : 0);
                    qr_b = true;
                }
                while ((found == 0));
                Fp2Copy(ref P.x, ref curve.A);
                Fp2Neg(ref P.x, ref P.x);
                Fp2Copy(ref P.z, ref z);
                hint = (byte)((int)n <= 128 ? (int)n - 1 : 0);
                return hint;
            }

            private uint IsOnCurve(ref ExtensionElement x, ref EcCurve curve)
            {
                ExtensionElement t0 = default;
                Fp2Add(ref t0, ref x, ref curve.A);
                Fp2Mul(ref t0, ref t0, ref x);
                Fp2AddOne(ref t0, ref t0);
                Fp2Mul(ref t0, ref t0, ref x);
                return Fp2IsSquare(ref t0);
            }

            private byte EcCurveToBasis2fToHint(ref EcBasis PQ2, ref EcCurve curve, int f, int e)
            {
                EcNormalizeCurveAndA24(ref curve);
                uint a_is_zero = Fp2IsZero(ref curve.A);
                if (a_is_zero != 0)
                {
                    EcBasisE02f(ref PQ2, ref curve, f);
                    return (byte)0;
                }
                byte hint = default;
                bool hint_A = Fp2IsSquare(ref curve.A) != 0;
                EcPoint P = default;
                EcPoint Q = default;
                if (!hint_A)
                {
                    hint = PQ_from_qr(ref P, ref Q, ref curve, (byte)1);
                }
                else
                {
                    hint = PQ_from_nqr(ref P, ref Q, ref curve, (byte)1);
                }
                ClearCofactorForMaximalEvenOrder(ref P, ref curve, f);
                ClearCofactorForMaximalEvenOrder(ref Q, ref curve, f);
                EcCopyPoint(ref PQ2.P, ref P);
                EcCopyPoint(ref PQ2.PmQ, ref Q);
                DifferencePoint(ref P, ref PQ2.Q, ref PQ2.P, ref PQ2.PmQ, ref curve);
                if (e > 0)
                {
                    EcPoint Q2 = default;
                    EcDblIter(ref Q, f - e, ref PQ2.Q, ref curve);
                    EcDblIter(ref Q2, f - e, ref P, ref curve);
                    ExtensionElement t0 = default;
                    ExtensionElement t1 = default;
                    ExtensionElement t2 = default;
                    Fp2Mul(ref t0, ref Q.x, ref Q2.z);
                    Fp2Mul(ref t1, ref Q2.x, ref Q.z);
                    Fp2Sub(ref t0, ref t0, ref t1);
                    Fp2Mul(ref t1, ref Q.z, ref Q2.z);
                    FpCopy(ref t2.re, ref t1.re);
                    FpNeg(ref t2.im, ref t1.im);
                    Fp2Sqr(ref t2, ref t2);
                    Fp2Mul(ref t1, ref t1, ref t2);
                    Fp2Mul(ref t0, ref t0, ref t1);
                    Fp2Sqr(ref t1, ref t0);
                    Fp2Sqrt(ref t1);
                    Fp2Select(ref PQ2.Q.x, ref PQ2.Q.x, ref P.x, Fp2IsEqual(ref t0, ref t1));
                }
                return (byte)((int)hint << 1 | (hint_A ? 1 : 0));
            }

            private void ClearCofac(ref ExtensionElement r, ref ExtensionElement a)
            {
                Fp2PowVartime(ref r, ref a, (Span<ulong>)_pCofactorFor2f, (int)((ulong)Unsafe.SizeOf<Buffer1<ulong>>() / 8UL));
            }

            private void ComputeKappa(ref ExtensionElement k00, ref ExtensionElement k01, ref ExtensionElement k11, ref EcPoint P,
                ref EcPoint Q, ref EcCurve E)
            {
                ExtensionElement xP1xP2 = default;
                ExtensionElement xP1zP2 = default;
                ExtensionElement zP1xP2 = default;
                ExtensionElement zP1zP2 = default;
                Fp2Mul(ref xP1xP2, ref P.x, ref Q.x);
                Fp2Mul(ref xP1zP2, ref P.x, ref Q.z);
                Fp2Mul(ref zP1xP2, ref P.z, ref Q.x);
                Fp2Mul(ref zP1zP2, ref P.z, ref Q.z);
                Fp2Sub(ref k00, ref xP1xP2, ref zP1zP2);
                Fp2Sqr(ref k00, ref k00);
                Fp2Sub(ref k11, ref xP1zP2, ref zP1xP2);
                Fp2Sqr(ref k11, ref k11);
                Fp2Mul(ref k01, ref xP1xP2, ref zP1zP2);
                Fp2Mul(ref k01, ref k01, ref E.A);
                Fp2Add(ref k01, ref k01, ref k01);
                Fp2Add(ref xP1xP2, ref xP1xP2, ref zP1zP2);
                Fp2Add(ref xP1zP2, ref xP1zP2, ref zP1xP2);
                Fp2Mul(ref xP1xP2, ref xP1xP2, ref xP1zP2);
                Fp2Mul(ref xP1xP2, ref xP1xP2, ref E.C);
                Fp2Add(ref k01, ref k01, ref xP1xP2);
                Fp2Add(ref k01, ref k01, ref k01);
            }

            private void ComputeSharedDifferencePoints(ref PairingDlogParams pairing_dlog_data, ref EcCurve curve)
            {
                ExtensionElement k00 = default;
                ExtensionElement k01 = default;
                ExtensionElement k11 = default;
                ComputeKappa(ref k00, ref k01, ref k11, ref pairing_dlog_data.PQ.P, ref pairing_dlog_data.RS.P, ref curve);
                Span<EcPoint> PmR = new Span<EcPoint>(ref pairing_dlog_data.diff.PmR);
                Fp2Mul(ref PmR[0].z, ref k00, ref k11);
                Fp2Add(ref PmR[0].z, ref PmR[0].z, ref PmR[0].z);
                Fp2Add(ref PmR[0].z, ref PmR[0].z, ref PmR[0].z);
                Fp2Sqr(ref PmR[0].x, ref k01);
                Fp2Sub(ref PmR[0].x, ref PmR[0].x, ref PmR[0].z);
                Fp2SqrtVerify(ref PmR[0].x);
                Fp2Add(ref PmR[0].x, ref k01, ref PmR[0].x);
                Fp2Add(ref PmR[0].z, ref k11, ref k11);
                SharedDifferencePoint(ref pairing_dlog_data.diff.RmQ, ref pairing_dlog_data.RS.P, ref pairing_dlog_data.PQ.Q, ref PmR[0],
                    ref pairing_dlog_data.PQ.PmQ, ref curve);
                SharedDifferencePoint(ref pairing_dlog_data.diff.PmS, ref pairing_dlog_data.PQ.P, ref pairing_dlog_data.RS.Q, ref PmR[0],
                    ref pairing_dlog_data.RS.PmQ, ref curve);
                SharedDifferencePoint(ref pairing_dlog_data.diff.SmQ, ref pairing_dlog_data.RS.Q, ref pairing_dlog_data.PQ.Q,
                    ref pairing_dlog_data.diff.PmS, ref pairing_dlog_data.PQ.PmQ, ref curve);
            }

            private void CubicalADD(ref EcPoint R, ref EcPoint P, ref EcPoint Q, ref ExtensionElement ixPQ)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                ExtensionElement t3 = default;
                Fp2Add(ref t0, ref P.x, ref P.z);
                Fp2Sub(ref t1, ref P.x, ref P.z);
                Fp2Add(ref t2, ref Q.x, ref Q.z);
                Fp2Sub(ref t3, ref Q.x, ref Q.z);
                Fp2Mul(ref t0, ref t0, ref t3);
                Fp2Mul(ref t1, ref t1, ref t2);
                Fp2Add(ref t2, ref t0, ref t1);
                Fp2Sub(ref t3, ref t0, ref t1);
                Fp2Sqr(ref R.z, ref t3);
                Fp2Sqr(ref t2, ref t2);
                Fp2Mul(ref R.x, ref ixPQ, ref t2);
            }

            private void CubicalDBLADD(ref EcPoint PpQ, ref EcPoint QQ, ref EcPoint P, ref EcPoint Q, ref ExtensionElement ixPQ, ref EcPoint A24)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                ExtensionElement t3 = default;
                Fp2Add(ref t0, ref P.x, ref P.z);
                Fp2Sub(ref t1, ref P.x, ref P.z);
                Fp2Add(ref PpQ.x, ref Q.x, ref Q.z);
                Fp2Sub(ref t3, ref Q.x, ref Q.z);
                Fp2Sqr(ref t2, ref PpQ.x);
                Fp2Sqr(ref QQ.z, ref t3);
                Fp2Mul(ref t0, ref t0, ref t3);
                Fp2Mul(ref t1, ref t1, ref PpQ.x);
                Fp2Add(ref PpQ.x, ref t0, ref t1);
                Fp2Sub(ref t3, ref t0, ref t1);
                Fp2Sqr(ref PpQ.z, ref t3);
                Fp2Sqr(ref PpQ.x, ref PpQ.x);
                Fp2Mul(ref PpQ.x, ref ixPQ, ref PpQ.x);
                Fp2Sub(ref t3, ref t2, ref QQ.z);
                Fp2Mul(ref QQ.x, ref t2, ref QQ.z);
                Fp2Mul(ref t0, ref t3, ref A24.x);
                Fp2Add(ref t0, ref t0, ref QQ.z);
                Fp2Mul(ref QQ.z, ref t0, ref t3);
            }

            private void CubicalNormalizationDlog(ref PairingDlogParams pairing_dlog_data, ref EcCurve curve)
            {
                Span<EcBasis> PQ = new Span<EcBasis>(ref pairing_dlog_data.PQ);
                Span<EcBasis> RS = new Span<EcBasis>(ref pairing_dlog_data.RS);
                Span<EcPoint> PmR = new Span<EcPoint>(ref pairing_dlog_data.diff.PmR);
                Span<EcPoint> PmS = new Span<EcPoint>(ref pairing_dlog_data.diff.PmS);
                Span<EcPoint> RmQ = new Span<EcPoint>(ref pairing_dlog_data.diff.RmQ);
                Span<EcPoint> SmQ = new Span<EcPoint>(ref pairing_dlog_data.diff.SmQ);
                Span<ExtensionElement> t = stackalloc ExtensionElement[12];
                t.Clear();
                Fp2Copy(ref t[0], ref curve.C);
                Fp2Copy(ref t[1], ref PQ[0].P.x);
                Fp2Copy(ref t[2], ref PQ[0].Q.x);
                Fp2Copy(ref t[3], ref PQ[0].P.z);
                Fp2Copy(ref t[4], ref PQ[0].Q.z);
                Fp2Copy(ref t[5], ref RS[0].P.z);
                Fp2Copy(ref t[6], ref RS[0].Q.z);
                Fp2Copy(ref t[7], ref PQ[0].PmQ.z);
                Fp2Copy(ref t[8], ref PmR[0].z);
                Fp2Copy(ref t[9], ref PmS[0].z);
                Fp2Copy(ref t[10], ref RmQ[0].z);
                Fp2Copy(ref t[11], ref SmQ[0].z);
                Fp2BatchedInv(t, 12);
                Fp2Mul(ref curve.A, ref curve.A, ref t[0]);
                Fp2SetOne(ref curve.C);
                Fp2Mul(ref pairing_dlog_data.ixP, ref PQ[0].P.z, ref t[1]);
                Fp2Mul(ref pairing_dlog_data.ixQ, ref PQ[0].Q.z, ref t[2]);
                Fp2Mul(ref PQ[0].P.x, ref PQ[0].P.x, ref t[3]);
                Fp2SetOne(ref PQ[0].P.z);
                Fp2Mul(ref PQ[0].Q.x, ref PQ[0].Q.x, ref t[4]);
                Fp2SetOne(ref PQ[0].Q.z);
                Fp2Mul(ref RS[0].P.x, ref RS[0].P.x, ref t[5]);
                Fp2SetOne(ref RS[0].P.z);
                Fp2Mul(ref RS[0].Q.x, ref RS[0].Q.x, ref t[6]);
                Fp2SetOne(ref RS[0].Q.z);
                Fp2Mul(ref PQ[0].PmQ.x, ref PQ[0].PmQ.x, ref t[7]);
                Fp2SetOne(ref PQ[0].PmQ.z);
                Fp2Mul(ref PmR[0].x, ref PmR[0].x, ref t[8]);
                Fp2SetOne(ref PmR[0].z);
                Fp2Mul(ref PmS[0].x, ref PmS[0].x, ref t[9]);
                Fp2SetOne(ref PmS[0].z);
                Fp2Mul(ref RmQ[0].x, ref RmQ[0].x, ref t[10]);
                Fp2SetOne(ref RmQ[0].z);
                Fp2Mul(ref SmQ[0].x, ref SmQ[0].x, ref t[11]);
                Fp2SetOne(ref SmQ[0].z);
            }

            private void EcCopyBasis(ref EcBasis B1, ref EcBasis B0)
            {
                EcCopyPoint(ref B1.P, ref B0.P);
                EcCopyPoint(ref B1.Q, ref B0.Q);
                EcCopyPoint(ref B1.PmQ, ref B0.PmQ);
            }

            private void EcCopyCurve(ref EcCurve E1, ref EcCurve E2)
            {
                Fp2Copy(ref E1.A, ref E2.A);
                Fp2Copy(ref E1.C, ref E2.C);
                E1.is_A24_computed_and_normalized = E2.is_A24_computed_and_normalized;
                EcCopyPoint(ref E1.A24, ref E2.A24);
            }

            private void EcCopyPoint(ref EcPoint P, ref EcPoint Q)
            {
                Fp2Copy(ref P.x, ref Q.x);
                Fp2Copy(ref P.z, ref Q.z);
            }

            private bool Fp2Dlog2e(scoped Span<ulong> scal, ref ExtensionElement f, ref ExtensionElement g_inverse, int e)
            {
                Ibz ibz_scal = default;
                long log = default;
                long len = (long)e;
                for (log = 0L; len > 1L; len >>= 1)
                {
                    log++;
                }
                log += 1L;
                Span<ExtensionElement> pows_f = stackalloc ExtensionElement[(int)log];
                pows_f.Clear();
                Span<ExtensionElement> pows_g = stackalloc ExtensionElement[(int)log];
                pows_g.Clear();
                pows_f[0] = f;
                pows_g[0] = g_inverse;
                for (int i = 0; i < 6; i++)
                {
                    scal[i] = 0UL;
                }
                bool ok = Fp2Dlog2eRec(ref ibz_scal, (long)e, pows_f, pows_g, 1L);
                IbzToDigits(scal, ref ibz_scal);
                return ok;
            }

            private bool Fp2Dlog2eRec(ref Ibz a, long len, scoped Span<ExtensionElement> pows_f, scoped Span<ExtensionElement> pows_g, long stacklen)
            {
                if (len == 0L)
                {
                    IbzSet(ref a, 0L, 1);
                    IbzSetBound(new Span<Ibz>(ref a), 385);
                    return true;
                }
                else
                {
                    if (len == 1L)
                    {
                        uint f_is_one = Fp2IsOne(ref pows_f[(int)(stacklen - 1L)]);
                        uint f_equals_g = Fp2IsEqual(ref pows_f[(int)(stacklen - 1L)], ref pows_g[(int)(stacklen - 1L)]);
                        IbzSet(ref a, 0L, 1);
                        IbzSetBound(new Span<Ibz>(ref a), 385);
                        a.limbs[0] = (ulong)(f_is_one + 1U);
                        for (int i = 0; (long)i < stacklen - 1L; ++i)
                        {
                            ExtensionElement fg = default;
                            Fp2Mul(ref fg, ref pows_f[i], ref pows_g[i]);
                            Fp2Select(ref pows_f[i], ref pows_f[i], ref fg, ~f_is_one);
                            Fp2Sqr(ref pows_g[i], ref pows_g[i]);
                        }
                        uint valid = f_is_one | f_equals_g;
                        return valid != 0U;
                    }
                    else
                    {
                        long right = (long)((double)len * 0.5);
                        long left = len - right;
                        pows_f[(int)stacklen] = pows_f[(int)(stacklen - 1L)];
                        pows_g[(int)stacklen] = pows_g[(int)(stacklen - 1L)];
                        for (int i2 = 0; (long)i2 < left; i2++)
                        {
                            Fp2Sqr(ref pows_f[(int)stacklen], ref pows_f[(int)stacklen]);
                            Fp2Sqr(ref pows_g[(int)stacklen], ref pows_g[(int)stacklen]);
                        }
                        Ibz dlp1 = default;
                        Ibz dlp2 = default;
                        bool ok = default;
                        ok = Fp2Dlog2eRec(ref dlp1, right, pows_f, pows_g, stacklen + 1L);
                        if (!ok)
                        {
                            return false;
                        }
                        ok = Fp2Dlog2eRec(ref dlp2, left, pows_f, pows_g, stacklen);
                        if (!ok)
                        {
                            return false;
                        }
                        IbzMul2exp(ref dlp2, ref dlp2, (uint)right);
                        IbzAdd(ref a, ref dlp2, ref dlp1);
                        IbzSetBound(new Span<Ibz>(ref a), 385);
                        return true;
                    }
                }
            }

            private void PointRatio(ref EcPoint R, ref EcPoint PnQ, ref EcPoint nQ, ref EcPoint P)
            {
                Fp2Mul(ref R.x, ref nQ.x, ref P.x);
                Fp2Copy(ref R.z, ref PnQ.x);
            }

            private void SharedDifferencePoint(ref EcPoint P1mP2, ref EcPoint P1, ref EcPoint P2, ref EcPoint P1Q, ref EcPoint P2Q, ref EcCurve curve)
            {
                ExtensionElement k00 = default;
                ExtensionElement k01 = default;
                ExtensionElement k11 = default;
                ExtensionElement k00b = default;
                ExtensionElement k01b = default;
                ExtensionElement k11b = default;
                ComputeKappa(ref k00, ref k01, ref k11, ref P1, ref P2, ref curve);
                ComputeKappa(ref k00b, ref k01b, ref k11b, ref P1Q, ref P2Q, ref curve);
                ExtensionElement t = default;
                Fp2Mul(ref t, ref k01, ref k00b);
                Fp2Mul(ref P1mP2.x, ref k01b, ref k00);
                Fp2Sub(ref P1mP2.x, ref P1mP2.x, ref t);
                Fp2Mul(ref t, ref k11, ref k00b);
                Fp2Mul(ref P1mP2.z, ref k11b, ref k00);
                Fp2Sub(ref P1mP2.z, ref P1mP2.z, ref t);
                Fp2Mul(ref P1mP2.z, ref P1mP2.z, ref curve.C);
            }

            private void PairingDlog2Tate(scoped Span<ulong> r1, scoped Span<ulong> r2, scoped Span<ulong> s1, scoped Span<ulong> s2,
                ref EcBasis PQ, ref EcBasis RS, ref EcCurve curve, int e)
            {
                EcCurveNormalizeA24(ref curve);
                PairingDlogParams pairing_dlog_data = default;
                pairing_dlog_data.e = (uint)e;
                pairing_dlog_data.PQ = PQ;
                pairing_dlog_data.RS = RS;
                pairing_dlog_data.A24 = curve.A24;
                ComputeSharedDifferencePoints(ref pairing_dlog_data, ref curve);
                CubicalNormalizationDlog(ref pairing_dlog_data, ref curve);
                TateDlogPartial(r1, r2, s1, s2, ref pairing_dlog_data);
            }

            private void TateDlogPartial(scoped Span<ulong> r1, scoped Span<ulong> r2, scoped Span<ulong> s1, scoped Span<ulong> s2,
                ref PairingDlogParams pairing_dlog_data)
            {
                uint e_full = 324U;
                uint e_diff = e_full - pairing_dlog_data.e;
                EcPoint nP = default;
                EcPoint nR = default;
                EcPoint nS = default;
                EcPoint nPQ = default;
                EcPoint PnR = default;
                EcPoint PnS = default;
                EcPoint nRQ = default;
                EcPoint nSQ = default;
                EcCopyPoint(ref nP, ref pairing_dlog_data.PQ.P);
                EcCopyPoint(ref nR, ref pairing_dlog_data.RS.P);
                EcCopyPoint(ref nS, ref pairing_dlog_data.RS.Q);
                EcCopyPoint(ref nPQ, ref pairing_dlog_data.PQ.PmQ);
                EcCopyPoint(ref PnR, ref pairing_dlog_data.diff.PmR);
                EcCopyPoint(ref PnS, ref pairing_dlog_data.diff.PmS);
                EcCopyPoint(ref nRQ, ref pairing_dlog_data.diff.RmQ);
                EcCopyPoint(ref nSQ, ref pairing_dlog_data.diff.SmQ);
                for (uint i = 0U; i < e_full - 1U; i++)
                {
                    CubicalDBLADD(ref nPQ, ref nP, ref nPQ, ref nP, ref pairing_dlog_data.ixQ, ref pairing_dlog_data.A24);
                }
                for (uint i2 = 0U; i2 < pairing_dlog_data.e - 1U; i2++)
                {
                    CubicalADD(ref PnR, ref PnR, ref nR, ref pairing_dlog_data.ixP);
                    CubicalDBLADD(ref nRQ, ref nR, ref nRQ, ref nR, ref pairing_dlog_data.ixQ, ref pairing_dlog_data.A24);
                    CubicalADD(ref PnS, ref PnS, ref nS, ref pairing_dlog_data.ixP);
                    CubicalDBLADD(ref nSQ, ref nS, ref nSQ, ref nS, ref pairing_dlog_data.ixQ, ref pairing_dlog_data.A24);
                }
                Translate(ref nPQ, ref nP);
                Translate(ref PnR, ref nR);
                Translate(ref nRQ, ref nR);
                Translate(ref PnS, ref nS);
                Translate(ref nSQ, ref nS);
                Translate(ref nP, ref nP);
                Translate(ref nR, ref nR);
                Translate(ref nS, ref nS);
                EcPoint T0 = default;
                Span<ExtensionElement> w1 = stackalloc ExtensionElement[5];
                w1.Clear();
                Span<ExtensionElement> w2 = stackalloc ExtensionElement[5];
                w2.Clear();
                PointRatio(ref T0, ref nPQ, ref nP, ref pairing_dlog_data.PQ.Q);
                Fp2Copy(ref w1[0], ref T0.x);
                Fp2Copy(ref w2[0], ref T0.z);
                PointRatio(ref T0, ref PnR, ref nR, ref pairing_dlog_data.PQ.P);
                Fp2Copy(ref w1[1], ref T0.x);
                Fp2Copy(ref w2[1], ref T0.z);
                PointRatio(ref T0, ref nRQ, ref nR, ref pairing_dlog_data.PQ.Q);
                Fp2Copy(ref w2[2], ref T0.x);
                Fp2Copy(ref w1[2], ref T0.z);
                PointRatio(ref T0, ref PnS, ref nS, ref pairing_dlog_data.PQ.P);
                Fp2Copy(ref w1[3], ref T0.x);
                Fp2Copy(ref w2[3], ref T0.z);
                PointRatio(ref T0, ref nSQ, ref nS, ref pairing_dlog_data.PQ.Q);
                Fp2Copy(ref w2[4], ref T0.x);
                Fp2Copy(ref w1[4], ref T0.z);
                for (int i3 = 0; i3 < 5; i3++)
                {
                    ExtensionElement frob = default;
                    ExtensionElement tmp = default;
                    Fp2Copy(ref tmp, ref w1[i3]);
                    Fp2Frob(ref frob, ref w1[i3]);
                    Fp2Mul(ref w1[i3], ref w2[i3], ref frob);
                    Fp2Frob(ref frob, ref w2[i3]);
                    Fp2Mul(ref w2[i3], ref tmp, ref frob);
                }
                Fp2BatchedInv(w2, 5);
                for (int i4 = 0; i4 < 5; i4++)
                {
                    Fp2Mul(ref w1[i4], ref w1[i4], ref w2[i4]);
                }
                for (int i5 = 0; i5 < 5; i5++)
                {
                    ClearCofac(ref w1[i5], ref w1[i5]);
                    for (uint j = 0U; j < e_diff; j++)
                    {
                        Fp2Sqr(ref w1[i5], ref w1[i5]);
                    }
                }
                Fp2Dlog2e(r2, ref w1[1], ref w1[0], (int)pairing_dlog_data.e);
                Fp2Dlog2e(r1, ref w1[2], ref w1[0], (int)pairing_dlog_data.e);
                Fp2Dlog2e(s2, ref w1[3], ref w1[0], (int)pairing_dlog_data.e);
                Fp2Dlog2e(s1, ref w1[4], ref w1[0], (int)pairing_dlog_data.e);
            }

            private void Translate(ref EcPoint P, ref EcPoint T)
            {
                ExtensionElement PX_new = default;
                ExtensionElement PZ_new = default;
                {
                    ExtensionElement t0 = default;
                    ExtensionElement t1 = default;
                    Fp2Mul(ref t0, ref T.x, ref P.x);
                    Fp2Mul(ref t1, ref T.z, ref P.z);
                    Fp2Sub(ref PX_new, ref t0, ref t1);
                    Fp2Mul(ref t0, ref T.z, ref P.x);
                    Fp2Mul(ref t1, ref T.x, ref P.z);
                    Fp2Sub(ref PZ_new, ref t0, ref t1);
                }
                uint TA_is_zero = Fp2IsZero(ref T.x);
                Fp2Select(ref PX_new, ref PX_new, ref P.z, TA_is_zero);
                Fp2Select(ref PZ_new, ref PZ_new, ref P.x, TA_is_zero);
                uint TB_is_zero = Fp2IsZero(ref T.z);
                Fp2Select(ref PX_new, ref PX_new, ref P.x, TB_is_zero);
                Fp2Select(ref PZ_new, ref PZ_new, ref P.z, TB_is_zero);
                Fp2Copy(ref P.x, ref PX_new);
                Fp2Copy(ref P.z, ref PZ_new);
            }

            private void CswapPoints(ref EcPoint P, ref EcPoint Q, ulong option)
            {
                Fp2Cswap(ref P.x, ref Q.x, (uint)option);
                Fp2Cswap(ref P.z, ref Q.z, (uint)option);
            }

            private void SelectPoint(ref EcPoint Q, ref EcPoint P1, ref EcPoint P2, ulong option)
            {
                Fp2Select(ref Q.x, ref P1.x, ref P2.x, (uint)option);
                Fp2Select(ref Q.z, ref P1.z, ref P2.z, (uint)option);
            }

            private int EcBiscalarMul(ref EcPoint res, scoped Span<ulong> scalarP, scoped Span<ulong> scalarQ, int kbits, ref EcBasis PQ,
                ref EcCurve curve)
            {
                uint pmq_invalid = Fp2IsZero(ref PQ.PmQ.z);
                if (pmq_invalid != 0)
                {
                    return 0;
                }
                if (kbits == 1)
                {
                    if ((EcIsTwoTorsion(ref PQ.P, ref curve) == 0) || (EcIsTwoTorsion(ref PQ.Q,
                        ref curve) == 0) || (EcIsTwoTorsion(ref PQ.PmQ, ref curve) == 0))
                    {
                        return 0;
                    }
                    ulong bP = scalarP[0] & 1UL;
                    ulong bQ = scalarQ[0] & 1UL;
                    EcPoint T0 = default;
                    EcPoint T1 = default;
                    EcPointInit(ref T0);
                    SelectPoint(ref T0, ref T0, ref PQ.Q, 0UL - bQ);
                    SelectPoint(ref T1, ref PQ.P, ref PQ.PmQ, 0UL - bQ);
                    SelectPoint(ref res, ref T0, ref T1, 0UL - bP);
                    return 1;
                }
                else
                {
                    EcCurve E = default;
                    EcCopyCurve(ref E, ref curve);
                    Ibz ibz_scalarP = default;
                    Ibz ibz_scalarQ = default;
                    IbzCopyBits(ref ibz_scalarP, scalarP, kbits);
                    IbzCopyBits(ref ibz_scalarQ, scalarQ, kbits);
                    uint a_is_zero = Fp2IsZero(ref curve.A);
                    if (a_is_zero == 0)
                    {
                        EcCurveNormalizeA24(ref E);
                    }
                    return XDBLMUL(ref res, ref PQ.P, ref ibz_scalarP, ref PQ.Q, ref ibz_scalarQ, ref PQ.PmQ, kbits, ref new Span<EcCurve>(ref E)[0]);
                }
            }

            private void EcCurveInit(ref EcCurve E)
            {
                Fp2SetZero(ref E.A);
                Fp2SetOne(ref E.C);
                EcPointInit(ref E.A24);
                E.is_A24_computed_and_normalized = false;
            }

            private void EcCurveNormalizeA24(ref EcCurve E)
            {
                if (!E.is_A24_computed_and_normalized)
                {
                    Fp2Add(ref E.A24.z, ref E.C, ref E.C);
                    Fp2Add(ref E.A24.x, ref E.A, ref E.A24.z);
                    Fp2Add(ref E.A24.z, ref E.A24.z, ref E.A24.z);
                    EcNormalizePoint(ref E.A24);
                    E.is_A24_computed_and_normalized = true;
                }
            }

            private void EcDbl(ref EcPoint res, ref EcPoint P, ref EcCurve curve)
            {
                if (curve.is_A24_computed_and_normalized)
                {
                    EcXDBLA24(ref res, ref P, ref curve.A24, true);
                }
                else
                {
                    EcXDBL(ref res, ref P, ref MemoryMarshal.Cast<EcCurve, EcPoint>(new Span<EcCurve>(ref curve))[0]);
                }
            }

            private void EcDblIter(ref EcPoint res, int n, ref EcPoint P, ref EcCurve curve)
            {
                if (n == 0)
                {
                    EcCopyPoint(ref res, ref P);
                    return;
                }
                if (n > 50)
                {
                    EcCurveNormalizeA24(ref curve);
                }
                if (curve.is_A24_computed_and_normalized)
                {
                    EcXDBLA24(ref res, ref P, ref curve.A24, true);
                    for (int i = 0; i < n - 1; i++)
                    {
                        EcXDBLA24(ref res, ref res, ref curve.A24, true);
                    }
                }
                else
                {
                    EcXDBL(ref res, ref P, ref MemoryMarshal.Cast<EcCurve, EcPoint>(new Span<EcCurve>(ref curve))[0]);
                    for (int i2 = 0; i2 < n - 1; i2++)
                    {
                        EcXDBL(ref res, ref res, ref MemoryMarshal.Cast<EcCurve, EcPoint>(new Span<EcCurve>(ref curve))[0]);
                    }
                }
            }

            private void EcDblIterBasis(ref EcBasis res, int n, ref EcBasis B, ref EcCurve curve)
            {
                EcDblIter(ref res.P, n, ref B.P, ref curve);
                EcDblIter(ref res.Q, n, ref B.Q, ref curve);
                EcDblIter(ref res.PmQ, n, ref B.PmQ, ref curve);
            }

            private uint EcHasZeroCoordinate(ref EcPoint P)
            {
                return Fp2IsZero(ref P.x) | Fp2IsZero(ref P.z);
            }

            private uint EcIsEqual(ref EcPoint P, ref EcPoint Q)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                uint l_zero = EcIsZero(ref P);
                uint r_zero = EcIsZero(ref Q);
                Fp2Mul(ref t0, ref P.x, ref Q.z);
                Fp2Mul(ref t1, ref P.z, ref Q.x);
                uint lr_equal = Fp2IsEqual(ref t0, ref t1);
                return l_zero & r_zero | ~l_zero & ~r_zero * lr_equal;
            }

            private uint EcIsTwoTorsion(ref EcPoint P, ref EcCurve E)
            {
                if (EcIsZero(ref P) != 0)
                {
                    return 0U;
                }
                uint x_is_zero = default;
                uint tmp_is_zero = default;
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                Fp2Add(ref t0, ref P.x, ref P.z);
                Fp2Sqr(ref t0, ref t0);
                Fp2Sub(ref t1, ref P.x, ref P.z);
                Fp2Sqr(ref t1, ref t1);
                Fp2Sub(ref t2, ref t0, ref t1);
                Fp2Add(ref t1, ref t0, ref t1);
                Fp2Mul(ref t2, ref t2, ref E.A);
                Fp2Mul(ref t1, ref t1, ref E.C);
                Fp2Add(ref t1, ref t1, ref t1);
                Fp2Add(ref t0, ref t1, ref t2);
                x_is_zero = Fp2IsZero(ref P.x);
                tmp_is_zero = Fp2IsZero(ref t0);
                return x_is_zero | tmp_is_zero;
            }

            private uint EcIsZero(ref EcPoint P)
            {
                return Fp2IsZero(ref P.z);
            }

            private void EcMul(ref EcPoint res, scoped Span<ulong> scalar, int kbits, ref EcPoint P, ref EcCurve curve)
            {
                if (kbits > 50)
                {
                    EcCurveNormalizeA24(ref curve);
                }
                XMUL(ref res, ref P, scalar, kbits, ref curve);
            }

            private void EcNormalizeCurve(ref EcCurve E)
            {
                Fp2Inv(ref E.C);
                Fp2Mul(ref E.A, ref E.A, ref E.C);
                Fp2SetOne(ref E.C);
            }

            private void EcNormalizeCurveAndA24(ref EcCurve E)
            {
                if (Fp2IsOne(ref E.C) == 0)
                {
                    EcNormalizeCurve(ref E);
                }
                if (!E.is_A24_computed_and_normalized)
                {
                    Fp2AddOne(ref E.A24.x, ref E.A);
                    Fp2AddOne(ref E.A24.x, ref E.A24.x);
                    FpCopy(ref E.A24.x.im, ref E.A.im);
                    Fp2Half(ref E.A24.x, ref E.A24.x);
                    Fp2Half(ref E.A24.x, ref E.A24.x);
                    Fp2SetOne(ref E.A24.z);
                    E.is_A24_computed_and_normalized = true;
                }
            }

            private void EcNormalizePoint(ref EcPoint P)
            {
                Fp2Inv(ref P.z);
                Fp2Mul(ref P.x, ref P.x, ref P.z);
                Fp2SetOne(ref P.z);
            }

            private void EcPointInit(ref EcPoint P)
            {
                Fp2SetOne(ref P.x);
                Fp2SetZero(ref P.z);
            }

            private void EcPointsToBaryCoordinates(ref EcBaryCoordinates uvw, ref EcPoint P, ref EcPoint Q, ref EcPoint PmQ)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                ExtensionElement t3 = default;
                Fp2Add(ref t0, ref P.x, ref P.z);
                Fp2Sub(ref t1, ref P.x, ref P.z);
                Fp2Add(ref t2, ref Q.x, ref Q.z);
                Fp2Sub(ref t3, ref Q.x, ref Q.z);
                Fp2Mul(ref t0, ref t0, ref t3);
                Fp2Mul(ref t1, ref t1, ref t2);
                Fp2Add(ref t2, ref t1, ref t0);
                Fp2Sub(ref t3, ref t1, ref t0);
                Fp2Mul(ref t0, ref PmQ.z, ref t2);
                Fp2Sqr(ref t0, ref t0);
                Fp2Mul(ref t1, ref t3, ref PmQ.x);
                Fp2Mul(ref t2, ref t3, ref PmQ.z);
                Fp2Sqr(ref t3, ref t1);
                Fp2Add(ref uvw.u, ref t3, ref t0);
                Fp2Sub(ref uvw.v, ref t3, ref t0);
                Fp2Mul(ref uvw.w, ref t1, ref t2);
                Fp2Add(ref uvw.w, ref uvw.w, ref uvw.w);
            }

            private void EcXADD(ref EcPoint R, ref EcPoint P, ref EcPoint Q, ref EcPoint PQ)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                ExtensionElement t3 = default;
                Fp2Add(ref t0, ref P.x, ref P.z);
                Fp2Sub(ref t1, ref P.x, ref P.z);
                Fp2Add(ref t2, ref Q.x, ref Q.z);
                Fp2Sub(ref t3, ref Q.x, ref Q.z);
                Fp2Mul(ref t0, ref t0, ref t3);
                Fp2Mul(ref t1, ref t1, ref t2);
                Fp2Add(ref t2, ref t0, ref t1);
                Fp2Sub(ref t3, ref t0, ref t1);
                Fp2Sqr(ref t2, ref t2);
                Fp2Sqr(ref t3, ref t3);
                Fp2Mul(ref t2, ref PQ.z, ref t2);
                Fp2Mul(ref R.z, ref PQ.x, ref t3);
                Fp2Copy(ref R.x, ref t2);
            }

            private void EcXDBL(ref EcPoint Q, ref EcPoint P, ref EcPoint AC)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                ExtensionElement t3 = default;
                Fp2Add(ref t0, ref P.x, ref P.z);
                Fp2Sqr(ref t0, ref t0);
                Fp2Sub(ref t1, ref P.x, ref P.z);
                Fp2Sqr(ref t1, ref t1);
                Fp2Sub(ref t2, ref t0, ref t1);
                Fp2Add(ref t3, ref AC.z, ref AC.z);
                Fp2Mul(ref t1, ref t1, ref t3);
                Fp2Add(ref t1, ref t1, ref t1);
                Fp2Mul(ref Q.x, ref t0, ref t1);
                Fp2Add(ref t0, ref t3, ref AC.x);
                Fp2Mul(ref t0, ref t0, ref t2);
                Fp2Add(ref t0, ref t0, ref t1);
                Fp2Mul(ref Q.z, ref t0, ref t2);
            }

            private void EcXDBLADD(ref EcPoint R, ref EcPoint S, ref EcPoint P, ref EcPoint Q, ref EcPoint PQ, ref EcPoint A24)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                Fp2Add(ref t0, ref P.x, ref P.z);
                Fp2Sub(ref t1, ref P.x, ref P.z);
                Fp2Sqr(ref R.x, ref t0);
                Fp2Sub(ref t2, ref Q.x, ref Q.z);
                Fp2Add(ref S.x, ref Q.x, ref Q.z);
                Fp2Mul(ref t0, ref t0, ref t2);
                Fp2Sqr(ref R.z, ref t1);
                Fp2Mul(ref t1, ref t1, ref S.x);
                Fp2Sub(ref t2, ref R.x, ref R.z);
                Fp2Mul(ref R.x, ref R.x, ref R.z);
                Fp2Mul(ref S.x, ref A24.x, ref t2);
                Fp2Sub(ref S.z, ref t0, ref t1);
                Fp2Add(ref R.z, ref R.z, ref S.x);
                Fp2Add(ref S.x, ref t0, ref t1);
                Fp2Mul(ref R.z, ref R.z, ref t2);
                Fp2Sqr(ref S.z, ref S.z);
                Fp2Sqr(ref S.x, ref S.x);
                Fp2Mul(ref S.z, ref S.z, ref PQ.x);
                Fp2Mul(ref S.x, ref S.x, ref PQ.z);
            }

            private void EcXDBLA24(ref EcPoint Q, ref EcPoint P, ref EcPoint A24, bool A24_normalized)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                Fp2Add(ref t0, ref P.x, ref P.z);
                Fp2Sqr(ref t0, ref t0);
                Fp2Sub(ref t1, ref P.x, ref P.z);
                Fp2Sqr(ref t1, ref t1);
                Fp2Sub(ref t2, ref t0, ref t1);
                if (!A24_normalized)
                {
                    Fp2Mul(ref t1, ref t1, ref A24.z);
                }
                Fp2Mul(ref Q.x, ref t0, ref t1);
                Fp2Mul(ref t0, ref t2, ref A24.x);
                Fp2Add(ref t0, ref t0, ref t1);
                Fp2Mul(ref Q.z, ref t0, ref t2);
            }

            private void EcXDBLE0(ref EcPoint Q, ref EcPoint P)
            {
                ExtensionElement t0 = default;
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                Fp2Add(ref t0, ref P.x, ref P.z);
                Fp2Sqr(ref t0, ref t0);
                Fp2Sub(ref t1, ref P.x, ref P.z);
                Fp2Sqr(ref t1, ref t1);
                Fp2Sub(ref t2, ref t0, ref t1);
                Fp2Add(ref t1, ref t1, ref t1);
                Fp2Mul(ref Q.x, ref t0, ref t1);
                Fp2Add(ref Q.z, ref t1, ref t2);
                Fp2Mul(ref Q.z, ref Q.z, ref t2);
            }

            private int XDBLMUL(ref EcPoint S, ref EcPoint P, ref Ibz k, ref EcPoint Q, ref Ibz l, ref EcPoint PQ, int kbits, ref EcCurve curve)
            {
                uint invalid_input = EcHasZeroCoordinate(ref P) | EcHasZeroCoordinate(ref Q) | EcHasZeroCoordinate(ref PQ);
                if (invalid_input != 0)
                {
                    return 0;
                }
                ulong bitk0 = (ulong)(1 & IbzIsOdd(ref k));
                ulong bitl0 = (ulong)(1 & IbzIsOdd(ref l));
                ulong maskk = 0UL - bitk0;
                ulong maskl = 0UL - bitl0;
                ulong sigma0 = bitk0 ^ 1UL;
                ulong sigma1 = bitl0 ^ 1UL;
                ulong evens = sigma0 + sigma1;
                ulong mevens = 0UL - (evens & 1UL);
                sigma0 &= mevens;
                sigma1 = (sigma1 & mevens) | (1UL & ~mevens);
                Ibz k_t = default;
                Ibz l_t = default;
                Ibz tmp = default;
                IbzSub(ref k_t, ref k, ref _ibzConstOne);
                IbzMod2exp(ref k_t, ref k_t, (uint)kbits);
                IbzSub(ref l_t, ref l, ref _ibzConstOne);
                IbzMod2exp(ref l_t, ref l_t, (uint)kbits);
                IbzCopy(new Span<Ibz>(ref tmp), ref k);
                IbzCswap(ref k_t, ref tmp, maskk);
                IbzCopy(new Span<Ibz>(ref tmp), ref l);
                IbzCswap(ref l_t, ref tmp, maskl);

                ulong k0 = k_t.limbs[0], k1 = k_t.limbs[1], k2 = k_t.limbs[2], k3 = k_t.limbs[3], k4 = k_t.limbs[4], k5 = k_t.limbs[5];
                ulong l0 = l_t.limbs[0], l1 = l_t.limbs[1], l2 = l_t.limbs[2], l3 = l_t.limbs[3], l4 = l_t.limbs[4], l5 = l_t.limbs[5];
                Span<byte> r = stackalloc byte[2 * kbits];
                ulong pre_sigma = 0UL;
                for (int i = 0; i < kbits; i++)
                {
                    maskk = 0UL - (sigma0 ^ pre_sigma);
                    ulong t0 = (k0 ^ l0) & maskk; k0 ^= t0; l0 ^= t0;
                    ulong t1 = (k1 ^ l1) & maskk; k1 ^= t1; l1 ^= t1;
                    ulong t2 = (k2 ^ l2) & maskk; k2 ^= t2; l2 ^= t2;
                    ulong t3 = (k3 ^ l3) & maskk; k3 ^= t3; l3 ^= t3;
                    ulong t4 = (k4 ^ l4) & maskk; k4 ^= t4; l4 ^= t4;
                    ulong t5 = (k5 ^ l5) & maskk; k5 ^= t5; l5 ^= t5;

                    ulong bs1_ip1;
                    ulong bs2_ip1;
                    if (i == kbits - 1)
                    {
                        bs1_ip1 = 0UL;
                        bs2_ip1 = 0UL;
                    }
                    else
                    {
                        bs1_ip1 = k0 & 1UL;
                        k0 = (k0 >> 1) | (k1 << 63);
                        k1 = (k1 >> 1) | (k2 << 63);
                        k2 = (k2 >> 1) | (k3 << 63);
                        k3 = (k3 >> 1) | (k4 << 63);
                        k4 = (k4 >> 1) | (k5 << 63);
                        k5 >>= 1;

                        bs2_ip1 = l0 & 1UL;
                        l0 = (l0 >> 1) | (l1 << 63);
                        l1 = (l1 >> 1) | (l2 << 63);
                        l2 = (l2 >> 1) | (l3 << 63);
                        l3 = (l3 >> 1) | (l4 << 63);
                        l4 = (l4 >> 1) | (l5 << 63);
                        l5 >>= 1;
                    }
                    ulong r0 = (k0 & 1UL) ^ bs1_ip1;
                    ulong r1 = (l0 & 1UL) ^ bs2_ip1;
                    r[2 * i] = (byte)r0;
                    r[2 * i + 1] = (byte)r1;
                    pre_sigma = sigma0;
                    maskk = 0UL - r1;
                    ulong swap = (sigma0 ^ sigma1) & maskk;
                    sigma0 ^= swap;
                    sigma1 ^= swap;
                }

                EcPoint DIFF1a = default;
                EcPoint DIFF1b = default;
                EcPoint DIFF2a = default;
                EcPoint DIFF2b = default;
                Span<EcPoint> R = stackalloc EcPoint[3];
                R.Clear();
                Span<EcPoint> T = stackalloc EcPoint[3];
                T.Clear();
                EcPointInit(ref R[0]);
                maskk = 0UL - sigma0;
                SelectPoint(ref R[1], ref P, ref Q, maskk);
                SelectPoint(ref R[2], ref Q, ref P, maskk);
                Fp2Copy(ref DIFF1a.x, ref R[1].x);
                Fp2Copy(ref DIFF1a.z, ref R[1].z);
                Fp2Copy(ref DIFF1b.x, ref R[2].x);
                Fp2Copy(ref DIFF1b.z, ref R[2].z);
                EcXADD(ref R[2], ref R[1], ref R[2], ref PQ);
                uint invalid_sum = EcHasZeroCoordinate(ref R[2]);
                if (invalid_sum != 0)
                {
                    return 0;
                }
                Fp2Copy(ref DIFF2a.x, ref R[2].x);
                Fp2Copy(ref DIFF2a.z, ref R[2].z);
                Fp2Copy(ref DIFF2b.x, ref PQ.x);
                Fp2Copy(ref DIFF2b.z, ref PQ.z);
                int A_is_zero = (int)Fp2IsZero(ref curve.A);
                for (int i = kbits - 1; i >= 0; i--)
                {
                    ulong r0 = r[2 * i];
                    ulong r1 = r[2 * i + 1];
                    ulong h = r0 + r1;
                    maskk = 0UL - (h & 1UL);
                    SelectPoint(ref T[0], ref R[0], ref R[1], maskk);
                    maskk = 0UL - (h >> 1);
                    SelectPoint(ref T[0], ref T[0], ref R[2], maskk);
                    if (A_is_zero != 0)
                    {
                        EcXDBLE0(ref T[0], ref T[0]);
                    }
                    else
                    {
                        EcXDBLA24(ref T[0], ref T[0], ref curve.A24, true);
                    }
                    maskk = 0UL - r1;
                    SelectPoint(ref T[1], ref R[0], ref R[1], maskk);
                    SelectPoint(ref T[2], ref R[1], ref R[2], maskk);
                    CswapPoints(ref DIFF1a, ref DIFF1b, maskk);
                    EcXADD(ref T[1], ref T[1], ref T[2], ref DIFF1a);
                    EcXADD(ref T[2], ref R[0], ref R[2], ref DIFF2a);
                    maskk = 0UL - (h & 1UL);
                    CswapPoints(ref DIFF2a, ref DIFF2b, maskk);
                    EcCopyPoint(ref R[0], ref T[0]);
                    EcCopyPoint(ref R[1], ref T[1]);
                    EcCopyPoint(ref R[2], ref T[2]);
                }
                SelectPoint(ref S, ref R[0], ref R[1], mevens);
                maskk = 0UL - (bitk0 & bitl0);
                SelectPoint(ref S, ref S, ref R[2], maskk);
                return 1;
            }

            private void XMUL(ref EcPoint Q, ref EcPoint P, scoped Span<ulong> k, int kbits, ref EcCurve curve)
            {
                EcPoint R0 = default;
                EcPoint R1 = default;
                EcPoint A24 = default;
                ulong mask = default;
                uint bit = default;
                uint prevbit = 0U;
                uint swap = default;
                if (!curve.is_A24_computed_and_normalized)
                {
                    Fp2Add(ref A24.x, ref curve.C, ref curve.C);
                    Fp2Add(ref A24.z, ref A24.x, ref A24.x);
                    Fp2Add(ref A24.x, ref A24.x, ref curve.A);
                }
                else
                {
                    Fp2Copy(ref A24.x, ref curve.A24.x);
                    Fp2Copy(ref A24.z, ref curve.A24.z);
                }
                EcPointInit(ref R0);
                Fp2Copy(ref R1.x, ref P.x);
                Fp2Copy(ref R1.z, ref P.z);
                for (int i = kbits - 1; i >= 0; i--)
                {
                    bit = (uint)(k[i >> 6] >> (i & 63) & 1UL);
                    swap = bit ^ prevbit;
                    prevbit = bit;
                    mask = 0UL - (ulong)swap;
                    CswapPoints(ref R0, ref R1, mask);
                    EcXDBLADD(ref R0, ref R1, ref R0, ref R1, ref P, ref A24);
                }
                swap = 0U ^ prevbit;
                mask = 0UL - (ulong)swap;
                CswapPoints(ref R0, ref R1, mask);
                Fp2Copy(ref Q.x, ref R0.x);
                Fp2Copy(ref Q.z, ref R0.z);
            }

            private void EcApplyIsomorphism(ref EcPoint P, ref EcChangeCoordMatrix M)
            {
                ExtensionElement x = default;
                ExtensionElement z = default;
                ExtensionElement u = default;
                ExtensionElement v = default;
                Fp2Mul(ref x, ref P.x, ref M.a);
                Fp2Mul(ref z, ref P.z, ref M.b);
                Fp2Mul(ref u, ref P.x, ref M.c);
                Fp2Mul(ref v, ref P.z, ref M.d);
                Fp2Add(ref P.x, ref x, ref z);
                Fp2Add(ref P.z, ref u, ref v);
            }

            private void EcComputeMontgomeryCoefficient(ref EcPoint mont, ref EcPoint th)
            {
                ExtensionElement xx = default;
                ExtensionElement zz = default;
                Fp2Sqr(ref xx, ref th.x);
                Fp2Sqr(ref zz, ref th.z);
                Fp2Sqr(ref xx, ref xx);
                Fp2Sqr(ref zz, ref zz);
                Fp2Add(ref mont.x, ref xx, ref zz);
                Fp2Sub(ref mont.z, ref xx, ref zz);
                Fp2Add(ref mont.x, ref mont.x, ref mont.x);
            }

            private byte EcFindMaxCoefficientInList(ref ExtensionElement max, scoped Span<ExtensionElement> list, byte len)
            {
                uint max_index = 0U;
                uint ctl = default;
                Fp2Copy(ref max, ref list[0]);
                for (byte i = (byte)1; (int)i < (int)len; i++)
                {
                    ctl = Fp2LessThan(ref max, ref list[i]);
                    Fp2Select(ref max, ref max, ref list[i], ctl);
                    max_index = max_index ^ (max_index ^ (uint)i) & ctl;
                }
                return (byte)max_index;
            }

            private bool EcThetaToMontgomery(ref EcCurve E, scoped Span<EcChangeCoordMatrix> M, ref EcPoint th)
            {
                EcPoint mont1 = default;
                EcPoint mont2 = default;
                EcPoint mont3 = default;
                EcPoint th2 = default;
                EcPoint th3 = default;
                ExtensionElement ma = default;
                ExtensionElement mb = default;
                ExtensionElement ia = default;
                ExtensionElement ib = default;
                Span<ExtensionElement> Montgomery_coefs = stackalloc ExtensionElement[6];
                Montgomery_coefs.Clear();
                Fp2Neg(ref ma, ref th.x);
                Fp2Neg(ref mb, ref th.z);
                Fp2MulByI(ref ia, ref th.x, 0U);
                Fp2MulByI(ref ib, ref th.z, 0U);
                EcCurveInit(ref E);
                EcComputeMontgomeryCoefficient(ref mont1, ref th);
                Fp2Add(ref th2.x, ref th.x, ref th.z);
                Fp2Sub(ref th2.z, ref th.x, ref th.z);
                EcComputeMontgomeryCoefficient(ref mont2, ref th2);
                Fp2Add(ref th3.x, ref ia, ref th.z);
                Fp2Add(ref th3.z, ref th.x, ref ib);
                EcComputeMontgomeryCoefficient(ref mont3, ref th3);
                Fp2Copy(ref Montgomery_coefs[0], ref mont1.z);
                Fp2Copy(ref Montgomery_coefs[1], ref mont2.z);
                Fp2Copy(ref Montgomery_coefs[2], ref mont3.z);
                Fp2BatchedInv(Montgomery_coefs, 3);
                uint coef_is_zero = Fp2IsZero(ref Montgomery_coefs[0]);
                if (coef_is_zero != 0)
                {
                    return false;
                }
                Fp2Mul(ref Montgomery_coefs[0], ref mont1.x, ref Montgomery_coefs[0]);
                Fp2Mul(ref Montgomery_coefs[1], ref mont2.x, ref Montgomery_coefs[1]);
                Fp2Mul(ref Montgomery_coefs[2], ref mont3.x, ref Montgomery_coefs[2]);
                Fp2Neg(ref Montgomery_coefs[3], ref Montgomery_coefs[0]);
                Fp2Neg(ref Montgomery_coefs[4], ref Montgomery_coefs[1]);
                Fp2Neg(ref Montgomery_coefs[5], ref Montgomery_coefs[2]);
                byte max = EcFindMaxCoefficientInList(ref E.A, Montgomery_coefs, (byte)6);
                EcNormalizeCurveAndA24(ref E);
                if (!M.IsEmpty)
                {
                    Fp2Select(ref M[0].a, ref th.z, ref ma, (uint)(-((int)max == 1 || (int)max == 4 ? 1 : 0)));
                    Fp2Select(ref M[0].a, ref M[0].a, ref ia, (uint)(-((int)max == 2 || (int)max == 5 ? 1 : 0)));
                    Fp2Select(ref M[0].b, ref th.x, ref th.z, (uint)(-((int)max == 1 || (int)max == 4 ? 1 : 0)));
                    Fp2Select(ref M[0].b, ref M[0].b, ref ib, (uint)(-((int)max == 2 || (int)max == 5 ? 1 : 0)));
                    Fp2Select(ref M[0].c, ref th.z, ref mb, (uint)(-((int)max == 2 || (int)max == 3 || (int)max == 4 ? 1 : 0)));
                    Fp2Select(ref M[0].d, ref th.x, ref ma, (uint)(-((int)max == 0 || (int)max == 1 || (int)max == 5 ? 1 : 0)));
                }
                return true;
            }
        }
    }
}
