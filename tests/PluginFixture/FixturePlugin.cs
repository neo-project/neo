// Copyright (C) 2015-2027 The Neo Project.
//
// FixturePlugin.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo;
using Neo.Cryptography.PostQuantum;
using Neo.Plugins;
using PluginFixture.Dependency;
using System.Reflection;

namespace PluginFixture
{
    public sealed class FixturePlugin : Plugin
    {
        public FixturePlugin()
        {
            _ = FixtureDependency.Value;
            _ = Logs.GetLogger("PluginFixture");
            _ = UovIsPkc.Verify([], [], []);
        }

        public string GetDependencyAssemblyLocation() =>
            typeof(FixtureDependency).Assembly.Location;

        public Assembly GetDependencyAssembly() =>
            typeof(FixtureDependency).Assembly;
    }
}
