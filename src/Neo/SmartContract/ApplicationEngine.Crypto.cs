// Copyright (C) 2015-2026 The Neo Project.
//
// ApplicationEngine.Crypto.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Network.P2P;
using System;

namespace Neo.SmartContract
{
    partial class ApplicationEngine
    {
        /// <summary>
        /// The price of System.Crypto.CheckSig.
        /// In the unit of datoshi, 1 datoshi = 1e-8 GAS
        /// </summary>
        public const long CheckSigPrice = 1 << 15;

        /// <summary>
        /// The price of a single signature verification since Huyao hardfork, in the unit of 1e-11 GAS.
        /// </summary>
        private const long CheckSigPriceSinceHuyao = 2326967;

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Crypto.CheckSig.
        /// Checks the signature for the current script container.
        /// </summary>
        public static readonly InteropDescriptor System_Crypto_CheckSig = Register("System.Crypto.CheckSig", nameof(CheckSig), CheckSigPrice, CallFlags.None, stateLess: true);

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Crypto.CheckMultisig.
        /// Checks the signatures for the current script container.
        /// </summary>
        public static readonly InteropDescriptor System_Crypto_CheckMultisig = Register("System.Crypto.CheckMultisig", nameof(CheckMultisig), 0, CallFlags.None, stateLess: true);

        /// <summary>
        /// The implementation of System.Crypto.CheckSig.
        /// Checks the signature for the current script container.
        /// </summary>
        /// <param name="pubkey">The public key of the account.</param>
        /// <param name="signature">The signature of the current script container.</param>
        /// <returns><see langword="true"/> if the signature is valid; otherwise, <see langword="false"/>.</returns>
        [InteropPrice(Hardfork.HF_Huyao, CheckSigPriceSinceHuyao)]
        protected internal bool CheckSig(ReadOnlyMemory<byte> pubkey, ReadOnlyMemory<byte> signature)
        {
            // Note (#4815): Mainnet only took the modern branch (T:15543950),
            // while Testnet took both (F:5548755, T:21567815). Forcing the
            // modern verifier left Mainnet state unchanged through Gorgon,
            // but changed 1,779,133 persisted Testnet entries at block
            // 17,960,000. Keep the historical gate for Testnet replay.
            if (IsHardforkEnabled(Hardfork.HF_Gorgon))
                return Crypto.VerifySignature(ScriptContainer!.GetSignData(ProtocolSettings.Network), signature.Span, pubkey.Span, ECCurve.Secp256r1);
            return Crypto.VerifySignatureV0(ScriptContainer!.GetSignData(ProtocolSettings.Network), signature.Span, pubkey.Span, ECCurve.Secp256r1);
        }

        /// <summary>
        /// The implementation of System.Crypto.CheckMultisig.
        /// Checks the signatures for the current script container.
        /// </summary>
        /// <param name="pubkeys">The public keys of the account.</param>
        /// <param name="signatures">The signatures of the current script container.</param>
        /// <returns><see langword="true"/> if the signatures are valid; otherwise, <see langword="false"/>.</returns>
        protected internal bool CheckMultisig(ReadOnlyMemory<byte>[] pubkeys, ReadOnlyMemory<byte>[] signatures)
        {
            var message = ScriptContainer!.GetSignData(ProtocolSettings.Network);
            int m = signatures.Length, n = pubkeys.Length;
            if (n == 0) throw new ArgumentException("pubkeys array cannot be empty.");
            if (m == 0) throw new ArgumentException("signatures array cannot be empty.");
            if (m > n) throw new ArgumentException($"signatures count ({m}) cannot be greater than pubkeys count ({n}).");
            if (IsHardforkEnabled(Hardfork.HF_Huyao))
                AddFemtoGas(CheckSigPriceSinceHuyao * n * _execFeeFactor, false);
            else
                AddFee(CheckSigPrice * n * _execFeeFactor, false);
            ECPoint[]? decodedPubkeys = null;
            if (IsHardforkEnabled(Hardfork.HF_Iara, enabledWithoutSnapshot: true))
            {
                // Validate all keys before signature matching can exit early.
                decodedPubkeys = new ECPoint[n];
                for (int j = 0; j < n; j++)
                {
                    var point = ECPoint.DecodePoint(pubkeys[j].Span, ECCurve.Secp256r1);
                    _ = Crypto.CreateECDsa(point);
                    decodedPubkeys[j] = point;
                }
            }
            for (int i = 0, j = 0; i < m && j < n;)
            {
                if (decodedPubkeys is not null
                    ? Crypto.VerifySignature(message, signatures[i].Span, decodedPubkeys[j])
                    : Crypto.VerifySignature(message, signatures[i].Span, pubkeys[j].Span, ECCurve.Secp256r1))
                    i++;
                j++;
                if (m - i > n - j)
                    return false;
            }
            return true;
        }
    }
}
