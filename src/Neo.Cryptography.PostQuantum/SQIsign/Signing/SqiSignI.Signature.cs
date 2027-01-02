// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Signature.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.
// src/signature/ref/lvlx/encode_secret.c
// src/signature/ref/lvlx/keygen.c
// src/signature/ref/lvlx/sign.c

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private void DecodeDigits(scoped Span<ulong> x, scoped Span<byte> enc, ulong nbytes, ulong ndigits)
            {
                enc.Slice(0, (int)nbytes).CopyTo(MemoryMarshal.AsBytes(x));
                MemoryMarshal.AsBytes(x).Slice((int)nbytes).Slice(0, (int)(ndigits * 8UL - nbytes)).Clear();
            }

            private void EncodeDigits(scoped Span<byte> enc, scoped Span<ulong> x, ulong nbytes)
            {
                MemoryMarshal.AsBytes(x).Slice(0, (int)nbytes).CopyTo(enc);
            }

            private Span<byte> SigIbzFromBytes(scoped ref Ibz x, Span<byte> enc, ulong nbytes)
            {
                ulong ndigits = (nbytes + 8UL - 1UL) / 8UL;
                Span<ulong> d = stackalloc ulong[(int)ndigits];
                d.Clear();
                DecodeDigits(d, enc, nbytes, ndigits);
                IbzCopyDigits(ref x, d, (int)ndigits);
                return enc.Slice((int)nbytes);
            }

            private Span<byte> SigIbzToBytes(Span<byte> enc, scoped ref Ibz x, ulong nbytes)
            {
                ulong digits = (nbytes + 8UL - 1UL) / 8UL;
                Span<ulong> d = stackalloc ulong[(int)digits];
                d.Clear();
                IbzToDigits(d, ref x);
                EncodeDigits(enc, d, nbytes);
                return enc.Slice((int)nbytes);
            }

            private void SecretKeyFromBytes(scoped Span<SecretKeyData> sk, scoped Span<PublicKeyData> pk, scoped Span<byte> enc)
            {
                enc = PublicKeyFromBytes(ref pk[0], enc);
                enc = SigIbzFromBytes(ref sk[0].secret_ideal.norm, enc, 41UL);
                enc = SigIbzFromBytes(ref sk[0].secret_ideal.x, enc, 41UL);
                enc = SigIbzFromBytes(ref sk[0].secret_ideal.y, enc, 41UL);
                enc = SigIbzFromBytes(ref sk[0].mat_BAcan_to_BA0_two.m[0][0], enc, 16UL);
                enc = SigIbzFromBytes(ref sk[0].mat_BAcan_to_BA0_two.m[0][1], enc, 16UL);
                enc = SigIbzFromBytes(ref sk[0].mat_BAcan_to_BA0_two.m[1][0], enc, 16UL);
                enc = SigIbzFromBytes(ref sk[0].mat_BAcan_to_BA0_two.m[1][1], enc, 16UL);
                sk[0].curve = pk[0].curve;
            }

            private void SecretKeyToBytes(scoped Span<byte> enc, scoped Span<SecretKeyData> sk, scoped Span<PublicKeyData> pk)
            {
                enc = PublicKeyToBytes(enc, pk);
                enc = SigIbzToBytes(enc, ref sk[0].secret_ideal.norm, 41UL);
                enc = SigIbzToBytes(enc, ref sk[0].secret_ideal.x, 41UL);
                enc = SigIbzToBytes(enc, ref sk[0].secret_ideal.y, 41UL);
                enc = SigIbzToBytes(enc, ref sk[0].mat_BAcan_to_BA0_two.m[0][0], 16UL);
                enc = SigIbzToBytes(enc, ref sk[0].mat_BAcan_to_BA0_two.m[0][1], 16UL);
                enc = SigIbzToBytes(enc, ref sk[0].mat_BAcan_to_BA0_two.m[1][0], 16UL);
                enc = SigIbzToBytes(enc, ref sk[0].mat_BAcan_to_BA0_two.m[1][1], 16UL);
            }

            private int GenerateCore(scoped Span<PublicKeyData> pk, scoped Span<SecretKeyData> sk)
            {
                EcBasis B_0_two = default;
                if (PrngSeed() != 0)
                {
                    return 0;
                }
                int prng_keygen_domain = default;
                if (PrngDomainSeed(new Span<int>(ref prng_keygen_domain), "key") != 0) return 0;
                // Key generation samples until all three reference operations succeed.
                var domain = new Span<int>(ref prng_keygen_domain);
                while (true)
                {
                    if (QuatRandomIdealO0GivenPrimeNorm(ref sk[0].secret_ideal, ref _secDegree, domain) == 0)
                        continue;
                    if (QuatIdealSmallEquivalentCoprime(default, ref sk[0].secret_ideal, ref sk[0].secret_ideal, ref _ibzConstZero, domain) == 0)
                        continue;
                    if (Dim2id2isoArbitraryIsogenyEvaluation(ref B_0_two, ref sk[0].curve, ref sk[0].secret_ideal) != 0)
                        break;
                }
                PrngDomainClear(new Span<int>(ref prng_keygen_domain));
                pk[0].hint_pk = EcCurveToBasis2fToHint(ref sk[0].canonical_basis, ref sk[0].curve, 130, 0);
                Id2isoChangeOfBasisMatrixTate(ref sk[0].mat_BAcan_to_BA0_two, ref sk[0].canonical_basis, ref B_0_two, ref sk[0].curve, 130);
                IbzMod2exp(ref sk[0].mat_BAcan_to_BA0_two.m[0][0], ref sk[0].mat_BAcan_to_BA0_two.m[0][0], 128U);
                IbzMod2exp(ref sk[0].mat_BAcan_to_BA0_two.m[0][1], ref sk[0].mat_BAcan_to_BA0_two.m[0][1], 128U);
                IbzMod2exp(ref sk[0].mat_BAcan_to_BA0_two.m[1][0], ref sk[0].mat_BAcan_to_BA0_two.m[1][0], 128U);
                IbzMod2exp(ref sk[0].mat_BAcan_to_BA0_two.m[1][1], ref sk[0].mat_BAcan_to_BA0_two.m[1][1], 128U);
                IbzMat2x2Normalize(ref sk[0].mat_BAcan_to_BA0_two, 128);
                EcCopyCurve(ref pk[0].curve, ref sk[0].curve);
                pk[0].curve.is_A24_computed_and_normalized = false;
                IbzSetBound(new Span<Ibz>(ref sk[0].secret_ideal.norm), 329);
                IbzSetBound(new Span<Ibz>(ref sk[0].secret_ideal.x), 329);
                IbzSetBound(new Span<Ibz>(ref sk[0].secret_ideal.y), 329);
                IbzSetBound((Span<Ibz>)sk[0].mat_BAcan_to_BA0_two.m[0], 129);
                IbzSetBound(((Span<Ibz>)sk[0].mat_BAcan_to_BA0_two.m[0]).Slice(1), 129);
                IbzSetBound((Span<Ibz>)sk[0].mat_BAcan_to_BA0_two.m[1], 129);
                IbzSetBound(((Span<Ibz>)sk[0].mat_BAcan_to_BA0_two.m[1]).Slice(1), 129);
                return 1;
            }

            private void SecretKeyInit(scoped Span<SecretKeyData> sk)
            {
                QuatIdealInit(ref sk[0].secret_ideal);
                IbzMat2x2Init(ref sk[0].mat_BAcan_to_BA0_two);
                EcCurveInit(ref sk[0].curve);
            }

            private bool Commit(ref EcCurve E_com, ref EcBasis basis_even_com, ref QuatIdeal ideal_com, scoped Span<int> prng_commit_domain)
            {
                return QuatRandomIdealO0GivenPrimeNorm(ref ideal_com, ref _comDegree, prng_commit_domain) != 0 &&
                    QuatIdealSmallEquivalentCoprime(default, ref ideal_com, ref ideal_com, ref _ibzConstTwo, prng_commit_domain) != 0 &&
                    Dim2id2isoArbitraryIsogenyEvaluation(ref basis_even_com, ref E_com, ref ideal_com) != 0;
            }

            private void ComputeAndSetBasisChangeMatrix(ref SignatureData sig, ref EcBasis B_aux_2, ref EcBasis B_chall_2,
                ref EcCurve E_aux_2, ref EcCurve E_chall, int f)
            {
                IbzMat2x2 mat_Baux2_to_Baux2_can = default;
                IbzMat2x2 mat_Bchall_can_to_Bchall = default;
                IbzMat2x2Init(ref mat_Baux2_to_Baux2_can);
                IbzMat2x2Init(ref mat_Bchall_can_to_Bchall);
                EcBasis B_can_chall = default;
                EcBasis B_aux_2_can = default;
                sig.hint_chall = EcCurveToBasis2fToHint(ref B_can_chall, ref E_chall, 324, f);
                sig.hint_aux = EcCurveToBasis2fToHint(ref B_aux_2_can, ref E_aux_2, 324, f);
                Id2isoChangeOfBasisMatrixTateInvert(ref mat_Baux2_to_Baux2_can, ref B_aux_2_can, ref B_aux_2, ref E_aux_2, f);
                Id2isoMatrixApplicationEvenBasis(ref B_chall_2, ref E_chall, ref mat_Baux2_to_Baux2_can, f, true);
                Id2isoChangeOfBasisMatrixTate(ref mat_Bchall_can_to_Bchall, ref B_chall_2, ref B_can_chall, ref E_chall, f);
                IbzMat2x2Normalize(ref mat_Bchall_can_to_Bchall, f);
                {
                    MemoryMarshal.AsBytes((Span<ulong>)sig.mat_Bchall_can_to_B_chall[0][0]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                    IbzToDigits((Span<ulong>)sig.mat_Bchall_can_to_B_chall[0][0], ref mat_Bchall_can_to_Bchall.m[0][0]);
                }
                {
                    MemoryMarshal.AsBytes((Span<ulong>)sig.mat_Bchall_can_to_B_chall[0][1]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                    IbzToDigits((Span<ulong>)sig.mat_Bchall_can_to_B_chall[0][1], ref mat_Bchall_can_to_Bchall.m[0][1]);
                }
                {
                    MemoryMarshal.AsBytes((Span<ulong>)sig.mat_Bchall_can_to_B_chall[1][0]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                    IbzToDigits((Span<ulong>)sig.mat_Bchall_can_to_B_chall[1][0], ref mat_Bchall_can_to_Bchall.m[1][0]);
                }
                {
                    MemoryMarshal.AsBytes((Span<ulong>)sig.mat_Bchall_can_to_B_chall[1][1]).Slice(0, (int)(ulong)Unsafe.SizeOf<Buffer6<ulong>>()).Clear();
                    IbzToDigits((Span<ulong>)sig.mat_Bchall_can_to_B_chall[1][1], ref mat_Bchall_can_to_Bchall.m[1][1]);
                }
            }

            private bool ComputeChallengeIdealSignature(ref QuatIdeal ideal_chall_two, ref QuatAlgElem chall_split, ref SignatureData sig,
                ref SecretKeyData sk)
            {
                IbzVec2 vec = default;
                IbzVec2Init(ref vec);
                IbzSet(ref vec.v[0], 1L, 2);
                IbzCopyDigits(ref vec.v[1], (Span<ulong>)sig.chall_coeff, 6);
                IbzMat2x2Eval(ref vec, ref sk.mat_BAcan_to_BA0_two, ref vec);
                return Id2isoKernelDlogsToIdealEven(ref ideal_chall_two, ref chall_split, ref vec, 128);
            }

            private int ComputeDim2IsogenyChallenge(ref ThetaCoupleCurveWithBasis codomain, ref ThetaCoupleCurveWithBasis domain, ref Ibz degree_resp_inv)
            {
                int reduced_order = 198;
                ThetaCoupleCurve EcomXEaux = default;
                EcCopyCurve(ref EcomXEaux.E1, ref domain.E1);
                EcCopyCurve(ref EcomXEaux.E2, ref domain.E2);
                ThetaKernelCouplePoints dim_two_ker = default;
                ThetaCopyBasesToKernel(ref dim_two_ker, ref domain.B1, ref domain.B2);
                Span<ulong> scalar = stackalloc ulong[6];
                scalar.Clear();
                {
                    MemoryMarshal.AsBytes(scalar).Slice(0, (int)((ulong)scalar.Length * 8UL)).Clear();
                    IbzToDigits(scalar, ref degree_resp_inv);
                }
                EcMul(ref dim_two_ker.T1.P2, scalar, reduced_order, ref dim_two_ker.T1.P2, ref EcomXEaux.E2);
                EcMul(ref dim_two_ker.T2.P2, scalar, reduced_order, ref dim_two_ker.T2.P2, ref EcomXEaux.E2);
                Span<ThetaCouplePoint> pushed_points = stackalloc ThetaCouplePoint[3];
                pushed_points.Clear();
                Span<ThetaCouplePoint> Tev1 = pushed_points.Slice(0);
                Span<ThetaCouplePoint> Tev2 = pushed_points.Slice(1);
                Span<ThetaCouplePoint> Tev1m2 = pushed_points.Slice(2);
                EcCopyPoint(ref Tev1[0].P1, ref domain.B1.P);
                EcCopyPoint(ref Tev2[0].P1, ref domain.B1.Q);
                EcCopyPoint(ref Tev1m2[0].P1, ref domain.B1.PmQ);
                EcPointInit(ref Tev1[0].P2);
                EcPointInit(ref Tev2[0].P2);
                EcPointInit(ref Tev1m2[0].P2);
                ThetaCoupleCurve codomain_product = default;
                if ((ThetaChainComputeAndEval((ushort)196, ref EcomXEaux, ref dim_two_ker, ref codomain_product, pushed_points,
                    (byte)((ulong)pushed_points.Length * (ulong)Unsafe.SizeOf<ThetaCouplePoint>() / (ulong)Unsafe.SizeOf<ThetaCouplePoint>())) == 0))
                {
                    return 0;
                }
                EcCopyCurve(ref codomain.E1, ref codomain_product.E2);
                EcCopyCurve(ref codomain.E2, ref codomain_product.E1);
                EcCopyPoint(ref codomain.B1.P, ref Tev1[0].P2);
                EcCopyPoint(ref codomain.B1.Q, ref Tev2[0].P2);
                EcCopyPoint(ref codomain.B1.PmQ, ref Tev1m2[0].P2);
                EcCopyPoint(ref codomain.B2.P, ref Tev1[0].P1);
                EcCopyPoint(ref codomain.B2.Q, ref Tev2[0].P1);
                EcCopyPoint(ref codomain.B2.PmQ, ref Tev1m2[0].P1);
                return 1;
            }

            private void SetAuxCurveSignature(ref SignatureData sig, ref EcCurve E_aux)
            {
                EcNormalizeCurve(ref E_aux);
                Fp2Copy(ref sig.E_aux_A, ref E_aux.A);
            }

            private int SignCore(scoped Span<SignatureData> sig, scoped Span<PublicKeyData> pk, scoped Span<SecretKeyData> sk,
                scoped ReadOnlySpan<byte> message)
            {
                if (PrngSeed() != 0)
                {
                    return 0;
                }
                int reduced_order = 198;
                QuatAlgElem resp_aux_quat = default;
                QuatIdeal ideal_skchall = default;
                QuatAlgElem aux_split = default;
                QuatAlgElem chall_split = default;
                QuatIdeal aux_ideal = default;
                QuatIdealInit(ref ideal_skchall);
                QuatAlgElemInit(ref aux_split);
                QuatIdealInit(ref aux_ideal);
                QuatAlgElemInit(ref resp_aux_quat);
                QuatAlgElemInit(ref chall_split);
                Ibz remain = default;
                Ibz lattice_content = default;
                Ibz random_aux_norm = default;
                Ibz degree_resp_inv = default;
                Ibz deg_odd = default;
                Ibz tmp_int = default;
                Ibz tmp_int2 = default;
                IbzInit(ref remain);
                IbzInit(ref tmp_int);
                IbzInit(ref tmp_int2);
                IbzInit(ref lattice_content);
                IbzInit(ref random_aux_norm);
                IbzInit(ref degree_resp_inv);
                IbzInit(ref deg_odd);
                QuatAlgElem resp_quat = default;
                QuatAlgElemInit(ref resp_quat);
                QuatIdeal ideal_commit = default;
                QuatIdeal ideal_skchall_aux = default;
                QuatIdealInit(ref ideal_commit);
                QuatIdealInit(ref ideal_skchall_aux);
                ThetaCoupleCurveWithBasis Ecom_Eaux = default;
                ThetaCoupleCurveWithBasis Eaux2_Echall2 = default;
                EcCurveInit(ref Ecom_Eaux.E1);
                EcCurveInit(ref Ecom_Eaux.E2);
                // Bind the public key and commitment to the exact message bytes.
                int prng_commit_domain = default;
                if (PrngDomainSeed(new Span<int>(ref prng_commit_domain), "com") != 0) return 0;
                bool committed = Commit(ref Ecom_Eaux.E1, ref Ecom_Eaux.B1, ref ideal_commit, new Span<int>(ref prng_commit_domain));
                PrngDomainClear(new Span<int>(ref prng_commit_domain));
                if (!committed) return 0;
                HashToChallenge(new Span<Buffer6<ulong>>(ref sig[0].chall_coeff), pk, new Span<EcCurve>(ref Ecom_Eaux.E1), message);
                {
                    QuatIdeal ideal_chall_two = default;
                    QuatAlgElem sk_chall_quat = default;
                    QuatAlgElemInit(ref sk_chall_quat);
                    QuatIdealInit(ref ideal_chall_two);
                    if (!ComputeChallengeIdealSignature(ref ideal_chall_two, ref chall_split, ref sig[0], ref sk[0]))
                        return 0;
                    // The response uses its own stream, independent of the commitment sampler.
                    int prng_resp_domain = default;
                    if (PrngDomainSeed(new Span<int>(ref prng_resp_domain), "res") != 0) return 0;
                    if (!QuatResponseElement(ref ideal_skchall, ref resp_quat, ref deg_odd, new Span<QuatAlgElem>(ref sk_chall_quat),
                        ref sk[0].secret_ideal, ref ideal_chall_two, ref chall_split, ref ideal_commit,
                        new Span<int>(ref prng_resp_domain), 195))
                        return 0;
                    IbzGcd(ref tmp_int, ref ideal_skchall.norm, new Span<Ibz>(ref ideal_commit.norm));
                    if (IbzIsOne(ref tmp_int) == 0)
                    {
                        return 0;
                    }
                    IbzMul2exp(ref remain, ref _ibzConstOne, 196U);
                    IbzSub(ref random_aux_norm, ref remain, ref deg_odd);
                    IbzSetBound(new Span<Ibz>(ref random_aux_norm), 197);
                    IbzMul2exp(ref remain, ref remain, 2U);
                    if ((QuatRandomIdealO0GivenArbitraryOddNorm(ref aux_ideal, ref aux_split, ref random_aux_norm, ref sk_chall_quat,
                        new Span<int>(ref prng_resp_domain)) == 0))
                    {
                        return 0;
                    }
                    PrngDomainClear(new Span<int>(ref prng_resp_domain));
                    IbzGcd(ref tmp_int, ref aux_ideal.norm, new Span<Ibz>(ref ideal_skchall.norm));
                    IbzGcd(ref tmp_int2, ref aux_ideal.norm, new Span<Ibz>(ref sk[0].secret_ideal.norm));
                    if ((IbzIsOne(ref tmp_int) == 0) || (IbzIsOne(ref tmp_int2) == 0))
                    {
                        return 0;
                    }
                    QuatIdealIntersectO0(ref ideal_skchall_aux, ref aux_ideal, ref ideal_skchall, new Span<QuatAlgElem>(ref aux_split));
                }
                {
                    Ibz d1 = default;
                    Ibz v = default;
                    QuatAlgElem b1 = default;
                    QuatAlgElemInit(ref b1);
                    IbzInit(ref d1);
                    IbzInit(ref v);
                    if (Dim2id2isoIdealToIsogenyQlapoty(ref b1, ref d1, ref Ecom_Eaux.E2, ref Ecom_Eaux.B2, ref ideal_skchall_aux) == 0)
                        return 0;
                    IbzInvmod(ref degree_resp_inv, ref ideal_skchall.norm, ref remain);
                    IbzMul(ref aux_split.coord.v[0], ref aux_split.coord.v[0], ref degree_resp_inv);
                    IbzMod(ref aux_split.coord.v[0], ref aux_split.coord.v[0], ref remain);
                    IbzMul(ref aux_split.coord.v[1], ref aux_split.coord.v[1], ref degree_resp_inv);
                    IbzMod(ref aux_split.coord.v[1], ref aux_split.coord.v[1], ref remain);
                    IbzSetBound(((Span<Ibz>)aux_split.coord.v).Slice(2), IbzGetBound(ref remain));
                    IbzSetBound(((Span<Ibz>)aux_split.coord.v).Slice(3), IbzGetBound(ref remain));
                    QuatAlgMul(new Span<QuatAlgElem>(ref resp_aux_quat), new Span<QuatAlgElem>(ref aux_split),
                        new Span<QuatAlgElem>(ref resp_quat), ref _quatalgPinfty);
                    Id2isoEndomorphismApplicationEvenBasis(ref Ecom_Eaux.B2, ref Ecom_Eaux.E2, ref resp_aux_quat, 324, false);
                    EcDblIterBasis(ref Ecom_Eaux.B1, 324 - reduced_order, ref Ecom_Eaux.B1, ref Ecom_Eaux.E1);
                    EcDblIterBasis(ref Ecom_Eaux.B2, 324 - reduced_order, ref Ecom_Eaux.B2, ref Ecom_Eaux.E2);
                    IbzInvmod(ref degree_resp_inv, ref deg_odd, ref remain);
                    int ret = ComputeDim2IsogenyChallenge(ref Eaux2_Echall2, ref Ecom_Eaux, ref degree_resp_inv);
                    if (ret == 0)
                    {
                        return 0;
                    }
                }
                SetAuxCurveSignature(ref sig[0], ref Eaux2_Echall2.E1);
                ComputeAndSetBasisChangeMatrix(ref sig[0], ref Eaux2_Echall2.B1, ref Eaux2_Echall2.B2, ref Eaux2_Echall2.E1,
                    ref Eaux2_Echall2.E2, reduced_order);
                return 1;
            }
        }
    }
}
