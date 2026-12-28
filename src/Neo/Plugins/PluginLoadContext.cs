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
using Neo.Cryptography.PostQuantum;
using Neo.IO;
using Neo.Json;
using Neo.VM;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;
using static System.IO.Path;

namespace Neo.Plugins
{
    internal sealed class PluginLoadContext : AssemblyLoadContext
    {
        internal static readonly StringComparer DirectoryPathComparer =
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

        private static readonly ConcurrentDictionary<string, PluginLoadContext> s_contexts = new(DirectoryPathComparer);
        private static readonly ConcurrentDictionary<Assembly, byte> s_loadedPluginAssemblies = new();
        private static readonly HashSet<string> s_sharedAssemblies = BuildSharedAssemblies();
        private static int s_defaultResolvingRegistered;

        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _pluginDirectory;
        private readonly object _loadLock = new();
        private readonly ConcurrentDictionary<Assembly, string> _assemblyPaths = new();

        private PluginLoadContext(string mainAssemblyPath, string pluginDirectory)
        {
            _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
            _pluginDirectory = pluginDirectory;
        }

        internal string? GetLoadedPath(Assembly assembly) =>
            _assemblyPaths.TryGetValue(assembly, out var path) ? path : null;

        private Assembly LoadInMemory(string path, string? expectedAssemblyName = null)
        {
            var fullPath = GetFullPath(path);
            lock (_loadLock)
            {
                if (!string.IsNullOrEmpty(expectedAssemblyName))
                {
                    var existing = Assemblies.FirstOrDefault(a =>
                        string.Equals(a.GetName().Name, expectedAssemblyName, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null)
                        return existing;
                }

                // Read assembly and optional PDB into memory so Windows does not lock plugin files
                // during neo-cli reinstall or uninstall.
                var assemblyBytes = File.ReadAllBytes(fullPath);
                using var assemblyStream = new MemoryStream(assemblyBytes, writable: false);
                using var symbolStream = TryReadSymbols(ChangeExtension(fullPath, ".pdb"));
                Assembly assembly;
                try
                {
                    assembly = LoadFromStream(assemblyStream, symbolStream);
                }
                catch (BadImageFormatException) when (symbolStream is not null)
                {
                    assemblyStream.Position = 0;
                    assembly = LoadFromStream(assemblyStream);
                }

                _assemblyPaths.TryAdd(assembly, fullPath);
                return assembly;
            }
        }

        private static MemoryStream? TryReadSymbols(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                return new MemoryStream(File.ReadAllBytes(path), writable: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable optional PDB must not prevent the assembly from loading.
                return null;
            }
        }

        private static HashSet<string> BuildSharedAssemblies()
        {
            HashSet<string> shared = new(StringComparer.OrdinalIgnoreCase)
            {
                typeof(Plugin).Assembly.GetName().Name!,
                typeof(ISerializable).Assembly.GetName().Name!,
                typeof(Logs).Assembly.GetName().Name!,
                typeof(JObject).Assembly.GetName().Name!,
                typeof(G1Affine).Assembly.GetName().Name!,
                typeof(UovIsPkc).Assembly.GetName().Name!,
                typeof(ExecutionEngine).Assembly.GetName().Name!,
                typeof(IActorRef).Assembly.GetName().Name!,
                typeof(ILogger).Assembly.GetName().Name!,
                typeof(IConfigurationSection).Assembly.GetName().Name!,
                "Microsoft.Extensions.Configuration",
                "Microsoft.Extensions.Configuration.Binder",
                "Microsoft.Extensions.Configuration.Json",
                "Microsoft.Extensions.Primitives"
            };

            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            {
                foreach (var entry in tpa.Split(PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var name = GetFileNameWithoutExtension(entry);
                    if (IsHostPlatformAssemblyName(name))
                        shared.Add(name);
                }
            }

            return shared;
        }

        private static bool IsHostPlatformAssemblyName(string name)
        {
            return name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                || name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase)
                || name.Equals("netstandard", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Microsoft.CSharp", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Microsoft.Win32.", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Microsoft.AspNetCore.", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Microsoft.Extensions.", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Neo", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Neo.", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsSharedHostAssembly(string? assemblyName)
        {
            if (string.IsNullOrEmpty(assemblyName))
                return false;

            if (s_sharedAssemblies.Contains(assemblyName))
                return true;

            return IsHostPlatformAssemblyName(assemblyName)
                && Default.Assemblies.Any(a =>
                    string.Equals(a.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool IsSafeAssemblyFileName(string? assemblyName)
        {
            return !string.IsNullOrEmpty(assemblyName)
                && assemblyName is not ("." or "..")
                && assemblyName.AsSpan().IndexOfAny('/', '\\') < 0
                && GetFileName(assemblyName) == assemblyName;
        }

        internal static string? ResolveMainAssembly(string directory, string[]? sortedPaths = null)
        {
            var paths = sortedPaths ?? Directory.GetFiles(directory, "*.dll", SearchOption.TopDirectoryOnly);
            if (paths.Length == 0)
                return null;

            if (sortedPaths is null)
                Array.Sort(paths, DirectoryPathComparer);

            var namedAssembly = Combine(directory, new DirectoryInfo(directory).Name + ".dll");
            if (File.Exists(namedAssembly) && TryGetAssemblyName(namedAssembly, out _))
                return namedAssembly;

            foreach (var path in paths)
            {
                if (File.Exists(ChangeExtension(path, ".deps.json")) && TryGetAssemblyName(path, out _))
                    return path;
            }

            foreach (var path in paths)
            {
                if (TryGetAssemblyName(path, out _))
                    return path;
            }

            return null;
        }

        internal static PluginLoadContext GetOrCreate(string mainAssemblyPath)
        {
            if (Interlocked.Exchange(ref s_defaultResolvingRegistered, 1) == 0)
                Default.Resolving += ResolveFromPluginContexts;

            var fullPath = GetFullPath(mainAssemblyPath);
            var directory = TrimEndingDirectorySeparator(GetDirectoryName(fullPath)!);
            return s_contexts.GetOrAdd(directory, _ => new PluginLoadContext(fullPath, directory));
        }

        internal static void RegisterPluginAssembly(Assembly assembly)
        {
            if (GetLoadContext(assembly) is PluginLoadContext)
                s_loadedPluginAssemblies.TryAdd(assembly, 0);
        }

        internal static Assembly? ResolveFromPluginContexts(AssemblyLoadContext _, AssemblyName assemblyName)
        {
            var name = assemblyName.Name;
            if (string.IsNullOrEmpty(name)
                || name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)
                || IsSharedHostAssembly(name))
            {
                return null;
            }

            // Host libraries such as ASP.NET Core MVC resolve plugin assemblies through Default.
            // Only consider registered plugins. The resolver's starting DLL can be a private dependency.
            Assembly? match = null;
            foreach (var assembly in s_loadedPluginAssemblies.Keys)
            {
                if (!string.Equals(assembly.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (match is not null && !ReferenceEquals(match, assembly))
                    return null;
                match = assembly;
            }

            return match;
        }

        internal Assembly? LoadPluginAssembly(string path)
        {
            if (!TryGetAssemblyName(path, out var assemblyName) || string.IsNullOrEmpty(assemblyName?.Name))
                return null;

            if (IsSharedHostAssembly(assemblyName.Name))
                return null;

            if (TryGetSiblingPluginAssemblyPath(assemblyName.Name, out _))
                return null;

            return LoadInMemory(GetFullPath(path), assemblyName.Name);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (IsSharedHostAssembly(assemblyName.Name))
                return Default.LoadFromAssemblyName(assemblyName);

            if (!IsSafeAssemblyFileName(assemblyName.Name))
                return null;

            if (TryGetSiblingPluginAssemblyPath(assemblyName.Name!, out var siblingPath))
            {
                var siblingDir = GetDirectoryName(siblingPath)!;
                var siblingMain = ResolveMainAssembly(siblingDir) ?? siblingPath;
                return GetOrCreate(siblingMain).LoadFromAssemblyName(assemblyName);
            }

            var resolvedPath = _resolver.ResolveAssemblyToPath(assemblyName);
            if (resolvedPath is not null)
                return LoadInMemory(resolvedPath, assemblyName.Name);

            var localPath = Combine(_pluginDirectory, $"{assemblyName.Name}.dll");
            if (File.Exists(localPath))
                return LoadInMemory(localPath, assemblyName.Name);

            if (GetDirectoryName(_pluginDirectory) is { } pluginsRoot)
            {
                var rootPath = Combine(pluginsRoot, $"{assemblyName.Name}.dll");
                if (File.Exists(rootPath))
                    return LoadInMemory(rootPath, assemblyName.Name);
            }

            return null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            if (string.IsNullOrEmpty(unmanagedDllName) || IsPathRooted(unmanagedDllName))
                return IntPtr.Zero;

            var resolvedPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            if (resolvedPath is not null)
                return LoadUnmanagedDllFromPath(resolvedPath);

            var candidateNames = GetNativeLibraryCandidateNames(unmanagedDllName);
            foreach (var directory in GetNativeProbeDirectories())
            {
                foreach (var candidateName in candidateNames)
                {
                    var candidatePath = Combine(directory, candidateName);
                    if (File.Exists(candidatePath))
                        return LoadUnmanagedDllFromPath(candidatePath);
                }
            }

            return IntPtr.Zero;
        }

        private IEnumerable<string> GetNativeProbeDirectories()
        {
            yield return _pluginDirectory;

            var seenRids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rid in new[] { RuntimeInformation.RuntimeIdentifier, GetPortableRid() })
            {
                if (!string.IsNullOrEmpty(rid) && seenRids.Add(rid))
                    yield return Combine(_pluginDirectory, "runtimes", rid, "native");
            }
        }

        private static string? GetPortableRid() =>
            GetPortableRid(
                RuntimeInformation.ProcessArchitecture,
                OperatingSystem.IsWindows(),
                OperatingSystem.IsLinux(),
                OperatingSystem.IsMacOS());

        internal static string? GetPortableRid(Architecture architecture, bool isWindows, bool isLinux, bool isMacOs)
        {
            var arch = architecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                Architecture.X86 => "x86",
                Architecture.Arm => "arm",
                _ => null
            };
            if (arch is null)
                return null;

            if (isWindows) return $"win-{arch}";
            if (isLinux) return $"linux-{arch}";
            if (isMacOs) return $"osx-{arch}";
            return null;
        }

        private static List<string> GetNativeLibraryCandidateNames(string unmanagedDllName) =>
            GetNativeLibraryCandidateNames(
                unmanagedDllName,
                OperatingSystem.IsWindows(),
                OperatingSystem.IsLinux(),
                OperatingSystem.IsMacOS());

        internal static List<string> GetNativeLibraryCandidateNames(string unmanagedDllName, bool isWindows, bool isLinux, bool isMacOs)
        {
            List<string> candidates = [unmanagedDllName];
            void Add(string name)
            {
                if (!candidates.Contains(name, StringComparer.Ordinal))
                    candidates.Add(name);
            }

            if (isWindows)
            {
                if (!unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    Add($"{unmanagedDllName}.dll");
            }
            else if (isLinux)
            {
                if (!unmanagedDllName.EndsWith(".so", StringComparison.Ordinal))
                    Add($"{unmanagedDllName}.so");

                if (!unmanagedDllName.StartsWith("lib", StringComparison.Ordinal))
                {
                    if (!unmanagedDllName.EndsWith(".so", StringComparison.Ordinal))
                        Add($"lib{unmanagedDllName}.so");
                    Add($"lib{unmanagedDllName}");
                }
            }
            else if (isMacOs)
            {
                if (!unmanagedDllName.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
                    Add($"{unmanagedDllName}.dylib");

                if (!unmanagedDllName.StartsWith("lib", StringComparison.Ordinal))
                {
                    if (!unmanagedDllName.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
                        Add($"lib{unmanagedDllName}.dylib");
                    Add($"lib{unmanagedDllName}");
                }
            }

            return candidates;
        }

        private bool TryGetSiblingPluginAssemblyPath(string assemblyName, out string siblingPath)
        {
            siblingPath = string.Empty;
            if (!IsSafeAssemblyFileName(assemblyName))
                return false;

            var pluginsRoot = GetDirectoryName(_pluginDirectory);
            if (pluginsRoot is null)
                return false;

            var candidateDir = TrimEndingDirectorySeparator(GetFullPath(Combine(pluginsRoot, assemblyName)));
            if (DirectoryPathComparer.Equals(candidateDir, _pluginDirectory))
                return false;

            var candidatePath = Combine(candidateDir, $"{assemblyName}.dll");
            if (!File.Exists(candidatePath))
                return false;

            if (!TryGetAssemblyName(candidatePath, out var candidateAssemblyName)
                || !string.Equals(candidateAssemblyName?.Name, assemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            siblingPath = candidatePath;
            return true;
        }

        private static bool TryGetAssemblyName(string path, out AssemblyName? assemblyName)
        {
            try
            {
                assemblyName = AssemblyName.GetAssemblyName(path);
                return true;
            }
            catch (BadImageFormatException)
            {
                assemblyName = null;
                return false;
            }
        }
    }
}
