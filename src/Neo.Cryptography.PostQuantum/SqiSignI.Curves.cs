// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Curves.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from the SQIsign reference implementation (Apache-2.0). See THIRD-PARTY-NOTICES.txt.

using System;
using System.Numerics;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private const int ChallengeOrderBits = 8 * ChallengeBytes + 2;
        private const int BasisOrderBits = ResponseBits + 2;

        private static bool IsPublicCurve(Fp2 a) => !a.IsZero && a != 2 && a != -2;

        private static bool TryPublicBasis(Fp2 a, byte hint, out Fp2 a24, out Basis basis)
        {
            a24 = default;
            basis = default;
            if (a.IsSquare() != ((hint & 1) != 0))
                return false;

            a24 = A24(a);
            return TryBasis(a, hint, ChallengeOrderBits, out basis) &&
                HasChallengeOrder(basis.P, a24) && HasChallengeOrder(basis.Q, a24) &&
                HasChallengeOrder(basis.PmQ, a24) && !basis.PmQ.X.IsZero;
        }

        private static bool TryComputeBases(Fp2 publicA, byte publicHint, Fp2 auxA, byte auxHint,
            byte challengeHint, UInt128 challenge, BigInteger m00, BigInteger m01, BigInteger m10,
            BigInteger m11, out Fp2 challengeA, out Basis challengeBasis, out Basis auxBasis)
        {
            challengeA = default;
            challengeBasis = auxBasis = default;
            if (!IsPublicCurve(publicA) || auxA == 2 || auxA == -2 ||
                !TryPublicBasis(publicA, publicHint, out var a24, out var basis))
                return false;

            var kernel = Ladder(basis, challenge, a24);
            if (!TryChallengeCurve(kernel, publicA, out challengeA) ||
                !TryBasis(challengeA, challengeHint, BasisOrderBits, out var canonical) ||
                !TryBasis(auxA, auxHint, BasisOrderBits, out auxBasis))
                return false;

            // Columns of the encoded matrix give the two generators of the theta kernel.
            a24 = A24(challengeA);
            if (!TryLinearCombination(canonical, m00, m10, a24, out var p) ||
                !TryLinearCombination(canonical, m01, m11, a24, out var q))
                return false;
            // The reference retains the canonical difference. Gluing consumes only P and Q.
            challengeBasis = new Basis(p, q, canonical.PmQ);
            return true;
        }

        private static Fp2 A24(Fp2 a)
        {
            var sum = a + 2;
            return new Fp2(sum.Real * s_quarter, sum.Imaginary * s_quarter);
        }

        private static bool IsTwoTorsion(Point p, Fp2 a) =>
            !p.Z.IsZero && (p.X.IsZero || (p.X.Square() + p.Z.Square() + a * p.X * p.Z).IsZero);

        private static bool HasChallengeOrder(Point p, Fp2 a24)
        {
            var t = DoubleN(p, a24, ChallengeOrderBits - 1);
            return !t.Z.IsZero && Double(t, a24).Z.IsZero;
        }

        private static Point Double(Point p, Fp2 a24)
        {
            var plus = (p.X + p.Z).Square();
            var minus = (p.X - p.Z).Square();
            var d = plus - minus;
            return new Point(plus * minus, (minus + d * a24) * d);
        }

        private static Point DoubleN(Point p, Fp2 a24, int n)
        {
            for (int i = 0; i < n; i++)
                p = Double(p, a24);
            return p;
        }

        // Montgomery differential addition requires the x-coordinate of P - Q.
        private static Point Add(Point p, Point q, Point difference)
        {
            var u = (p.X + p.Z) * (q.X - q.Z);
            var v = (p.X - p.Z) * (q.X + q.Z);
            return new Point((u + v).Square() * difference.Z, (u - v).Square() * difference.X);
        }

        private static bool TryBasis(Fp2 a, byte hint, int bits, out Basis basis)
        {
            basis = default;
            var a24 = A24(a);
            Point p, q;
            if (a.IsZero)
            {
                // The p324_3 base curve has fixed generators (e0_basis.c, ordinary field encoding).
                static BigInteger Field(string hex) => new(Convert.FromHexString(hex), isUnsigned: true);
                p = new Point(new Fp2(
                    Field("d3c47bf17a9dd732f5747cb7ad4b14d1d912fe3bd8b1ef44e645c859efe1cceea90afd128cac94572f"),
                    Field("2e60ba538789697239958fd1ca9c11004738ded20fca8fa673378a2fa5e7d12db6681e962aad13521f")), 1);
                q = new Point(new Fp2(
                    Field("5b38a6b15722517912f14b9f0108a084348a48ca72069e84b0288cefb5ed6a9648aaa7aa70f726ff17"),
                    Field("bb365b94956deecb6f922822a616d290ac5f0c03d54e02ef2ba4c8a4a49fe217bfd27f56dec60da21d")), 1);
            }
            else
            {
                // Direct hints give x(P) = n*A or -A/(1+n*i). Clear the odd cofactor 3.
                int n = hint >> 1;
                p = (hint & 1) == 0 ? new Point(a * n, 1) : new Point(-a, new Fp2(1, n));
                q = new Point(-(p.X + a * p.Z), p.Z);
                p = Add(Double(p, a24), p, p);
                q = Add(Double(q, a24), q, q);
            }
            p = DoubleN(p, a24, 324 - bits);
            q = DoubleN(q, a24, 324 - bits);

            // The conjugate fixes the projective scale before taking the deterministic root.
            var xx = p.X * q.X;
            var zz = p.Z * q.Z;
            var xz = p.X * q.Z;
            var zx = p.Z * q.X;
            var denom = (xz - zx).Square();
            var scale = denom.Conjugate();
            var bxx = (xx - zz).Square() * scale;
            var bxz = ((xx + zz) * (xz + zx) + 2 * a * xz * zx) * scale;
            var bzz = denom * scale;
            if (bzz.IsZero || !(bxz.Square() - bxx * bzz).TrySqrt(out var root))
                return false;
            var difference = new Point(bxz - root, bzz);
            basis = a.IsZero ? new Basis(p, q, difference) : new Basis(p, difference, q);
            return true;
        }

        // Three-point ladder for P + [k]Q. Challenge bits are public and processed low to high.
        private static Point Ladder(Basis b, UInt128 k, Fp2 a24)
        {
            var (p, q, d) = b;
            for (; k > 0; k >>= 1)
            {
                if ((k & 1) == 0)
                    d = Add(q, d, p);
                else
                    p = Add(q, p, d);
                q = Double(q, a24);
            }
            return p;
        }

        private static bool TryChallengeCurve(Point kernel, Fp2 a, out Fp2 result)
        {
            result = default;
            // Split 65 degree-four steps in halves. At most eight live kernels are needed.
            const int length = ChallengeOrderBits / 2;
            Span<Point> pending = stackalloc Point[8];
            Span<int> remaining = stackalloc int[8];
            pending[0] = kernel;
            remaining[0] = length;
            int top = 0;
            var curve = new Point(A24(a), 1);
            for (int step = 0; step < length - 1; step++)
            {
                while (remaining[top] > 1)
                {
                    var t = pending[top];
                    int split = remaining[top] / 2;
                    for (int i = 0; i < split * 2; i++)
                    {
                        var plus = (t.X + t.Z).Square();
                        var minus = (t.X - t.Z).Square();
                        var d = plus - minus;
                        minus *= curve.Z;
                        t = new Point(plus * minus, (minus + d * curve.X) * d);
                    }
                    remaining[top + 1] = remaining[top] - split;
                    pending[++top] = t;
                }

                var k = pending[top--];
                if (step == 0)
                {
                    var twice = Double(k, curve.X);
                    if (twice.X.IsZero || !IsTwoTorsion(twice, a))
                        return false;
                }

                var z2 = k.Z.Square();
                var z4 = z2.Square();
                curve = new Point(z4 - k.X.Square().Square(), z4);
                var u = k.X - k.Z;
                var v = k.X + k.Z;
                var twiceZ = z2 + z2;
                var w = twiceZ + twiceZ;
                for (int i = 0; i <= top; i++)
                {
                    var x = pending[i].X + pending[i].Z;
                    var z = pending[i].X - pending[i].Z;
                    var d = x * z * w;
                    x *= u;
                    z *= v;
                    var sum = (x + z).Square();
                    var diff = (x - z).Square();
                    pending[i] = new Point((d + sum) * sum, diff * (d - diff));
                    remaining[i]--;
                }
            }
            return TryMontgomery(pending[0], out result);
        }

        // Choose the largest of the six normalized Montgomery coefficients, comparing
        // the imaginary component first as in the little-endian field encoding.
        private static bool TryMontgomery(Point theta, out Fp2 a)
        {
            static Point Coefficient(Fp2 x, Fp2 z)
            {
                var u = x.Square().Square();
                var v = z.Square().Square();
                return new Point(2 * (u + v), u - v);
            }

            static Fp2 Max(Fp2 x, Fp2 y)
            {
                var cmp = x.Imaginary.CompareValue(y.Imaginary);
                return cmp > 0 || (cmp == 0 && x.Real.CompareValue(y.Real) > 0) ? x : y;
            }

            var (x, z) = theta;
            var p = Coefficient(x, z);
            var q = Coefficient(x + z, x - z);
            var r = Coefficient(Fp2.I * x + z, x + Fp2.I * z);
            var denominator = p.Z * q.Z * r.Z;
            a = default;
            if (denominator.IsZero)
                return false;
            var inverse = denominator.Inverse();
            var u = p.X * q.Z * r.Z * inverse;
            var v = q.X * p.Z * r.Z * inverse;
            var w = r.X * p.Z * q.Z * inverse;
            a = Max(Max(u, -u), Max(Max(v, -v), Max(w, -w)));
            return true;
        }

        // Euclidean differential addition chain for [m]P + [n]Q, with the same
        // exceptional-coordinate checks as ec_biscalar_mul_verif.
        private static bool TryLinearCombination(Basis b, BigInteger m, BigInteger n, Fp2 a24, out Point result)
        {
            static bool Invalid(Point p) => p.X.IsZero || p.Z.IsZero;
            result = default;
            var (p, q, d) = b;
            if (Invalid(p) || Invalid(q) || Invalid(d) || (m.IsZero && n.IsZero))
                return false;
            while (!m.IsZero)
            {
                if (n < m)
                {
                    (m, n) = (n, m);
                    (p, q) = (q, p);
                }
                if (n < (m << 2))
                {
                    n -= m;
                    (p, d) = (Add(q, p, d), p);
                }
                else if (n.IsEven == m.IsEven)
                {
                    n = (n - m) >> 1;
                    p = Add(q, p, d);
                    q = Double(q, a24);
                }
                else if (n.IsEven)
                {
                    n >>= 1;
                    d = Add(q, d, p);
                    q = Double(q, a24);
                }
                else
                {
                    m >>= 1;
                    d = Add(p, d, q);
                    p = Double(p, a24);
                }
                if (Invalid(p) || Invalid(q) || Invalid(d))
                    return false;
            }

            for (; n.IsEven; n >>= 1)
                q = Double(q, a24);
            if (!n.IsOne)
            {
                var next = Double(q, a24);
                var difference = q;
                for (int bit = (int)n.GetBitLength() - 2; bit >= 0; bit--)
                {
                    var sum = Add(q, next, difference);
                    (q, next) = (n >> bit).IsEven ? (Double(q, a24), sum) : (sum, Double(next, a24));
                }
            }
            result = q;
            return !Invalid(result);
        }
    }
}
