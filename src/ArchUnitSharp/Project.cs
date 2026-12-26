namespace ArchUnitSharp;

using ArchUnitSharp.Common.Extraction;
using ArchUnitSharp.Extraction;

/// <summary>
/// The composition root and the DSL's entry points: the noun phrases that begin a rule chain.
/// <c>project files</c> (alias <c>files</c>) locates a project, extracts its dependency graph and
/// hands the caller the files module's fluent surface over that graph; <c>project layers</c> (alias
/// <c>layers</c>) does the same for the layers module; <c>project slices</c> (alias <c>slices</c>) does
/// the same for the slices module; <c>project graph</c> (alias <c>graph</c>) does the same for the
/// graph module's reports; <c>project metrics</c> (alias <c>metrics</c>) does the same for the metrics
/// module's count, cohesion, distance and custom metrics.
/// </summary>
/// <remarks>
/// <para>
/// Each files entry point returns an immutable <see cref="ArchUnitSharp.Files.Files"/> selection,
/// each layers entry point returns an immutable <see cref="ArchUnitSharp.Layers.Layers"/> policy, each
/// slices entry point returns an immutable <see cref="ArchUnitSharp.Slices.Slices"/> policy, each
/// graph entry point returns an immutable <see cref="ArchUnitSharp.Graph.GraphReport"/> and each
/// metrics entry point returns an immutable <see cref="ArchUnitSharp.Metrics.Metrics"/> scope —
/// except the type-scoped <c>Metrics&lt;T&gt;()</c> / <c>ProjectMetrics&lt;T&gt;()</c> forms, which
/// reject the call with a <see cref="UserError"/> until type extraction is supported. The
/// parameterless overloads locate the project from the current working directory; the overloads that
/// take a <see cref="ProjectLocation"/> analyse exactly the located project, which is how a caller
/// targets a repository other than the current one.
/// </para>
/// <para>
/// This type is stateless and safe for concurrent use. The extraction it triggers goes through the
/// graph cache, so a suite that checks many rules over one project reads and parses its source files
/// once.
/// </para>
/// <para>
/// Every entry point extracts the project's graph when it is called, so a project that cannot be read
/// fails there. The value it returns resolves its graph again for each check, from the options the
/// check is given: <see cref="CheckOptions.IgnoreTestCode"/> and
/// <see cref="CheckOptions.IgnoreGeneratedCode"/> check against the graph without those files, and
/// <see cref="CheckOptions.ClearCache"/> rebuilds the graph from source first. A graph report resolves
/// it from the options of <see cref="ArchUnitSharp.Graph.GraphReport.WithCheckOptions"/> when it
/// renders.
/// </para>
/// <para>
/// Each files selection is wired with a source-text provider that reads a file's content from the
/// located project's root on demand, which is what an <c>adhere to</c> rule hands its custom
/// predicate and what a metrics scope's count rules extract their counts from. The read happens
/// lazily, per selected file and per check, and only when such a rule runs.
/// </para>
/// </remarks>
public static class Project
{
    /// <summary>
    /// <c>project files</c>: the files of the project located from the current working directory.
    /// </summary>
    /// <returns>A selection of every file of the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Files.Files ProjectFiles() => ProjectFiles(ProjectLocator.Locate());

    /// <summary>
    /// <c>project files</c>: the files of exactly the given project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>A selection of every file of the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Files.Files ProjectFiles(ProjectLocation location) =>
        ArchUnitSharp.Files.Files.FromGraphSource(GraphSource(location), identifier => ReadSource(location, identifier));

    /// <summary>
    /// <c>files</c>, the alias of <c>project files</c>: the files of the project located from the
    /// current working directory.
    /// </summary>
    /// <returns>A selection of every file of the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Files.Files Files() => ProjectFiles();

    /// <summary>
    /// <c>files</c>, the alias of <c>project files</c>: the files of exactly the given project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>A selection of every file of the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Files.Files Files(ProjectLocation location) => ProjectFiles(location);

    /// <summary>
    /// <c>project layers</c>: a named-layer policy over the project located from the current working
    /// directory.
    /// </summary>
    /// <returns>An empty layers policy over the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Layers.Layers ProjectLayers() => ProjectLayers(ProjectLocator.Locate());

