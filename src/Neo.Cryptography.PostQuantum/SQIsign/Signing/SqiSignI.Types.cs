// Copyright (C) 2015-2027 The Neo Project.
//
// SqiSignI.Types.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from SQIsign p324_3, revision 6d017708 (Apache-2.0).
// See THIRD-PARTY-NOTICES.txt for attribution and license terms.

using System;
using System.Runtime.CompilerServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer
        {
            private struct CtComplex
            {
                public Ibz re;
                public Ibz im;
            }

            private struct CtMkResult
            {
                public Buffer4<Buffer4<sbyte>> T;
                public Buffer4<Buffer4<Ibz>> Ainv_total;
                public Buffer4<Buffer4<Ibz>> G;
            }

            private struct CurveWithEndomorphismRing
            {
                public EcCurve curve;
                public EcBasis basis_even;
                public IbzMat2x2 action_i;
                public IbzMat2x2 action_j;
                public IbzMat2x2 action_k;
                public IbzMat2x2 action_gen2;
                public IbzMat2x2 action_gen3;
                public IbzMat2x2 action_gen4;
            }

            private struct EcBaryCoordinates
            {
                public ExtensionElement u;
                public ExtensionElement v;
                public ExtensionElement w;
            }

            private struct EcBasis
            {
                public EcPoint P;
                public EcPoint Q;
                public EcPoint PmQ;
            }

            private struct EcChangeCoordMatrix
            {
                public ExtensionElement a;
                public ExtensionElement b;
                public ExtensionElement c;
                public ExtensionElement d;
            }

            private struct EcCurve
            {
                public ExtensionElement A;
                public ExtensionElement C;
                public EcPoint A24;
                public bool is_A24_computed_and_normalized;
            }

            private struct EcPoint
            {
                public ExtensionElement x;
                public ExtensionElement z;
            }

            private struct ExtensionElement
            {
                public FieldElement re;
                public FieldElement im;
            }

            private struct FpLdl
            {
                public Buffer4<Ibz> D;
                public Buffer4<Buffer4<Ibz>> L;
                public Buffer4<Buffer4<Ibz>> Ainv;
            }

            private struct FieldElement
            {
                public Buffer6<ulong> fp;
            }

            private struct GluingChangeCoordMatrix
            {
                public Buffer4<Buffer4<ExtensionElement>> m;
            }

            private struct GluingSymmetricElementBasis
            {
                public ExtensionElement delta;
                public GluingSymmetricElement g1;
                public GluingSymmetricElement g2;
                public GluingSymmetricElement g3;
            }

            private struct GluingSymmetricElement
            {
                public ExtensionElement s00;
                public ExtensionElement s01;
                public ExtensionElement s10;
            }

            private struct I32Complex
            {
                public int re;
                public int im;
            }

            private struct I64Complex
            {
                public long re;
                public long im;
            }

            private struct IbzMat2x2
            {
                public Buffer2<Buffer2<Ibz>> m;
            }

            private struct IbzMat4x4
            {
                public Buffer4<Buffer4<Ibz>> m;
            }

            private struct Ibz
            {
                public int bitlen;
                public Buffer30<ulong> limbs;
            }

            private struct IbzVec2
            {
                public Buffer2<Ibz> v;
            }

            private struct IbzVec4
            {
                public Buffer4<Ibz> v;
            }

            private struct PairingDlogParams
            {
                public uint e;
                public EcBasis PQ;
                public EcBasis RS;
                public PairingDlogDiffPoints diff;
                public ExtensionElement ixP;
                public ExtensionElement ixQ;


                public EcPoint A24;
            }

            private struct PairingDlogDiffPoints
            {
                public EcPoint PmR;
                public EcPoint PmS;
                public EcPoint RmQ;
                public EcPoint SmQ;
            }

            private struct ProbprimeCtx
            {
                public int numwords;
                public Buffer32<ulong> n;
                public Buffer32<ulong> two_n;
                public Buffer32<ulong> one;
                public Buffer32<ulong> minus_one;
                public ulong ndash;
                public Ibz d;
                public int s;
            }

            private struct ProbprimeSieveBatch
            {
                public ulong d;
                public ulong di;
                public uint shift;
                public uint first;
                public uint last;
            }

            private struct PublicKeyData
            {
                public EcCurve curve;
                public byte hint_pk;
            }

            private struct QuatAlgElem
            {
                public Ibz denom;
                public IbzVec4 coord;
            }

            private struct QuatAlg
            {
                public Ibz p;
            }

            private struct QuatIdeal
            {
                public Ibz x;
                public Ibz y;
                public Ibz norm;
            }

            private struct QuatLattice
            {
                public Ibz denom;
                public IbzMat4x4 basis;
            }

            private struct QuatLllGram2
            {
                public Ibz a;
                public Ibz b;
                public Ibz c;
                public int e;
            }

            private struct SecretKeyData
            {
                public EcCurve curve;
                public QuatIdeal secret_ideal;
                public IbzMat2x2 mat_BAcan_to_BA0_two;
                public EcBasis canonical_basis;
            }

            private struct SignatureData
            {
                public ExtensionElement E_aux_A;
                public Buffer2<Buffer2<Buffer6<ulong>>> mat_Bchall_can_to_B_chall;
                public Buffer6<ulong> chall_coeff;
                public byte hint_aux;
                public byte hint_chall;
            }

            private struct ThetaCoupleCurve
            {
                public EcCurve E1;
                public EcCurve E2;
            }

            private struct ThetaCoupleCurveWithBasis
            {
                public EcCurve E1;
                public EcCurve E2;
                public EcBasis B1;
                public EcBasis B2;
            }

            private struct ThetaCouplePoint
            {
                public EcPoint P1;
                public EcPoint P2;
            }

            private struct ThetaGluing
            {
                public ThetaPoint inv_imageK1_8;
                public ThetaPoint inv_imageK2_8;
                public GluingChangeCoordMatrix M;
                public ThetaPoint inv_dual_theta_null;
                public ThetaPoint codomain;
            }

            private struct ThetaIsogeny
            {
                public ThetaStructure codomain;
            }

            private struct ThetaKernelCouplePoints
            {
                public ThetaCouplePoint T1;
                public ThetaCouplePoint T2;
            }

            private struct ThetaPoint
            {
                public ExtensionElement x;
                public ExtensionElement y;
                public ExtensionElement z;
                public ExtensionElement t;
            }

            private struct ThetaStructure
            {
                public ThetaPoint inv_dual_null_point;
                public ThetaPoint dbl_data;
                public ThetaPoint inv_sqr_null_point;
                public bool precomputation;
            }

            [InlineArray(1)]
            private struct Buffer1<T>
            {
                private T _element0;
            }

            [InlineArray(2)]
            private struct Buffer2<T>
            {
                private T _element0;
            }

            [InlineArray(3)]
            private struct Buffer3<T>
            {
                private T _element0;
            }

            [InlineArray(4)]
            private struct Buffer4<T>
            {
                private T _element0;
            }

            [InlineArray(6)]
            private struct Buffer6<T>
            {
                private T _element0;
            }

            [InlineArray(10)]
            private struct Buffer10<T>
            {
                private T _element0;
            }

            [InlineArray(13)]
            private struct Buffer13<T>
            {
                private T _element0;
            }

            [InlineArray(30)]
            private struct Buffer30<T>
            {
                private T _element0;
            }

            [InlineArray(32)]
            private struct Buffer32<T>
            {
                private T _element0;
            }

            [InlineArray(34)]
            private struct Buffer34<T>
            {
                private T _element0;
            }

            [InlineArray(171)]
            private struct Buffer171<T>
            {
                private T _element0;
            }
        }
    }
}
