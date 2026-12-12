// Copyright (C) 2015-2026 The Neo Project.
//
// NEP6Contract.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Extensions;
using Neo.Json;
using Neo.SmartContract;
using System;
using System.Linq;

namespace Neo.Wallets.NEP6
{
    internal class NEP6Contract : Contract
    {
        public required string[] ParameterNames;
        public bool Deployed;

        public static NEP6Contract? FromJson(JObject? json)
        {
            if (json == null) return null;
            var parameters = (JArray)json.GetRequiredField("parameters", nameof(NEP6Contract));
            return new NEP6Contract
            {
                Script = Convert.FromBase64String(json.GetRequiredField("script", nameof(NEP6Contract)).AsString()),
                ParameterList = parameters.Select(p => ((JObject)p!).GetRequiredField("type", "NEP6Contract parameter").GetEnum<ContractParameterType>()).ToArray(),
                ParameterNames = parameters.Select(p => ((JObject)p!).GetRequiredField("name", "NEP6Contract parameter").AsString()).ToArray(),
                Deployed = json.GetRequiredField("deployed", nameof(NEP6Contract)).AsBoolean()
            };
        }

        public JObject ToJson()
        {
            JObject contract = new();
            contract["script"] = Convert.ToBase64String(Script);
            contract["parameters"] = new JArray(ParameterList.Zip(ParameterNames, (type, name) =>
            {
                JObject parameter = new();
                parameter["name"] = name;
                parameter["type"] = type;
                return parameter;
            }));
            contract["deployed"] = Deployed;
            return contract;
        }
    }
}
