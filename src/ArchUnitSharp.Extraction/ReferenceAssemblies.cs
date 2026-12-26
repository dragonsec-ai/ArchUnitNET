namespace ArchUnitSharp.Extraction;

using System.Collections.Concurrent;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;

/// <summary>
/// Finds the reference assemblies a project compiles against and loads them as Roslyn metadata
/// references: the shared frameworks' reference packs from the .NET SDK's <c>packs</c> folder (or a
/// NuGet-cached copy), with the running runtime's own assemblies as the last resort, and any assembly
/// file a restore or a <c>HintPath</c> names.
/// </summary>
/// <remarks>
/// <para>
/// Loaded files are cached for the process, keyed by path, so a suite that extracts many graphs
/// opens each reference assembly once. When two files define the same assembly name — a NuGet
/// package that ships an assembly the shared framework also contains — the higher assembly version
/// wins and, on a tie, the one listed first, which mirrors the SDK's conflict resolution closely
/// enough that the compiler never sees the same type twice. This type is thread-safe.
/// </para>
/// </remarks>
internal static class ReferenceAssemblies
{
    private static readonly ConcurrentDictionary<string, Lazy<AssemblyFile?>> Cache = new(PathComparer.Instance);

    private static readonly Lazy<IReadOnlyList<string>> Roots = new(FindDotnetRoots);

    /// <summary>The .NET installation roots searched for reference packs, most specific first.</summary>
    public static IReadOnlyList<string> DotnetRoots => Roots.Value;

    /// <summary>
    /// The reference assemblies of one shared framework for one target framework.
    /// </summary>
    /// <param name="framework">The shared framework, such as <c>Microsoft.NETCore.App</c> or <c>Microsoft.AspNetCore.App</c>.</param>
    /// <param name="target">The target framework the project compiles for.</param>
    /// <param name="packageFolders">The NuGet package folders a restore recorded, searched for downloaded reference packs.</param>
    /// <param name="diagnostic">Set to a sentence when the exact reference pack was not found and a substitute (or nothing) was used.</param>
    /// <returns>The assembly paths; empty when nothing was found.</returns>
    public static IReadOnlyList<string> ForFramework(
        string framework,
        TargetFramework target,
        IReadOnlyList<string> packageFolders,
        out string? diagnostic)
    {
        diagnostic = null;
        string packName = framework + ".Ref";

        foreach (string root in DotnetRoots)
        {
            if (ExactPack(Path.Combine(root, "packs", packName), target) is { } exact)
            {
                return exact;
            }
        }

        foreach (string folder in packageFolders)
        {
            if (ExactPack(Path.Combine(folder, packName.ToLowerInvariant()), target) is { } downloaded)
            {
                return downloaded;
            }
        }

        foreach (string root in DotnetRoots)
        {
            if (NewestPack(Path.Combine(root, "packs", packName)) is { } newest)
            {
                diagnostic = $"The {framework} reference assemblies for {target.Moniker} were not found; {newest.Description} is used instead.";
                return newest.Files;
            }
        }

        if (RuntimeFramework(framework) is { } runtime)
        {
            diagnostic = $"The {framework} reference assemblies for {target.Moniker} were not found; the running runtime's {runtime.Description} is used instead.";
            return runtime.Files;
        }

        diagnostic = $"The {framework} reference assemblies for {target.Moniker} were not found, so types from that framework are not resolved.";
        return Array.Empty<string>();
    }

    /// <summary>
    /// Loads the given assembly files as metadata references, dropping files that are not managed
    /// assemblies and keeping one file per assembly name: the highest version, or on a tie the first.
    /// </summary>
    /// <param name="paths">The candidate files, in priority order.</param>
    /// <returns>The references.</returns>
    public static IReadOnlyList<MetadataReference> Load(IEnumerable<string> paths)
    {
        var chosen = new Dictionary<string, AssemblyFile>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (string path in paths)
        {
            if (Read(path) is not { } file)
            {
                continue;
            }

            if (!chosen.TryGetValue(file.Name, out AssemblyFile? existing))
            {
                chosen[file.Name] = file;
                order.Add(file.Name);
            }
            else if (file.Version > existing.Version)
            {
                chosen[file.Name] = file;
            }
        }

        return order.Select(name => (MetadataReference)chosen[name].Reference).ToArray();
    }