    /// <summary>
    /// <c>project layers</c>: a named-layer policy over exactly the given project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>An empty layers policy over the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Layers.Layers ProjectLayers(ProjectLocation location) =>
        ArchUnitSharp.Layers.Layers.FromGraphSource(GraphSource(location));

    /// <summary>
    /// <c>layers</c>, the alias of <c>project layers</c>: a named-layer policy over the project
    /// located from the current working directory.
    /// </summary>
    /// <returns>An empty layers policy over the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Layers.Layers Layers() => ProjectLayers();

    /// <summary>
    /// <c>layers</c>, the alias of <c>project layers</c>: a named-layer policy over exactly the given
    /// project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>An empty layers policy over the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Layers.Layers Layers(ProjectLocation location) => ProjectLayers(location);

    /// <summary>
    /// <c>project graph</c>: a report over the dependency graph of the project located from the
    /// current working directory.
    /// </summary>
    /// <returns>A graph report over the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Graph.GraphReport ProjectGraph() => ProjectGraph(ProjectLocator.Locate());

    /// <summary>
    /// <c>project graph</c>: a report over the dependency graph of exactly the given project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>A graph report over the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Graph.GraphReport ProjectGraph(ProjectLocation location) =>
        ArchUnitSharp.Graph.GraphReport.FromGraphSource(GraphSource(location));

    /// <summary>
    /// <c>graph</c>, the alias of <c>project graph</c>: a report over the dependency graph of the
    /// project located from the current working directory.
    /// </summary>
    /// <returns>A graph report over the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Graph.GraphReport Graph() => ProjectGraph();

    /// <summary>
    /// <c>graph</c>, the alias of <c>project graph</c>: a report over the dependency graph of exactly
    /// the given project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>A graph report over the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Graph.GraphReport Graph(ProjectLocation location) => ProjectGraph(location);

    /// <summary>
    /// <c>project slices</c>: a slicing policy over the project located from the current working
    /// directory.
    /// </summary>
    /// <returns>An empty slices policy over the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Slices.Slices ProjectSlices() => ProjectSlices(ProjectLocator.Locate());

    /// <summary>
    /// <c>project slices</c>: a slicing policy over exactly the given project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>An empty slices policy over the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Slices.Slices ProjectSlices(ProjectLocation location) =>
        ArchUnitSharp.Slices.Slices.FromGraphSource(GraphSource(location));

    /// <summary>
    /// <c>slices</c>, the alias of <c>project slices</c>: a slicing policy over the project located
    /// from the current working directory.
    /// </summary>
    /// <returns>An empty slices policy over the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Slices.Slices Slices() => ProjectSlices();

    /// <summary>
    /// <c>slices</c>, the alias of <c>project slices</c>: a slicing policy over exactly the given
    /// project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>An empty slices policy over the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Slices.Slices Slices(ProjectLocation location) => ProjectSlices(location);

    /// <summary>
    /// <c>project metrics</c>: a count-, cohesion-, distance- and custom-metrics scope over the project
    /// located from the current working directory.
    /// </summary>
    /// <returns>A metrics scope over the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Metrics.Metrics ProjectMetrics() => ProjectMetrics(ProjectLocator.Locate());

    /// <summary>
    /// <c>project metrics</c>: a count-, cohesion-, distance- and custom-metrics scope over exactly the
    /// given project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>A metrics scope over the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Metrics.Metrics ProjectMetrics(ProjectLocation location) =>
        ArchUnitSharp.Metrics.Metrics.FromGraphSource(GraphSource(location), identifier => ReadSource(location, identifier));

    /// <summary>
    /// <c>metrics</c>, the alias of <c>project metrics</c>: a count-, cohesion-, distance- and
    /// custom-metrics scope over the project located from the current working directory.
    /// </summary>
    /// <returns>A metrics scope over the located project.</returns>
    /// <exception cref="TechnicalError">No <c>.sln</c>, <c>.slnx</c> or <c>.csproj</c> exists at or above the current working directory, or the project cannot be read.</exception>
    public static ArchUnitSharp.Metrics.Metrics Metrics() => ProjectMetrics();

    /// <summary>
    /// <c>metrics</c>, the alias of <c>project metrics</c>: a count-, cohesion-, distance- and
    /// custom-metrics scope over exactly the given project.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <returns>A metrics scope over the located project.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    public static ArchUnitSharp.Metrics.Metrics Metrics(ProjectLocation location) => ProjectMetrics(location);

