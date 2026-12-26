namespace ArchUnitSharp.Extraction;

using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

/// <summary>
/// The per-line ignore convention: a <c>// archunit: ignore</c> comment that excludes the
/// dependencies of the line it marks from the dependency graph. ArchUnitPython's
/// <c># archunit: ignore</c> rendered in the C# comment idiom.
/// </summary>
/// <remarks>
/// <para>
/// An ignore comment marks exactly one line. It can trail code on that line —
/// <c>var repository = new Infrastructure.OrderRepository(); // archunit: ignore</c> — or stand alone
/// on the line immediately above it. Every reference on a marked line is left out of the graph.
/// </para>
/// <para>
/// A marked <c>using</c> directive excludes what the directive imports: the file's references to the
/// types of the namespace it names (or to the type a <c>using static</c> or alias names). A marked
/// <c>global using</c> directive does the same for every file of its project. The directive itself
/// is never a dependency; only the references it makes resolvable are.
/// </para>
/// <para>
/// The comment may be scoped to named namespaces: listing names after <c>ignore</c> —
/// <c>// archunit: ignore MyApp.Models</c> — restricts it to references whose namespace or full type
/// name is one of the listed names or lies beneath one (equal to a listed name, or starting with
/// <c>listed.</c>); for a directive, the name it is matched against is the name the directive
/// imports. A scoped comment that names none of them is inert. Both the <c>archunit:</c> and
/// <c>archunit-</c> spellings are recognised; every other comment — including doc comments
/// (<c>///</c>) and block comments — is not an ignore comment.
/// </para>
/// <para>
/// This type is stateless and safe for concurrent use. It reads only syntax trivia; nothing in it
/// touches the filesystem.
/// </para>
/// </remarks>
internal static class IgnoreDirectiveReader
{
    private static readonly Regex DirectivePattern = new(
        @"\A//\s*archunit(?::|-)\s*ignore(?<modules>(?:\s+[\w.]+)*)\s*\z",
        RegexOptions.Compiled);

    /// <summary>
    /// Whether <paramref name="directive"/> carries an applicable ignore comment: a matching comment
    /// trailing the directive on its last line, or standing alone on the line immediately above it,
    /// that is unscoped or names the directive's imported name or one of its ancestors.
    /// </summary>
    /// <param name="directive">The using directive to inspect. Must not be <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the directive is marked to be ignored.</returns>
    public static bool ShouldIgnore(UsingDirectiveSyntax directive)
    {
        string name = NameOf(directive);
        FileLinePositionSpan span = directive.GetLocation().GetLineSpan();

        return HasApplicableComment(directive.GetTrailingTrivia(), span.EndLinePosition.Line, name)
            || HasApplicableComment(directive.GetLeadingTrivia(), span.StartLinePosition.Line - 1, name);
    }

    /// <summary>
    /// The name a directive imports, as written, without a <c>global::</c> prefix or type arguments:
    /// <c>MyApp.Models</c> for <c>using global::MyApp.Models;</c>, <c>MyApp.Text</c> for
    /// <c>using static MyApp.Text&lt;int&gt;;</c>. A C# 12 alias of a tuple, array or keyword type
    /// (<c>using Point = (int X, int Y);</c>) has no name and imports nothing nameable, so it yields
    /// the type's text.
    /// </summary>
    /// <param name="directive">The directive. Must not be <see langword="null"/>.</param>
    /// <returns>The imported name.</returns>
    public static string NameOf(UsingDirectiveSyntax directive)
    {
        string written = directive.Name?.ToString() ?? directive.NamespaceOrType.ToString();
        return Clean(written);
    }

