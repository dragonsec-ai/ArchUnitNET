namespace ArchUnitSharp.Extraction;

using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using ArchUnitSharp.Common.Extraction;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

/// <summary>
/// Binds every file's references with the C# compiler and turns them into dependency edges: an edge
/// runs from the file that uses a type or member to the file(s) that declare it, or to the external
/// namespace of a type the project gets from a framework or package.
/// </summary>
/// <remarks>
/// <para>
/// Each project is one <see cref="CSharpCompilation"/>, built the way the SDK would build it: its own
/// files, the global usings its SDK and <c>&lt;Using&gt;</c> items add, its preprocessor symbols, the
/// reference assemblies of its target framework and shared frameworks, the package assemblies its
/// last restore recorded, and the compilations of the projects it references (transitively). A file
/// belongs to the project in the nearest folder above it, plus any project that includes it
/// explicitly; files under no project are bound together against every project and the running
/// .NET's framework.
/// </para>
/// <para>
/// A reference is a bound type name (in a declaration, a cast, <c>typeof</c>, <c>is</c>, a generic
/// argument, an attribute, a fully qualified name, an inferred <c>var</c>), a member access (method,
/// property, field, event, indexer, constructor, extension method, user-defined operator) — charged to
/// the file that declares the member — or an implicit <c>new()</c>. The type arguments of a use count
/// too, also when the compiler infers them: <c>items.Select(i =&gt; i.Item)</c> depends on the type of
/// <c>i</c> just as <c>foreach (var i in items)</c> does. Namespaces, locals, parameters,
/// type parameters and <c>using</c> directives are not references: an unused <c>using</c> creates no
/// edge. A name the compiler cannot bind (a missing package, generated code that does not exist on
/// disk) creates no edge rather than a guessed one. When the compiler reports several candidates that
/// all belong to one type (an inaccessible member, a failed overload resolution, a method group), that
/// type's members are used; genuinely ambiguous names are skipped.
/// </para>
/// <para>
/// Files are bound in parallel. The output is deterministic: edges are unique and sorted. This type is
/// stateless and safe for concurrent use.
/// </para>
/// </remarks>
internal static class SemanticResolver
{
    private const string GlobalUsingsFolder = "<global-usings>/";

