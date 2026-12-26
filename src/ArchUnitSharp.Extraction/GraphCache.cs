namespace ArchUnitSharp.Extraction;

using System.Collections.Concurrent;
using ArchUnitSharp.Common.Extraction;

/// <summary>
/// Memoises the extraction pipeline so a test suite that runs dozens of rules over one project reads,
/// parses and binds its source files once. The pipeline — enumerate, read the project files, bind,
/// normalise — runs once per project and exclusion set, and its <see cref="Graph"/> is reused for
/// every later call with the same input.
/// </summary>
/// <remarks>
/// <para>
/// The full graph is keyed on the project <see cref="ProjectLocation"/> (what
/// <see cref="ProjectLocator.Locate()"/> produces) and the excluded directories of the
/// <see cref="SourceEnumerationOptions"/>. The analysis toggles
/// <see cref="CheckOptions.IgnoreTestCode"/> and <see cref="CheckOptions.IgnoreGeneratedCode"/> do
/// not trigger a second extraction: every file is always compiled, so a production file's reference
/// to a type declared in a test or generated file still binds, and the toggles are applied to the
/// full graph afterwards by dropping every edge that starts or ends in an excluded file. Each
/// filtered graph is memoised too. The keys are built by single functions so a new input cannot
/// silently be left out of them.
/// </para>
/// <para>
/// Two escape hatches exist. A call that passes <see cref="CheckOptions.ClearCache"/> set to
/// <see langword="true"/> bypasses the cache: the graph is rebuilt from source and the fresh result
/// replaces the entry (and drops the filtered graphs derived from the old one), so the next call with
/// the same input reuses it. <see cref="Clear"/> empties the whole cache — the global "clear graph
/// cache" — for a consumer that knows the sources changed out of band.
/// </para>
/// <para>
/// The cache is global to the process and thread-safe: <see cref="Get"/> and <see cref="Clear"/> may
/// be called concurrently. Concurrent first calls for the same input run the pipeline once; the other
/// callers wait for its result rather than building their own copy. A pipeline that fails (a
/// <see cref="TechnicalError"/>) is never cached, so a project that becomes readable later is not
/// blocked by an earlier failure.
/// </para>
/// <para>
/// The <see cref="Graph"/> returned is the same immutable instance on every hit, so callers may hold
/// it and compare by reference.
/// </para>
/// </remarks>
public static class GraphCache
{
    private static readonly ConcurrentDictionary<GraphCacheKey, Lazy<Graph>> _cache = new();
    private static readonly ConcurrentDictionary<FilteredKey, Lazy<Graph>> _filtered = new();
    private static long _builds;

    /// <summary>
    /// How many times the extraction pipeline has run in this process. Internal: a test reads it to
    /// prove that concurrent first calls build a graph once.
    /// </summary>
    internal static long Builds => Interlocked.Read(ref _builds);

    /// <summary>
    /// Returns the project's dependency graph, extracting it if it is not cached. Identical inputs
    /// return the same immutable <see cref="Graph"/> instance while its cache entry is valid.
    /// </summary>
    /// <param name="location">The project to analyse, as produced by <see cref="ProjectLocator.Locate()"/>. Must not be <see langword="null"/>.</param>
    /// <param name="enumerationOptions">The enumeration exclusions; <see langword="null"/> means <see cref="SourceEnumerationOptions.DefaultExcludedDirectories"/>.</param>
    /// <param name="checkOptions">The analysis toggles and the cache bypass; <see langword="null"/> means the defaults in <see cref="CheckOptions"/>.</param>
    /// <returns>The project's graph, without the test or generated files the toggles exclude.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="TechnicalError">The project cannot be enumerated or read.</exception>
    public static Graph Get(
        ProjectLocation location,
        SourceEnumerationOptions? enumerationOptions = null,
        CheckOptions? checkOptions = null)
    {
        ArgumentNullException.ThrowIfNull(location);

        GraphCacheKey key = BuildKey(location, enumerationOptions);
        Graph full;
        if (checkOptions?.ClearCache == true)
        {
            full = Build(location, enumerationOptions);
            _cache[key] = new Lazy<Graph>(full);
            foreach (FilteredKey stale in _filtered.Keys.Where(filtered => filtered.Source == key))
            {
                _filtered.TryRemove(stale, out _);
            }
        }
        else
        {
            full = Resolve(_cache, key, () => Build(location, enumerationOptions));
        }

        bool ignoreTestCode = checkOptions?.IgnoreTestCode ?? false;
        bool ignoreGeneratedCode = checkOptions?.IgnoreGeneratedCode ?? false;
        if (!ignoreTestCode && !ignoreGeneratedCode)
        {
            return full;
        }

        return Resolve(
            _filtered,
            new FilteredKey(key, full, ignoreTestCode, ignoreGeneratedCode),
            () => Filter(full, ignoreTestCode, ignoreGeneratedCode));
    }

