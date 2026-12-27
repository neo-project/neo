// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Field.cs file belongs to the neo project and is free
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
using System.Runtime.CompilerServices;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private static readonly BigInteger s_prime = (new BigInteger(3) << 324) - 1;
        private static readonly Fp s_rSquared = Fp.FromInteger(BigInteger.One << 330);
        // Since p = -1 mod 4, (p + 1) / 4 is the inverse of 4 modulo p.
        private static readonly Fp s_quarter = Fp.FromInteger((s_prime + 1) >> 2);

        // The p324_3 base curve has fixed generators (e0_basis.c, ordinary field encoding).
        private static readonly Point s_e0P = new(new Fp2(
            new BigInteger(Convert.FromHexString("d3c47bf17a9dd732f5747cb7ad4b14d1d912fe3bd8b1ef44e645c859efe1cceea90afd128cac94572f"), isUnsigned: true),
            new BigInteger(Convert.FromHexString("2e60ba538789697239958fd1ca9c11004738ded20fca8fa673378a2fa5e7d12db6681e962aad13521f"), isUnsigned: true)), 1);

        private static readonly Point s_e0Q = new(new Fp2(
            new BigInteger(Convert.FromHexString("5b38a6b15722517912f14b9f0108a084348a48ca72069e84b0288cefb5ed6a9648aaa7aa70f726ff17"), isUnsigned: true),
            new BigInteger(Convert.FromHexString("bb365b94956deecb6f922822a616d290ac5f0c03d54e02ef2ba4c8a4a49fe217bfd27f56dec60da21d"), isUnsigned: true)), 1);

        private readonly record struct Point(Fp2 X, Fp2 Z);
        private readonly record struct Basis(Point P, Point Q, Point PmQ);

        // Fp[i], i^2 = -1. Use fixed-width limbs for the arithmetic in the
        // isogeny chains. Inversions and square roots only operate on public data.
        internal readonly record struct Fp2(Fp Real, Fp Imaginary)
        {
            // Pass these fields directly to 'in' parameters without copying each Fp.
            public readonly Fp Real = Real;
            public readonly Fp Imaginary = Imaginary;

            public Fp2(BigInteger re, BigInteger im) : this(Fp.FromInteger(re), Fp.FromInteger(im)) { }
            public Fp2(int re, int im) : this(Fp.FromSmall(re), Fp.FromSmall(im)) { }

            public BigInteger Re => Real.Value;
            public BigInteger Im => Imaginary.Value;
            public static Fp2 One { get; } = new(Fp.FromInteger(1), default);
            private static Fp2 Two { get; } = new(Fp.FromInteger(2), default);
            public static Fp2 I { get; } = new(default, Fp.FromInteger(1));
            public bool IsZero => this == default;

            public static implicit operator Fp2(int n) => n switch
            {
                0 => default,
                1 => One,
                2 => Two,
                -2 => -Two,
                _ => new(Fp.FromSmall(n), default)
            };

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static Fp2 operator +(in Fp2 a, in Fp2 b) => new(a.Real + b.Real, a.Imaginary + b.Imaginary);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static Fp2 operator -(in Fp2 a, in Fp2 b) => new(a.Real - b.Real, a.Imaginary - b.Imaginary);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static Fp2 operator -(in Fp2 a) => default(Fp2) - a;

            // (a + b)(c + d) - ac - bd gives the imaginary part with one additional product.
            public static Fp2 operator *(in Fp2 a, in Fp2 b)
            {
                var ac = a.Real * b.Real;
                var bd = a.Imaginary * b.Imaginary;
                var sum = Fp.UnreducedSum(a.Real, a.Imaginary) * Fp.UnreducedSum(b.Real, b.Imaginary);
                return new(ac - bd, sum - ac - bd);
            }

            public Fp2 Conjugate() => new(Real, default(Fp) - Imaginary);

            public Fp2 Square() => new(
                Fp.UnreducedSum(Real, Imaginary) * Fp.UnreducedDifference(Real, Imaginary),
                Fp.UnreducedSum(Real, Real) * Imaginary);

            private Fp Norm() => Real * Real + Imaginary * Imaginary;

            private static Fp SquareN(Fp x, int count)
            {
                for (var i = 0; i < count; i++)
                    x = x * x;
                return x;
            }

            // Build f(k) = x^(2^k - 1) using f(2k) = f(k)^(2^k) * f(k) and f(k+1) = f(k)^2 * x.
            // For t = f(322), t * (t*x)^2 = x^(3*2^322 - 1) = x^((p-3)/4).
            private static Fp PowPMinus3Over4(Fp x)
            {
                var t = x * x * x;       // f(2)
                t = SquareN(t, 2) * t;   // f(4)
                t = t * t * x;           // f(5)
                for (var k = 5; k <= 80; k *= 2)
                    t = SquareN(t, k) * t;
                t = t * t * x;           // f(161)
                t = SquareN(t, 161) * t; // f(322)
                var y = t * x;
                return t * (y * y);
            }

            public Fp2 Inverse()
            {
                var norm = Norm();
                var inverseNorm = SquareN(PowPMinus3Over4(norm), 2) * norm; // norm^(p-2)
                return new(Real * inverseNorm, default(Fp) - Imaginary * inverseNorm);
            }

            public bool IsSquare()
            {
                if (IsZero) return true;
                var norm = Norm();
                var t = PowPMinus3Over4(norm);
                return t * t * norm == One.Real; // norm^((p-1)/2)
            }

            // Match fp2_sqrt's choice of root. For a real input use Real to avoid cancellation.
            public bool TrySqrt(out Fp2 root)
            {
                var delta = Real;
                if (Imaginary != default)
                {
                    var norm = Norm();
                    delta = SquareN(norm * norm * norm, 322); // (p+1)/4 = 3*2^322
                }
                var sum = delta + Real;
                var twice = sum + sum;
                var factor = PowPMinus3Over4(twice);
                var x = sum * factor;
                var y = Imaginary * factor;
                var twoX = x + x;
                root = twoX * twoX == twice ? new(x, y) : new(y, default(Fp) - x);
                return root.Square() == this;
            }
        }
    }
}