    /// <summary>
    /// Binds <paramref name="files"/> (with contents <paramref name="codes"/>) against
    /// <paramref name="projects"/> and returns one edge per distinct dependency. Self-edges are not
    /// included; <see cref="ImportEdgeNormaliser"/> adds them.
    /// </summary>
    /// <param name="files">The files to bind.</param>
    /// <param name="codes">The files' contents, parallel to <paramref name="files"/>.</param>
    /// <param name="projects">The evaluated projects the files belong to; empty binds every file as a loose file.</param>
    /// <param name="diagnostics">Receives a sentence per way the binding is less complete than the code.</param>
    /// <returns>The edges, sorted by source, then target.</returns>
    public static IReadOnlyList<Edge> Resolve(
        IReadOnlyList<SourceFile> files,
        IReadOnlyList<string> codes,
        IReadOnlyList<MsBuildProject> projects,
        ICollection<string> diagnostics)
    {
        var identifiers = new HashSet<string>(files.Select(static file => file.Identifier), StringComparer.Ordinal);
        List<MsBuildProject>[] owners = AssignOwners(files, projects, out bool[] removed);
        IReadOnlyList<MsBuildProject> order = TopologicalOrder(projects);
        var texts = new SourceText?[files.Count];
        SourceText TextOf(int index) => texts[index] ??= SourceText.From(codes[index]);

        var units = new List<Unit>();
        var compilations = new Dictionary<MsBuildProject, CSharpCompilation>();
        var closures = new Dictionary<MsBuildProject, List<MsBuildProject>>();
        var byFile = projects.ToDictionary(static project => project.ProjectFile, PathComparer.Instance);
        var localDiagnostics = new List<string>();

        foreach (MsBuildProject project in order)
        {
            var closure = new List<MsBuildProject>();
            foreach (string reference in project.ProjectReferences)
            {
                if (!byFile.TryGetValue(reference, out MsBuildProject? referenced) || !closures.TryGetValue(referenced, out List<MsBuildProject>? inherited))
                {
                    continue;
                }

                foreach (MsBuildProject transitive in inherited.Prepend(referenced))
                {
                    if (!closure.Contains(transitive))
                    {
                        closure.Add(transitive);
                    }
                }
            }

            closures[project] = closure;

            int[] owned = Enumerable.Range(0, files.Count).Where(index => owners[index].Contains(project)).ToArray();
            CSharpParseOptions parseOptions = ParseOptions(project.PreprocessorSymbols);
            SyntaxTree[] trees = Parse(owned, files, TextOf, parseOptions);

            var allTrees = new List<SyntaxTree>(trees);
            if (project.Usings.Count > 0)
            {
                allTrees.Add(CSharpSyntaxTree.ParseText(
                    GlobalUsingsSource(project.Usings),
                    parseOptions,
                    path: GlobalUsingsFolder + project.AssemblyName + ".cs"));
            }

            var references = new List<MetadataReference>(FrameworkAndPackageReferences(project, localDiagnostics));
            references.AddRange(closure.Where(compilations.ContainsKey).Select(referenced => compilations[referenced].ToMetadataReference()));

            CSharpCompilation compilation = CSharpCompilation.Create(
                project.AssemblyName,
                allTrees,
                references,
                CompilationOptions());
            compilations[project] = compilation;
            units.Add(new Unit(compilation, trees, owned));
        }

        int[] loose = Enumerable.Range(0, files.Count).Where(index => owners[index].Count == 0 && !removed[index]).ToArray();
        if (loose.Length > 0)
        {
            TargetFramework current = TargetFramework.Current;
            var symbols = new List<string> { "TRACE", MsBuildEvaluator.Configuration.ToUpperInvariant() };
            symbols.AddRange(current.PreprocessorSymbols());
            SyntaxTree[] trees = Parse(loose, files, TextOf, ParseOptions(symbols));

            var paths = new List<string>();
            foreach (string framework in new[] { "Microsoft.NETCore.App", "Microsoft.AspNetCore.App" })
            {
                paths.AddRange(ReferenceAssemblies.ForFramework(framework, current, Array.Empty<string>(), out _));
            }

            var references = new List<MetadataReference>(ReferenceAssemblies.Load(paths));
            references.AddRange(order.Select(project => compilations[project].ToMetadataReference()));
            CSharpCompilation compilation = CSharpCompilation.Create(
                "ArchUnitSharp.LooseFiles",
                trees,
                references,
                CompilationOptions());
            units.Add(new Unit(compilation, trees, loose));
        }

        IReadOnlyList<Edge> edges = Bind(units, files, identifiers, localDiagnostics);
        foreach (string diagnostic in localDiagnostics.Distinct(StringComparer.Ordinal))
        {
            diagnostics.Add(diagnostic);
        }

        return edges;
    }

