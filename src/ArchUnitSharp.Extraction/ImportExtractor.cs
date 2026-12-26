namespace ArchUnitSharp.Extraction;

using ArchUnitSharp.Common.Extraction;

/// <summary>
/// Reads a project's source files from disk and extracts the canonical dependency
/// <see cref="Edge"/>s of its graph. The filesystem half of extraction: it turns a list of enumerated
/// <see cref="SourceFile"/>s into the edges the compiler binds from their contents, normalised by
/// <see cref="ImportEdgeNormaliser"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each file's text is read from its <see cref="SourceFile.AbsolutePath"/>. A file that cannot be
/// read is an environment failure and surfaces as a <see cref="TechnicalError"/>; a file whose text
/// has syntax errors is still bound, as far as the compiler's tolerant parse allows.
/// </para>
/// <para>
/// <see cref="Extract(IReadOnlyList{SourceFile})"/> binds the files as loose files, exactly as
/// <see cref="ImportResolver.Resolve"/> does. The graph cache uses the project-aware form, which also
/// reads every <c>.csproj</c> under the project root so that each file is bound against its own
/// project's references, global usings and preprocessor symbols.
/// </para>
/// <para>
/// The raw edges are normalised before they are returned: every file gets a self-edge, so a file with
/// no dependencies still appears as a node, and parallel edges are merged with their import kinds
/// unioned, so <c>(source, target)</c> is unique. The result is sorted. References marked with the
/// per-line ignore convention produce no edges; see <see cref="IgnoreDirectiveReader"/>.
/// </para>
/// <para>
/// This type is stateless and safe for concurrent use. The list it returns is a fresh copy on every
/// call, and the <see cref="Edge"/> values in it are immutable.
/// </para>
/// </remarks>
public static class ImportExtractor
{
    /// <summary>
    /// Reads <paramref name="sourceFiles"/> from disk, binds them as loose files and returns the
    /// canonical edges of their dependency graph: a self-edge per file, the references' edges with
    /// parallel edges merged and their import kinds unioned, sorted.
    /// </summary>
    /// <param name="sourceFiles">The source files. Must not be <see langword="null"/>.</param>
    /// <returns>The canonical edges, sorted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sourceFiles"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">A file cannot be read from disk.</exception>
    public static IReadOnlyList<Edge> Extract(IReadOnlyList<SourceFile> sourceFiles)
    {
        ArgumentNullException.ThrowIfNull(sourceFiles);

        return ImportEdgeNormaliser.Normalise(sourceFiles, ImportResolver.Resolve(sourceFiles, ReadAll(sourceFiles)));
    }

    /// <summary>
    /// Reads <paramref name="sourceFiles"/> from disk and binds each against the project it belongs
    /// to among the <c>.csproj</c> files under <paramref name="location"/>'s root, returning the graph
    /// with the extraction's diagnostics.
    /// </summary>
    /// <param name="location">The project root whose project files are read. Must not be <see langword="null"/>.</param>
    /// <param name="sourceFiles">The source files, enumerated from the same root. Must not be <see langword="null"/>.</param>
    /// <param name="enumerationOptions">The exclusions used to enumerate the files; project files in excluded folders are not read.</param>
    /// <returns>The canonical graph, with diagnostics describing what could not be bound.</returns>
    /// <exception cref="TechnicalError">A file cannot be read from disk.</exception>
    internal static Graph Extract(
        ProjectLocation location,
        IReadOnlyList<SourceFile> sourceFiles,
        SourceEnumerationOptions? enumerationOptions)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(sourceFiles);

        IReadOnlyList<string> codes = ReadAll(sourceFiles);
        var diagnostics = new List<string>();
        var projects = new List<MsBuildProject>();
        foreach (string projectFile in SourceEnumerator.EnumerateProjectFiles(location, enumerationOptions))
        {
            if (MsBuildEvaluator.Evaluate(projectFile, diagnostics) is { } project)
            {
                projects.Add(project);
            }
        }

        IReadOnlyList<Edge> edges = SemanticResolver.Resolve(sourceFiles, codes, projects, diagnostics);
        return new Graph(
            ImportEdgeNormaliser.Normalise(sourceFiles, edges),
            diagnostics.Select(diagnostic => Relativise(diagnostic, location.Root)).Distinct(StringComparer.Ordinal));
    }

    private static IReadOnlyList<string> ReadAll(IReadOnlyList<SourceFile> sourceFiles)
    {
        var codes = new List<string>(sourceFiles.Count);
        foreach (SourceFile file in sourceFiles)
        {
            try
            {
                codes.Add(File.ReadAllText(file.AbsolutePath));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new TechnicalError($"Failed to read source file '{file.Identifier}'.", exception);
            }
        }

        return codes;
    }

    /// <summary>Shortens absolute paths under the project root in a diagnostic to root-relative ones.</summary>
    private static string Relativise(string diagnostic, string root)
    {
        string normalisedRoot = PathNormaliser.Normalise(Path.GetFullPath(root)).TrimEnd('/') + "/";
        return diagnostic.Replace(normalisedRoot, string.Empty, StringComparison.OrdinalIgnoreCase);
    }
}
