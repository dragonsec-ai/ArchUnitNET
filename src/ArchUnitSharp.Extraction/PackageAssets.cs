namespace ArchUnitSharp.Extraction;

using System.Text.Json;

/// <summary>
/// What a NuGet restore recorded for one project in its <c>obj/project.assets.json</c>: the package
/// assemblies the project compiles against for one target framework, the shared frameworks its
/// packages and referenced projects bring in transitively, and the package folders.
/// </summary>
/// <remarks>
/// <para>
/// Reading the assets file instead of resolving packages keeps extraction offline and exactly as
/// precise as the last restore. The reference-assembly packages the SDK adds for
/// <c>netstandard2.0</c> (<c>NETStandard.Library</c>) and .NET Framework targets
/// (<c>Microsoft.NETFramework.ReferenceAssemblies.*</c>) carry their assemblies under <c>build/</c>
/// rather than as compile assets; they are added from there. This type is immutable and safe for
/// concurrent use.
/// </para>
/// </remarks>
internal sealed class PackageAssets
{
    private PackageAssets(
        IReadOnlyList<string> compileAssemblies,
        IReadOnlyList<string> frameworkReferences,
        IReadOnlyList<string> packageFolders,
        int missingAssemblies)
    {
        CompileAssemblies = compileAssemblies;
        FrameworkReferences = frameworkReferences;
        PackageFolders = packageFolders;
        MissingAssemblies = missingAssemblies;
    }

    /// <summary>The package assemblies the project compiles against, absolute paths.</summary>
    public IReadOnlyList<string> CompileAssemblies { get; }

    /// <summary>The shared frameworks referenced directly or through packages and referenced projects.</summary>
    public IReadOnlyList<string> FrameworkReferences { get; }

    /// <summary>The NuGet package folders the restore used.</summary>
    public IReadOnlyList<string> PackageFolders { get; }

    /// <summary>How many compile assets the file lists that no package folder contains (a stale restore).</summary>
    public int MissingAssemblies { get; }

