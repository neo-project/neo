// Copyright (C) 2015-2026 The Neo Project.
//
// Program.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Neo;
using Neo.Cryptography.BLS12_381;
using Neo.Cryptography.PostQuantum;
using Neo.IO;
using Neo.Json;
using Neo.Plugins;
using Neo.VM;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;

namespace PluginFixture
{
    internal static class Program
    {
        public static int Main(string[] args)
        {
            var fixtureRoot = args[0];
            if (args.Length == 2 && args[1] == "--test-default-resolve")
                return RunDefaultResolveTest(fixtureRoot);

            var assemblyPaths = args[1..];
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", fixtureRoot + Path.DirectorySeparatorChar);
            var loader = typeof(Plugin).GetMethod("LoadPlugins", BindingFlags.NonPublic | BindingFlags.Static)!;
            loader.Invoke(null, null);

            var hostAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                typeof(Plugin).Assembly.GetName().Name!,
                typeof(ISerializable).Assembly.GetName().Name!,
                typeof(Logs).Assembly.GetName().Name!,
                typeof(JObject).Assembly.GetName().Name!,
                typeof(ExecutionEngine).Assembly.GetName().Name!,
                typeof(G1Affine).Assembly.GetName().Name!,
                typeof(UovIsPkc).Assembly.GetName().Name!,
                typeof(IActorRef).Assembly.GetName().Name!,
                typeof(ILogger).Assembly.GetName().Name!
            };