    /// <summary>
    /// <c>project metrics&lt;T&gt;</c>: the type-scoped form of <see cref="ProjectMetrics()"/> — a
    /// metric rule over the single class <typeparamref name="T"/>. Not supported yet: extracting a
    /// class's metric facts from a runtime <see cref="Type"/> is not implemented, so this entry point
    /// always rejects the call with a <see cref="UserError"/> naming the type and the file-scoped
    /// alternative — <see cref="ProjectMetrics()"/> with
    /// <see cref="ArchUnitSharp.Metrics.Metrics.ForClassesMatching(string)"/> — instead of silently
    /// measuring nothing.
    /// </summary>
    /// <typeparam name="T">The class a rule would measure. Must be a class.</typeparam>
    /// <returns>Never returns: the call is always rejected.</returns>
    /// <exception cref="UserError">Always raised: type-based metric extraction is not yet supported.</exception>
    public static ArchUnitSharp.Metrics.Metrics ProjectMetrics<T>() where T : class =>
        throw UnsupportedTypeMetric(typeof(T));

    /// <summary>
    /// <c>metrics&lt;T&gt;</c>, the alias of <c>project metrics&lt;T&gt;</c>: the type-scoped form of
    /// <see cref="Metrics()"/>. Not supported yet, exactly like <see cref="ProjectMetrics{T}()"/>: the
    /// call always rejects with a <see cref="UserError"/> naming the type and the file-scoped
    /// alternative instead of silently measuring nothing.
    /// </summary>
    /// <typeparam name="T">The class a rule would measure. Must be a class.</typeparam>
    /// <returns>Never returns: the call is always rejected.</returns>
    /// <exception cref="UserError">Always raised: type-based metric extraction is not yet supported.</exception>
    public static ArchUnitSharp.Metrics.Metrics Metrics<T>() where T : class =>
        ProjectMetrics<T>();

    /// <summary>
    /// The <see cref="UserError"/> a type-scoped metrics entry point raises. Type extraction is not
    /// implemented, so the call is rejected rather than silently measuring nothing — the false-green a
    /// metric rule over an unpopulated class extractor would otherwise be. The message names the type
    /// and the file-scoped alternative that selects the type's source file.
    /// </summary>
    /// <param name="type">The type a rule would measure. Must not be <see langword="null"/>.</param>
    /// <returns>The rejection error naming the type and the file-scoped alternative.</returns>
    private static UserError UnsupportedTypeMetric(Type type) =>
        new(
            $"Metrics<{type.Name}>() is not supported: extracting a class's metric facts from a "
            + "runtime type is not implemented, so this call rejects rather than silently measuring "
            + "nothing. Select the class's source file instead — "
            + $"Project.Metrics().ForClassesMatching(\"*.{type.Name}\") — to run the rule over the "
            + "real extracted facts.");

    /// <summary>
    /// The graph source every entry point wires: the located project's graph for the options of the
    /// check that resolves it, through the graph cache. The default graph is extracted now, so a
    /// project that cannot be read fails at the entry point rather than at its first check.
    /// </summary>
    /// <param name="location">The project to analyse. Must not be <see langword="null"/>.</param>
    /// <returns>The graph source the entry point's fluent value resolves its graph from.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be read.</exception>
    private static Func<CheckOptions?, ArchUnitSharp.Common.Extraction.Graph> GraphSource(ProjectLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        GraphCache.Get(location);
        return options => GraphCache.Get(location, checkOptions: options);
    }

    /// <summary>
    /// The source-text provider's disk half: reads one file's full text, given its project-relative
    /// identifier, by joining it onto the located project's root. A file that cannot be read is an
    /// environment failure and surfaces as a <see cref="TechnicalError"/>, the same treatment
    /// extraction gives an unreadable source file.
    /// </summary>
    /// <param name="location">The project whose root resolves the identifier. Must not be <see langword="null"/>.</param>
    /// <param name="identifier">The file's project-relative identifier. Must not be <see langword="null"/>.</param>
    /// <returns>The file's full source text.</returns>
    /// <exception cref="TechnicalError">The file cannot be read from disk.</exception>
    private static string ReadSource(ProjectLocation location, string identifier)
    {
        try
        {
            return File.ReadAllText(Path.Combine(location.Root, identifier));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new TechnicalError($"Failed to read source file '{identifier}'.", exception);
        }
    }
}