    /// <summary>
    /// Reads the assets file at <paramref name="path"/> for <paramref name="framework"/>, or returns
    /// <see langword="null"/> with <paramref name="error"/> set when it cannot be read.
    /// </summary>
    /// <param name="path">The assets file's absolute path. Must exist.</param>
    /// <param name="framework">The target framework whose assets to read; <see langword="null"/> reads the first target.</param>
    /// <param name="error">Set to the reason when the file cannot be read.</param>
    /// <returns>The assets, or <see langword="null"/>.</returns>
    public static PackageAssets? Read(string path, TargetFramework? framework, out string? error)
    {
        error = null;
        try
        {
            using FileStream stream = File.OpenRead(path);
            using JsonDocument document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true });
            return Parse(document.RootElement, framework);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            error = exception.Message;
            return null;
        }
    }

    private static PackageAssets Parse(JsonElement root, TargetFramework? framework)
    {
        string[] folders = root.TryGetProperty("packageFolders", out JsonElement packageFolders) && packageFolders.ValueKind == JsonValueKind.Object
            ? packageFolders.EnumerateObject().Select(static folder => folder.Name).ToArray()
            : Array.Empty<string>();

        var libraryPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("libraries", out JsonElement libraries) && libraries.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty library in libraries.EnumerateObject())
            {
                if (library.Value.ValueKind == JsonValueKind.Object
                    && library.Value.TryGetProperty("path", out JsonElement libraryPath)
                    && libraryPath.ValueKind == JsonValueKind.String)
                {
                    libraryPaths[library.Name] = libraryPath.GetString()!;
                }
            }
        }

        var assemblies = new List<string>();
        var frameworks = new List<string>();
        int missing = 0;

        string? targetKey = null;
        if (root.TryGetProperty("targets", out JsonElement targets) && targets.ValueKind == JsonValueKind.Object)
        {
            targetKey = ChooseTarget(targets, framework);
            if (targetKey is not null)
            {
                foreach (JsonProperty library in targets.GetProperty(targetKey).EnumerateObject())
                {
                    JsonElement entry = library.Value;
                    if (entry.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (entry.TryGetProperty("frameworkReferences", out JsonElement references) && references.ValueKind == JsonValueKind.Array)
                    {
                        frameworks.AddRange(references.EnumerateArray().Where(static name => name.ValueKind == JsonValueKind.String).Select(static name => name.GetString()!));
                    }

                    if (!entry.TryGetProperty("type", out JsonElement type) || type.GetString() != "package"
                        || !libraryPaths.TryGetValue(library.Name, out string? libraryPath))
                    {
                        continue;
                    }

                    if (entry.TryGetProperty("compile", out JsonElement compile) && compile.ValueKind == JsonValueKind.Object)
                    {
                        foreach (JsonProperty asset in compile.EnumerateObject())
                        {
                            if (!asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string? found = folders
                                .Select(folder => Path.Combine(folder, libraryPath, asset.Name))
                                .FirstOrDefault(File.Exists);
                            if (found is null)
                            {
                                missing++;
                            }
                            else
                            {
                                assemblies.Add(found);
                            }
                        }
                    }

                    assemblies.AddRange(BuildReferenceAssemblies(library.Name, libraryPath, folders, framework));
                }
            }
        }

        if (root.TryGetProperty("project", out JsonElement project)
            && project.TryGetProperty("frameworks", out JsonElement projectFrameworks)
            && projectFrameworks.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty candidate in projectFrameworks.EnumerateObject())
            {
                bool matches = targetKey is null
                    || candidate.Name.Equals(targetKey, StringComparison.OrdinalIgnoreCase)
                    || TargetFramework.Parse(candidate.Name) == framework;
                if (!matches)
                {
                    continue;
                }

                if (candidate.Value.ValueKind == JsonValueKind.Object
                    && candidate.Value.TryGetProperty("frameworkReferences", out JsonElement direct)
                    && direct.ValueKind == JsonValueKind.Object)
                {
                    frameworks.AddRange(direct.EnumerateObject().Select(static reference => reference.Name));
                }

                break;
            }
        }

        return new PackageAssets(
            assemblies.Distinct(PathComparer.Instance).ToArray(),
            frameworks.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            folders,
            missing);
    }

    private static string? ChooseTarget(JsonElement targets, TargetFramework? framework)
    {
        string[] keys = targets.EnumerateObject().Select(static target => target.Name).ToArray();
        string[] portable = keys.Where(static key => !key.Contains('/', StringComparison.Ordinal)).ToArray();
        string[] candidates = portable.Length > 0 ? portable : keys;
        if (candidates.Length == 0)
        {
            return null;
        }

        if (framework is null)
        {
            return candidates[0];
        }

        return candidates.FirstOrDefault(key => TargetFramework.Parse(key) == framework || Long(key) == framework)
            ?? (candidates.Length == 1 ? candidates[0] : null);
    }

    /// <summary>Parses the long form a restore used before target aliases: <c>.NETCoreApp,Version=v8.0</c>.</summary>
    private static TargetFramework? Long(string key)
    {
        int comma = key.IndexOf(",Version=v", StringComparison.OrdinalIgnoreCase);
        if (comma < 0)
        {
            return null;
        }

        string identifier = key[..comma];
        string version = key[(comma + ",Version=v".Length)..];
        int slash = version.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0)
        {
            version = version[..slash];
        }

        return identifier switch
        {
            TargetFramework.NetCoreApp => TargetFramework.Parse((Version.TryParse(version, out Version? parsed) && parsed.Major >= 5 ? "net" : "netcoreapp") + version),
            TargetFramework.NetStandard => TargetFramework.Parse("netstandard" + version),
            TargetFramework.NetFramework => TargetFramework.Parse("net" + version.Replace(".", string.Empty, StringComparison.Ordinal)),
            _ => null,
        };
    }

    private static IEnumerable<string> BuildReferenceAssemblies(
        string libraryKey,
        string libraryPath,
        IReadOnlyList<string> folders,
        TargetFramework? framework)
    {
        string name = libraryKey.Split('/')[0];
        string? relative = null;
        if (name.Equals("NETStandard.Library", StringComparison.OrdinalIgnoreCase)
            && framework is { Identifier: TargetFramework.NetStandard } && framework.Version <= new Version(2, 0))
        {
            relative = Path.Combine("build", "netstandard2.0", "ref");
        }
        else if (name.StartsWith("Microsoft.NETFramework.ReferenceAssemblies.", StringComparison.OrdinalIgnoreCase)
                 && framework is { Identifier: TargetFramework.NetFramework })
        {
            relative = Path.Combine("build", ".NETFramework", "v" + framework.Version);
        }

        if (relative is null)
        {
            yield break;
        }

        foreach (string folder in folders)
        {
            string directory = Path.Combine(folder, libraryPath, relative);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(directory, "*.dll").OrderBy(static file => file, StringComparer.Ordinal))
            {
                yield return file;
            }

            string facades = Path.Combine(directory, "Facades");
            if (Directory.Exists(facades))
            {
                foreach (string file in Directory.EnumerateFiles(facades, "*.dll").OrderBy(static file => file, StringComparer.Ordinal))
                {
                    yield return file;
                }
            }

            yield break;
        }
    }
}
