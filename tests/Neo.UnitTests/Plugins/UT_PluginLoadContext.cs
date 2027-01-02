// Copyright (C) 2015-2027 The Neo Project.
//
// UT_PluginLoadContext.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.BLS12_381;
using Neo.Cryptography.PostQuantum;
using Neo.IO;
using Neo.Json;
using Neo.Plugins;
using Neo.VM;
using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace Neo.UnitTests.Plugins
{
    [TestClass]
    public class UT_PluginLoadContext
    {
        private const string FixtureAssemblyName = "PluginFixture";
        private const string DependencyAssemblyName = "PluginFixture.Dependency";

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
                var dependencyPath = Path.Combine(directory.FullName, dependencyFile);
                File.Copy(Path.Combine(testOutput, dependencyFile), dependencyPath);

                var (nativeLibrary, nativeExtension, nativePrefix) = OperatingSystem.IsWindows()
                    ? ("hostpolicy.dll", ".dll", string.Empty)
                    : OperatingSystem.IsMacOS()
                        ? ("libhostpolicy.dylib", ".dylib", "lib")
                        : ("libhostpolicy.so", ".so", "lib");
                var nativePath = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), nativeLibrary);
                File.Copy(nativePath, Path.Combine(directory.FullName, $"{nativePrefix}PluginFixtureNative{nativeExtension}"));
                File.Copy(nativePath, Path.Combine(directory.FullName, "PluginFixtureNativeExact.bin"));
                File.Copy(nativePath, Path.Combine(directory.FullName, $"libPluginFixturePrefixed{nativeExtension}"));

                var rid = GetPortableRid();
                if (rid is not null)
                {
                    var ridNativeDir = Directory.CreateDirectory(Path.Combine(directory.FullName, "runtimes", rid, "native"));
                    File.Copy(nativePath, Path.Combine(ridNativeDir.FullName, $"{nativePrefix}PluginFixtureRidNative{nativeExtension}"));
                }

                foreach (var hostAssembly in new[]
                {
                    typeof(Plugin).Assembly,
                    typeof(ISerializable).Assembly,
                    typeof(Logs).Assembly,
                    typeof(JObject).Assembly,
                    typeof(ExecutionEngine).Assembly,
                    typeof(G1Affine).Assembly,
                    typeof(UovIsPkc).Assembly,
                    typeof(IActorRef).Assembly,
                    typeof(ILogger).Assembly
                })
                {
                    File.Copy(hostAssembly.Location, Path.Combine(directory.FullName, Path.GetFileName(hostAssembly.Location)));
                }

                using var result = await RunFixtureAsync(root.FullName, assemblyPath);
                var observations = result.RootElement.GetProperty("plugins")[0];
                Assert.IsFalse(observations.GetProperty("loadedInDefaultContext").GetBoolean());
                Assert.IsFalse(observations.GetProperty("ownsHostAssembly").GetBoolean());
                Assert.AreEqual(ResolveRealPath(dependencyPath), observations.GetProperty("dependencyLocation").GetString());
                Assert.IsTrue(observations.GetProperty("nativeAssetLoaded").GetBoolean());
                Assert.IsTrue(observations.GetProperty("nativeAssetLoadedByExactName").GetBoolean());
                Assert.IsTrue(observations.GetProperty("prefixedNativeAssetLoaded").GetBoolean());
                if (rid is not null)
                    Assert.IsTrue(observations.GetProperty("ridNativeAssetLoaded").GetBoolean());
                Assert.IsFalse(observations.GetProperty("missingNativeAssetLoaded").GetBoolean());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task TestLoadPluginsIsolatesDependenciesAcrossPlugins()
        {
            var root = Directory.CreateTempSubdirectory("neo-plugin-isolate-");
            var testOutput = AppContext.BaseDirectory;
            var fixture = Path.Combine(testOutput, FixtureAssemblyName + ".dll");
            var dependency = Path.Combine(testOutput, DependencyAssemblyName + ".dll");
            try
            {
                var pluginsDirectory = root.CreateSubdirectory("Plugins");
                var dirA = pluginsDirectory.CreateSubdirectory("PluginA");
                var pathA = Path.Combine(dirA.FullName, FixtureAssemblyName + ".dll");
                var depA = Path.Combine(dirA.FullName, DependencyAssemblyName + ".dll");
                File.Copy(fixture, pathA);
                File.Copy(dependency, depA);

                var dirB = pluginsDirectory.CreateSubdirectory("PluginB");
                var pathB = Path.Combine(dirB.FullName, FixtureAssemblyName + ".dll");
                var depB = Path.Combine(dirB.FullName, DependencyAssemblyName + ".dll");
                File.Copy(fixture, pathB);
                File.Copy(dependency, depB);

                using var result = await RunFixtureAsync(root.FullName, pathA, pathB);
                var plugins = result.RootElement.GetProperty("plugins");
                var a = plugins[0];
                var b = plugins[1];

                Assert.AreEqual(2, result.RootElement.GetProperty("pluginCount").GetInt32());
                Assert.IsFalse(a.GetProperty("loadedInDefaultContext").GetBoolean());
                Assert.IsFalse(b.GetProperty("loadedInDefaultContext").GetBoolean());
                Assert.AreNotEqual(a.GetProperty("contextId").GetInt32(), b.GetProperty("contextId").GetInt32());
                Assert.AreNotEqual(a.GetProperty("dependencyAssemblyHash").GetInt32(), b.GetProperty("dependencyAssemblyHash").GetInt32());
                Assert.AreEqual(ResolveRealPath(depA), a.GetProperty("dependencyLocation").GetString());
                Assert.AreEqual(ResolveRealPath(depB), b.GetProperty("dependencyLocation").GetString());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task TestLoadPluginsResolvesAndDeduplicatesSiblingPluginAssembly()
        {
            var root = Directory.CreateTempSubdirectory("neo-plugin-sibling-");
            var testOutput = AppContext.BaseDirectory;
            var fixture = Path.Combine(testOutput, FixtureAssemblyName + ".dll");
            var dependency = Path.Combine(testOutput, DependencyAssemblyName + ".dll");
            try
            {
                var pluginsDirectory = root.CreateSubdirectory("Plugins");
                // Sort consumer before sibling so sibling is resolved during Load() first,
                // and verify the stray duplicate inside consumerDir is skipped.
                var consumerDir = pluginsDirectory.CreateSubdirectory("AConsumerPlugin");
                var assemblyPath = Path.Combine(consumerDir.FullName, FixtureAssemblyName + ".dll");
                File.Copy(fixture, assemblyPath);
                File.Copy(dependency, Path.Combine(consumerDir.FullName, DependencyAssemblyName + ".dll"));

                var siblingDir = pluginsDirectory.CreateSubdirectory(DependencyAssemblyName);
                var siblingPath = Path.Combine(siblingDir.FullName, DependencyAssemblyName + ".dll");
                File.Copy(dependency, siblingPath);

                using var result = await RunFixtureAsync(root.FullName, assemblyPath);
                var observations = result.RootElement.GetProperty("plugins")[0];
                Assert.IsFalse(observations.GetProperty("loadedInDefaultContext").GetBoolean());
                Assert.IsFalse(observations.GetProperty("ownsHostAssembly").GetBoolean());
                Assert.AreEqual(ResolveRealPath(siblingPath), observations.GetProperty("dependencyLocation").GetString());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task TestLoadPluginsResolvesLegacyPluginsRootFallback()
        {
            var root = Directory.CreateTempSubdirectory("neo-plugin-root-");
            var testOutput = AppContext.BaseDirectory;
            var fixture = Path.Combine(testOutput, FixtureAssemblyName + ".dll");
            var dependency = Path.Combine(testOutput, DependencyAssemblyName + ".dll");
            try
            {
                var pluginsDirectory = root.CreateSubdirectory("Plugins");
                var consumerDir = pluginsDirectory.CreateSubdirectory("ConsumerPlugin");
                var assemblyPath = Path.Combine(consumerDir.FullName, FixtureAssemblyName + ".dll");
                File.Copy(fixture, assemblyPath);

                var rootDependencyPath = Path.Combine(pluginsDirectory.FullName, DependencyAssemblyName + ".dll");
                File.Copy(dependency, rootDependencyPath);

                using var result = await RunFixtureAsync(root.FullName, assemblyPath);
                var observations = result.RootElement.GetProperty("plugins")[0];
                Assert.IsFalse(observations.GetProperty("loadedInDefaultContext").GetBoolean());
                Assert.IsFalse(observations.GetProperty("ownsHostAssembly").GetBoolean());
                Assert.AreEqual(ResolveRealPath(rootDependencyPath), observations.GetProperty("dependencyLocation").GetString());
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

        [TestMethod]
        public async Task TestDefaultContextResolvesUniquePluginMainAssembly()
        {
            var root = Directory.CreateTempSubdirectory("neo-plugin-default-resolve-");
            try
            {
                using var result = await RunFixtureAsync(root.FullName, "--test-default-resolve");
                var observations = result.RootElement;
                Assert.AreEqual(6, observations.GetProperty("pluginCount").GetInt32());
                Assert.IsTrue(observations.GetProperty("sameInstance").GetBoolean());
                Assert.IsTrue(observations.GetProperty("consoleServiceLoadedInPluginContext").GetBoolean());
                Assert.IsTrue(observations.GetProperty("uniqueSecondarySameInstance").GetBoolean());
                Assert.IsTrue(observations.GetProperty("privateThrew").GetBoolean());
                Assert.IsTrue(observations.GetProperty("firstDependencyThrew").GetBoolean());
                Assert.IsTrue(observations.GetProperty("ambiguousThrew").GetBoolean());
                Assert.IsTrue(observations.GetProperty("crossConflictThrew").GetBoolean());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void TestGetNativeLibraryCandidateNamesAllPlatforms()
        {
            var win = PluginLoadContext.GetNativeLibraryCandidateNames("libleveldb", isWindows: true, isLinux: false, isMacOs: false);
            Assert.AreSequenceEqual(new[] { "libleveldb", "libleveldb.dll" }, win);

            var winExact = PluginLoadContext.GetNativeLibraryCandidateNames("native.DLL", isWindows: true, isLinux: false, isMacOs: false);
            Assert.AreSequenceEqual(new[] { "native.DLL" }, winExact);

            var linux = PluginLoadContext.GetNativeLibraryCandidateNames("foo", isWindows: false, isLinux: true, isMacOs: false);
            Assert.AreSequenceEqual(new[] { "foo", "foo.so", "libfoo.so", "libfoo" }, linux);

            var linuxPrefixed = PluginLoadContext.GetNativeLibraryCandidateNames("libfoo", isWindows: false, isLinux: true, isMacOs: false);
            Assert.AreSequenceEqual(new[] { "libfoo", "libfoo.so" }, linuxPrefixed);

            var mac = PluginLoadContext.GetNativeLibraryCandidateNames("foo", isWindows: false, isLinux: false, isMacOs: true);
            Assert.AreSequenceEqual(new[] { "foo", "foo.dylib", "libfoo.dylib", "libfoo" }, mac);

            var macExact = PluginLoadContext.GetNativeLibraryCandidateNames("libfoo.dylib", isWindows: false, isLinux: false, isMacOs: true);
            Assert.AreSequenceEqual(new[] { "libfoo.dylib" }, macExact);
        }

        [TestMethod]
        public void TestGetPortableRidAllPlatforms()
        {
            Assert.AreEqual("win-x64", PluginLoadContext.GetPortableRid(Architecture.X64, true, false, false));
            Assert.AreEqual("win-arm64", PluginLoadContext.GetPortableRid(Architecture.Arm64, true, false, false));
            Assert.AreEqual("win-x86", PluginLoadContext.GetPortableRid(Architecture.X86, true, false, false));
            Assert.AreEqual("linux-x64", PluginLoadContext.GetPortableRid(Architecture.X64, false, true, false));
            Assert.AreEqual("linux-arm", PluginLoadContext.GetPortableRid(Architecture.Arm, false, true, false));
            Assert.AreEqual("osx-arm64", PluginLoadContext.GetPortableRid(Architecture.Arm64, false, false, true));
            Assert.IsNull(PluginLoadContext.GetPortableRid(Architecture.Wasm, true, false, false));
            Assert.IsNull(PluginLoadContext.GetPortableRid(Architecture.X64, false, false, false));
        }

        [TestMethod]
        public void TestIsSafeAssemblyFileNameAndResolveMainAssemblyEdgeCases()
        {
            Assert.IsTrue(PluginLoadContext.IsSafeAssemblyFileName("RpcServer"));
            Assert.IsTrue(PluginLoadContext.IsSafeAssemblyFileName("PluginFixture.Dependency"));
            Assert.IsFalse(PluginLoadContext.IsSafeAssemblyFileName(null));
            Assert.IsFalse(PluginLoadContext.IsSafeAssemblyFileName(string.Empty));
            Assert.IsFalse(PluginLoadContext.IsSafeAssemblyFileName("."));
            Assert.IsFalse(PluginLoadContext.IsSafeAssemblyFileName(".."));
            Assert.IsFalse(PluginLoadContext.IsSafeAssemblyFileName("../RpcServer"));
            Assert.IsFalse(PluginLoadContext.IsSafeAssemblyFileName("sub/RpcServer"));
            Assert.IsFalse(PluginLoadContext.IsSafeAssemblyFileName("sub\\RpcServer"));

            var root = Directory.CreateTempSubdirectory("neo-plugin-resolve-main-");
            try
            {
                Assert.IsNull(PluginLoadContext.ResolveMainAssembly(root.FullName));

                File.WriteAllText(Path.Combine(root.FullName, "Invalid.dll"), "not an assembly");
                Assert.IsNull(PluginLoadContext.ResolveMainAssembly(root.FullName));

                var depPath = Path.Combine(root.FullName, DependencyAssemblyName + ".dll");
                File.Copy(Path.Combine(AppContext.BaseDirectory, DependencyAssemblyName + ".dll"), depPath);
                Assert.AreEqual(depPath, PluginLoadContext.ResolveMainAssembly(root.FullName));
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void TestLoadPluginWithLockedPdb()
        {
            var directory = Directory.CreateTempSubdirectory("neo-plugin-locked-pdb-");
            try
            {
                var path = Path.Combine(directory.FullName, FixtureAssemblyName + ".dll");
                File.Copy(Path.Combine(AppContext.BaseDirectory, FixtureAssemblyName + ".dll"), path);
                using var symbols = File.Open(Path.ChangeExtension(path, ".pdb"), FileMode.CreateNew, FileAccess.Write, FileShare.None);

                var assembly = PluginLoadContext.GetOrCreate(path).LoadPluginAssembly(path);
                Assert.AreEqual(FixtureAssemblyName, assembly?.GetName().Name);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task TestReinstallUninstall()
        {
            var root = Directory.CreateTempSubdirectory("neo-plugin-reinstall-");
            var testOutput = AppContext.BaseDirectory;
            try
            {
                var pluginDir = root.CreateSubdirectory("Plugins").CreateSubdirectory("InstalledPlugin");
                var pluginPath = Path.Combine(pluginDir.FullName, FixtureAssemblyName + ".dll");
                var depPath = Path.Combine(pluginDir.FullName, DependencyAssemblyName + ".dll");
                File.Copy(Path.Combine(testOutput, FixtureAssemblyName + ".dll"), pluginPath);
                File.Copy(Path.Combine(testOutput, DependencyAssemblyName + ".dll"), depPath);

                foreach (var baseName in new[] { FixtureAssemblyName, DependencyAssemblyName })
                {
                    var pdb = Path.Combine(testOutput, baseName + ".pdb");
                    if (File.Exists(pdb))
                        File.Copy(pdb, Path.Combine(pluginDir.FullName, baseName + ".pdb"));
                }

                using var result = await RunFixtureAsync(root.FullName, "--test-reinstall-uninstall", pluginDir.FullName, pluginPath, depPath);
                var obs = result.RootElement;
                Assert.IsTrue(obs.GetProperty("loaded").GetBoolean());
                Assert.IsTrue(obs.GetProperty("assemblyLocationEmpty").GetBoolean());
                Assert.IsTrue(obs.GetProperty("overwritten").GetBoolean());
                Assert.IsTrue(obs.GetProperty("deleted").GetBoolean());
                Assert.IsTrue(obs.GetProperty("stillWorks").GetBoolean());
            }
            finally
            {
                if (root.Exists)
                    root.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TestInvalidSibling(bool corruptSibling)
        {
            var root = Directory.CreateTempSubdirectory("neo-plugin-invalid-sibling-");
            var testOutput = AppContext.BaseDirectory;
            var fixture = Path.Combine(testOutput, FixtureAssemblyName + ".dll");
            var dependency = Path.Combine(testOutput, DependencyAssemblyName + ".dll");
            try
            {
                var pluginsDirectory = root.CreateSubdirectory("Plugins");
                var consumerDir = pluginsDirectory.CreateSubdirectory("AConsumerPlugin");
                var assemblyPath = Path.Combine(consumerDir.FullName, FixtureAssemblyName + ".dll");
                var localDependencyPath = Path.Combine(consumerDir.FullName, DependencyAssemblyName + ".dll");
                File.Copy(fixture, assemblyPath);
                File.Copy(dependency, localDependencyPath);

                var siblingDir = pluginsDirectory.CreateSubdirectory(DependencyAssemblyName);
                var siblingPath = Path.Combine(siblingDir.FullName, DependencyAssemblyName + ".dll");
                if (corruptSibling)
                {
                    File.WriteAllText(siblingPath, "not a managed assembly");
                }
                else
                {
                    var builder = new System.Reflection.Emit.PersistedAssemblyBuilder(
                        new System.Reflection.AssemblyName("WrongSiblingName"), typeof(object).Assembly);
                    builder.DefineDynamicModule("WrongSiblingName");
                    using var stream = File.Create(siblingPath);
                    builder.Save(stream);
                }

                using var result = await RunFixtureAsync(root.FullName, assemblyPath);
                var observations = result.RootElement.GetProperty("plugins")[0];
                Assert.AreEqual(ResolveRealPath(localDependencyPath), observations.GetProperty("dependencyLocation").GetString());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task TestVersionConflict()
        {
            var root = Directory.CreateTempSubdirectory("neo-plugin-version-");
            try
            {
                using var result = await RunFixtureAsync(root.FullName, "--test-version-conflict");
                var obs = result.RootElement;
                Assert.AreEqual(2, obs.GetProperty("pluginCount").GetInt32());
                Assert.IsTrue(obs.GetProperty("distinctContexts").GetBoolean());
                Assert.IsTrue(obs.GetProperty("distinctDepAssemblies").GetBoolean());
                Assert.AreEqual("1.0.0.0", obs.GetProperty("versionA").GetString());
                Assert.AreEqual("2.0.0.0", obs.GetProperty("versionB").GetString());
                Assert.AreEqual("1.0.0.0", obs.GetProperty("tagA").GetString());
                Assert.AreEqual("2.0.0.0", obs.GetProperty("tagB").GetString());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task TestMalformedDeps()
        {
            var root = Directory.CreateTempSubdirectory("neo-plugin-bad-deps-");
            var testOutput = AppContext.BaseDirectory;
            var fixture = Path.Combine(testOutput, FixtureAssemblyName + ".dll");
            var dependency = Path.Combine(testOutput, DependencyAssemblyName + ".dll");
            var deps = Path.Combine(testOutput, FixtureAssemblyName + ".deps.json");
            try
            {
                var pluginsDirectory = root.CreateSubdirectory("Plugins");
                var badDir = pluginsDirectory.CreateSubdirectory("ABadDepsPlugin");
                File.Copy(fixture, Path.Combine(badDir.FullName, FixtureAssemblyName + ".dll"));
                File.Copy(dependency, Path.Combine(badDir.FullName, DependencyAssemblyName + ".dll"));
                File.WriteAllText(Path.Combine(badDir.FullName, FixtureAssemblyName + ".deps.json"), "{ invalid json");

                var goodDir = pluginsDirectory.CreateSubdirectory("GoodPlugin");
                var goodPath = Path.Combine(goodDir.FullName, FixtureAssemblyName + ".dll");
                var goodDepPath = Path.Combine(goodDir.FullName, DependencyAssemblyName + ".dll");
                File.Copy(fixture, goodPath);
                File.Copy(dependency, goodDepPath);
                File.Copy(deps, Path.Combine(goodDir.FullName, FixtureAssemblyName + ".deps.json"));

                using var result = await RunFixtureAsync(root.FullName, goodPath);
                Assert.AreEqual(1, result.RootElement.GetProperty("pluginCount").GetInt32());
                var obs = result.RootElement.GetProperty("plugins")[0];
                Assert.IsFalse(obs.GetProperty("loadedInDefaultContext").GetBoolean());
                Assert.AreEqual(ResolveRealPath(goodDepPath), obs.GetProperty("dependencyLocation").GetString());
            }
            finally
            {
                root.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void TestSharedHostAssembliesAndVirtualDispose()
        {
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Neo"));
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Neo.IO"));
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Neo.Extensions"));
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Neo.Json"));
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Neo.VM"));
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Neo.Cryptography.BLS12_381"));
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Neo.Cryptography.PostQuantum"));
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Neo.UnitTests"));
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Akka"));
            Assert.IsTrue(PluginLoadContext.IsSharedHostAssembly("Serilog"));

            Assert.IsFalse(PluginLoadContext.IsSharedHostAssembly(null));
            Assert.IsFalse(PluginLoadContext.IsSharedHostAssembly(string.Empty));
            Assert.IsFalse(PluginLoadContext.IsSharedHostAssembly("Neo.ConsoleService"));
            Assert.IsFalse(PluginLoadContext.IsSharedHostAssembly(FixtureAssemblyName));
            Assert.IsFalse(PluginLoadContext.IsSharedHostAssembly("RpcServer"));
            Assert.IsFalse(PluginLoadContext.IsSharedHostAssembly("Google.Protobuf"));
            Assert.IsFalse(PluginLoadContext.IsSharedHostAssembly("Newtonsoft.Json"));

            var disposeMethod = typeof(Plugin).GetMethod(nameof(Plugin.Dispose), Type.EmptyTypes);
            Assert.IsNotNull(disposeMethod);
            Assert.IsTrue(disposeMethod.IsVirtual);
        }

        private static async Task<JsonDocument> RunFixtureAsync(string root, params string[] assemblyPaths)
        {
            var testOutput = AppContext.BaseDirectory;
            var fixture = Path.Combine(testOutput, FixtureAssemblyName + ".dll");
            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("exec");
            startInfo.ArgumentList.Add("--runtimeconfig");
            startInfo.ArgumentList.Add(Path.Combine(testOutput, "Neo.UnitTests.runtimeconfig.json"));
            startInfo.ArgumentList.Add("--depsfile");
            startInfo.ArgumentList.Add(Path.Combine(testOutput, "Neo.UnitTests.deps.json"));
            startInfo.ArgumentList.Add(fixture);
            startInfo.ArgumentList.Add(root);
            foreach (var path in assemblyPaths)
                startInfo.ArgumentList.Add(path);

            using var process = Process.Start(startInfo)!;
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.AreEqual(0, process.ExitCode, await errors);
            return JsonDocument.Parse(await output);
        }

        private static string GetPortableRid()
        {
            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => null
            };
            if (arch is null)
                return null;

            if (OperatingSystem.IsWindows()) return $"win-{arch}";
            if (OperatingSystem.IsLinux()) return $"linux-{arch}";
            if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
            return null;
        }

        private static string ResolveRealPath(string path)
        {
            var fullPath = Path.GetFullPath(path);
            if (File.ResolveLinkTarget(fullPath, returnFinalTarget: true) is { } fileTarget)
                fullPath = fileTarget.FullName;

            var segments = new Stack<string>();
            segments.Push(Path.GetFileName(fullPath));
            var current = Path.GetDirectoryName(fullPath);
            while (!string.IsNullOrEmpty(current))
            {
                var parent = Path.GetDirectoryName(current);
                if (parent is null || parent == current)
                    break;
                if (Directory.ResolveLinkTarget(current, returnFinalTarget: true) is { } dirTarget)
                {
                    current = dirTarget.FullName;
                    continue;
                }
                segments.Push(Path.GetFileName(current));
                current = parent;
            }

            foreach (var segment in segments)
                current = string.IsNullOrEmpty(current) ? segment : Path.Combine(current, segment);
            return Path.GetFullPath(current!);
        }
    }
}
