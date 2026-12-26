namespace ArchUnitSharp.Extraction;

using ArchUnitSharp.Common.Extraction;

/// <summary>
/// Binds the references of a set of source files with the C# compiler, producing the dependency
/// <see cref="Edge"/>s of the graph: an edge from each file to every file that declares a type or
/// member it uses, or to the external namespace of a framework type it uses. The pure half of
/// extraction for loose files: source texts in, edges out, no project files read.
/// </summary>
/// <remarks>
/// <para>
/// The files are compiled together as one project against the running .NET's reference assemblies
/// (and ASP.NET Core's, when installed), with no global usings and the preprocessor symbols of a
/// Debug build of the running .NET (<c>DEBUG</c>, <c>TRACE</c>, <c>NET</c>, <c>NET10_0</c>, …). The
/// compiler's semantic model decides what each name refers to, so a fully qualified name, a type in
/// the file's own namespace, an extension method, an attribute and a <c>typeof</c>/<c>nameof</c>/
/// <c>is</c> operand are dependencies, and an unused <c>using</c> directive is not. Each reference
/// is charged to the file that declares the member used, or to every file of a partial type when the
/// type itself is named. A name that binds to nothing creates no edge.
/// </para>
/// <para>
/// This entry point knows nothing about project files; a project-aware extraction (one compilation
/// per <c>.csproj</c>, with its references, implicit usings and symbols) is what
/// <see cref="GraphCache"/> runs. A file with syntax errors is still bound: the compiler's tolerant
/// parse keeps every reference it can read.
/// </para>
/// <para>
/// A per-line ignore convention excludes references: a <c>// archunit: ignore</c> comment trailing
/// a line, or standing alone on the line above it, drops that line's references, and one marking a
/// <c>using</c> directive drops what the directive imports. See <see cref="IgnoreDirectiveReader"/>
/// for the full convention, including scoping to named namespaces.
/// </para>
/// <para>
/// Edges are returned sorted by source, then target, each with <see cref="ImportKind.Reference"/>.
/// Self-edges are not added here; <see cref="ImportEdgeNormaliser"/> turns this raw output into the
/// canonical edge set. This type is stateless and safe for concurrent use. The list it returns is a
/// fresh copy on every call, and the <see cref="Edge"/> values in it are immutable.
/// </para>
/// </remarks>
public static class ImportResolver
{
    /// <summary>
    /// Binds the given source files and returns the dependency edges their references imply.
    /// </summary>
    /// <param name="sourceFiles">The source files, in the order their codes are supplied. Must not be <see langword="null"/>.</param>
    /// <param name="sourceCodes">Each file's source text, matching <paramref name="sourceFiles"/> element for element. Must not be <see langword="null"/>.</param>
    /// <returns>The dependency edges implied by the files' references, sorted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sourceFiles"/> or <paramref name="sourceCodes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sourceCodes"/> has a different number of entries than <paramref name="sourceFiles"/>, or contains a <see langword="null"/> entry.</exception>
    public static IReadOnlyList<Edge> Resolve(
        IReadOnlyList<SourceFile> sourceFiles,
        IReadOnlyList<string> sourceCodes)
    {
        ArgumentNullException.ThrowIfNull(sourceFiles);
        ArgumentNullException.ThrowIfNull(sourceCodes);
        if (sourceFiles.Count != sourceCodes.Count)
        {
            throw new ArgumentException(
                $"{nameof(sourceFiles)} and {nameof(sourceCodes)} must have the same number of entries.",
                nameof(sourceCodes));
        }

        if (sourceCodes.Any(static code => code is null))
        {
            throw new ArgumentException(
                $"{nameof(sourceCodes)} must not contain a null entry.",
                nameof(sourceCodes));
        }

        return SemanticResolver.Resolve(sourceFiles, sourceCodes, Array.Empty<MsBuildProject>(), new List<string>());
    }
}