    private static IReadOnlyList<Edge> Bind(
        IReadOnlyList<Unit> units,
        IReadOnlyList<SourceFile> files,
        IReadOnlySet<string> identifiers,
        List<string> diagnostics)
    {
        var work = new List<(Unit Unit, int Slot)>();
        foreach (Unit unit in units)
        {
            for (int slot = 0; slot < unit.Trees.Length; slot++)
            {
                work.Add((unit, slot));
            }
        }

        var ignoreMaps = new IgnoreMap[work.Count];
        Parallel.For(0, work.Count, index =>
        {
            (Unit unit, int slot) = work[index];
            ignoreMaps[index] = IgnoreDirectiveReader.Read(unit.Trees[slot]);
        });

        var projectNames = new Dictionary<Unit, HashSet<string>>();
        for (int index = 0; index < work.Count; index++)
        {
            if (ignoreMaps[index].GlobalNames.Count == 0)
            {
                continue;
            }

            Unit unit = work[index].Unit;
            if (!projectNames.TryGetValue(unit, out HashSet<string>? names))
            {
                names = new HashSet<string>(StringComparer.Ordinal);
                projectNames[unit] = names;
            }

            names.UnionWith(ignoreMaps[index].GlobalNames);
        }

        var targets = new ConcurrentDictionary<ISymbol, Target?>(SymbolEqualityComparer.Default);
        var results = new HashSet<(string Source, string Target, bool External)>[work.Count];
        var failures = new ConcurrentBag<string>();

        Parallel.For(0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, index =>
        {
            (Unit unit, int slot) = work[index];
            SyntaxTree tree = unit.Trees[slot];
            string source = files[unit.FileIndices[slot]].Identifier;
            IgnoreMap ignores = ignoreMaps[index];
            IReadOnlySet<string>? names = projectNames.GetValueOrDefault(unit);
            bool checkIgnores = !ignores.IsEmpty || names is not null;
            var found = new HashSet<(string Source, string Target, bool External)>();

            try
            {
                SemanticModel model = unit.Compilation.GetSemanticModel(tree);
                var walker = new ReferenceWalker(model, (symbol, node) =>
                {
                    foreach (ISymbol normalised in Normalise(symbol))
                    {
                        Target? target = targets.GetOrAdd(normalised, static (key, ids) => TargetOf(key, ids), identifiers);
                        if (target is null)
                        {
                            continue;
                        }

                        if (checkIgnores
                            && ignores.Ignores(node.GetLocation().GetLineSpan().StartLinePosition.Line, target.Namespace, target.FullName, names))
                        {
                            continue;
                        }

                        if (target.External is { } external)
                        {
                            found.Add((source, external, true));
                            continue;
                        }

                        foreach (string file in target.Files)
                        {
                            if (file != source)
                            {
                                found.Add((source, file, false));
                            }
                        }
                    }
                });
                walker.Visit(tree.GetRoot());
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NullReferenceException or IndexOutOfRangeException or InvalidCastException)
            {
                failures.Add($"The file '{source}' could not be bound completely ({exception.GetType().Name}: {exception.Message}); some of its dependencies may be missing.");
            }

            results[index] = found;
        });

        diagnostics.AddRange(failures.OrderBy(static failure => failure, StringComparer.Ordinal));

        var merged = new HashSet<(string Source, string Target, bool External)>();
        foreach (HashSet<(string Source, string Target, bool External)> found in results)
        {
            merged.UnionWith(found);
        }

        return merged
            .Select(static edge => new Edge(edge.Source, edge.Target, edge.External, ImportKind.Reference))
            .OrderBy(static edge => edge.Source, StringComparer.Ordinal)
            .ThenBy(static edge => edge.Target, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// The symbols a bound symbol stands for in the graph: the original definition of a type or
    /// member, the static method behind a reduced extension method, both halves of a partial method or
    /// property, the element type of an array or pointer, plus every type argument the use supplies,
    /// whether the code spells it out or the compiler infers it (a constructed type, a generic method's
    /// type arguments, the type arguments of the constructed type a member is used on). Symbols that are
    /// not dependencies (namespaces, locals, parameters, type parameters, lambdas, local functions,
    /// built-in operators, anonymous and error types) yield nothing.
    /// </summary>
    private static IEnumerable<ISymbol> Normalise(ISymbol symbol)
    {
        if (symbol.ContainingType is { IsAnonymousType: true })
        {
            return Array.Empty<ISymbol>();
        }

        switch (symbol)
        {
            case IAliasSymbol alias:
                return Normalise(alias.Target);
            case IArrayTypeSymbol array:
                return Normalise(array.ElementType);
            case IPointerTypeSymbol pointer:
                return Normalise(pointer.PointedAtType);
            case INamedTypeSymbol type:
                if (type.TypeKind == TypeKind.Error || type.IsAnonymousType)
                {
                    return Array.Empty<ISymbol>();
                }

                // A tuple's element types are its dependencies; ValueTuple itself is an implementation detail.
                return type.IsTupleType ? TypeArgumentsOf(type) : TypeArgumentsOf(type).Prepend(type.OriginalDefinition);
            case IMethodSymbol method:
                if (method.MethodKind is MethodKind.LocalFunction or MethodKind.AnonymousFunction or MethodKind.BuiltinOperator
                    or MethodKind.FunctionPointerSignature)
                {
                    return Array.Empty<ISymbol>();
                }

                IMethodSymbol definition = (method.ReducedFrom ?? method).OriginalDefinition;
                ISymbol[] parts = definition.PartialImplementationPart is { } implementation
                    ? new ISymbol[] { definition, implementation }
                    : definition.PartialDefinitionPart is { } declaration
                        ? new ISymbol[] { declaration, definition }
                        : new ISymbol[] { definition };

                // Inferred type arguments count like an inferred var: items.Select(i => i.Item) uses the type of i.
                IMethodSymbol constructed = method.ReducedFrom is null ? method : method.GetConstructedReducedFrom() ?? method;
                return parts.Concat(constructed.TypeArguments.SelectMany(Normalise)).Concat(TypeArgumentsOf(method.ContainingType));
            case IPropertySymbol property:
                IPropertySymbol propertyDefinition = property.OriginalDefinition;
                ISymbol[] propertyParts = propertyDefinition.PartialImplementationPart is { } propertyImplementation
                    ? new ISymbol[] { propertyDefinition, propertyImplementation }
                    : propertyDefinition.PartialDefinitionPart is { } propertyDeclaration
                        ? new ISymbol[] { propertyDeclaration, propertyDefinition }
                        : new ISymbol[] { propertyDefinition };
                return propertyParts.Concat(TypeArgumentsOf(property.ContainingType));
            case IFieldSymbol field:
                return field.ContainingType is { IsTupleType: true }
                    ? TypeArgumentsOf(field.ContainingType)
                    : TypeArgumentsOf(field.ContainingType).Prepend(field.OriginalDefinition);
            case IEventSymbol @event:
                return TypeArgumentsOf(@event.ContainingType).Prepend(@event.OriginalDefinition);
            default:
                return Array.Empty<ISymbol>();
        }
    }

    /// <summary>
    /// The normalised type arguments of a constructed type and of the constructed types it is nested
    /// in (<c>Dictionary&lt;K, V&gt;.ValueCollection</c> uses <c>K</c> and <c>V</c>). A type that is
    /// not constructed yields nothing: its arguments are its own type parameters.
    /// </summary>
    private static IEnumerable<ISymbol> TypeArgumentsOf(INamedTypeSymbol? type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            foreach (ITypeSymbol argument in current.TypeArguments)
            {
                foreach (ISymbol normalised in Normalise(argument))
                {
                    yield return normalised;
                }
            }
        }
    }

    /// <summary>
    /// Where a normalised symbol lives: the analysed files that declare it (for a member without a
    /// declaration of its own, such as an implicit constructor, the files that declare its type), or
    /// the namespace of the framework or package type it belongs to. <see langword="null"/> when it
    /// is neither, such as a symbol declared in a synthesized file.
    /// </summary>
    private static Target? TargetOf(ISymbol symbol, IReadOnlySet<string> identifiers)
    {
        INamedTypeSymbol? type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
        if (type is null)
        {
            return null;
        }

        INamedTypeSymbol outermost = type;
        var chain = new List<string> { type.Name };
        while (outermost.ContainingType is { } containing)
        {
            outermost = containing;
            chain.Insert(0, containing.Name);
        }

        string namespaceName = outermost.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : string.Empty;
        string fullName = namespaceName.Length == 0 ? string.Join('.', chain) : namespaceName + "." + string.Join('.', chain);

        string[] files = DeclaringFiles(symbol, identifiers);
        if (files.Length == 0 && !SymbolEqualityComparer.Default.Equals(symbol, type) && symbol.Locations.Any(static location => location.IsInSource))
        {
            files = DeclaringFiles(type, identifiers);
        }

        if (files.Length > 0)
        {
            return new Target(files, External: null, namespaceName, fullName);
        }

        if (symbol.Locations.Any(static location => location.IsInMetadata) || type.Locations.Any(static location => location.IsInMetadata))
        {
            return new Target(Array.Empty<string>(), namespaceName.Length > 0 ? namespaceName : outermost.Name, namespaceName, fullName);
        }

        return null;
    }

    private static string[] DeclaringFiles(ISymbol symbol, IReadOnlySet<string> identifiers) =>
        symbol.DeclaringSyntaxReferences
            .Select(static reference => reference.SyntaxTree.FilePath)
            .Where(identifiers.Contains)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static file => file, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// The projects that compile each file: the project in the nearest folder above it (when that
    /// project uses the SDK's default compile items and does not remove the file with
    /// <c>&lt;Compile Remove&gt;</c>), plus every project that includes it explicitly. A file its
    /// folder's project removes and no project includes is reported in <paramref name="removed"/>: it
    /// is not code of the build, so it is not bound at all.
    /// </summary>
    private static List<MsBuildProject>[] AssignOwners(IReadOnlyList<SourceFile> files, IReadOnlyList<MsBuildProject> projects, out bool[] removed)
    {
        removed = new bool[files.Count];
        var owners = new List<MsBuildProject>[files.Count];
        var removals = projects.ToDictionary(
            static project => project,
            static project => project.CompileRemoves.Select(static remove => remove.IndexOfAny(new[] { '*', '?' }) >= 0 ? GlobPattern(remove) : null).ToArray());
        var byDirectory = projects
            .Where(static project => project.EnableDefaultCompileItems)
            .GroupBy(static project => project.Directory, PathComparer.Instance)
            .ToDictionary(static group => group.Key, static group => group.ToList(), PathComparer.Instance);
        var byPath = new Dictionary<string, int>(PathComparer.Instance);

        for (int index = 0; index < files.Count; index++)
        {
            owners[index] = new List<MsBuildProject>();
            byPath[files[index].AbsolutePath] = index;
            string? directory = Path.GetDirectoryName(files[index].AbsolutePath);
            while (directory is not null)
            {
                if (byDirectory.TryGetValue(PathNormaliser.Normalise(directory), out List<MsBuildProject>? found))
                {
                    foreach (MsBuildProject project in found)
                    {
                        if (IsRemoved(project, removals[project], files[index].AbsolutePath))
                        {
                            removed[index] = true;
                        }
                        else
                        {
                            owners[index].Add(project);
                        }
                    }

                    break;
                }

                directory = Path.GetDirectoryName(directory);
            }
        }

        foreach (MsBuildProject project in projects)
        {
            foreach (string include in project.CompileIncludes)
            {
                if (byPath.TryGetValue(include, out int index) && !owners[index].Contains(project))
                {
                    owners[index].Add(project);
                }
            }

            foreach (string glob in project.CompileIncludeGlobs)
            {
                Regex pattern = GlobPattern(glob);
                for (int index = 0; index < files.Count; index++)
                {
                    if (pattern.IsMatch(files[index].AbsolutePath) && !owners[index].Contains(project))
                    {
                        owners[index].Add(project);
                    }
                }
            }
        }

        for (int index = 0; index < files.Count; index++)
        {
            removed[index] &= owners[index].Count == 0;
        }

        return owners;
    }

    private static bool IsRemoved(MsBuildProject project, Regex?[] patterns, string path)
    {
        for (int slot = 0; slot < patterns.Length; slot++)
        {
            if (patterns[slot] is { } pattern ? pattern.IsMatch(path) : PathComparer.Instance.Equals(project.CompileRemoves[slot], path))
            {
                return true;
            }
        }

        return false;
    }

    private static Regex GlobPattern(string glob)
    {
        var builder = new StringBuilder("\\A");
        for (int index = 0; index < glob.Length; index++)
        {
            char current = glob[index];
            if (current == '*' && index + 1 < glob.Length && glob[index + 1] == '*')
            {
                bool slash = index + 2 < glob.Length && glob[index + 2] == '/';
                builder.Append(slash ? "(?:.*/)?" : ".*");
                index += slash ? 2 : 1;
            }
            else if (current == '*')
            {
                builder.Append("[^/]*");
            }
            else if (current == '?')
            {
                builder.Append("[^/]");
            }
            else
            {
                builder.Append(Regex.Escape(current.ToString()));
            }
        }

        builder.Append("\\z");
        RegexOptions options = RegexOptions.CultureInvariant;
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            options |= RegexOptions.IgnoreCase;
        }

        return new Regex(builder.ToString(), options);
    }

