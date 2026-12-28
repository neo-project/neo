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
            if (args.Length == 2 && args[1] == "--test-version-conflict")
                return RunVersionConflictTest(fixtureRoot);
            if (args.Length == 5 && args[1] == "--test-reinstall-uninstall")
                return RunReinstallTest(fixtureRoot, args[2], args[3], args[4]);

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
                var plugin = Plugin.Plugins.Single(p =>
                    ResolveRealPath(GetLoadedPath(p.GetType().Assembly)!) == ResolveRealPath(assemblyPath));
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
                    assemblyLocationEmpty = string.IsNullOrEmpty(assembly.Location) && string.IsNullOrEmpty(dependencyLocation),
                    dependencyLocation = ResolveRealPath(GetLoadedPath(dependencyAssembly)!),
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

        private static string? GetLoadedPath(Assembly assembly)
        {
            var context = AssemblyLoadContext.GetLoadContext(assembly);
            var method = context?.GetType().GetMethod("GetLoadedPath", BindingFlags.Instance | BindingFlags.NonPublic);
            return method?.Invoke(context, [assembly]) as string ?? assembly.Location;
        }

        private static int RunReinstallTest(string fixtureRoot, string pluginDir, string pluginPath, string depPath)
        {
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", fixtureRoot + Path.DirectorySeparatorChar);
            var loader = typeof(Plugin).GetMethod("LoadPlugins", BindingFlags.NonPublic | BindingFlags.Static)!;
            loader.Invoke(null, null);

            var plugin = Plugin.Plugins.Single(p =>
                ResolveRealPath(GetLoadedPath(p.GetType().Assembly)!) == ResolveRealPath(pluginPath));
            var assembly = plugin.GetType().Assembly;
            var depAssembly = (Assembly)plugin.GetType().GetMethod(nameof(FixturePlugin.GetDependencyAssembly))!.Invoke(plugin, null)!;
            var locationEmpty = string.IsNullOrEmpty(assembly.Location) && string.IsNullOrEmpty(depAssembly.Location);

            // Overwrite files in place (reinstall), then remove the directory (uninstall).
            var pluginBytes = File.ReadAllBytes(pluginPath);
            var depBytes = File.ReadAllBytes(depPath);
            File.WriteAllBytes(pluginPath, pluginBytes);
            File.WriteAllBytes(depPath, depBytes);
            var pluginPdb = Path.ChangeExtension(pluginPath, ".pdb");
            if (File.Exists(pluginPdb))
                File.WriteAllBytes(pluginPdb, File.ReadAllBytes(pluginPdb));
            var depPdb = Path.ChangeExtension(depPath, ".pdb");
            if (File.Exists(depPdb))
                File.WriteAllBytes(depPdb, File.ReadAllBytes(depPdb));
            var overwritten = true;

            Directory.Delete(pluginDir, recursive: true);
            var deleted = !Directory.Exists(pluginDir);

            var afterDep = (Assembly)plugin.GetType().GetMethod(nameof(FixturePlugin.GetDependencyAssembly))!.Invoke(plugin, null)!;
            var stillWorks = ReferenceEquals(depAssembly, afterDep);

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                loaded = true,
                assemblyLocationEmpty = locationEmpty,
                overwritten,
                deleted,
                stillWorks
            }));
            return 0;
        }

        private static int RunVersionConflictTest(string fixtureRoot)
        {
            var pluginsDir = Path.Combine(fixtureRoot, "Plugins");
            var dirA = Directory.CreateDirectory(Path.Combine(pluginsDir, "PluginV1")).FullName;
            var dirB = Directory.CreateDirectory(Path.Combine(pluginsDir, "PluginV2")).FullName;

            var depPathA = Path.Combine(dirA, "SharedDep.dll");
            var depPathB = Path.Combine(dirB, "SharedDep.dll");
            var pluginPathA = Path.Combine(dirA, "PluginV1.dll");
            var pluginPathB = Path.Combine(dirB, "PluginV2.dll");

            var v1 = new Version(1, 0, 0, 0);
            var v2 = new Version(2, 0, 0, 0);
            EmitVersionedDep(depPathA, v1);
            EmitVersionedDep(depPathB, v2);
            EmitVersionedPlugin(pluginPathA, "PluginV1", depPathA);
            EmitVersionedPlugin(pluginPathB, "PluginV2", depPathB);

            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", fixtureRoot + Path.DirectorySeparatorChar);
            var loader = typeof(Plugin).GetMethod("LoadPlugins", BindingFlags.NonPublic | BindingFlags.Static)!;
            loader.Invoke(null, null);

            var pluginA = Plugin.Plugins.Single(p => p.GetType().Name == "PluginV1");
            var pluginB = Plugin.Plugins.Single(p => p.GetType().Name == "PluginV2");
            var depAsmA = (Assembly)pluginA.GetType().GetMethod("GetDepAssembly")!.Invoke(pluginA, null)!;
            var depAsmB = (Assembly)pluginB.GetType().GetMethod("GetDepAssembly")!.Invoke(pluginB, null)!;
            var tagA = (string)pluginA.GetType().GetMethod("GetDepTag")!.Invoke(pluginA, null)!;
            var tagB = (string)pluginB.GetType().GetMethod("GetDepTag")!.Invoke(pluginB, null)!;

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                pluginCount = Plugin.Plugins.Count,
                distinctContexts = !ReferenceEquals(
                    AssemblyLoadContext.GetLoadContext(pluginA.GetType().Assembly),
                    AssemblyLoadContext.GetLoadContext(pluginB.GetType().Assembly)),
                distinctDepAssemblies = !ReferenceEquals(depAsmA, depAsmB),
                versionA = depAsmA.GetName().Version?.ToString(),
                versionB = depAsmB.GetName().Version?.ToString(),
                tagA,
                tagB
            }));
            return 0;
        }

        private static void EmitVersionedDep(string path, Version version)
        {
            var asmName = new AssemblyName("SharedDep") { Version = version };
            var builder = new PersistedAssemblyBuilder(asmName, typeof(object).Assembly);
            var module = builder.DefineDynamicModule("SharedDep");
            var type = module.DefineType("SharedDep.Info", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
            var tagMethod = type.DefineMethod("Tag", MethodAttributes.Public | MethodAttributes.Static, typeof(string), Type.EmptyTypes);
            var il = tagMethod.GetILGenerator();
            il.Emit(OpCodes.Ldstr, version.ToString());
            il.Emit(OpCodes.Ret);
            type.CreateType();
            using var stream = File.Create(path);
            builder.Save(stream);
        }

        private static void EmitVersionedPlugin(string path, string pluginName, string depPath)
        {
            var tempAlc = new AssemblyLoadContext($"emit-{pluginName}", isCollectible: true);
            try
            {
                using var depStream = File.OpenRead(depPath);
                var depAsm = tempAlc.LoadFromStream(depStream);
                var infoType = depAsm.GetType("SharedDep.Info")!;
                var tagMethod = infoType.GetMethod("Tag", BindingFlags.Public | BindingFlags.Static)!;

                var builder = new PersistedAssemblyBuilder(new AssemblyName(pluginName), typeof(object).Assembly);
                var module = builder.DefineDynamicModule(pluginName);
                var type = module.DefineType(pluginName, TypeAttributes.Public, typeof(Plugin));
                type.DefineDefaultConstructor(MethodAttributes.Public);

                var getTag = type.DefineMethod("GetDepTag", MethodAttributes.Public, typeof(string), Type.EmptyTypes);
                var tagIl = getTag.GetILGenerator();
                tagIl.Emit(OpCodes.Call, tagMethod);
                tagIl.Emit(OpCodes.Ret);

                var getDepAsm = type.DefineMethod("GetDepAssembly", MethodAttributes.Public, typeof(Assembly), Type.EmptyTypes);
                var getTypeFromHandle = typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle), [typeof(RuntimeTypeHandle)])!;
                var getAssembly = typeof(Type).GetProperty(nameof(Type.Assembly))!.GetGetMethod()!;
                var asmIl = getDepAsm.GetILGenerator();
                asmIl.Emit(OpCodes.Ldtoken, infoType);
                asmIl.Emit(OpCodes.Call, getTypeFromHandle);
                asmIl.Emit(OpCodes.Callvirt, getAssembly);
                asmIl.Emit(OpCodes.Ret);

                type.CreateType();
                using var outStream = File.Create(path);
                builder.Save(outStream);
            }
            finally
            {
                tempAlc.Unload();
            }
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
            var crossMainDir = Directory.CreateDirectory(Path.Combine(pluginsDir, "CrossMain")).FullName;
            var crossMainPath = Path.Combine(crossMainDir, "CrossConflict.dll");
            var holderDir = Directory.CreateDirectory(Path.Combine(pluginsDir, "SecondaryHolder")).FullName;
            // No directory-named DLL or .deps.json. The resolver starts from a private dependency.
            var firstDependencyPath = Path.Combine(holderDir, "FirstDependency.dll");
            var uniqueSecondaryPath = Path.Combine(holderDir, "UniqueSecondary.dll");
            var crossSecondaryPath = Path.Combine(holderDir, "ZCrossConflict.dll");

            EmitAssembly(uniquePath, "DefaultResolvePlugin", isPlugin: true);
            EmitAssembly(privateDepPath, "PrivateUnsharedDep");
            EmitAssembly(consoleServicePath, "Neo.ConsoleService");
            EmitAssembly(ambiguousPathA, "AmbiguousResolvePlugin", isPlugin: true);
            EmitAssembly(ambiguousPathB, "AmbiguousResolvePlugin", isPlugin: true);
            EmitAssembly(crossMainPath, "CrossConflict", isPlugin: true);
            EmitAssembly(firstDependencyPath, "FirstDependency");
            EmitAssembly(uniqueSecondaryPath, "UniqueSecondary", isPlugin: true);
            EmitAssembly(crossSecondaryPath, "CrossConflict", isPlugin: true);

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

            var holderContext = AssemblyLoadContext.All
                .Where(c => c != AssemblyLoadContext.Default)
                .Single(c => c.Assemblies.Any(a => a.GetName().Name == "FirstDependency"));
            var uniqueSecondary = holderContext.Assemblies.Single(a => a.GetName().Name == "UniqueSecondary");

            var resolved = Assembly.Load(new AssemblyName("DefaultResolvePlugin"));
            var resolvedSecondary = Assembly.Load(new AssemblyName("UniqueSecondary"));

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                pluginCount = Plugin.Plugins.Count,
                sameInstance = ReferenceEquals(uniqueLoaded, resolved),
                consoleServiceLoadedInPluginContext = consoleServiceLoaded is not null && AssemblyLoadContext.GetLoadContext(consoleServiceLoaded) == uniqueContext,
                uniqueSecondarySameInstance = ReferenceEquals(uniqueSecondary, resolvedSecondary),
                privateThrew = CannotResolve("PrivateUnsharedDep"),
                firstDependencyThrew = CannotResolve("FirstDependency"),
                ambiguousThrew = CannotResolve("AmbiguousResolvePlugin"),
                crossConflictThrew = CannotResolve("CrossConflict")
            }));
            return 0;
        }

        private static bool CannotResolve(string name)
        {
            try
            {
                _ = Assembly.Load(new AssemblyName(name));
                return false;
            }
            catch (FileNotFoundException)
            {
                return true;
            }
        }

        private static void EmitAssembly(string path, string assemblyName, bool isPlugin = false)
        {
            var builder = new PersistedAssemblyBuilder(new AssemblyName(assemblyName), typeof(object).Assembly);
            var module = builder.DefineDynamicModule(assemblyName);
            if (isPlugin)
            {
                var type = module.DefineType(assemblyName, TypeAttributes.Public, typeof(Plugin));
                type.DefineDefaultConstructor(MethodAttributes.Public);
                type.CreateType();
            }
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
