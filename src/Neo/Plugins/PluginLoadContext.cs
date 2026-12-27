// Copyright (C) 2015-2026 The Neo Project.
//
// PluginLoadContext.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Microsoft.Extensions.Configuration;
using Neo.Cryptography.BLS12_381;
using Neo.IO;
using Neo.Json;
using Neo.VM;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using static System.IO.Path;

namespace Neo.Plugins;

internal sealed class PluginLoadContext : AssemblyLoadContext
{
    internal static readonly StringComparer DirectoryPathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private static readonly ConcurrentDictionary<string, PluginLoadContext> s_contexts = new(DirectoryPathComparer);

    private static readonly HashSet<string> s_sharedAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        typeof(Plugin).Assembly.GetName().Name!,
        typeof(ISerializable).Assembly.GetName().Name!,
        typeof(ByteArrayComparer).Assembly.GetName().Name!,
        typeof(JObject).Assembly.GetName().Name!,
        typeof(G1Affine).Assembly.GetName().Name!,
        typeof(ExecutionEngine).Assembly.GetName().Name!,
        typeof(IActorRef).Assembly.GetName().Name!,
        typeof(IConfigurationSection).Assembly.GetName().Name!,
        "Microsoft.Extensions.Configuration"
    };

    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _pluginDirectory;

    private PluginLoadContext(string mainAssemblyPath, string pluginDirectory)
    {
        _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
        _pluginDirectory = pluginDirectory;
    }

    internal static PluginLoadContext GetOrCreate(string mainAssemblyPath)
    {
        var directory = TrimEndingDirectorySeparator(GetFullPath(GetDirectoryName(mainAssemblyPath)!));
        return s_contexts.GetOrAdd(directory, _ => new PluginLoadContext(mainAssemblyPath, directory));
    }

    internal Assembly? LoadPluginAssembly(string path)
    {
        var assemblyName = AssemblyName.GetAssemblyName(path);
        if (s_sharedAssemblies.Contains(assemblyName.Name!))
            return null;
        return Assemblies.FirstOrDefault(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
            ?? LoadFromAssemblyPath(path);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (s_sharedAssemblies.Contains(assemblyName.Name!))
            return Default.LoadFromAssemblyName(assemblyName);

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        if (path != null)
            return LoadFromAssemblyPath(path);

        if (assemblyName.Name is null)
            return null;

        var localPath = Combine(_pluginDirectory, $"{assemblyName.Name}.dll");
        if (File.Exists(localPath))
            return LoadFromAssemblyPath(localPath);

        var siblingPath = Combine(GetDirectoryName(_pluginDirectory)!, assemblyName.Name, $"{assemblyName.Name}.dll");
        return File.Exists(siblingPath) ? GetOrCreate(siblingPath).LoadFromAssemblyName(assemblyName) : null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (path != null)
            return LoadUnmanagedDllFromPath(path);

        var localPath = Combine(_pluginDirectory, unmanagedDllName);
        if (File.Exists(localPath))
            return LoadUnmanagedDllFromPath(localPath);

        if (OperatingSystem.IsWindows())
        {
            localPath = Combine(_pluginDirectory, $"{unmanagedDllName}.dll");
            if (File.Exists(localPath))
                return LoadUnmanagedDllFromPath(localPath);
        }

        if (OperatingSystem.IsLinux())
        {
            localPath = Combine(_pluginDirectory, $"lib{unmanagedDllName}.so");
            if (File.Exists(localPath))
                return LoadUnmanagedDllFromPath(localPath);
        }

        if (OperatingSystem.IsMacOS())
        {
            localPath = Combine(_pluginDirectory, $"lib{unmanagedDllName}.dylib");
            if (File.Exists(localPath))
                return LoadUnmanagedDllFromPath(localPath);
        }

        return IntPtr.Zero;
    }
}
