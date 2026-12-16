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

// Adapted from the SQIsign reference implementation (Apache-2.0), see NOTICE.

using System.Numerics;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private static readonly BigInteger s_prime = (new BigInteger(3) << 324) - 1;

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

            public BigInteger Re => Real.Value;
            public BigInteger Im => Imaginary.Value;
            public static Fp2 One { get; } = new(1, 0);
            private static Fp2 Two { get; } = new(2, 0);
            public static Fp2 I { get; } = new(0, 1);
            public bool IsZero => this == default;

            public static implicit operator Fp2(int n) => n switch
            {
                0 => default,
                1 => One,
                2 => Two,
                -2 => -Two,
                _ => new(n, 0)
            };
            public static Fp2 operator +(in Fp2 a, in Fp2 b) => new(a.Real + b.Real, a.Imaginary + b.Imaginary);
            public static Fp2 operator -(in Fp2 a, in Fp2 b) => new(a.Real - b.Real, a.Imaginary - b.Imaginary);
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

            private BigInteger Norm() => (Real * Real + Imaginary * Imaginary).Value;

            public Fp2 Inverse()
            {
                var inverseNorm = BigInteger.ModPow(Norm(), s_prime - 2, s_prime);
                return new(Re * inverseNorm, -Im * inverseNorm);
            }

            public bool IsSquare() => IsZero || BigInteger.ModPow(Norm(), s_prime >> 1, s_prime).IsOne;

            // Match fp2_sqrt's choice of root. Since p = 3 mod 4, a square root of a norm
            // is its (p+1)/4 power. When Im is zero, use Re to avoid cancellation.
            public bool TrySqrt(out Fp2 root)
            {
                var delta = Im.IsZero ? Re : BigInteger.ModPow(Norm(), (s_prime + 1) >> 2, s_prime);
                var sum = (delta + Re) % s_prime;
                var twice = (sum << 1) % s_prime;
                var factor = BigInteger.ModPow(twice, s_prime >> 2, s_prime);
                var x = sum * factor % s_prime;
                var y = Im * factor % s_prime;
                root = (4 * x * x) % s_prime == twice ? new(x, y) : new(y, -x);
                return root.Square() == this;
            }
        }
    }
}
