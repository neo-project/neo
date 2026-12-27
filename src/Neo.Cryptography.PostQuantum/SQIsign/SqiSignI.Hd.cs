// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Hd.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/hd/ref/lvlx/gluing.c
// src/hd/ref/lvlx/hd.c
// src/hd/ref/lvlx/splitting.c
// src/hd/ref/lvlx/theta_isogenies.c
// src/hd/ref/lvlx/theta_structure.c

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void BatchEcNormalisePoints(scoped Span<EcPoint> Pts, byte len)
            {
                Span<ExtensionElement> mem = stackalloc ExtensionElement[(int)len];
                mem.Clear();
                byte i = default;
                for (i = (byte)0; (int)i < (int)len; i++)
                {
                    Fp2Copy(ref mem[i], ref Pts[i].z);
                }
                Fp2BatchedInv(mem, (int)len);
                for (i = (byte)0; (int)i < (int)len; i++)
                {
                    Fp2Mul(ref Pts[i].x, ref Pts[i].x, ref mem[i]);
                    Fp2SetOne(ref Pts[i].z);
                }
            }

            private void ComputeSymmetricElement(ref GluingSymmetricElementBasis basis, ref EcPoint T1_4, ref EcPoint T2_4)
            {
                ExtensionElement r1 = default;
                ExtensionElement r2 = default;
                ExtensionElement s1 = default;
                ExtensionElement s2 = default;
                ExtensionElement tmp1 = default;
                ExtensionElement tmp2 = default;
                uint pos = 255U;
                Fp2Add(ref r1, ref T1_4.x, ref T1_4.z);
                Fp2Sub(ref s1, ref T1_4.x, ref T1_4.z);
                Fp2Add(ref r2, ref T2_4.x, ref T2_4.z);
                Fp2Sub(ref s2, ref T2_4.x, ref T2_4.z);
                pos ^= (pos ^ 0U) & Fp2IsZero(ref s1);
                pos ^= (pos ^ 1U) & Fp2IsZero(ref r1);
                pos ^= (pos ^ 2U) & Fp2IsZero(ref s2);
                pos ^= (pos ^ 3U) & Fp2IsZero(ref r2);
                Fp2Mul(ref s2, ref r1, ref s2);
                Fp2MulByI(ref r1, ref s2, 1U);
                Fp2Mul(ref r2, ref r2, ref s1);
                Fp2Add(ref s1, ref r1, ref r2);
                Fp2Sub(ref s2, ref r1, ref r2);
                pos ^= (pos ^ 4U) & Fp2IsZero(ref s1);
                pos ^= (pos ^ 5U) & Fp2IsZero(ref s2);
                Fp2Copy(ref tmp1, ref T1_4.x);
                Fp2Copy(ref tmp2, ref T1_4.z);
                Fp2Select(ref tmp1, ref tmp1, ref T2_4.x, CtEqMask(pos >> 1, 0U));
                Fp2Select(ref tmp2, ref tmp2, ref T2_4.z, CtEqMask(pos >> 1, 0U));
                Fp2Sqr(ref s1, ref tmp1);
                Fp2Sqr(ref s2, ref tmp2);
                Fp2Sub(ref basis.delta, ref s1, ref s2);
                Fp2Add(ref r1, ref s1, ref s2);
                Fp2Mul(ref r2, ref tmp1, ref tmp2);
                Fp2Add(ref r2, ref r2, ref r2);
                Fp2Neg(ref basis.g1.s00, ref r1);
                Fp2Copy(ref basis.g1.s01, ref r2);
                Fp2Neg(ref basis.g1.s10, ref r2);
                Fp2SetZero(ref basis.g2.s00);
                Fp2Neg(ref basis.g2.s01, ref basis.delta);
                Fp2Select(ref basis.g2.s01, ref basis.g2.s01, ref basis.delta, 0U - (pos & 1U));
                Fp2Copy(ref basis.g2.s10, ref basis.g2.s01);
                Fp2Cswap(ref basis.g1.s00, ref basis.g2.s00, CtEqMask(pos >> 1, 0U));
                Fp2Cswap(ref basis.g1.s01, ref basis.g2.s01, CtEqMask(pos >> 1, 0U));
                Fp2Cswap(ref basis.g1.s10, ref basis.g2.s10, CtEqMask(pos >> 1, 0U));
                uint flg1 = (CtEqMask(pos, 0U) | CtEqMask(pos, 3U) | CtEqMask(pos, 4U)) & 1U;
                uint flg2 = (CtEqMask(pos, 1U) | CtEqMask(pos, 2U) | CtEqMask(pos, 5U)) & 1U;
                Fp2MulByI(ref basis.g3.s00, ref r2, flg1);
                Fp2MulByI(ref basis.g3.s01, ref r1, flg2);
                Fp2MulByI(ref basis.g3.s10, ref r1, flg1);
                Fp2Cswap(ref basis.g2.s00, ref basis.g3.s00, CtEqMask(pos >> 1, 2U));
                Fp2Cswap(ref basis.g2.s01, ref basis.g3.s01, CtEqMask(pos >> 1, 2U));
                Fp2Cswap(ref basis.g2.s10, ref basis.g3.s10, CtEqMask(pos >> 1, 2U));
            }

            private uint CtEqMask(uint a, uint b)
            {
                uint d = a ^ b;
                return ((d | 0U - d) >> 31) - 1U;
            }

            private void GluingApplyChangeCoord(ref ThetaPoint res, ref GluingChangeCoordMatrix M, ref ThetaPoint P, bool Pt_not_zero)
            {
                ExtensionElement x1 = default;
                ThetaPoint temp = default;
                Fp2Mul(ref temp.x, ref P.x, ref M.m[0][0]);
                Fp2Mul(ref x1, ref P.y, ref M.m[0][1]);
                Fp2Add(ref temp.x, ref temp.x, ref x1);
                Fp2Mul(ref x1, ref P.z, ref M.m[0][2]);
                Fp2Add(ref temp.x, ref temp.x, ref x1);
                Fp2Mul(ref temp.y, ref P.x, ref M.m[1][0]);
                Fp2Mul(ref x1, ref P.y, ref M.m[1][1]);
                Fp2Add(ref temp.y, ref temp.y, ref x1);
                Fp2Mul(ref x1, ref P.z, ref M.m[1][2]);
                Fp2Add(ref temp.y, ref temp.y, ref x1);
                Fp2Mul(ref temp.z, ref P.x, ref M.m[2][0]);
                Fp2Mul(ref x1, ref P.y, ref M.m[2][1]);
                Fp2Add(ref temp.z, ref temp.z, ref x1);
                Fp2Mul(ref x1, ref P.z, ref M.m[2][2]);
                Fp2Add(ref temp.z, ref temp.z, ref x1);
                Fp2Mul(ref temp.t, ref P.x, ref M.m[3][0]);
                Fp2Mul(ref x1, ref P.y, ref M.m[3][1]);
                Fp2Add(ref temp.t, ref temp.t, ref x1);
                Fp2Mul(ref x1, ref P.z, ref M.m[3][2]);
                Fp2Add(ref temp.t, ref temp.t, ref x1);
                if (Pt_not_zero)
                {
                    Fp2Mul(ref x1, ref P.t, ref M.m[0][3]);
                    Fp2Add(ref temp.x, ref temp.x, ref x1);
                    Fp2Mul(ref x1, ref P.t, ref M.m[1][3]);
                    Fp2Add(ref temp.y, ref temp.y, ref x1);
                    Fp2Mul(ref x1, ref P.t, ref M.m[2][3]);
                    Fp2Add(ref temp.z, ref temp.z, ref x1);
                    Fp2Mul(ref x1, ref P.t, ref M.m[3][3]);
                    Fp2Add(ref temp.t, ref temp.t, ref x1);
                }
                Fp2Copy(ref res.x, ref temp.x);
                Fp2Copy(ref res.y, ref temp.y);
                Fp2Copy(ref res.z, ref temp.z);
                Fp2Copy(ref res.t, ref temp.t);
            }

            private void GluingDoubleKernelCouplePoints(ref ThetaCouplePoint @out, ref ThetaCouplePoint @in, ref EcPoint diff, int pow2, ref EcCurve E)
            {
                GluingLadder(ref @out.P1, ref @out.P2, ref @in.P1, ref @in.P2, ref diff, pow2, ref E);
            }

            private void GluingSpecialXDBLADD(ref EcPoint R, ref EcPoint S, ref EcPoint P, ref EcPoint Q, ref EcPoint PQ, ref EcPoint A24)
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
            }

            private void GluingBasisCompute(ref GluingChangeCoordMatrix M, ref ThetaCouplePoint K1_4, ref ThetaCouplePoint K2_4)
            {
                GluingSymmetricElementBasis Basis_1 = default;
                GluingSymmetricElementBasis Basis_2 = default;
                ExtensionElement delta12 = default;
                ExtensionElement tmp1 = default;
                ComputeSymmetricElement(ref Basis_1, ref K1_4.P1, ref K2_4.P1);
                ComputeSymmetricElement(ref Basis_2, ref K1_4.P2, ref K2_4.P2);
                Fp2Mul(ref delta12, ref Basis_1.delta, ref Basis_2.delta);
                Fp2Copy(ref M.m[0][0], ref delta12);
                Fp2Mul(ref tmp1, ref Basis_1.g1.s00, ref Basis_2.g1.s00);
                Fp2Add(ref M.m[0][0], ref M.m[0][0], ref tmp1);
                Fp2Mul(ref tmp1, ref Basis_1.g2.s00, ref Basis_2.g2.s00);
                Fp2Add(ref M.m[0][0], ref M.m[0][0], ref tmp1);
                Fp2Mul(ref tmp1, ref Basis_1.g3.s00, ref Basis_2.g3.s00);
                Fp2Sub(ref M.m[0][0], ref M.m[0][0], ref tmp1);
                Fp2Mul(ref M.m[0][1], ref Basis_1.g1.s00, ref Basis_2.g1.s01);
                Fp2Mul(ref tmp1, ref Basis_1.g2.s00, ref Basis_2.g2.s01);
                Fp2Add(ref M.m[0][1], ref M.m[0][1], ref tmp1);
                Fp2Mul(ref tmp1, ref Basis_1.g3.s00, ref Basis_2.g3.s01);
                Fp2Sub(ref M.m[0][1], ref M.m[0][1], ref tmp1);
                Fp2Mul(ref M.m[0][2], ref Basis_1.g1.s01, ref Basis_2.g1.s00);
                Fp2Mul(ref tmp1, ref Basis_1.g2.s01, ref Basis_2.g2.s00);
                Fp2Add(ref M.m[0][2], ref M.m[0][2], ref tmp1);
                Fp2Mul(ref tmp1, ref Basis_1.g3.s01, ref Basis_2.g3.s00);
                Fp2Sub(ref M.m[0][2], ref M.m[0][2], ref tmp1);
                Fp2Mul(ref M.m[0][3], ref Basis_1.g1.s01, ref Basis_2.g1.s01);
                Fp2Mul(ref tmp1, ref Basis_1.g2.s01, ref Basis_2.g2.s01);
                Fp2Add(ref M.m[0][3], ref M.m[0][3], ref tmp1);
                Fp2Mul(ref tmp1, ref Basis_1.g3.s01, ref Basis_2.g3.s01);
                Fp2Sub(ref M.m[0][3], ref M.m[0][3], ref tmp1);
                Fp2Mul(ref M.m[1][0], ref Basis_2.g2.s00, ref M.m[0][0]);
                Fp2Mul(ref tmp1, ref Basis_2.g2.s10, ref M.m[0][1]);
                Fp2Add(ref M.m[1][0], ref M.m[1][0], ref tmp1);
                Fp2Mul(ref M.m[1][1], ref Basis_2.g2.s01, ref M.m[0][0]);
                Fp2Mul(ref tmp1, ref Basis_2.g2.s00, ref M.m[0][1]);
                Fp2Sub(ref M.m[1][1], ref M.m[1][1], ref tmp1);
                Fp2Mul(ref M.m[1][2], ref Basis_2.g2.s00, ref M.m[0][2]);
                Fp2Mul(ref tmp1, ref Basis_2.g2.s10, ref M.m[0][3]);
                Fp2Add(ref M.m[1][2], ref M.m[1][2], ref tmp1);
                Fp2Mul(ref M.m[1][3], ref Basis_2.g2.s01, ref M.m[0][2]);
                Fp2Mul(ref tmp1, ref Basis_2.g2.s00, ref M.m[0][3]);
                Fp2Sub(ref M.m[1][3], ref M.m[1][3], ref tmp1);
                Fp2Mul(ref M.m[2][0], ref Basis_1.g1.s00, ref M.m[0][0]);
                Fp2Mul(ref tmp1, ref Basis_1.g1.s10, ref M.m[0][2]);
                Fp2Add(ref M.m[2][0], ref M.m[2][0], ref tmp1);
                Fp2Mul(ref M.m[2][1], ref Basis_1.g1.s00, ref M.m[0][1]);
                Fp2Mul(ref tmp1, ref Basis_1.g1.s10, ref M.m[0][3]);
                Fp2Add(ref M.m[2][1], ref M.m[2][1], ref tmp1);
                Fp2Mul(ref M.m[2][2], ref Basis_1.g1.s01, ref M.m[0][0]);
                Fp2Mul(ref tmp1, ref Basis_1.g1.s00, ref M.m[0][2]);
                Fp2Sub(ref M.m[2][2], ref M.m[2][2], ref tmp1);
                Fp2Mul(ref M.m[2][3], ref Basis_1.g1.s01, ref M.m[0][1]);
                Fp2Mul(ref tmp1, ref Basis_1.g1.s00, ref M.m[0][3]);
                Fp2Sub(ref M.m[2][3], ref M.m[2][3], ref tmp1);
                Fp2Mul(ref M.m[3][0], ref Basis_1.g1.s00, ref M.m[1][0]);
                Fp2Mul(ref tmp1, ref Basis_1.g1.s10, ref M.m[1][2]);
                Fp2Add(ref M.m[3][0], ref M.m[3][0], ref tmp1);
                Fp2Mul(ref M.m[3][1], ref Basis_1.g1.s00, ref M.m[1][1]);
                Fp2Mul(ref tmp1, ref Basis_1.g1.s10, ref M.m[1][3]);
                Fp2Add(ref M.m[3][1], ref M.m[3][1], ref tmp1);
                Fp2Mul(ref M.m[3][2], ref Basis_1.g1.s01, ref M.m[1][0]);
                Fp2Mul(ref tmp1, ref Basis_1.g1.s00, ref M.m[1][2]);
                Fp2Sub(ref M.m[3][2], ref M.m[3][2], ref tmp1);
                Fp2Mul(ref M.m[3][3], ref Basis_1.g1.s01, ref M.m[1][1]);
                Fp2Mul(ref tmp1, ref Basis_1.g1.s00, ref M.m[1][3]);
                Fp2Sub(ref M.m[3][3], ref M.m[3][3], ref tmp1);
                for (byte i = (byte)0; (int)i < 4; i++)
                {
                    Fp2Mul(ref M.m[0][i], ref M.m[0][i], ref delta12);
                    Fp2Mul(ref M.m[1][i], ref M.m[1][i], ref Basis_1.delta);
                    Fp2Mul(ref M.m[2][i], ref M.m[2][i], ref Basis_2.delta);
                }
            }

            private int GluingCompute(ref ThetaGluing @out, ref ThetaCoupleCurve E12, ref ThetaCouplePoint K1_8, ref ThetaCouplePoint K2_8,
                bool dual_codomain_bool, bool verify)
            {
                ThetaCouplePoint K1_4 = default;
                ThetaCouplePoint K2_4 = default;
                ThetaCouplePoint K1_2 = default;
                ThetaCouplePoint K2_2 = default;
                ThetaDblCouplePoint(ref K1_4, ref K1_8, ref E12);
                ThetaDblCouplePoint(ref K2_4, ref K2_8, ref E12);
                ThetaDblCouplePoint(ref K1_2, ref K1_4, ref E12);
                ThetaDblCouplePoint(ref K2_2, ref K2_4, ref E12);
                if (verify)
                {
                    if (VerifyTwoTorsion(ref K1_2, ref K2_2, ref E12) == 0)
                    {
                        return 0;
                    }
                }
                GluingBasisCompute(ref @out.M, ref K1_4, ref K2_4);
                ThetaPoint TT1 = default;
                ThetaPoint TT2 = default;
                GluingCouplePointToTheta(ref TT1, ref @out.M, ref K1_8);
                GluingCouplePointToTheta(ref TT2, ref @out.M, ref K2_8);
                ToSquaredTheta(ref TT1, ref TT1);
                ToSquaredTheta(ref TT2, ref TT2);
                uint t_coords_zero = Fp2IsZero(ref TT1.t) & Fp2IsZero(ref TT2.t);
                if (t_coords_zero == 0)
                {
                    return 0;
                }
                uint proj_factor_zero = Fp2IsZero(ref TT1.x) | Fp2IsZero(ref TT2.x) | Fp2IsZero(ref TT1.y) | Fp2IsZero(ref TT2.z) | Fp2IsZero(ref TT1.z);
                if (proj_factor_zero != 0)
                {
                    return 0;
                }
                Fp2Mul(ref @out.codomain.x, ref TT1.x, ref TT2.x);
                Fp2Mul(ref @out.codomain.y, ref TT1.y, ref TT2.x);
                Fp2Mul(ref @out.codomain.z, ref TT1.x, ref TT2.z);
                Fp2SetZero(ref @out.codomain.t);
                Fp2Mul(ref @out.inv_dual_theta_null.x, ref TT1.y, ref TT2.z);
                Fp2Copy(ref @out.inv_dual_theta_null.y, ref @out.codomain.z);
                Fp2Copy(ref @out.inv_dual_theta_null.z, ref @out.codomain.y);
                Fp2SetZero(ref @out.inv_dual_theta_null.t);
                Fp2Mul(ref @out.inv_imageK1_8.x, ref TT1.z, ref @out.inv_dual_theta_null.z);
                Fp2Mul(ref @out.inv_imageK1_8.z, ref TT1.x, ref @out.inv_dual_theta_null.x);
                Fp2Copy(ref @out.inv_imageK1_8.y, ref @out.inv_imageK1_8.x);
                Fp2Copy(ref @out.inv_imageK1_8.t, ref @out.inv_imageK1_8.z);
                Fp2Mul(ref @out.inv_imageK2_8.x, ref TT2.y, ref @out.inv_dual_theta_null.y);
                Fp2Mul(ref @out.inv_imageK2_8.y, ref TT2.x, ref @out.inv_dual_theta_null.x);
                Fp2Copy(ref @out.inv_imageK2_8.z, ref @out.inv_imageK2_8.x);
                Fp2Copy(ref @out.inv_imageK2_8.t, ref @out.inv_imageK2_8.y);
                if (!dual_codomain_bool)
                {
                    ThetaHadamard(ref @out.codomain, ref @out.codomain);
                }
                return 1;
            }

            private void GluingCouplePointToTheta(ref ThetaPoint @out, ref GluingChangeCoordMatrix M, ref ThetaCouplePoint T)
            {
                ThetaPoint null_point = default;
                Fp2Mul(ref null_point.x, ref T.P1.x, ref T.P2.x);
                Fp2Mul(ref null_point.y, ref T.P1.x, ref T.P2.z);
                Fp2Mul(ref null_point.z, ref T.P2.x, ref T.P1.z);
                Fp2Mul(ref null_point.t, ref T.P1.z, ref T.P2.z);
                GluingApplyChangeCoord(ref @out, ref M, ref null_point, true);
            }

            private void GluingEvalPointBary(ref ThetaPoint image, ref EcBaryCoordinates add_comp1, ref EcBaryCoordinates add_comp2,
                ref ThetaGluing phi, ref ThetaPoint aux_point_inv, bool dual_codomain_bool)
            {
                ThetaPoint T1 = default;
                ThetaPoint T2 = default;
                Fp2Mul(ref T1.x, ref add_comp1.u, ref add_comp2.u);
                Fp2Mul(ref T2.t, ref add_comp1.v, ref add_comp2.v);
                Fp2Add(ref T1.x, ref T1.x, ref T2.t);
                Fp2Mul(ref T1.y, ref add_comp1.u, ref add_comp2.w);
                Fp2Mul(ref T1.z, ref add_comp1.w, ref add_comp2.u);
                Fp2Mul(ref T1.t, ref add_comp1.w, ref add_comp2.w);
                Fp2Add(ref T2.x, ref add_comp1.u, ref add_comp1.v);
                Fp2Add(ref T2.y, ref add_comp2.u, ref add_comp2.v);
                Fp2Mul(ref T2.x, ref T2.x, ref T2.y);
                Fp2Sub(ref T2.x, ref T2.x, ref T1.x);
                Fp2Mul(ref T2.y, ref add_comp1.v, ref add_comp2.w);
                Fp2Mul(ref T2.z, ref add_comp1.w, ref add_comp2.v);
                Fp2SetZero(ref T2.t);
                GluingApplyChangeCoord(ref T1, ref phi.M, ref T1, true);
                GluingApplyChangeCoord(ref T2, ref phi.M, ref T2, false);
                PointwiseSquare(ref T1, ref T1);
                PointwiseSquare(ref T2, ref T2);
                Fp2Sub(ref T1.x, ref T1.x, ref T2.x);
                Fp2Sub(ref T1.y, ref T1.y, ref T2.y);
                Fp2Sub(ref T1.z, ref T1.z, ref T2.z);
                Fp2Sub(ref T1.t, ref T1.t, ref T2.t);
                ThetaHadamard(ref T1, ref T1);
                Fp2Mul(ref image.x, ref T1.x, ref aux_point_inv.x);
                Fp2Mul(ref image.y, ref T1.y, ref aux_point_inv.y);
                Fp2Mul(ref image.z, ref T1.z, ref aux_point_inv.z);
                Fp2Mul(ref image.t, ref T1.t, ref aux_point_inv.t);
                if (!dual_codomain_bool)
                {
                    ThetaHadamard(ref image, ref image);
                }
            }

            private int GluingEvalPointSpecialCase(ref ThetaPoint image, ref ThetaCouplePoint P, ref ThetaGluing phi, bool dual_codomain_bool)
            {
                ThetaPoint T = default;
                GluingCouplePointToTheta(ref T, ref phi.M, ref P);
                ToSquaredTheta(ref T, ref T);
                uint t_coord_zero = Fp2IsZero(ref T.t);
                if (t_coord_zero == 0)
                {
                    return 0;
                }
                Fp2Mul(ref image.x, ref T.x, ref phi.inv_dual_theta_null.x);
                Fp2Mul(ref image.y, ref T.y, ref phi.inv_dual_theta_null.y);
                Fp2Mul(ref image.z, ref T.z, ref phi.inv_dual_theta_null.z);
                Fp2SetZero(ref image.t);
                if (!dual_codomain_bool)
                {
                    ThetaHadamard(ref image, ref image);
                }
                return 1;
            }

            private void GluingLadder(ref EcPoint Reven, ref EcPoint Rodd, ref EcPoint P, ref EcPoint Q, ref EcPoint PmQ, int pow2, ref EcCurve curve)
            {
                EcPoint R0 = default;
                EcPoint R1 = default;
                Fp2Copy(ref R1.x, ref P.x);
                Fp2Copy(ref R1.z, ref P.z);
                Fp2Copy(ref R0.x, ref Q.x);
                Fp2Copy(ref R0.z, ref Q.z);
                for (int i = pow2; i > 0; i--)
                {
                    GluingSpecialXDBLADD(ref R1, ref R0, ref R1, ref R0, ref PmQ, ref curve.A24);
                }
                Fp2Copy(ref Reven.x, ref R1.x);
                Fp2Copy(ref Reven.z, ref R1.z);
                Fp2Copy(ref Rodd.x, ref R0.x);
                Fp2Copy(ref Rodd.z, ref R0.z);
            }

            private int GluingStartChain(ref ThetaGluing first_step, scoped Span<ThetaPoint> thetaQ1, scoped Span<ThetaPoint> thetaQ2,
                scoped Span<ThetaPoint> pts, scoped Span<ushort> todo, byte space, byte numP, ref ThetaCoupleCurve E12,
                scoped Span<ThetaCouplePoint> P12, ref ThetaKernelCouplePoints ker, sbyte mode)
            {
                int current = 0;
                Span<ThetaCouplePoint> T_11 = stackalloc ThetaCouplePoint[(int)space];
                T_11.Clear();
                Span<ThetaCouplePoint> T_12 = stackalloc ThetaCouplePoint[(int)space];
                T_12.Clear();
                Span<ThetaCouplePoint> T_21 = stackalloc ThetaCouplePoint[(int)space];
                T_21.Clear();
                Span<ThetaCouplePoint> T_22 = stackalloc ThetaCouplePoint[(int)space];
                T_22.Clear();
                {
                    Span<EcPoint> ker_pts = stackalloc EcPoint[4];
                    ker_pts.Clear();
                    EcCopyPoint(ref ker_pts[0], ref ker.T1.P1);
                    EcCopyPoint(ref ker_pts[1], ref ker.T1.P2);
                    EcCopyPoint(ref ker_pts[2], ref ker.T2.P1);
                    EcCopyPoint(ref ker_pts[3], ref ker.T2.P2);
                    BatchEcNormalisePoints(ker_pts, (byte)4);
                    EcCopyPoint(ref T_11[0].P1, ref ker_pts[0]);
                    EcPointInit(ref T_11[0].P2);
                    EcCopyPoint(ref T_12[0].P1, ref ker_pts[1]);
                    EcPointInit(ref T_12[0].P2);
                    EcCopyPoint(ref T_21[0].P1, ref ker_pts[2]);
                    EcPointInit(ref T_21[0].P2);
                    EcCopyPoint(ref T_22[0].P1, ref ker_pts[3]);
                    EcPointInit(ref T_22[0].P2);
                }
                while ((int)todo[current] != 1)
                {
                    ++current;
                    ushort num_dbls = (ushort)((int)todo[current - 1] >= 16 ? (int)todo[current - 1] / 2 : (int)todo[current - 1] - 1);
                    GluingDoubleKernelCouplePoints(ref T_11[current], ref T_11[current - 1], ref T_11[0].P1, (int)num_dbls, ref E12.E1);
                    GluingDoubleKernelCouplePoints(ref T_12[current], ref T_12[current - 1], ref T_12[0].P1, (int)num_dbls, ref E12.E2);
                    GluingDoubleKernelCouplePoints(ref T_21[current], ref T_21[current - 1], ref T_21[0].P1, (int)num_dbls, ref E12.E1);
                    GluingDoubleKernelCouplePoints(ref T_22[current], ref T_22[current - 1], ref T_22[0].P1, (int)num_dbls, ref E12.E2);
                    todo[current] = (ushort)((int)todo[current - 1] - (int)num_dbls);
                }
                {
                    ThetaCouplePoint K1_8 = default;
                    ThetaCouplePoint K2_8 = default;
                    EcCopyPoint(ref K1_8.P1, ref T_11[current].P1);
                    EcCopyPoint(ref K1_8.P2, ref T_12[current].P1);
                    EcCopyPoint(ref K2_8.P1, ref T_21[current].P1);
                    EcCopyPoint(ref K2_8.P2, ref T_22[current].P1);
                    if ((GluingCompute(ref first_step, ref E12, ref K1_8, ref K2_8, false, (int)mode == -1) == 0))
                    {
                        return 0;
                    }
                    for (int j = 0; j < (int)numP; ++j)
                    {
                        if (GluingEvalPointSpecialCase(ref pts[j], ref P12[j], ref first_step, false) == 0)
                        {
                            return 0;
                        }
                    }
                    EcBaryCoordinates add_comp1 = default;
                    EcBaryCoordinates add_comp2 = default;
                    EcPointsToBaryCoordinates(ref add_comp1, ref K1_8.P1, ref T_11[0].P1, ref T_11[current].P2);
                    EcPointsToBaryCoordinates(ref add_comp2, ref K1_8.P2, ref T_12[0].P1, ref T_12[current].P2);
                    GluingEvalPointBary(ref thetaQ1[0], ref add_comp1, ref add_comp2, ref first_step, ref first_step.inv_imageK1_8, true);
                    EcPointsToBaryCoordinates(ref add_comp1, ref K2_8.P1, ref T_21[0].P1, ref T_21[current].P2);
                    EcPointsToBaryCoordinates(ref add_comp2, ref K2_8.P2, ref T_22[0].P1, ref T_22[current].P2);
                    GluingEvalPointBary(ref thetaQ2[0], ref add_comp1, ref add_comp2, ref first_step, ref first_step.inv_imageK2_8, true);
                    --todo[0];
                    ThetaPoint inv_phiK1 = default;
                    ThetaPoint inv_phiK2 = default;
                    ThetaInvertPoint(ref inv_phiK1, ref thetaQ1[0]);
                    ThetaInvertPoint(ref inv_phiK2, ref thetaQ2[0]);
                    ThetaHadamard(ref thetaQ1[0], ref thetaQ1[0]);
                    ThetaHadamard(ref thetaQ2[0], ref thetaQ2[0]);
                    for (int j2 = 1; j2 < current; ++j2)
                    {
                        EcPointsToBaryCoordinates(ref add_comp1, ref T_11[j2].P1, ref T_11[0].P1, ref T_11[j2].P2);
                        EcPointsToBaryCoordinates(ref add_comp2, ref T_12[j2].P1, ref T_12[0].P1, ref T_12[j2].P2);
                        GluingEvalPointBary(ref thetaQ1[j2], ref add_comp1, ref add_comp2, ref first_step, ref inv_phiK1, false);
                        EcPointsToBaryCoordinates(ref add_comp1, ref T_21[j2].P1, ref T_21[0].P1, ref T_21[j2].P2);
                        EcPointsToBaryCoordinates(ref add_comp2, ref T_22[j2].P1, ref T_22[0].P1, ref T_22[j2].P2);
                        GluingEvalPointBary(ref thetaQ2[j2], ref add_comp1, ref add_comp2, ref first_step, ref inv_phiK2, false);
                        --todo[j2];
                    }
                    --current;
                    return current;
                }
            }

            private int VerifyTwoTorsion(ref ThetaCouplePoint K1_2, ref ThetaCouplePoint K2_2, ref ThetaCoupleCurve E12)
            {
                if ((EcIsTwoTorsion(ref K1_2.P1, ref E12.E1) == 0) || (EcIsTwoTorsion(ref K1_2.P2,
                    ref E12.E2) == 0) || (EcIsTwoTorsion(ref K2_2.P1, ref E12.E1) == 0) || (EcIsTwoTorsion(ref K2_2.P2, ref E12.E2) == 0))
                {
                    return 0;
                }
                if (EcIsEqual(ref K1_2.P1, ref K2_2.P1) != 0 || EcIsEqual(ref K1_2.P2, ref K2_2.P2) != 0)
                {
                    return 0;
                }
                return 1;
            }

            private void ThetaDblCouplePoint(ref ThetaCouplePoint @out, ref ThetaCouplePoint @in, ref ThetaCoupleCurve E1E2)
            {
                EcDbl(ref @out.P1, ref @in.P1, ref E1E2.E1);
                EcDbl(ref @out.P2, ref @in.P2, ref E1E2.E2);
            }

            private void ThetaCopyBasesToKernel(ref ThetaKernelCouplePoints ker, ref EcBasis B1, ref EcBasis B2)
            {
                EcCopyPoint(ref ker.T1.P1, ref B1.P);
                EcCopyPoint(ref ker.T2.P1, ref B1.Q);
                EcCopyPoint(ref ker.T1.P2, ref B2.P);
                EcCopyPoint(ref ker.T2.P2, ref B2.Q);
            }

            private void SplittingChangeCoordToProductThetaStruct(ref ThetaPoint P)
            {
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                ExtensionElement t3 = default;
                ExtensionElement t4 = default;
                Fp2Add(ref t1, ref P.x, ref P.z);
                Fp2Add(ref t2, ref P.y, ref P.t);
                Fp2Sub(ref t3, ref P.y, ref P.t);
                Fp2Sub(ref t4, ref P.x, ref P.z);
                Fp2Copy(ref P.x, ref t1);
                Fp2Copy(ref P.y, ref t2);
                Fp2Copy(ref P.z, ref t3);
                Fp2Copy(ref P.t, ref t4);
            }

            private bool SplittingCheckValidThetaNullPoint(ref EcPoint th)
            {
                ExtensionElement xx = default;
                ExtensionElement zz = default;
                Fp2Sqr(ref xx, ref th.x);
                Fp2Sqr(ref zz, ref th.z);
                Fp2Sqr(ref xx, ref xx);
                Fp2Sqr(ref zz, ref zz);
                return (Fp2IsZero(ref th.x) == 0) && (Fp2IsZero(ref th.z) == 0) && (Fp2IsEqual(ref xx, ref zz) == 0);
            }

            private bool SplittingTensorProductToCouplePoint(ref ThetaCouplePoint res, ref ThetaPoint P)
            {
                uint is_product = ThetaIsProductThetaPoint(ref P);
                if (is_product == 0)
                {
                    return false;
                }
                Fp2Copy(ref res.P2.x, ref P.x);
                Fp2Copy(ref res.P2.z, ref P.y);
                Fp2Copy(ref res.P1.x, ref P.x);
                Fp2Copy(ref res.P1.z, ref P.z);
                return true;
            }

            private bool SplittingToEllipticProduct(ref ThetaCoupleCurve E12, scoped Span<ThetaCouplePoint> P12,
                ref ThetaPoint dual_null_point, scoped Span<ThetaPoint> pts, ulong numP, int index)
            {
                SplittingChangeCoordToProductThetaStruct(ref dual_null_point);
                uint coord_is_zero = Fp2IsZero(ref dual_null_point.x) | Fp2IsZero(ref dual_null_point.y) | Fp2IsZero(ref dual_null_point.z) | Fp2IsZero(ref dual_null_point.t);
                if (coord_is_zero != 0)
                {
                    return false;
                }
                ThetaCouplePoint th1th2 = default;
                if (!SplittingTensorProductToCouplePoint(ref th1th2, ref dual_null_point))
                {
                    return false;
                }
                for (ulong j = 0UL; j < numP; ++j)
                {
                    SplittingChangeCoordToProductThetaStruct(ref pts[(int)j]);
                    if (!SplittingTensorProductToCouplePoint(ref P12[(int)j], ref pts[(int)j]))
                    {
                        return false;
                    }
                }
                EcChangeCoordMatrix M = default;
                if (index == -1 && !SplittingCheckValidThetaNullPoint(ref th1th2.P2))
                {
                    return false;
                }
                if (index == 0 || index == 1 || index == -1)
                {
                    if (!EcThetaToMontgomery(ref E12.E1, new Span<EcChangeCoordMatrix>(ref M), ref th1th2.P1))
                    {
                        return false;
                    }
                    for (ulong j2 = 0UL; j2 < numP; ++j2)
                    {
                        EcApplyIsomorphism(ref P12[(int)j2].P1, ref M);
                    }
                }
                if (index == 0 || index == 2)
                {
                    if (!EcThetaToMontgomery(ref E12.E2, new Span<EcChangeCoordMatrix>(ref M), ref th1th2.P2))
                    {
                        return false;
                    }
                    for (ulong j3 = 0UL; j3 < numP; ++j3)
                    {
                        EcApplyIsomorphism(ref P12[(int)j3].P2, ref M);
                    }
                }
                return true;
            }

            private void PointwiseProduct(ref ThetaPoint @out, ref ThetaPoint P, ref ThetaPoint Q)
            {
                Fp2Mul(ref @out.x, ref P.x, ref Q.x);
                Fp2Mul(ref @out.y, ref P.y, ref Q.y);
                Fp2Mul(ref @out.z, ref P.z, ref Q.z);
                Fp2Mul(ref @out.t, ref P.t, ref Q.t);
            }

            private void PointwiseSquare(ref ThetaPoint @out, ref ThetaPoint @in)
            {
                Fp2Sqr(ref @out.x, ref @in.x);
                Fp2Sqr(ref @out.y, ref @in.y);
                Fp2Sqr(ref @out.z, ref @in.z);
                Fp2Sqr(ref @out.t, ref @in.t);
            }

            private int ThetaChainComputeAndEval(ushort n, ref ThetaCoupleCurve E12, ref ThetaKernelCouplePoints ker,
                ref ThetaCoupleCurve E34, scoped Span<ThetaCouplePoint> P12, byte numP)
            {
                return ThetaChainComputeImpl(n, ref E12, ref ker, ref E34, P12, numP, (sbyte)0);
            }

            private int ThetaChainComputeAndEvalE2(ushort n, ref ThetaCoupleCurve E12, ref ThetaKernelCouplePoints ker,
                ref ThetaCoupleCurve E34, scoped Span<ThetaCouplePoint> P12, byte numP)
            {
                return ThetaChainComputeImpl(n, ref E12, ref ker, ref E34, P12, numP, (sbyte)2);
            }

            private int ThetaChainComputeImpl(ushort n, ref ThetaCoupleCurve E12, ref ThetaKernelCouplePoints ker,
                ref ThetaCoupleCurve E34, scoped Span<ThetaCouplePoint> P12, byte numP, sbyte mode)
            {
                EcCurveNormalizeA24(ref E12.E1);
                EcCurveNormalizeA24(ref E12.E2);
                Span<ThetaPoint> pts = stackalloc ThetaPoint[(int)(numP != 0 ? numP : 1)];
                pts.Clear();
                byte space = (byte)1;
                for (ushort i = (ushort)1; (int)i < (int)n; i *= 2)
                {
                    ++space;
                }
                Span<ushort> todo = stackalloc ushort[(int)space];
                todo.Clear();
                todo[0] = n;
                Span<ThetaPoint> thetaQ1 = stackalloc ThetaPoint[(int)space];
                thetaQ1.Clear();
                Span<ThetaPoint> thetaQ2 = stackalloc ThetaPoint[(int)space];
                thetaQ2.Clear();
                ThetaGluing first_step = default;
                sbyte current = (sbyte)0;
                current = (sbyte)GluingStartChain(ref first_step, thetaQ1, thetaQ2, pts, todo, space, numP, ref E12, P12, ref ker, mode);
                ThetaIsogeny step = default;
                uint ret = default;
                bool is_not_step2 = default;
                ThetaInvertPoint(ref step.codomain.inv_dual_null_point, ref first_step.codomain);
                ToSquaredTheta(ref step.codomain.inv_sqr_null_point, ref first_step.codomain);
                ThetaInvertPoint(ref step.codomain.inv_sqr_null_point, ref step.codomain.inv_sqr_null_point);
                step.codomain.precomputation = true;
                for (ushort i2 = (ushort)1; (int)current >= 0 && (int)todo[current] != 0; ++i2)
                {
                    is_not_step2 = (int)i2 != 1;
                    while ((int)todo[current] != 1)
                    {
                        ++current;
                        ushort num_dbls = (ushort)((int)todo[(int)current - 1] / 2);
                        ThetaDblIter(ref thetaQ1[current], ref step.codomain, ref thetaQ1[(int)current - 1], num_dbls);
                        ThetaDblIter(ref thetaQ2[current], ref step.codomain, ref thetaQ2[(int)current - 1], num_dbls);
                        todo[current] = (ushort)((int)todo[(int)current - 1] - (int)num_dbls);
                    }
                    if ((int)i2 == (int)n - 1)
                    {
                        ret = (uint)ThetaIsogenyCompute(ref step, ref thetaQ1[current], ref thetaQ2[current], is_not_step2, false);
                    }
                    else
                    {
                        ret = (uint)ThetaIsogenyCompute(ref step, ref thetaQ1[current], ref thetaQ2[current], is_not_step2, (int)mode == -1);
                    }
                    if (ret == 0)
                    {
                        return 0;
                    }
                    for (int j = 0; j < (int)numP; ++j)
                    {
                        ThetaIsogenyEval(ref pts[j], ref step, ref pts[j], is_not_step2);
                    }
                    for (int j2 = 0; j2 < (int)current; ++j2)
                    {
                        ThetaIsogenyEval(ref thetaQ1[j2], ref step, ref thetaQ1[j2], is_not_step2);
                        ThetaIsogenyEval(ref thetaQ2[j2], ref step, ref thetaQ2[j2], is_not_step2);
                        --todo[j2];
                    }
                    --current;
                }
                ThetaPoint dual_null_pt = default;
                ThetaExtractDualNullPoint(ref dual_null_pt, ref step.codomain);
                if (!SplittingToEllipticProduct(ref E34, P12, ref dual_null_pt, pts, (ulong)numP, (int)mode))
                {
                    return 0;
                }
                return 1;
            }

            private void ThetaHadamard(ref ThetaPoint @out, ref ThetaPoint @in)
            {
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                ExtensionElement t3 = default;
                ExtensionElement t4 = default;
                Fp2Add(ref t1, ref @in.x, ref @in.y);
                Fp2Sub(ref t2, ref @in.x, ref @in.y);
                Fp2Add(ref t3, ref @in.z, ref @in.t);
                Fp2Sub(ref t4, ref @in.z, ref @in.t);
                Fp2Add(ref @out.x, ref t1, ref t3);
                Fp2Add(ref @out.y, ref t2, ref t4);
                Fp2Sub(ref @out.z, ref t1, ref t3);
                Fp2Sub(ref @out.t, ref t2, ref t4);
            }

            private void ThetaInvertPoint(ref ThetaPoint inv, ref ThetaPoint @in)
            {
                ExtensionElement a = default;
                ExtensionElement b = default;
                ExtensionElement c = default;
                ExtensionElement d = default;
                Fp2Mul(ref a, ref @in.x, ref @in.y);
                Fp2Mul(ref d, ref @in.z, ref @in.t);
                Fp2Copy(ref b, ref @in.x);
                Fp2Copy(ref c, ref @in.z);
                Fp2Mul(ref inv.x, ref @in.y, ref d);
                Fp2Mul(ref inv.y, ref b, ref d);
                Fp2Mul(ref inv.z, ref @in.t, ref a);
                Fp2Mul(ref inv.t, ref c, ref a);
            }

            private int ThetaIsogenyCompute(ref ThetaIsogeny @out, ref ThetaPoint T1_8, ref ThetaPoint T2_8, bool dual_domain_bool, bool verify)
            {
                @out.codomain.precomputation = false;
                ThetaPoint TT1 = default;
                ThetaPoint TT2 = default;
                if (dual_domain_bool)
                {
                    ThetaHadamard(ref TT1, ref T1_8);
                    ToSquaredTheta(ref TT1, ref TT1);
                    ThetaHadamard(ref TT2, ref T2_8);
                    ToSquaredTheta(ref TT2, ref TT2);
                }
                else
                {
                    ToSquaredTheta(ref TT1, ref T1_8);
                    ToSquaredTheta(ref TT2, ref T2_8);
                }
                if ((verify ? 1 : 0) != 0 && (Fp2IsZero(ref TT2.x) | Fp2IsZero(ref TT2.y) | Fp2IsZero(ref TT2.z) | Fp2IsZero(ref TT2.t) | Fp2IsZero(ref TT1.x) | Fp2IsZero(ref TT1.y)) != 0)
                {
                    return 0;
                }
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                Fp2Mul(ref t1, ref TT1.y, ref TT2.t);
                Fp2Mul(ref t2, ref TT1.x, ref TT2.z);
                Fp2Mul(ref @out.codomain.inv_dual_null_point.x, ref t1, ref TT2.z);
                Fp2Mul(ref @out.codomain.inv_dual_null_point.z, ref t1, ref TT2.x);
                Fp2Mul(ref @out.codomain.inv_dual_null_point.y, ref t2, ref TT2.t);
                Fp2Mul(ref @out.codomain.inv_dual_null_point.t, ref t2, ref TT2.y);
                Fp2Copy(ref @out.codomain.dbl_data.x, ref TT2.x);
                Fp2Copy(ref @out.codomain.dbl_data.y, ref TT1.x);
                Fp2Copy(ref @out.codomain.dbl_data.z, ref TT1.y);
                Fp2Copy(ref @out.codomain.dbl_data.t, ref TT2.y);
                if (verify)
                {
                    Fp2Mul(ref t1, ref TT1.z, ref @out.codomain.inv_dual_null_point.z);
                    Fp2Mul(ref t2, ref TT1.t, ref @out.codomain.inv_dual_null_point.t);
                    if (Fp2IsEqual(ref t1, ref t2) == 0)
                    {
                        return 0;
                    }
                }
                return 1;
            }

            private void ThetaIsogenyEval(ref ThetaPoint @out, ref ThetaIsogeny phi, ref ThetaPoint P, bool dual_domain_bool)
            {
                if (dual_domain_bool)
                {
                    ThetaHadamard(ref @out, ref P);
                    ToSquaredTheta(ref @out, ref @out);
                }
                else
                {
                    ToSquaredTheta(ref @out, ref P);
                }
                Fp2Mul(ref @out.x, ref @out.x, ref phi.codomain.inv_dual_null_point.x);
                Fp2Mul(ref @out.y, ref @out.y, ref phi.codomain.inv_dual_null_point.y);
                Fp2Mul(ref @out.z, ref @out.z, ref phi.codomain.inv_dual_null_point.z);
                Fp2Mul(ref @out.t, ref @out.t, ref phi.codomain.inv_dual_null_point.t);
            }

            private void ToSquaredTheta(ref ThetaPoint @out, ref ThetaPoint @in)
            {
                PointwiseSquare(ref @out, ref @in);
                ThetaHadamard(ref @out, ref @out);
            }

            private void ThetaDbl(ref ThetaPoint @out, ref ThetaStructure A, ref ThetaPoint @in)
            {
                if (!A.precomputation)
                {
                    ThetaPrecomputation(ref A);
                }
                ToSquaredTheta(ref @out, ref @in);
                PointwiseSquare(ref @out, ref @out);
                PointwiseProduct(ref @out, ref @out, ref A.inv_sqr_null_point);
                ThetaHadamard(ref @out, ref @out);
                PointwiseProduct(ref @out, ref @out, ref A.inv_dual_null_point);
            }

            private void ThetaDblIter(ref ThetaPoint @out, ref ThetaStructure A, ref ThetaPoint @in, ushort exp)
            {
                if ((int)exp == 0)
                {
                    @out = @in;
                }
                else
                {
                    ThetaDbl(ref @out, ref A, ref @in);
                    for (ushort i = (ushort)1; (int)i < (int)exp; i++)
                    {
                        ThetaDbl(ref @out, ref A, ref @out);
                    }
                }
            }

            private void ThetaExtractDualNullPoint(ref ThetaPoint dual_null_point, ref ThetaStructure A)
            {
                ExtensionElement tmp = default;
                Fp2Copy(ref dual_null_point.t, ref A.inv_dual_null_point.z);
                Fp2Copy(ref dual_null_point.z, ref A.inv_dual_null_point.t);
                Fp2Mul(ref tmp, ref A.dbl_data.x, ref A.dbl_data.t);
                Fp2Mul(ref dual_null_point.x, ref tmp, ref A.dbl_data.y);
                Fp2Mul(ref dual_null_point.y, ref tmp, ref A.dbl_data.z);
            }

            private uint ThetaIsProductThetaPoint(ref ThetaPoint P)
            {
                ExtensionElement t1 = default;
                ExtensionElement t2 = default;
                Fp2Mul(ref t1, ref P.x, ref P.t);
                Fp2Mul(ref t2, ref P.y, ref P.z);
                return Fp2IsEqual(ref t1, ref t2);
            }

            private void ThetaPrecomputation(ref ThetaStructure A)
            {
                if (A.precomputation)
                {
                    return;
                }
                ThetaPoint dual_null_point = default;
                ThetaExtractDualNullPoint(ref dual_null_point, ref A);
                ToSquaredTheta(ref dual_null_point, ref dual_null_point);
                ThetaInvertPoint(ref A.inv_sqr_null_point, ref dual_null_point);
                A.precomputation = true;
            }
        }
    }
}
