namespace ArchUnitSharp.Common.Extraction;

/// <summary>
/// The kind of a C# dependency that an <see cref="Edge"/> records. Flag values so that parallel edges
/// between the same two files can be merged with their import kinds unioned, and so that filters
/// can test membership with <see cref="Enum.HasFlag"/>.
/// </summary>
/// <remarks>
/// <para>
/// The graph the library extracts records <see cref="Reference"/>: a dependency found by binding the
/// code's references with the compiler. The directive kinds (<see cref="Using"/> through
/// <see cref="ExternAlias"/>) describe <c>using</c> directives themselves; the directive listing of
/// <c>ImportParser.Parse</c> uses them, but a directive alone is not a dependency, so extracted edges do not
/// carry them.
/// </para>
/// </remarks>
[Flags]
public enum ImportKind
{
    /// <summary>No import kind. The zero value; never produced by parsing a real import.</summary>
    None = 0,

    /// <summary>A regular <c>using Namespace;</c> directive.</summary>
    Using = 1 << 0,

    /// <summary>A <c>using static Type;</c> directive.</summary>
    UsingStatic = 1 << 1,

    /// <summary>A <c>global using Namespace;</c> directive.</summary>
    GlobalUsing = 1 << 2,

    /// <summary>An aliased <c>using Alias = Namespace;</c> directive.</summary>
    AliasUsing = 1 << 3,

    /// <summary>An <c>extern alias Name;</c> directive.</summary>
    ExternAlias = 1 << 4,

    /// <summary>
    /// A reference the compiler bound in the code: a type, member, constructor, attribute, extension
    /// method or operator that a file uses, however the name was written (a <c>using</c>, a
    /// <c>global using</c>, an SDK implicit using, a fully qualified name, or the file's own
    /// namespace).
    /// </summary>
    Reference = 1 << 5,
}
