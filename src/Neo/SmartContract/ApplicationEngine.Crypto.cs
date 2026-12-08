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
        public static readonly InteropDescriptor System_Crypto_CheckSig = Register("System.Crypto.CheckSig", nameof(CheckSig), CheckSigPrice, CallFlags.None);

        private bool IsMainnetOrGorgonEnabled()
        {
            const uint mainnetNetwork = 0x334F454Eu;
            return ProtocolSettings?.Network == mainnetNetwork || IsHardforkEnabled(Hardfork.HF_Gorgon);
        }

        /// <summary>
        /// The <see cref="InteropDescriptor"/> of System.Crypto.CheckMultisig.
        /// Checks the signatures for the current script container.
        /// </summary>
        public static readonly InteropDescriptor System_Crypto_CheckMultisig = Register("System.Crypto.CheckMultisig", nameof(CheckMultisig), 0, CallFlags.None);

        /// <summary>
        /// The implementation of System.Crypto.CheckSig.
        /// Checks the signature for the current script container.
        /// </summary>
        /// <param name="pubkey">The public key of the account.</param>
        /// <param name="signature">The signature of the current script container.</param>
        /// <returns><see langword="true"/> if the signature is valid; otherwise, <see langword="false"/>.</returns>
        [InteropPrice(Hardfork.HF_Huyao, CheckSigPriceSinceHuyao)]
        protected internal bool CheckSig(byte[] pubkey, byte[] signature)
        {
            // Note (#4815): Mainnet only took the modern branch (T:15543950),
            // while Testnet took both (F:5548755, T:21567815). Skip the fork
            // lookup on Mainnet; Testnet and other networks keep the old check.
            // IsTestnetAndHardforkEnabled would choose the legacy branch on Mainnet.
            /* Previous code:
            if (IsHardforkEnabled(Hardfork.HF_Gorgon))
                return Crypto.VerifySignature(ScriptContainer!.GetSignData(ProtocolSettings.Network), signature, pubkey, ECCurve.Secp256r1);
            return Crypto.VerifySignatureV0(ScriptContainer!.GetSignData(ProtocolSettings.Network), signature, pubkey, ECCurve.Secp256r1);
            */
            if (IsMainnetOrGorgonEnabled())
                return Crypto.VerifySignature(ScriptContainer!.GetSignData(ProtocolSettings.Network), signature, pubkey, ECCurve.Secp256r1);
            return Crypto.VerifySignatureV0(ScriptContainer!.GetSignData(ProtocolSettings.Network), signature, pubkey, ECCurve.Secp256r1);
        }

        /// <summary>
        /// The implementation of System.Crypto.CheckMultisig.
        /// Checks the signatures for the current script container.
        /// </summary>
        /// <param name="pubkeys">The public keys of the account.</param>
        /// <param name="signatures">The signatures of the current script container.</param>
        /// <returns><see langword="true"/> if the signatures are valid; otherwise, <see langword="false"/>.</returns>
        protected internal bool CheckMultisig(byte[][] pubkeys, byte[][] signatures)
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
            var isGorgon = IsHardforkEnabled(Hardfork.HF_Gorgon);
            for (int i = 0, j = 0; i < m && j < n;)
            {
                var ok = isGorgon ? Crypto.VerifySignature(message, signatures[i], pubkeys[j], ECCurve.Secp256r1) : Crypto.VerifySignatureV0(message, signatures[i], pubkeys[j], ECCurve.Secp256r1);
                if (ok)
                    i++;
                j++;
                if (m - i > n - j)
                    return false;
            }
            return true;
        }
    }
}