    /// <summary>
    /// Reads every ignore comment of <paramref name="tree"/> into an <see cref="IgnoreMap"/>: the
    /// lines they mark, and the names the file's marked using directives import.
    /// </summary>
    /// <param name="tree">The parsed file. Must not be <see langword="null"/>.</param>
    /// <returns>The file's ignore map; <see cref="IgnoreMap.Empty"/> when it has no ignore comment.</returns>
    public static IgnoreMap Read(SyntaxTree tree)
    {
        SyntaxNode root = tree.GetRoot();
        Dictionary<int, List<string[]>>? lines = null;

        foreach (SyntaxTrivia trivia in root.DescendantTrivia())
        {
            if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
            {
                continue;
            }

            string[]? modules = MatchModules(trivia.ToString());
            if (modules is null)
            {
                continue;
            }

            int line = trivia.GetLocation().GetLineSpan().StartLinePosition.Line;
            int marked = trivia.Token.TrailingTrivia.Contains(trivia) ? line : line + 1;
            lines ??= new Dictionary<int, List<string[]>>();
            if (!lines.TryGetValue(marked, out List<string[]>? entries))
            {
                entries = new List<string[]>();
                lines[marked] = entries;
            }

            entries.Add(modules);
        }

        if (lines is null)
        {
            return IgnoreMap.Empty;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var globalNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (UsingDirectiveSyntax directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            if (!ShouldIgnore(directive))
            {
                continue;
            }

            string name = NameOf(directive);
            names.Add(name);
            if (directive.GlobalKeyword.RawKind != 0)
            {
                globalNames.Add(name);
            }
        }

        return new IgnoreMap(lines, names, globalNames);
    }

    /// <summary>Whether <paramref name="name"/> is <paramref name="module"/> or lies beneath it.</summary>
    internal static bool IsWithin(string name, string module) =>
        name == module || name.StartsWith(module + ".", StringComparison.Ordinal);

    private static string Clean(string written)
    {
        string name = written.StartsWith("global::", StringComparison.Ordinal) ? written["global::".Length..] : written;
        int generic = name.IndexOf('<', StringComparison.Ordinal);
        return (generic >= 0 ? name[..generic] : name).Replace(" ", string.Empty, StringComparison.Ordinal);
    }

    private static bool HasApplicableComment(SyntaxTriviaList trivia, int commentLine, string name)
    {
        foreach (SyntaxTrivia entry in trivia)
        {
            if (!entry.IsKind(SyntaxKind.SingleLineCommentTrivia)
                || entry.GetLocation().GetLineSpan().StartLinePosition.Line != commentLine)
            {
                continue;
            }

            string[]? modules = MatchModules(entry.ToString());
            if (modules is null)
            {
                continue;
            }

            if (modules.Length == 0 || modules.Any(module => IsWithin(name, module)))
            {
                return true;
            }
        }

        return false;
    }

    private static string[]? MatchModules(string commentText)
    {
        Match match = DirectivePattern.Match(commentText);
        if (!match.Success)
        {
            return null;
        }

        string modules = match.Groups["modules"].Value.Trim();
        return modules.Length == 0
            ? Array.Empty<string>()
            : modules.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }
}

/// <summary>
/// The ignore comments of one file: which lines are marked (and for which names), and which names
/// the file's marked using directives import. Produced by <see cref="IgnoreDirectiveReader.Read"/>.
/// </summary>
/// <remarks>
/// <para>
/// This type is immutable after construction and safe for concurrent use.
/// </para>
/// </remarks>
internal sealed class IgnoreMap
{
    private readonly IReadOnlyDictionary<int, List<string[]>> _lines;
    private readonly IReadOnlySet<string> _names;

    /// <summary>The map of a file without any ignore comment.</summary>
    public static readonly IgnoreMap Empty = new(
        new Dictionary<int, List<string[]>>(),
        new HashSet<string>(),
        new HashSet<string>());

    /// <summary>Creates a map from marked lines, file-wide ignored names and project-wide ignored names.</summary>
    /// <param name="lines">The 0-based marked lines and the module lists of their comments (an empty list means every name).</param>
    /// <param name="names">The names the file's marked using directives import.</param>
    /// <param name="globalNames">The names the file's marked <c>global using</c> directives import.</param>
    public IgnoreMap(IReadOnlyDictionary<int, List<string[]>> lines, IReadOnlySet<string> names, IReadOnlySet<string> globalNames)
    {
        _lines = lines;
        _names = names;
        GlobalNames = globalNames;
    }

    /// <summary>The names the file's marked <c>global using</c> directives import, which apply to the whole project.</summary>
    public IReadOnlySet<string> GlobalNames { get; }

    /// <summary>Whether the file has no ignore comment at all.</summary>
    public bool IsEmpty => _lines.Count == 0;

    /// <summary>
    /// Whether a reference on the 0-based <paramref name="line"/> to a symbol in namespace
    /// <paramref name="namespaceName"/> with full name <paramref name="fullName"/> is ignored: the
    /// line is marked for every name or for a name the reference lies within, or a marked using
    /// directive of this file (or a marked global using of its project) imports exactly that
    /// namespace or type.
    /// </summary>
    /// <param name="line">The 0-based line of the reference.</param>
    /// <param name="namespaceName">The namespace of the referenced type (for a member, of its type).</param>
    /// <param name="fullName">The referenced type's full name, without type arguments.</param>
    /// <param name="projectNames">The names the project's marked global usings import, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the reference is left out of the graph.</returns>
    public bool Ignores(int line, string namespaceName, string fullName, IReadOnlySet<string>? projectNames)
    {
        if (_names.Contains(namespaceName) || _names.Contains(fullName)
            || (projectNames is not null && (projectNames.Contains(namespaceName) || projectNames.Contains(fullName))))
        {
            return true;
        }

        if (!_lines.TryGetValue(line, out List<string[]>? entries))
        {
            return false;
        }

        foreach (string[] modules in entries)
        {
            if (modules.Length == 0
                || modules.Any(module => IgnoreDirectiveReader.IsWithin(namespaceName, module) || IgnoreDirectiveReader.IsWithin(fullName, module)))
            {
                return true;
            }
        }

        return false;
    }
}
