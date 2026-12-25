// Copyright (C) 2015-2026 The Neo Project.
//
// FixturePlugin.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Plugins;

namespace Neo.PluginFixture;

public sealed class FixturePlugin : Plugin
{
    public FixturePlugin()
    {
        _ = Dependency.FixtureDependency.Value;
    }

    public string GetDependencyAssemblyLocation() =>
        typeof(Dependency.FixtureDependency).Assembly.Location;
}
