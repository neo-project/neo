// Copyright (C) 2015-2026 The Neo Project.
//
// SqiSignI.Random.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

// Adapted from the SQIsign reference implementation (Apache-2.0). See THIRD-PARTY-NOTICES.txt.

using Org.BouncyCastle.Crypto.Digests;
using System;
using System.Security.Cryptography;

namespace Neo.Cryptography.PostQuantum
{
    public static partial class SqiSignI
    {
        private sealed partial class Signer : IDisposable
        {
            // Each operation owns its root seed and independent SHAKE256 streams.
            // Context handles are one-based so zero always means unseeded.
            private readonly ShakeDigest?[] _streams = new ShakeDigest?[4];
            private byte[]? _entropy;
            private bool _seeded;
            private int _defaultDomain;

            public Signer(ReadOnlySpan<byte> entropy)
            {
                if (!BitConverter.IsLittleEndian)
                    throw new PlatformNotSupportedException("SQIsign signing requires a little-endian platform.");
                if (entropy.Length != EntropyBytes)
                    throw new ArgumentException("Expected 48 bytes of SQIsign entropy.", nameof(entropy));
                InitializeParameters();
                _entropy = entropy.ToArray();
            }

            private int PrngSeed()
            {
                if (_entropy is null || _seeded) return -1;
                _seeded = true;
                return PrngDomainSeed(new Span<int>(ref _defaultDomain), "def");
            }

            private int PrngDomainSeed(Span<int> ctx, string domain)
            {
                if (!_seeded || _entropy is null || ctx.IsEmpty) return -1;
                int index = domain switch
                {
                    "def" => 0,
                    "key" => 1,
                    "com" => 2,
                    "res" => 3,
                    _ => -1
                };
                if (index < 0 || _streams[index] is not null) return -1;

                var stream = _streams[index] = new ShakeDigest(256);
                stream.BlockUpdate(_entropy);
                foreach (char c in domain) stream.Update((byte)c);
                ctx[0] = index + 1;
                return 0;
            }

            private int PrngRandomBytes(Span<int> ctx, Span<byte> output, ulong count)
            {
                if (ctx.IsEmpty || ctx[0] < 1 || ctx[0] > _streams.Length ||
                    _streams[ctx[0] - 1] is not { } stream || count > (ulong)output.Length)
                    return -1;

                // Output continues squeezing this domain from the previous call.
                stream.Output(output[..(int)count]);
                return 0;
            }

            private void PrngDomainClear(Span<int> ctx)
            {
                if (ctx.IsEmpty || ctx[0] == 0) return;
                int index = ctx[0] - 1;
                _streams[index]?.Reset();
                _streams[index] = null;
                ctx[0] = 0;
            }

            private void PrngClear()
            {
                if (_entropy is null) return;
                CryptographicOperations.ZeroMemory(_entropy);
                _entropy = null;
                _seeded = false;
                _defaultDomain = 0;
                foreach (var stream in _streams) stream?.Reset();
                Array.Clear(_streams);
            }

            public void Dispose() => PrngClear();

            private void ChallengeHash(ReadOnlySpan<byte> encoded, ReadOnlySpan<byte> message, Span<byte> dest)
            {
                // encoded is the public key followed by the commitment curve's Montgomery A coefficient.
                var hash = ShakePool.RentShake256();
                hash.BlockUpdate("SQI"u8);
                hash.BlockUpdate(encoded);
                hash.BlockUpdate(message);
                dest.Clear();
                hash.OutputFinal(dest[..ChallengeBytes]);
            }
        }
    }
}
