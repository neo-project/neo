// Copyright (C) 2015-2026 The Neo Project.
//
// Hardfork.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;

namespace Neo
{
    public enum Hardfork : byte
    {
        HF_Aspidochelone,
        HF_Basilisk,
        HF_Cockatrice,
        /// <summary>
        /// Historical activation point. Once #4883 and #4884
        /// are applied, no remaining IsHardforkEnabled check selects a Domovoi-specific
        /// runtime path. Retained for activation order and configuration compatibility.
        /// </summary>
        HF_Domovoi,
        HF_Echidna,
        HF_Faun,
        HF_Gorgon,
        HF_Huyao,
        /// <summary>
        /// First hardfork that can be activated via Policy's `activateHardfork` call.
        /// </summary>
        HF_Iara,
        HF_Jackalope,
        HF_SmartAccountV1
    }

    /// <summary>
    /// Helpers for the raw hardfork names used by Policy (e.g. <c>Iara</c>, not <c>HF_Iara</c>).
    /// </summary>
    public static class Hardforks
    {
        /// <summary>
        /// Returns the on-chain name of a hardfork (the enum identifier without the <c>HF_</c> prefix).
        /// </summary>
        public static string GetName(Hardfork hardfork)
        {
            var name = hardfork.ToString();
            return name.StartsWith("HF_", StringComparison.Ordinal) ? name[3..] : name;
        }

        /// <summary>
        /// Parses a Policy hardfork name. Only the full raw name is accepted
        /// (case-sensitive), e.g. <c>Iara</c>, not <c>iara</c> or <c>HF_Iara</c>.
        /// </summary>
        public static bool TryParseExact(string? name, out Hardfork hardfork)
        {
            hardfork = default;
            if (string.IsNullOrEmpty(name))
                return false;

            // Enum.TryParse also accepts numeric names (e.g. "8"). Require the canonical "HF_*" name.
            var key = "HF_" + name;
            if (!Enum.TryParse(key, ignoreCase: false, out hardfork))
                return false;
            if (Enum.GetName(hardfork) != key)
            {
                hardfork = default;
                return false;
            }

            return true;
        }
    }
}
