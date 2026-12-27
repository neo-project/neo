// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Gluing.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from the SQIsign reference implementation (Apache-2.0). See THIRD-PARTY-NOTICES.txt.

using System;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        // Each point on the product pairs one X:Z point from each curve.
        private readonly record struct Couple(Point C, Point A)
        {
            public Couple Twice(Fp2 c24, Fp2 a24) => new(Double(C, c24), Double(A, a24));

            public Couple Sum(in Couple other, in Couple difference) =>
                new(Add(C, other.C, difference.C), Add(A, other.A, difference.A));
        }

        // The ladder retains [2^k]P and [2^k - 1]P. Their difference is always P.
        private readonly record struct Lift(Couple Even, Couple Odd)
        {
            public Lift Advance(in Couple seed, Fp2 c24, Fp2 a24, int count)
            {
                Couple even = Even, odd = Odd;
                for (int i = 0; i < count; i++)
                {
                    odd = even.Sum(odd, seed);
                    even = even.Twice(c24, a24);
                }
                return new(even, odd);
            }
        }

        // Translation by a two-torsion point acts by a trace-zero matrix [A B; C -A].
        private readonly record struct Translation(Fp2 A, Fp2 B, Fp2 C)
        {
            public Theta TensorRow(Translation other) => new(A * other.A, A * other.B, B * other.A, B * other.B);

            public Theta OnFirst(in Theta row) => new(A * row.X + C * row.Z, A * row.Y + C * row.T,
                B * row.X - A * row.Z, B * row.Y - A * row.T);

            public Theta OnSecond(in Theta row) => new(A * row.X + C * row.Y, B * row.X - A * row.Y,
                A * row.Z + C * row.T, B * row.Z - A * row.T);
        }

        private readonly record struct Translations(Fp2 Delta, Translation P, Translation Q, Translation Sum);

        private static bool TryTranslations(Point p, Point q, Fp2 a, Fp2 a24, out Translations basis)
        {
            basis = default;
            Point p2 = Double(p, a24), q2 = Double(q, a24);
            if (!IsTwoTorsion(p2, a) || !IsTwoTorsion(q2, a) || p2.X * q2.Z == p2.Z * q2.X)
                return false;

            // Locate the canonical order-four point among P, Q and P+Q.
            Fp2 plus = Fp2.I * (p.X + p.Z) * (q.X - q.Z);
            Fp2 minus = (p.X - p.Z) * (q.X + q.Z);
            int position;
            if (p.X == p.Z) position = 0;
            else if (p.X == -p.Z) position = 1;
            else if (q.X == q.Z) position = 2;
            else if (q.X == -q.Z) position = 3;
            else if (plus == -minus) position = 4;
            else if (plus == minus) position = 5;
            else return false;

            Point other = position < 2 ? q : p;
            Fp2 xx = other.X.Square(), zz = other.Z.Square();
            Fp2 delta = xx - zz, sum = xx + zz, cross = 2 * other.X * other.Z;
            Fp2 d = (position & 1) == 0 ? -delta : delta;
            Fp2 i = position is 0 or 3 or 4 ? Fp2.I : -Fp2.I;
            Translation g1 = new(-sum, cross, -cross);
            Translation g2 = new(0, d, d);
            Translation g3 = new(i * cross, -i * sum, i * sum);
            if (position < 2) (g1, g2) = (g2, g1);
            if (position >= 4) (g2, g3) = (g3, g2);
            basis = new(delta, g1, g2, g3);
            return true;
        }

        private readonly record struct GluingMatrix(Theta R0, Theta R1, Theta R2, Theta R3)
        {
            public static GluingMatrix Create(in Translations c, in Translations a)
            {
                Fp2 delta = c.Delta * a.Delta;
                Theta u = c.P.TensorRow(a.P), v = c.Q.TensorRow(a.Q), w = c.Sum.TensorRow(a.Sum);
                Theta first = new(delta + u.X + v.X - w.X, u.Y + v.Y - w.Y,
                    u.Z + v.Z - w.Z, u.T + v.T - w.T);
                Theta second = a.Q.OnSecond(first);
                return new(Scale(first, delta), Scale(second, c.Delta),
                    Scale(c.P.OnFirst(first), a.Delta), c.P.OnFirst(second));
            }

            private static Theta Scale(in Theta p, Fp2 k) => new(k * p.X, k * p.Y, k * p.Z, k * p.T);

            private static Fp2 Dot(in Theta r, in Theta p) => r.X * p.X + r.Y * p.Y + r.Z * p.Z + r.T * p.T;

            public Theta Apply(in Couple p)
            {
                Theta t = new(p.C.X * p.A.X, p.C.X * p.A.Z, p.C.Z * p.A.X, p.C.Z * p.A.Z);
                return new(Dot(R0, t), Dot(R1, t), Dot(R2, t), Dot(R3, t));
            }

            // Differential addition supplies P+Q and P-Q directly. Their
            // pointwise product recovers the image up to a common factor.
            public Theta Image(in Lift lift, in Couple seed, in Theta inverse)
            {
                Couple sum = lift.Even.Sum(seed, lift.Odd);
                return Apply(sum).Multiply(Apply(lift.Odd)).Hadamard().Multiply(inverse);
            }
        }

        private static bool TryGlue(Fp2 challengeA, Basis challenge, Fp2 auxA, Basis aux, Span<ThetaPair> kernel,
            Span<int> remaining, out int top, out Theta origin)
        {
            top = 0;
            origin = default;
            if (challenge.P.Z.IsZero || challenge.Q.Z.IsZero || aux.P.Z.IsZero || aux.Q.Z.IsZero)
                return false;

            Fp2 c24 = A24(challengeA), a24 = A24(auxA);
            Couple p = new(challenge.P, aux.P), q = new(challenge.Q, aux.Q);
            Couple zero = new(new Point(1, 0), new Point(1, 0));
            Span<(Lift P, Lift Q)> lifts = stackalloc (Lift P, Lift Q)[kernel.Length];
            lifts[0] = (new(p, zero), new(q, zero));
            remaining[0] = ResponseBits;
            // Recomputing the short tail in theta coordinates is cheaper than
            // pushing more points through the gluing isogeny.
            while (remaining[top] > 1)
            {
                int count = remaining[top] >= 16 ? remaining[top] / 2 : remaining[top] - 1;
                lifts[top + 1] = (lifts[top].P.Advance(p, c24, a24, count),
                    lifts[top].Q.Advance(q, c24, a24, count));
                remaining[top + 1] = remaining[top] - count;
                top++;
            }

            Couple p8 = lifts[top].P.Even, q8 = lifts[top].Q.Even;
            Couple p4 = p8.Twice(c24, a24), q4 = q8.Twice(c24, a24);
            if (!TryTranslations(p4.C, q4.C, challengeA, c24, out var c) ||
                !TryTranslations(p4.A, q4.A, auxA, a24, out var a))
                return false;

            var matrix = GluingMatrix.Create(c, a);
            Theta u = matrix.Apply(p8).Square().Hadamard(), v = matrix.Apply(q8).Square().Hadamard();
            if (!u.T.IsZero || !v.T.IsZero || u.X.IsZero || u.Y.IsZero || u.Z.IsZero || v.X.IsZero || v.Z.IsZero)
                return false;

            Fp2 x = u.X * v.X, y = u.Y * v.X, z = u.X * v.Z, yz = u.Y * v.Z;
            origin = new Theta(x, y, z, 0).Hadamard();
            Fp2 p1 = u.Z * y, p2 = u.X * yz, q1 = v.Y * z, q2 = v.X * yz;
            Theta imageP = matrix.Image(lifts[top].P, p, new Theta(p1, p1, p2, p2));
            Theta imageQ = matrix.Image(lifts[top].Q, q, new Theta(q1, q2, q1, q2));
            kernel[0] = new(imageP.Hadamard(), imageQ.Hadamard());
            remaining[0]--;
            Theta inverseP = imageP.Reciprocal(), inverseQ = imageQ.Reciprocal();
            for (int i = 1; i < top; i++)
            {
                kernel[i] = new(matrix.Image(lifts[i].P, p, inverseP).Hadamard(),
                    matrix.Image(lifts[i].Q, q, inverseQ).Hadamard());
                remaining[i]--;
            }
            top--;
            return true;
        }
    }
}
