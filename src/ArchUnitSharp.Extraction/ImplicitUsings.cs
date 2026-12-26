namespace ArchUnitSharp.Extraction;

/// <summary>
/// The global usings the .NET SDK adds when a project sets <c>&lt;ImplicitUsings&gt;</c> to
/// <c>enable</c>, and the shared frameworks an SDK references implicitly. The lists are copied from
/// the SDK's own props files (<c>Microsoft.NET.Sdk.CSharp.props</c>, <c>Sdk.Server.props</c> of
/// <c>Microsoft.NET.Sdk.Web</c>, <c>Microsoft.NET.Sdk.Worker.props</c>, the BlazorWebAssembly
/// <c>Sdk.props</c> and the Windows Forms props of <c>Microsoft.NET.Sdk.WindowsDesktop</c>).
/// </summary>
/// <remarks>
/// <para>
/// A project-specific SDK this table does not know (<c>MSTest.Sdk</c>, <c>Aspire.AppHost.Sdk</c>, …)
/// gets the base list: those SDKs build on <c>Microsoft.NET.Sdk</c>. This type is stateless and safe
/// for concurrent use.
/// </para>
/// </remarks>
internal static class ImplicitUsings
{
    private static readonly string[] Web =
    {
        "System.Net.Http.Json",
        "Microsoft.AspNetCore.Builder",
        "Microsoft.AspNetCore.Hosting",
        "Microsoft.AspNetCore.Http",
        "Microsoft.AspNetCore.Routing",
        "Microsoft.Extensions.Configuration",
        "Microsoft.Extensions.DependencyInjection",
        "Microsoft.Extensions.Hosting",
        "Microsoft.Extensions.Logging",
    };

    private static readonly string[] Worker =
    {
        "Microsoft.Extensions.Configuration",
        "Microsoft.Extensions.DependencyInjection",
        "Microsoft.Extensions.Hosting",
        "Microsoft.Extensions.Logging",
    };

    private static readonly string[] BlazorWebAssembly =
    {
        "Microsoft.Extensions.Configuration",
        "Microsoft.Extensions.DependencyInjection",
        "Microsoft.Extensions.Logging",
    };

    /// <summary>
    /// The implicit global usings of a project with <c>ImplicitUsings</c> enabled.
    /// </summary>
    /// <param name="sdk">The project's SDK name, such as <c>Microsoft.NET.Sdk.Web</c>.</param>
    /// <param name="framework">The project's target framework; <c>System.Net.Http</c> is not implicit on .NET Framework.</param>
    /// <param name="useWindowsForms">Whether the project sets <c>UseWindowsForms</c>.</param>
    /// <returns>The namespaces, in the SDK's order.</returns>
    public static IReadOnlyList<string> For(string sdk, TargetFramework? framework, bool useWindowsForms)
    {
        var usings = new List<string> { "System", "System.Collections.Generic", "System.IO", "System.Linq" };
        if (framework?.Identifier != TargetFramework.NetFramework)
        {
            usings.Add("System.Net.Http");
        }

        usings.Add("System.Threading");
        usings.Add("System.Threading.Tasks");

        if (Is(sdk, "Microsoft.NET.Sdk.Web"))
        {
            usings.AddRange(Web);
        }
        else if (Is(sdk, "Microsoft.NET.Sdk.Worker"))
        {
            usings.AddRange(Worker);
        }
        else if (Is(sdk, "Microsoft.NET.Sdk.BlazorWebAssembly"))
        {
            usings.AddRange(BlazorWebAssembly);
        }

        if (useWindowsForms)
        {
            usings.Add("System.Drawing");
            usings.Add("System.Windows.Forms");
        }

        return usings.Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// The shared frameworks an SDK references implicitly: <c>Microsoft.AspNetCore.App</c> for
    /// <c>Microsoft.NET.Sdk.Web</c>. <c>Microsoft.NETCore.App</c> is implied by every .NET target and
    /// is not listed.
    /// </summary>
    /// <param name="sdk">The project's SDK name.</param>
    /// <returns>The framework names.</returns>
    public static IReadOnlyList<string> SdkFrameworkReferences(string sdk) =>
        Is(sdk, "Microsoft.NET.Sdk.Web") ? new[] { "Microsoft.AspNetCore.App" } : Array.Empty<string>();

    private static bool Is(string sdk, string name) => sdk.Equals(name, StringComparison.OrdinalIgnoreCase);
}
