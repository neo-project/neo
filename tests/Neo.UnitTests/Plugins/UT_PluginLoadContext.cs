// Copyright (C) 2015-2026 The Neo Project.
//
// UT_PluginLoadContext.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Plugins;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Neo.UnitTests.Plugins;

[TestClass]
public class UT_PluginLoadContext
{
    private const string FixtureAssemblyName = "Neo.PluginFixture";
    private const string DependencyAssemblyName = "Neo.PluginFixture.Dependency";

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TestLoadPluginsUsesIsolatedContext(bool nameMatchesDirectory)
    {
        var root = Directory.CreateTempSubdirectory("neo-plugin-");
        var testOutput = AppContext.BaseDirectory;
        var fixture = Path.Combine(testOutput, FixtureAssemblyName + ".dll");
        try
        {
            var pluginsDirectory = root.CreateSubdirectory("Plugins");
            pluginsDirectory.CreateSubdirectory("Empty");
            var directory = pluginsDirectory.CreateSubdirectory("InstalledPlugin");
            var assemblyName = nameMatchesDirectory ? directory.Name : FixtureAssemblyName;
            if (nameMatchesDirectory)
            {
                File.Copy(Path.Combine(testOutput, FixtureAssemblyName + ".deps.json"),
                    Path.Combine(directory.FullName, assemblyName + ".deps.json"));
                File.WriteAllText(Path.Combine(directory.FullName, "Invalid.dll"), "This file is not an assembly.");
            }
            else
            {
                File.Copy(Path.Combine(testOutput, FixtureAssemblyName + ".deps.json"),
                    Path.Combine(directory.FullName, FixtureAssemblyName + ".deps.json"));
                File.WriteAllText(Path.Combine(directory.FullName, "000_NotMain.dll"), "This file is not an assembly.");
            }
            var assemblyPath = Path.Combine(directory.FullName, assemblyName + ".dll");
            File.Copy(fixture, assemblyPath);
            var dependencyFile = DependencyAssemblyName + ".dll";
            File.Copy(Path.Combine(testOutput, dependencyFile), Path.Combine(directory.FullName, dependencyFile));
            var (nativeLibrary, nativeFixture) = OperatingSystem.IsWindows()
                ? ("hostpolicy.dll", "NeoPluginFixtureNative.dll")
                : OperatingSystem.IsMacOS()
                    ? ("libhostpolicy.dylib", "libNeoPluginFixtureNative.dylib")
                    : ("libhostpolicy.so", "libNeoPluginFixtureNative.so");
            // Reuse a native image from the test runtime to exercise the plugin's native sidecar probing.
            var nativePath = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), nativeLibrary);
            File.Copy(nativePath, Path.Combine(directory.FullName, nativeFixture));
            File.Copy(nativePath, Path.Combine(directory.FullName, "NeoPluginFixtureNativeExact.bin"));
            var hostAssemblyPath = typeof(Plugin).Assembly.Location;
            File.Copy(hostAssemblyPath, Path.Combine(directory.FullName, Path.GetFileName(hostAssemblyPath)));
            var ioAssemblyPath = typeof(Neo.IO.ISerializable).Assembly.Location;
            File.Copy(ioAssemblyPath, Path.Combine(directory.FullName, Path.GetFileName(ioAssemblyPath)));
            var extensionsAssemblyPath = typeof(ByteArrayComparer).Assembly.Location;
            File.Copy(extensionsAssemblyPath, Path.Combine(directory.FullName, Path.GetFileName(extensionsAssemblyPath)));