    private static IReadOnlyList<MsBuildProject> TopologicalOrder(IReadOnlyList<MsBuildProject> projects)
    {
        var byFile = projects.ToDictionary(static project => project.ProjectFile, PathComparer.Instance);
        var order = new List<MsBuildProject>();
        var visited = new HashSet<MsBuildProject>();

        void Visit(MsBuildProject project)
        {
            if (!visited.Add(project))
            {
                return;
            }

            foreach (string reference in project.ProjectReferences)
            {
                if (byFile.TryGetValue(reference, out MsBuildProject? referenced))
                {
                    Visit(referenced);
                }
            }

            order.Add(project);
        }

        foreach (MsBuildProject project in projects.OrderBy(static project => project.ProjectFile, StringComparer.Ordinal))
        {
            Visit(project);
        }

        return order;
    }

    private static SyntaxTree[] Parse(int[] indices, IReadOnlyList<SourceFile> files, Func<int, SourceText> text, CSharpParseOptions options)
    {
        SourceText[] sources = indices.Select(text).ToArray();
        var trees = new SyntaxTree[indices.Length];
        Parallel.For(0, indices.Length, slot =>
        {
            trees[slot] = CSharpSyntaxTree.ParseText(sources[slot], options, path: files[indices[slot]].Identifier);
        });
        return trees;
    }

