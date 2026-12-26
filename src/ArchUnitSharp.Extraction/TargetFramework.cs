namespace ArchUnitSharp.Extraction;

using System.Globalization;

/// <summary>
/// One parsed target framework moniker (<c>net10.0</c>, <c>netstandard2.0</c>, <c>net48</c>,
/// <c>net10.0-windows</c>): the framework family, its version and its optional platform, plus the
/// preprocessor symbols the .NET SDK defines for it.
/// </summary>
/// <remarks>
/// <para>
/// The symbols follow the SDK's own <c>GenerateTargetFrameworkDefineConstants</c> and
/// <c>GenerateNETCompatibleDefineConstants</c> targets: the versionless family symbol
/// (<c>NET</c>/<c>NETCOREAPP</c>, <c>NETSTANDARD</c>, <c>NETFRAMEWORK</c>), the versioned one
/// (<c>NET10_0</c>, <c>NETSTANDARD2_0</c>, <c>NET48</c>), and one <c>…_OR_GREATER</c> symbol per
/// earlier version of the family. This type is immutable and safe for concurrent use.
/// </para>
/// </remarks>
internal sealed record TargetFramework
{
    private static readonly string[] NetCoreAppLegacyVersions = { "1.0", "1.1", "2.0", "2.1", "2.2", "3.0", "3.1" };
    private static readonly string[] NetStandardVersions = { "1.0", "1.1", "1.2", "1.3", "1.4", "1.5", "1.6", "2.0", "2.1" };
    private static readonly string[] NetFrameworkVersions =
    {
        "2.0", "3.0", "3.5", "4.0", "4.5", "4.5.1", "4.5.2", "4.6", "4.6.1", "4.6.2", "4.7", "4.7.1", "4.7.2", "4.8", "4.8.1",
    };

    /// <summary>The <c>.NETCoreApp</c> family: .NET Core and .NET 5 and later.</summary>
    public const string NetCoreApp = ".NETCoreApp";

    /// <summary>The <c>.NETStandard</c> family.</summary>
    public const string NetStandard = ".NETStandard";

    /// <summary>The <c>.NETFramework</c> family.</summary>
    public const string NetFramework = ".NETFramework";

    private TargetFramework(string moniker, string identifier, Version version, string? platform)
    {
        Moniker = moniker;
        Identifier = identifier;
        Version = version;
        Platform = platform;
    }

    /// <summary>The moniker without its platform part, lower case: <c>net10.0</c>, <c>netstandard2.0</c>, <c>net48</c>.</summary>
    public string Moniker { get; }

    /// <summary>The framework family: <see cref="NetCoreApp"/>, <see cref="NetStandard"/> or <see cref="NetFramework"/>.</summary>
    public string Identifier { get; }

    /// <summary>The framework version, such as 10.0, 2.0 or 4.8.</summary>
    public Version Version { get; }

    /// <summary>The platform part of the moniker (<c>windows</c> in <c>net10.0-windows</c>), or <see langword="null"/>.</summary>
    public string? Platform { get; }

    /// <summary>
    /// Parses a target framework moniker, or returns <see langword="null"/> for one this type does
    /// not understand (a portable profile, a typo, an empty string).
    /// </summary>
    /// <param name="moniker">The moniker as written in the project file.</param>
    /// <returns>The parsed framework, or <see langword="null"/>.</returns>
    public static TargetFramework? Parse(string? moniker)
    {
        if (string.IsNullOrWhiteSpace(moniker))
        {
            return null;
        }

        string text = moniker.Trim().ToLowerInvariant();
        string? platform = null;
        int dash = text.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            platform = text[(dash + 1)..];
            text = text[..dash];
        }

        if (text.StartsWith("netstandard", StringComparison.Ordinal))
        {
            return TryVersion(text["netstandard".Length..], out Version? version)
                ? new TargetFramework(text, NetStandard, version, platform)
                : null;
        }

        if (text.StartsWith("netcoreapp", StringComparison.Ordinal))
        {
            return TryVersion(text["netcoreapp".Length..], out Version? version)
                ? new TargetFramework(text, NetCoreApp, version, platform)
                : null;
        }

        if (!text.StartsWith("net", StringComparison.Ordinal) || text.Length == 3)
        {
            return null;
        }

        string rest = text[3..];
        if (rest.Contains('.', StringComparison.Ordinal))
        {
            return TryVersion(rest, out Version? version) && version.Major >= 5
                ? new TargetFramework(text, NetCoreApp, version, platform)
                : null;
        }