            // Windows keeps loaded assembly files open until the child process exits.
            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            foreach (var argument in new[]
            {
                "exec", "--runtimeconfig", Path.Combine(testOutput, "Neo.UnitTests.runtimeconfig.json"),
                "--depsfile", Path.Combine(testOutput, "Neo.UnitTests.deps.json"),
                fixture, root.FullName, assemblyPath
            })
                startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo)!;
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.AreEqual(0, process.ExitCode, await errors);

            using var result = JsonDocument.Parse(await output);
            var observations = result.RootElement;
            Assert.IsFalse(observations.GetProperty("loadedInDefaultContext").GetBoolean());
            Assert.IsFalse(observations.GetProperty("ownsHostAssembly").GetBoolean());
            Assert.IsTrue(observations.GetProperty("usesLocalDependency").GetBoolean());
            Assert.IsTrue(observations.GetProperty("nativeAssetLoaded").GetBoolean());
            Assert.IsTrue(observations.GetProperty("nativeAssetLoadedByExactName").GetBoolean());
            Assert.IsFalse(observations.GetProperty("missingNativeAssetLoaded").GetBoolean());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task TestLoadPluginsResolvesSiblingPluginAssembly()
    {
        var root = Directory.CreateTempSubdirectory("neo-plugin-sibling-");
        var testOutput = AppContext.BaseDirectory;
        var fixture = Path.Combine(testOutput, FixtureAssemblyName + ".dll");
        try
        {
            var pluginsDirectory = root.CreateSubdirectory("Plugins");
            // Sort consumer directory before sibling directory so sibling assembly is pulled in via Load() first,
            // then reused when LoadPlugins() visits the sibling directory (mirrors ApplicationLogs -> RpcServer).
            var consumerDir = pluginsDirectory.CreateSubdirectory("AConsumerPlugin");
            var assemblyPath = Path.Combine(consumerDir.FullName, FixtureAssemblyName + ".dll");
            File.Copy(fixture, assemblyPath);

            var siblingDir = pluginsDirectory.CreateSubdirectory(DependencyAssemblyName);
            var siblingPath = Path.Combine(siblingDir.FullName, DependencyAssemblyName + ".dll");
            File.Copy(Path.Combine(testOutput, DependencyAssemblyName + ".dll"), siblingPath);

            var (nativeLibrary, nativeFixture) = OperatingSystem.IsWindows()
                ? ("hostpolicy.dll", "NeoPluginFixtureNative.dll")
                : OperatingSystem.IsMacOS()
                    ? ("libhostpolicy.dylib", "libNeoPluginFixtureNative.dylib")
                    : ("libhostpolicy.so", "libNeoPluginFixtureNative.so");
            var nativePath = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), nativeLibrary);
            File.Copy(nativePath, Path.Combine(consumerDir.FullName, nativeFixture));
            File.Copy(nativePath, Path.Combine(consumerDir.FullName, "NeoPluginFixtureNativeExact.bin"));

            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            foreach (var argument in new[]
            {
                "exec", "--runtimeconfig", Path.Combine(testOutput, "Neo.UnitTests.runtimeconfig.json"),
                "--depsfile", Path.Combine(testOutput, "Neo.UnitTests.deps.json"),
                fixture, root.FullName, assemblyPath, siblingPath
            })
                startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo)!;
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.AreEqual(0, process.ExitCode, await errors);

            using var result = JsonDocument.Parse(await output);
            var observations = result.RootElement;
            Assert.IsFalse(observations.GetProperty("loadedInDefaultContext").GetBoolean());
            Assert.IsFalse(observations.GetProperty("ownsHostAssembly").GetBoolean());
            Assert.IsTrue(observations.GetProperty("usesLocalDependency").GetBoolean());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void TestDirectoryPathComparerMatchesPlatform()
    {
        var expected = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        Assert.AreSame(expected, PluginLoadContext.DirectoryPathComparer);

        var root = Directory.CreateTempSubdirectory("neo-plugin-case-");
        var fixture = Path.Combine(AppContext.BaseDirectory, FixtureAssemblyName + ".dll");
        try
        {
            var upperDir = Path.Combine(root.FullName, "PluginA");
            var lowerDir = Path.Combine(root.FullName, "plugina");
            Directory.CreateDirectory(upperDir);
            Directory.CreateDirectory(lowerDir);

            var upperPath = Path.Combine(upperDir, FixtureAssemblyName + ".dll");
            var lowerPath = Path.Combine(lowerDir, FixtureAssemblyName + ".dll");
            File.Copy(fixture, upperPath);
            if (!File.Exists(lowerPath))
                File.Copy(fixture, lowerPath);

            var upperContext = PluginLoadContext.GetOrCreate(upperPath);
            var lowerContext = PluginLoadContext.GetOrCreate(lowerPath);

            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
                Assert.AreSame(upperContext, lowerContext);
            else
                Assert.AreNotSame(upperContext, lowerContext);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