    private static CSharpParseOptions ParseOptions(IEnumerable<string> symbols) =>
        new CSharpParseOptions(LanguageVersion.Preview, DocumentationMode.None, SourceCodeKind.Regular, symbols.Distinct(StringComparer.Ordinal))
            .WithFeatures(new[] { new KeyValuePair<string, string>("run-nullable-analysis", "never") });

    private static CSharpCompilationOptions CompilationOptions() =>
        new(
            OutputKind.DynamicallyLinkedLibrary,
            allowUnsafe: true,
            nullableContextOptions: NullableContextOptions.Disable);

    private static string GlobalUsingsSource(IReadOnlyList<GlobalUsing> usings)
    {
        var builder = new StringBuilder();
        foreach (GlobalUsing entry in usings)
        {
            string name = entry.Name.StartsWith("global::", StringComparison.Ordinal) ? entry.Name : "global::" + entry.Name;
            builder.Append("global using ");
            if (entry.IsStatic)
            {
                builder.Append("static ");
            }

            if (entry.Alias is { } alias)
            {
                builder.Append(alias).Append(" = ");
            }

            builder.Append(name).Append(";\n");
        }

        return builder.ToString();
    }

    private static IEnumerable<MetadataReference> FrameworkAndPackageReferences(MsBuildProject project, List<string> diagnostics)
    {
        TargetFramework framework = project.TargetFramework ?? TargetFramework.Current;
        PackageAssets? assets = null;
        if (File.Exists(project.AssetsFile))
        {
            assets = PackageAssets.Read(project.AssetsFile, framework, out string? error);
            if (assets is null)
            {
                diagnostics.Add($"The restore output '{project.AssetsFile}' could not be read ({error}); package types of '{project.ProjectFile}' are not resolved.");
            }
            else if (assets.MissingAssemblies > 0)
            {
                diagnostics.Add($"{assets.MissingAssemblies} package assemblies listed in '{project.AssetsFile}' are missing from the NuGet cache; run 'dotnet restore' so references to their types are seen.");
            }
        }
        else if (project.HasPackageReferences)
        {
            diagnostics.Add($"The project '{project.ProjectFile}' references NuGet packages but has not been restored ('{project.AssetsFile}' is missing), so references to package types are not in the graph; run 'dotnet restore' before the architecture tests.");
        }

        IReadOnlyList<string> packageFolders = assets?.PackageFolders ?? Array.Empty<string>();
        var frameworks = new List<string>();
        var paths = new List<string>();
        switch (framework.Identifier)
        {
            case TargetFramework.NetCoreApp:
                frameworks.Add("Microsoft.NETCore.App");
                break;
            case TargetFramework.NetStandard when framework.Version >= new Version(2, 1):
                frameworks.Add("NETStandard.Library");
                break;
            case TargetFramework.NetStandard or TargetFramework.NetFramework
                when assets is null || !assets.CompileAssemblies.Any(IsFrameworkReferencePackage):
                // No restored reference assemblies for the old framework: bind against the running
                // .NET, which carries (nearly) every type those frameworks have.
                paths.AddRange(ReferenceAssemblies.ForFramework("Microsoft.NETCore.App", TargetFramework.Current, packageFolders, out _));
                if (framework.Identifier == TargetFramework.NetFramework)
                {
                    diagnostics.Add($"The .NET Framework reference assemblies for {framework.Moniker} were not found (restore '{project.ProjectFile}'); it is bound against .NET {Environment.Version.Major} instead, so .NET Framework-only types are not resolved.");
                }

                break;
        }

        frameworks.AddRange(project.FrameworkReferences);
        if (assets is not null)
        {
            frameworks.AddRange(assets.FrameworkReferences);
        }

        foreach (string name in frameworks.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (framework.Identifier != TargetFramework.NetCoreApp && !name.Equals("NETStandard.Library", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            paths.AddRange(ReferenceAssemblies.ForFramework(name, framework, packageFolders, out string? diagnostic));
            if (diagnostic is not null)
            {
                diagnostics.Add(diagnostic);
            }
        }

        if (assets is not null)
        {
            paths.AddRange(assets.CompileAssemblies);
        }

        paths.AddRange(project.AssemblyReferences);
        return ReferenceAssemblies.Load(paths);
    }

    private static bool IsFrameworkReferencePackage(string path)
    {
        string normalised = PathNormaliser.Normalise(path);
        return normalised.Contains("/build/netstandard2.0/ref/", StringComparison.OrdinalIgnoreCase)
            || normalised.Contains("/build/.NETFramework/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One compilation and the analysed files it binds, with their indices in the file list.</summary>
    private sealed record Unit(CSharpCompilation Compilation, SyntaxTree[] Trees, int[] FileIndices);

    /// <summary>
    /// Where a symbol lives: the analysed files declaring it, or the external module (the namespace of
    /// a framework or package type); plus its namespace and full type name for ignore comments.
    /// </summary>
    private sealed record Target(string[] Files, string? External, string Namespace, string FullName);

    /// <summary>
    /// Walks one syntax tree and reports every symbol a reference binds to. Using directives,
    /// extern aliases and namespace declaration names are skipped: they name namespaces, which are
    /// not dependencies.
    /// </summary>
    private sealed class ReferenceWalker : CSharpSyntaxWalker
    {
        private readonly SemanticModel _model;
        private readonly Action<ISymbol, SyntaxNode> _sink;

        public ReferenceWalker(SemanticModel model, Action<ISymbol, SyntaxNode> sink)
            : base(SyntaxWalkerDepth.Node)
        {
            _model = model;
            _sink = sink;
        }

        public override void VisitUsingDirective(UsingDirectiveSyntax node)
        {
        }

        public override void VisitExternAliasDirective(ExternAliasDirectiveSyntax node)
        {
        }

        public override void VisitNamespaceDeclaration(NamespaceDeclarationSyntax node)
        {
            foreach (MemberDeclarationSyntax member in node.Members)
            {
                Visit(member);
            }
        }

        public override void VisitFileScopedNamespaceDeclaration(FileScopedNamespaceDeclarationSyntax node)
        {
            foreach (MemberDeclarationSyntax member in node.Members)
            {
                Visit(member);
            }
        }

        public override void VisitIdentifierName(IdentifierNameSyntax node) => Bind(node);

        public override void VisitGenericName(GenericNameSyntax node)
        {
            Bind(node);
            base.VisitGenericName(node);
        }

        public override void VisitImplicitObjectCreationExpression(ImplicitObjectCreationExpressionSyntax node)
        {
            Bind(node);
            base.VisitImplicitObjectCreationExpression(node);
        }

        public override void VisitConstructorInitializer(ConstructorInitializerSyntax node)
        {
            Bind(node);
            base.VisitConstructorInitializer(node);
        }

        public override void VisitPrimaryConstructorBaseType(PrimaryConstructorBaseTypeSyntax node)
        {
            Bind(node);
            base.VisitPrimaryConstructorBaseType(node);
        }

        public override void VisitElementAccessExpression(ElementAccessExpressionSyntax node)
        {
            Bind(node);
            base.VisitElementAccessExpression(node);
        }

        public override void VisitBinaryExpression(BinaryExpressionSyntax node)
        {
            BindOperator(node);
            base.VisitBinaryExpression(node);
        }

        public override void VisitPrefixUnaryExpression(PrefixUnaryExpressionSyntax node)
        {
            BindOperator(node);
            base.VisitPrefixUnaryExpression(node);
        }

        public override void VisitPostfixUnaryExpression(PostfixUnaryExpressionSyntax node)
        {
            BindOperator(node);
            base.VisitPostfixUnaryExpression(node);
        }

        public override void VisitAssignmentExpression(AssignmentExpressionSyntax node)
        {
            if (!node.IsKind(SyntaxKind.SimpleAssignmentExpression))
            {
                BindOperator(node);
            }

            base.VisitAssignmentExpression(node);
        }

        private void BindOperator(ExpressionSyntax node)
        {
            if (_model.GetSymbolInfo(node).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator } method)
            {
                _sink(method, node);
            }
        }

        private void Bind(SyntaxNode node)
        {
            SymbolInfo info = _model.GetSymbolInfo(node);
            if (info.Symbol is { } symbol)
            {
                _sink(symbol, node);
                return;
            }

            if (info.CandidateSymbols.IsDefaultOrEmpty
                || info.CandidateReason is CandidateReason.Ambiguous or CandidateReason.LateBound or CandidateReason.None)
            {
                return;
            }

            ISymbol? owner = null;
            foreach (ISymbol candidate in info.CandidateSymbols)
            {
                ISymbol? candidateOwner = OwnerOf(candidate);
                if (candidateOwner is null || (owner is not null && !SymbolEqualityComparer.Default.Equals(owner, candidateOwner)))
                {
                    return;
                }

                owner = candidateOwner;
            }

            foreach (ISymbol candidate in info.CandidateSymbols)
            {
                _sink(candidate, node);
            }
        }

        private static ISymbol? OwnerOf(ISymbol symbol) => symbol switch
        {
            INamedTypeSymbol type => type.OriginalDefinition,
            IMethodSymbol { ReducedFrom: { } reduced } => reduced.ContainingType?.OriginalDefinition,
            _ => symbol.ContainingType?.OriginalDefinition,
        };
    }
}
