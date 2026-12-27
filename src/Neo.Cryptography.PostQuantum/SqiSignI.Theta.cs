// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Theta.cs file belongs to the neo project and is free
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
        private readonly record struct Theta(Fp2 X, Fp2 Y, Fp2 Z, Fp2 T)
        {
            public readonly Fp2 X = X;
            public readonly Fp2 Y = Y;
            public readonly Fp2 Z = Z;
            public readonly Fp2 T = T;

            public Theta Hadamard()
            {
                Fp2 a = X + Y, b = X - Y, c = Z + T, d = Z - T;
                return new(a + c, b + d, a - c, b - d);
            }

            public Theta Square() => new(X.Square(), Y.Square(), Z.Square(), T.Square());

            public Theta Multiply(in Theta p) => new(X * p.X, Y * p.Y, Z * p.Z, T * p.T);

            // Projective reciprocal, without a field inversion.
            public Theta Reciprocal()
            {
                Fp2 xy = X * Y, zt = Z * T;
                return new(Y * zt, X * zt, T * xy, Z * xy);
            }

            public Theta Transform(bool dual) => (dual ? Hadamard() : this).Square().Hadamard();

            public Theta Double(in Theta inverseSquare, in Theta inverseDual) =>
                Square().Hadamard().Square().Multiply(inverseSquare).Hadamard().Multiply(inverseDual);
        }

        private readonly record struct ThetaPair(Theta P, Theta Q);

        // After gluing, the first quotient uses regular coordinates. Subsequent
        // quotients use dual coordinates until the final elliptic product.
        private static bool TryCommitment(Fp2 challengeA, Basis challengeBasis, Fp2 auxA, Basis auxBasis,
            out Fp2 commitmentA)
        {
            commitmentA = default;
            // Splitting the remaining length in half requires ceil(log2(n)) + 1 slots.
            int capacity = BitOperations.Log2((uint)(ResponseBits - 1)) + 2;
            Span<int> remaining = stackalloc int[capacity];
            Span<ThetaPair> kernel = stackalloc ThetaPair[capacity];
            if (!TryGlue(challengeA, challengeBasis, auxA, auxBasis, kernel, remaining,
                out int top, out Theta origin))
                return false;

            Theta inverseDual = origin.Reciprocal();
            for (int step = 1; step < ResponseBits; step++)
            {
                if (remaining[top] > 1)
                {
                    Theta inverseSquare = origin.Square().Hadamard().Reciprocal();
                    while (remaining[top] > 1)
                    {
                        int count = remaining[top] / 2;
                        var (p, q) = kernel[top];
                        for (int j = 0; j < count; j++)
                        {
                            p = p.Double(inverseSquare, inverseDual);
                            q = q.Double(inverseSquare, inverseDual);
                        }
                        kernel[top + 1] = new(p, q);
                        remaining[top + 1] = remaining[top] - count;
                        top++;
                    }
                }

                bool dual = step != 1;
                Theta u = kernel[top].P.Transform(dual);
                Theta v = kernel[top].Q.Transform(dual);
                Fp2 left = u.Y * v.T, right = u.X * v.Z;
                inverseDual = new(left * v.Z, right * v.T, left * v.X, right * v.Y);

                // Before the last step the factors must be nonzero and the
                // lifted 4-torsion must be isotropic. The final step splits.
                if (step != ResponseBits - 1 &&
                    (u.X.IsZero || u.Y.IsZero || v.X.IsZero || v.Y.IsZero || v.Z.IsZero || v.T.IsZero ||
                     u.Z * inverseDual.Z != u.T * inverseDual.T))
                    return false;

                Fp2 factor = v.X * v.Y;
                origin = new(factor * u.X, factor * u.Y, inverseDual.T, inverseDual.Z);
                for (int j = 0; j < top; j++)
                {
                    var (p, q) = kernel[j];
                    kernel[j] = new(p.Transform(dual).Multiply(inverseDual), q.Transform(dual).Multiply(inverseDual));
                    remaining[j]--;
                }
                top--;
            }

            // A nondegenerate rank-one tensor gives the two elliptic factors.
            // The commitment is the first factor. Validate the other one too.
            Fp2 x = origin.X + origin.Z, y = origin.Y + origin.T;
            Fp2 z = origin.Y - origin.T, t = origin.X - origin.Z;
            if (x.IsZero || y.IsZero || z.IsZero || t.IsZero || x * t != y * z ||
                x.Square().Square() == y.Square().Square())
                return false;
            return TryMontgomery(new Point(x, z), out commitmentA);
        }
    }
}