    /// <summary>
    /// Empties the graph cache so the next <see cref="Get"/> rebuilds every graph from source. The
    /// global escape hatch for a consumer that knows the project's sources changed out of band.
    /// </summary>
    public static void Clear()
    {
        _cache.Clear();
        _filtered.Clear();
    }

    /// <summary>
    /// Returns the value cached under <paramref name="key"/>, running <paramref name="build"/> once
    /// when there is none — concurrent callers share that one run — and removing the entry again if
    /// the build fails, so a failure is never cached.
    /// </summary>
    private static Graph Resolve<TKey>(ConcurrentDictionary<TKey, Lazy<Graph>> cache, TKey key, Func<Graph> build)
        where TKey : notnull
    {
        Lazy<Graph> entry = cache.GetOrAdd(key, _ => new Lazy<Graph>(build, LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return entry.Value;
        }
        catch
        {
            cache.TryRemove(new KeyValuePair<TKey, Lazy<Graph>>(key, entry));
            throw;
        }
    }

    /// <summary>
    /// Folds every input that can change the extracted graph into a cache key. The one place the key
    /// is built, so a new input cannot be forgotten.
    /// </summary>
    private static GraphCacheKey BuildKey(ProjectLocation location, SourceEnumerationOptions? enumerationOptions) =>
        new(location, BuildExclusionsKey(enumerationOptions));

    /// <summary>
    /// The excluded directory names as a value: behaviour-equivalent bags (same names, any case and
    /// order) fold to the same string, because exclusion is matched case-insensitively.
    /// </summary>
    private static string BuildExclusionsKey(SourceEnumerationOptions? enumerationOptions)
    {
        string[] names = (enumerationOptions?.ExcludedDirectories
                ?? SourceEnumerationOptions.DefaultExcludedDirectories)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(static name => name.ToLowerInvariant())
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();

        return string.Join("\u0001", names);
    }

    private static Graph Build(ProjectLocation location, SourceEnumerationOptions? enumerationOptions)
    {
        Interlocked.Increment(ref _builds);
        return ImportExtractor.Extract(location, SourceEnumerator.Enumerate(location, enumerationOptions), enumerationOptions);
    }

    /// <summary>
    /// The graph without the files the toggles exclude: every edge that starts in an excluded file, or
    /// ends in one, is dropped, so an excluded file is neither a node nor a dependency target.
    /// </summary>
    private static Graph Filter(Graph full, bool ignoreTestCode, bool ignoreGeneratedCode) =>
        new(
            full.Edges.Where(edge =>
                !SourceFileFilter.IsExcluded(edge.Source, ignoreTestCode, ignoreGeneratedCode)
                && (edge.External || !SourceFileFilter.IsExcluded(edge.Target, ignoreTestCode, ignoreGeneratedCode))),
            full.Diagnostics);

    private sealed record GraphCacheKey(ProjectLocation Location, string ExcludedDirectories);

    /// <summary>
    /// A filtered graph's key: the full graph's key and instance (so a rebuilt full graph never
    /// reuses a filter of the old one) and the toggles.
    /// </summary>
    private sealed record FilteredKey(GraphCacheKey Source, Graph Full, bool IgnoreTestCode, bool IgnoreGeneratedCode)
    {
        public bool Equals(FilteredKey? other) =>
            other is not null
            && Source == other.Source
            && ReferenceEquals(Full, other.Full)
            && IgnoreTestCode == other.IgnoreTestCode
            && IgnoreGeneratedCode == other.IgnoreGeneratedCode;

        public override int GetHashCode() =>
            HashCode.Combine(Source, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Full), IgnoreTestCode, IgnoreGeneratedCode);
    }
}
