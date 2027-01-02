// Copyright (C) 2015-2026 The Neo Project.
//
// ECCurve.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Org.BouncyCastle.Crypto.Parameters;
using System;
using System.Globalization;
using System.Numerics;

namespace Neo.Cryptography.ECC
{
    /// <summary>
    /// Represents an elliptic curve.
    /// </summary>
    public class ECCurve
    {
        internal readonly BigInteger Q;
        internal readonly ECFieldElement A;
        internal readonly ECFieldElement B;
        public readonly BigInteger N;
        /// <summary>
        /// The point at infinity.
        /// </summary>
        public readonly ECPoint Infinity;
        /// <summary>
        /// The generator, or base point, for operations on the curve.
        /// </summary>
        public readonly ECPoint G;

        public readonly Org.BouncyCastle.Asn1.X9.X9ECParameters BouncyCastleCurve;
        /// <summary>
        /// Holds domain parameters for Secp256r1 elliptic curve.
        /// </summary>
        public readonly ECDomainParameters BouncyCastleDomainParams;
        internal readonly int ExpectedECPointLength;
        private readonly int _hashCode;

        private ECCurve(BigInteger Q, BigInteger A, BigInteger B, BigInteger N, byte[] G, string curveName)
        {
            this.Q = Q;
            ExpectedECPointLength = ((int)Q.GetBitLength() + 7) / 8;
            this.A = new ECFieldElement(A, this);
            this.B = new ECFieldElement(B, this);
            this.N = N;
            Infinity = new ECPoint(null, null, this);
            Infinity.Seal();
            this.G = ECPoint.DecodePoint(G, this);
            this.G.Seal();
            BouncyCastleCurve = Org.BouncyCastle.Asn1.Sec.SecNamedCurves.GetByName(curveName);
            BouncyCastleDomainParams = new ECDomainParameters(BouncyCastleCurve.Curve, BouncyCastleCurve.G, BouncyCastleCurve.N, BouncyCastleCurve.H);
            _hashCode = HashCode.Combine(Q.GetHashCode(), A.GetHashCode(), B.GetHashCode(), N.GetHashCode(), G.Murmur32((uint)G.Length), curveName);
        }

        /// <summary>
        /// Represents a secp256k1 named curve.
        /// </summary>
        public static readonly ECCurve Secp256k1 = new
        (
            BigInteger.Parse("00FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEFFFFFC2F", NumberStyles.AllowHexSpecifier),
            BigInteger.Zero,
            7,
            BigInteger.Parse("00FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364141", NumberStyles.AllowHexSpecifier),
            ("04" + "79BE667EF9DCBBAC55A06295CE870B07029BFCDB2DCE28D959F2815B16F81798" + "483ADA7726A3C4655DA4FBFC0E1108A8FD17B448A68554199C47D08FFB10D4B8").HexToBytes(),
            "secp256k1"
        );

        /// <summary>
        /// Represents a secp256r1 named curve.
        /// </summary>
        public static readonly ECCurve Secp256r1 = new
        (
            BigInteger.Parse("00FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF", NumberStyles.AllowHexSpecifier),
            BigInteger.Parse("00FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFC", NumberStyles.AllowHexSpecifier),
            BigInteger.Parse("005AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B", NumberStyles.AllowHexSpecifier),
            BigInteger.Parse("00FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", NumberStyles.AllowHexSpecifier),
            ("04" + "6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296" + "4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5").HexToBytes(),
            "secp256r1"
        );

        /// <summary>
        /// Determines whether the coordinates represent a finite point on this curve.
        /// </summary>
        /// <param name="x">The X coordinate.</param>
        /// <param name="y">The Y coordinate.</param>
        /// <returns>True if both coordinates are in the field and satisfy the curve equation.</returns>
        public bool IsOnCurve(BigInteger x, BigInteger y)
        {
            if (x.Sign < 0 || y.Sign < 0 || x >= Q || y >= Q)
                return false;
            return (y * y).Mod(Q) == (x * (x * x + A.Value) + B.Value).Mod(Q);
        }

        public override int GetHashCode()
        {
            return _hashCode;
        }
    }
}