    private static AssemblyFile? Read(string path)
    {
        string normalised = PathNormaliser.Normalise(path);
        return Cache.GetOrAdd(normalised, static key => new Lazy<AssemblyFile?>(() => Open(key), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private static AssemblyFile? Open(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            using var reader = new PEReader(stream);
            if (!reader.HasMetadata)
            {
                return null;
            }

            MetadataReader metadata = reader.GetMetadataReader();
            if (!metadata.IsAssembly)
            {
                return null;
            }

            AssemblyDefinition definition = metadata.GetAssemblyDefinition();
            return new AssemblyFile(
                metadata.GetString(definition.Name),
                definition.Version,
                MetadataReference.CreateFromFile(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string>? ExactPack(string packDirectory, TargetFramework target)
    {
        if (!Directory.Exists(packDirectory))
        {
            return null;
        }

        return Directory.EnumerateDirectories(packDirectory)
            .Select(directory => (Version: ParseVersion(Path.GetFileName(directory)), Folder: Path.Combine(directory, "ref", target.Moniker)))
            .Where(static candidate => candidate.Version is not null && Directory.Exists(candidate.Folder))
            .OrderByDescending(static candidate => candidate.Version)
            .Select(static candidate => Dlls(candidate.Folder))
            .FirstOrDefault(static files => files.Count > 0);
    }

    private static (IReadOnlyList<string> Files, string Description)? NewestPack(string packDirectory)
    {
        if (!Directory.Exists(packDirectory))
        {
            return null;
        }

        foreach (string directory in Directory.EnumerateDirectories(packDirectory)
                     .Where(static directory => ParseVersion(Path.GetFileName(directory)) is not null)
                     .OrderByDescending(static directory => ParseVersion(Path.GetFileName(directory))))
        {
            string refs = Path.Combine(directory, "ref");
            if (!Directory.Exists(refs))
            {
                continue;
            }

            foreach (string folder in Directory.EnumerateDirectories(refs).OrderByDescending(static folder => TargetFramework.Parse(Path.GetFileName(folder))?.Version))
            {
                IReadOnlyList<string> files = Dlls(folder);
                if (files.Count > 0)
                {
                    return (files, $"{Path.GetFileName(packDirectory)} {Path.GetFileName(directory)} ({Path.GetFileName(folder)})");
                }
            }
        }

        return null;
    }

    private static (IReadOnlyList<string> Files, string Description)? RuntimeFramework(string framework)
    {
        string runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
        if (framework.Equals("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<string> files = Dlls(runtimeDirectory);
            return files.Count > 0 ? (files, $"{framework} {Environment.Version}") : null;
        }

        foreach (string root in DotnetRoots)
        {
            string shared = Path.Combine(root, "shared", framework);
            if (!Directory.Exists(shared))
            {
                continue;
            }

            string? best = Directory.EnumerateDirectories(shared)
                .Where(static directory => ParseVersion(Path.GetFileName(directory)) is not null)
                .OrderByDescending(directory => ParseVersion(Path.GetFileName(directory))!.Major == Environment.Version.Major)
                .ThenByDescending(static directory => ParseVersion(Path.GetFileName(directory)))
                .FirstOrDefault();
            if (best is not null && Dlls(best) is { Count: > 0 } files)
            {
                return (files, $"{framework} {Path.GetFileName(best)}");
            }
        }

        return null;
    }

    private static IReadOnlyList<string> Dlls(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.dll").OrderBy(static file => file, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();

    private static Version? ParseVersion(string text)
    {
        int dash = text.IndexOf('-', StringComparison.Ordinal);
        string core = dash >= 0 ? text[..dash] : text;
        return Version.TryParse(core, out Version? version) ? version : null;
    }

    private static IReadOnlyList<string> FindDotnetRoots()
    {
        var roots = new List<string>();
        void Add(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            try
            {
                string full = Path.GetFullPath(candidate);
                if (Directory.Exists(full) && !roots.Contains(full, PathComparer.Instance))
                {
                    roots.Add(full);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        Add(Environment.GetEnvironmentVariable("DOTNET_ROOT"));
        Add(Environment.GetEnvironmentVariable(RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "DOTNET_ROOT_X64" : "DOTNET_ROOT_ARM64"));
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host)
        {
            Add(Path.GetDirectoryName(host));
        }

        // <root>/shared/Microsoft.NETCore.App/<version>/ is where the running runtime lives.
        string? runtime = Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory());
        Add(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(runtime))));

        if (OperatingSystem.IsWindows())
        {
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
        }
        else
        {
            Add("/usr/local/share/dotnet");
            Add("/usr/share/dotnet");
            Add("/usr/lib/dotnet");
            Add("/opt/homebrew/share/dotnet");
        }

        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet"));
        return roots.ToArray();
    }

    private sealed record AssemblyFile(string Name, Version Version, PortableExecutableReference Reference);
}
