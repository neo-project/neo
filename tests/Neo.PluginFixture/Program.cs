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

using Neo.Plugins;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;

namespace Neo.PluginFixture;

internal static class Program
{
    public static int Main(string[] args)
    {
        var fixtureRoot = args[0];
        var assemblyPath = args[1];
        var dependencyPath = args.Length > 2
            ? args[2]
            : Path.Combine(Path.GetDirectoryName(assemblyPath)!, "Neo.PluginFixture.Dependency.dll");
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", fixtureRoot + Path.DirectorySeparatorChar);
        var loader = typeof(Plugin).GetMethod("LoadPlugins", BindingFlags.NonPublic | BindingFlags.Static)!;
        loader.Invoke(null, null);

        var plugin = Plugin.Plugins.Single(p => ResolveRealPath(p.GetType().Assembly.Location) == ResolveRealPath(assemblyPath));
        var assembly = plugin.GetType().Assembly;
        var context = AssemblyLoadContext.GetLoadContext(assembly)!;
        var hostAssembly = typeof(Plugin).Assembly.GetName().Name;
        var ioAssembly = typeof(Neo.IO.ISerializable).Assembly.GetName().Name;
        var extensionsAssembly = typeof(ByteArrayComparer).Assembly.GetName().Name;
        var method = plugin.GetType().GetMethod(nameof(FixturePlugin.GetDependencyAssemblyLocation))!;
        var dependencyLocation = (string)method.Invoke(plugin, null)!;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            loadedInDefaultContext = context == AssemblyLoadContext.Default,
            ownsHostAssembly = context.Assemblies.Any(a =>
                a.GetName().Name == hostAssembly ||
                a.GetName().Name == ioAssembly ||
                a.GetName().Name == extensionsAssembly),
            usesLocalDependency = ResolveRealPath(dependencyLocation) == ResolveRealPath(dependencyPath),
            nativeAssetLoaded = CanLoadNativeImage("NeoPluginFixtureNative", context),
            nativeAssetLoadedByExactName = CanLoadNativeImage("NeoPluginFixtureNativeExact.bin", context),
            missingNativeAssetLoaded = CanLoadNativeImage("NeoPluginFixtureMissingNative", context)
        }));

        return 0;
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