            var results = new List<object>(assemblyPaths.Length);
            foreach (var assemblyPath in assemblyPaths)
            {
                var plugin = Plugin.Plugins.Single(p => ResolveRealPath(p.GetType().Assembly.Location) == ResolveRealPath(assemblyPath));
                var assembly = plugin.GetType().Assembly;
                var context = AssemblyLoadContext.GetLoadContext(assembly)!;
                var dependencyAssembly = (Assembly)plugin.GetType().GetMethod(nameof(FixturePlugin.GetDependencyAssembly))!.Invoke(plugin, null)!;
                var dependencyLocation = (string)plugin.GetType().GetMethod(nameof(FixturePlugin.GetDependencyAssemblyLocation))!.Invoke(plugin, null)!;

                results.Add(new
                {
                    loadedInDefaultContext = context == AssemblyLoadContext.Default,
                    contextId = RuntimeHelpers.GetHashCode(context),
                    ownsHostAssembly = context.Assemblies.Any(a =>
                        a.GetName().Name is { } name && hostAssemblies.Contains(name)),
                    dependencyLocation = ResolveRealPath(dependencyLocation),
                    dependencyAssemblyHash = RuntimeHelpers.GetHashCode(dependencyAssembly),
                    nativeAssetLoaded = CanLoadNativeImage("PluginFixtureNative", context),
                    nativeAssetLoadedByExactName = CanLoadNativeImage("PluginFixtureNativeExact.bin", context),
                    prefixedNativeAssetLoaded = CanLoadNativeImage("libPluginFixturePrefixed", context),
                    ridNativeAssetLoaded = CanLoadNativeImage("PluginFixtureRidNative", context),
                    missingNativeAssetLoaded = CanLoadNativeImage("PluginFixtureMissingNative", context),
                    pluginCount = Plugin.Plugins.Count
                });
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                pluginCount = Plugin.Plugins.Count,
                plugins = results
            }));

            return 0;
        }

        private static int RunDefaultResolveTest(string fixtureRoot)
        {
            var pluginsDir = Path.Combine(fixtureRoot, "Plugins");
            var uniqueDir = Directory.CreateDirectory(Path.Combine(pluginsDir, "DefaultResolvePlugin")).FullName;
            var uniquePath = Path.Combine(uniqueDir, "DefaultResolvePlugin.dll");
            var privateDepPath = Path.Combine(uniqueDir, "PrivateUnsharedDep.dll");
            var consoleServicePath = Path.Combine(uniqueDir, "Neo.ConsoleService.dll");
            var ambiguousDirA = Directory.CreateDirectory(Path.Combine(pluginsDir, "AmbiguousA")).FullName;
            var ambiguousDirB = Directory.CreateDirectory(Path.Combine(pluginsDir, "AmbiguousB")).FullName;
            var ambiguousPathA = Path.Combine(ambiguousDirA, "AmbiguousResolvePlugin.dll");
            var ambiguousPathB = Path.Combine(ambiguousDirB, "AmbiguousResolvePlugin.dll");
            var crossMainDir = Directory.CreateDirectory(Path.Combine(pluginsDir, "CrossConflict")).FullName;
            var crossMainPath = Path.Combine(crossMainDir, "CrossConflict.dll");
            var holderDir = Directory.CreateDirectory(Path.Combine(pluginsDir, "SecondaryHolder")).FullName;
            var holderMainPath = Path.Combine(holderDir, "SecondaryHolder.dll");
            var uniqueSecondaryPath = Path.Combine(holderDir, "UniqueSecondary.dll");
            var crossSecondaryDir = Directory.CreateDirectory(Path.Combine(fixtureRoot, "SecondaryCopies")).FullName;
            var crossSecondaryPath = Path.Combine(crossSecondaryDir, "CrossConflict.dll");

            EmitEmptyAssembly(uniquePath, "DefaultResolvePlugin");
            EmitEmptyAssembly(privateDepPath, "PrivateUnsharedDep");
            EmitEmptyAssembly(consoleServicePath, "Neo.ConsoleService");
            EmitEmptyAssembly(ambiguousPathA, "AmbiguousResolvePlugin");
            EmitEmptyAssembly(ambiguousPathB, "AmbiguousResolvePlugin");
            EmitEmptyAssembly(crossMainPath, "CrossConflict");
            EmitEmptyAssembly(holderMainPath, "SecondaryHolder");
            EmitEmptyAssembly(uniqueSecondaryPath, "UniqueSecondary");
            EmitEmptyAssembly(crossSecondaryPath, "CrossConflict");

            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", fixtureRoot + Path.DirectorySeparatorChar);
            var loader = typeof(Plugin).GetMethod("LoadPlugins", BindingFlags.NonPublic | BindingFlags.Static)!;
            loader.Invoke(null, null);

            var uniqueLoaded = AssemblyLoadContext.All
                .Where(c => c != AssemblyLoadContext.Default)
                .SelectMany(c => c.Assemblies)
                .Single(a => a.GetName().Name == "DefaultResolvePlugin");
            var uniqueContext = AssemblyLoadContext.GetLoadContext(uniqueLoaded)!;

            var consoleServiceLoaded = uniqueContext.Assemblies
                .FirstOrDefault(a => a.GetName().Name == "Neo.ConsoleService");

            var registerPlugin = typeof(Plugin).Assembly
                .GetType("Neo.Plugins.PluginLoadContext")!
                .GetMethod("RegisterPluginAssembly", BindingFlags.NonPublic | BindingFlags.Static)!;

            var holderContext = AssemblyLoadContext.All
                .Where(c => c != AssemblyLoadContext.Default)
                .First(c => c.Assemblies.Any(a => a.GetName().Name == "SecondaryHolder"));
            var uniqueSecondary = holderContext.Assemblies.Single(a => a.GetName().Name == "UniqueSecondary");
            registerPlugin.Invoke(null, [uniqueSecondary]);
            var crossSecondary = holderContext.LoadFromAssemblyPath(crossSecondaryPath);
            registerPlugin.Invoke(null, [crossSecondary]);

            var resolved = Assembly.Load(new AssemblyName("DefaultResolvePlugin"));
            var resolvedSecondary = Assembly.Load(new AssemblyName("UniqueSecondary"));

            bool privateThrew = false;
            try
            {
                _ = Assembly.Load(new AssemblyName("PrivateUnsharedDep"));
            }
            catch (FileNotFoundException)
            {
                privateThrew = true;
            }

            bool ambiguousThrew = false;
            try
            {
                _ = Assembly.Load(new AssemblyName("AmbiguousResolvePlugin"));
            }
            catch (FileNotFoundException)
            {
                ambiguousThrew = true;
            }

            bool crossConflictThrew = false;
            try
            {
                _ = Assembly.Load(new AssemblyName("CrossConflict"));
            }
            catch (FileNotFoundException)
            {
                crossConflictThrew = true;
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                sameInstance = ReferenceEquals(uniqueLoaded, resolved),
                consoleServiceLoadedInPluginContext = consoleServiceLoaded is not null && AssemblyLoadContext.GetLoadContext(consoleServiceLoaded) == uniqueContext,
                uniqueSecondarySameInstance = ReferenceEquals(uniqueSecondary, resolvedSecondary),
                privateThrew,
                ambiguousThrew,
                crossConflictThrew
            }));
            return 0;
        }

        private static void EmitEmptyAssembly(string path, string assemblyName)
        {
            var builder = new PersistedAssemblyBuilder(new AssemblyName(assemblyName), typeof(object).Assembly);
            builder.DefineDynamicModule(assemblyName);
            using var stream = File.Create(path);
            builder.Save(stream);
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

        private static bool CanLoadNativeImage(string libraryName, AssemblyLoadContext context)
        {
            var loadNative = context.GetType().GetMethod("LoadUnmanagedDll", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var handle = (IntPtr)loadNative.Invoke(context, [libraryName])!;
            if (handle == IntPtr.Zero)
                return false;
            try
            {
                return NativeLibrary.TryGetExport(handle, "corehost_main", out _);
            }
            finally
            {
                NativeLibrary.Free(handle);
            }
        }
    }
}
