namespace ArchUnitSharp.Extraction;

/// <summary>
/// The facts of one evaluated <c>.csproj</c> that binding needs: what the project compiles against
/// (target framework, framework references, packages, project references), the global usings the
/// SDK and the project add, and the preprocessor symbols its build defines. Produced by
/// <see cref="MsBuildEvaluator"/>.
/// </summary>
/// <remarks>
/// <para>
/// Paths are absolute and use forward slashes. This type is immutable and safe for concurrent use.
/// </para>
/// </remarks>
internal sealed record MsBuildProject
{
    /// <summary>The project file's absolute path.</summary>
    public required string ProjectFile { get; init; }

    /// <summary>The project file's directory, absolute, without a trailing separator.</summary>
    public required string Directory { get; init; }

    /// <summary>The compiled assembly's name (<c>AssemblyName</c>, by default the project's file name).</summary>
    public required string AssemblyName { get; init; }

    /// <summary>The project's SDK (<c>Microsoft.NET.Sdk.Web</c>, …), or the empty string for a project that names none.</summary>
    public required string Sdk { get; init; }

    /// <summary>The target framework the project is bound against, or <see langword="null"/> when none could be read.</summary>
    public required TargetFramework? TargetFramework { get; init; }

    /// <summary>The global usings the build adds: SDK implicit usings and <c>&lt;Using&gt;</c> items, after removals.</summary>
    public required IReadOnlyList<GlobalUsing> Usings { get; init; }

    /// <summary>The referenced projects' absolute file paths, analyzer-only references excluded.</summary>
    public required IReadOnlyList<string> ProjectReferences { get; init; }

    /// <summary>The shared frameworks the project references explicitly or through its SDK (<c>Microsoft.AspNetCore.App</c>, …).</summary>
    public required IReadOnlyList<string> FrameworkReferences { get; init; }

    /// <summary>Whether the project declares any <c>&lt;PackageReference&gt;</c>, so it needs a restore to bind package types.</summary>
    public required bool HasPackageReferences { get; init; }

    /// <summary>Assemblies referenced by <c>&lt;Reference&gt;</c> items with a <c>HintPath</c> that exists.</summary>
    public required IReadOnlyList<string> AssemblyReferences { get; init; }

    /// <summary>Files the project compiles explicitly (<c>&lt;Compile Include&gt;</c> without wildcards), absolute.</summary>
    public required IReadOnlyList<string> CompileIncludes { get; init; }

    /// <summary>Wildcard <c>&lt;Compile Include&gt;</c> patterns, as absolute globs with forward slashes.</summary>
    public required IReadOnlyList<string> CompileIncludeGlobs { get; init; }

    /// <summary>Files and wildcard patterns the project removes from compilation (<c>&lt;Compile Remove&gt;</c>), as absolute paths or globs with forward slashes.</summary>
    public required IReadOnlyList<string> CompileRemoves { get; init; }

    /// <summary>Whether the SDK's default <c>**/*.cs</c> glob applies (<c>EnableDefaultCompileItems</c>).</summary>
    public required bool EnableDefaultCompileItems { get; init; }

    /// <summary>The preprocessor symbols the project's build defines, configuration and framework symbols included.</summary>
    public required IReadOnlyList<string> PreprocessorSymbols { get; init; }

    /// <summary>The absolute path where a restore writes the project's <c>project.assets.json</c>.</summary>
    public required string AssetsFile { get; init; }

    /// <summary>Sentences describing what could not be evaluated, for the graph's diagnostics.</summary>
    public required IReadOnlyList<string> Diagnostics { get; init; }
}

/// <summary>
/// One global using a project's build adds: <c>global using Name;</c>,
/// <c>global using Alias = Name;</c> or <c>global using static Name;</c>.
/// </summary>
/// <param name="Name">The namespace or type, as written in the item.</param>
/// <param name="Alias">The alias, or <see langword="null"/>.</param>
/// <param name="IsStatic">Whether the using is a <c>using static</c>.</param>
internal sealed record GlobalUsing(string Name, string? Alias, bool IsStatic);
