namespace ArchUnitSharp.Common.Extraction;

/// <summary>
/// An immutable collection of <see cref="Edge"/> instances: the project's dependency graph as a list
/// of its edges, plus the diagnostics the extraction that built it reported.
/// </summary>
/// <remarks>
/// <para>
/// The edge list is copied on construction and copied again on every read, so a caller can never
/// corrupt the graph through a reference it obtained from this type. The order of edges is preserved
/// exactly as supplied. This type is immutable and safe for concurrent use: once constructed, it
/// never changes.
/// </para>
/// <para>
/// <see cref="Diagnostics"/> says where the graph is less complete than the code it was extracted
/// from — for example a project whose NuGet packages were never restored, so references to package
/// types could not be bound. A graph built by hand has none.
/// </para>
/// </remarks>
public sealed class Graph
{
    private readonly Edge[] _edges;
    private readonly string[] _diagnostics;

    /// <summary>
    /// Creates a graph from the given edges, with no diagnostics. The supplied sequence is copied;
    /// later mutation of it does not affect this graph.
    /// </summary>
    /// <param name="edges">The edges of the graph. Must not be <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="edges"/> is <see langword="null"/>.</exception>
    public Graph(IEnumerable<Edge> edges)
        : this(edges, Array.Empty<string>())
    {
    }

    /// <summary>
    /// Creates a graph from the given edges and the diagnostics of the extraction that produced them.
    /// Both sequences are copied; later mutation of them does not affect this graph.
    /// </summary>
    /// <param name="edges">The edges of the graph. Must not be <see langword="null"/>.</param>
    /// <param name="diagnostics">
    /// One sentence per way the graph is less complete than the code, in the order reported. Must not
    /// be <see langword="null"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="edges"/> or <paramref name="diagnostics"/> is <see langword="null"/>.</exception>
    public Graph(IEnumerable<Edge> edges, IEnumerable<string> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(edges);
        ArgumentNullException.ThrowIfNull(diagnostics);
        _edges = edges.ToArray();
        _diagnostics = diagnostics.ToArray();
    }

    /// <summary>
    /// The graph's edges, in the order they were supplied. Each access returns a fresh copy, so the
    /// returned list is always safe to hold or mutate.
    /// </summary>
    public IReadOnlyList<Edge> Edges => _edges.ToArray();

    /// <summary>
    /// The extraction's diagnostics: one sentence per way this graph is less complete than the code
    /// it was extracted from, such as a project whose packages were never restored. Empty when the
    /// extraction saw everything it needed, and for a graph built by hand. A check logs each one as a
    /// <see cref="LoggingLevel.Warn"/> line. Each access returns a fresh copy.
    /// </summary>
    public IReadOnlyList<string> Diagnostics => _diagnostics.ToArray();
}