        if (rest.All(char.IsAsciiDigit))
        {
            string dotted = string.Join('.', rest.Select(static digit => digit.ToString()));
            if (rest.Length == 1)
            {
                dotted += ".0";
            }

            return TryVersion(dotted, out Version? version)
                ? new TargetFramework(text, NetFramework, version, platform)
                : null;
        }

        return null;
    }

    /// <summary>
    /// The framework a binding run uses when a project targets several: the newest .NET (Core), then
    /// the newest .NET Standard, then the newest .NET Framework. The newest .NET offers the most API
    /// surface, so the most references bind. Returns <see langword="null"/> when none parses.
    /// </summary>
    /// <param name="monikers">The monikers a project declares.</param>
    /// <returns>The chosen framework, or <see langword="null"/>.</returns>
    public static TargetFramework? Choose(IEnumerable<string> monikers) =>
        monikers
            .Select(Parse)
            .OfType<TargetFramework>()
            .OrderBy(static framework => framework.Identifier switch
            {
                NetCoreApp => 0,
                NetStandard => 1,
                _ => 2,
            })
            .ThenByDescending(static framework => framework.Version)
            .FirstOrDefault();

    /// <summary>
    /// The framework of the running .NET, which binds loose source files that belong to no project.
    /// </summary>
    public static TargetFramework Current =>
        Parse($"net{Environment.Version.Major}.0") ?? throw new InvalidOperationException("The running runtime has no target framework moniker.");

    /// <summary>The preprocessor symbols the .NET SDK defines for this framework.</summary>
    /// <returns>The symbols, without the configuration symbols (<c>DEBUG</c>, <c>TRACE</c>).</returns>
    public IReadOnlyList<string> PreprocessorSymbols()
    {
        var symbols = new List<string>();
        switch (Identifier)
        {
            case NetCoreApp when Version.Major >= 5:
                symbols.Add("NET");
                symbols.Add("NETCOREAPP");
                symbols.Add($"NET{Version.Major}_{Version.Minor}");
                symbols.AddRange(NetCoreAppLegacyVersions.Select(static version => $"NETCOREAPP{Underscored(version)}_OR_GREATER"));
                for (int major = 5; major <= Version.Major; major++)
                {
                    symbols.Add($"NET{major}_0_OR_GREATER");
                }

                break;
            case NetCoreApp:
                symbols.Add("NETCOREAPP");
                symbols.Add($"NETCOREAPP{Version.Major}_{Version.Minor}");
                symbols.AddRange(OrGreater(NetCoreAppLegacyVersions, "NETCOREAPP", dotted: true));
                break;
            case NetStandard:
                symbols.Add("NETSTANDARD");
                symbols.Add($"NETSTANDARD{Version.Major}_{Version.Minor}");
                symbols.AddRange(OrGreater(NetStandardVersions, "NETSTANDARD", dotted: true));
                break;
            default:
                symbols.Add("NETFRAMEWORK");
                symbols.Add($"NET{Version.ToString().Replace(".", string.Empty, StringComparison.Ordinal)}");
                symbols.AddRange(OrGreater(NetFrameworkVersions, "NET", dotted: false));
                break;
        }

        if (Platform is { Length: > 0 } platform)
        {
            string name = new(platform.TakeWhile(char.IsAsciiLetter).ToArray());
            if (name.Length > 0)
            {
                symbols.Add(name.ToUpperInvariant());
            }
        }

        return symbols;
    }

    private IEnumerable<string> OrGreater(string[] versions, string prefix, bool dotted) =>
        versions
            .Where(version => Version.Parse(version) <= Version)
            .Select(version => dotted
                ? $"{prefix}{Underscored(version)}_OR_GREATER"
                : $"{prefix}{version.Replace(".", string.Empty, StringComparison.Ordinal)}_OR_GREATER");

    private static string Underscored(string version) => version.Replace('.', '_');

    private static bool TryVersion(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Version? version)
    {
        if (Version.TryParse(text, out Version? parsed))
        {
            version = new Version(parsed.Major, Math.Max(parsed.Minor, 0), Math.Max(parsed.Build, 0));
            if (version.Build == 0)
            {
                version = new Version(version.Major, version.Minor);
            }

            return true;
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int major))
        {
            version = new Version(major, 0);
            return true;
        }

        version = null;
        return false;
    }
}
