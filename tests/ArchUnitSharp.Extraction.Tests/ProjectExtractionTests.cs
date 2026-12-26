namespace ArchUnitSharp.Extraction.Tests;

using System.Text.Json;
using ArchUnitSharp.Common.Extraction;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

/// <summary>
/// Extraction of a tree with <c>.csproj</c> files: each project is compiled the way its SDK builds it
/// (implicit usings, <c>Using</c> items, project references, define constants, compile items), so an
/// edge exists exactly where the project's code uses a type or member.
/// </summary>
public class ProjectExtractionTests
{
    private static Graph Extract(TempProject project)
    {
        var location = new ProjectLocation(project.Root, Path.Combine(project.Root, "App.sln"), null);
        return ImportExtractor.Extract(location, SourceEnumerator.Enumerate(location), null);
    }

    private static string Csproj(string sdk = "Microsoft.NET.Sdk", string properties = "", string items = "", string framework = "<TargetFramework>net10.0</TargetFramework>") =>
        $"<Project Sdk=\"{sdk}\"><PropertyGroup>{framework}{properties}</PropertyGroup><ItemGroup>{items}</ItemGroup></Project>";

    private static IReadOnlyList<string> Targets(Graph graph, string source) =>
        graph.Edges.Where(edge => edge.Source == source && edge.Target != source).Select(edge => edge.Target).ToArray();

    private static IReadOnlyList<string> InternalTargets(Graph graph, string source) =>
        graph.Edges.Where(edge => edge.Source == source && edge.Target != source && !edge.External).Select(edge => edge.Target).ToArray();

    [Fact]
    public void Extract_binds_a_framework_type_used_through_the_sdk_implicit_usings()
    {
        using var project = new TempProject();
        project.WriteFile("App/App.csproj", Csproj(properties: "<ImplicitUsings>enable</ImplicitUsings>"));
        project.WriteFile("App/PriceFeed.cs", "namespace App; public class PriceFeed { private readonly HttpClient _client = new(); }");

        Graph graph = Extract(project);

        Assert.Contains("System.Net.Http", Targets(graph, "App/PriceFeed.cs"));
    }

    [Fact]
    public void Extract_reads_implicit_usings_from_directory_build_props()
    {
        using var project = new TempProject();
        project.WriteFile("Directory.Build.props", "<Project><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");
        project.WriteFile("src/App/App.csproj", Csproj());
        project.WriteFile("src/App/Worker.cs", "namespace App; public class Worker { public Task Run() => Task.CompletedTask; }");

        Graph graph = Extract(project);

        Assert.Contains("System.Threading.Tasks", Targets(graph, "src/App/Worker.cs"));
    }

    [Fact]
    public void Extract_binds_types_used_through_csproj_using_items()
    {
        using var project = new TempProject();
        project.WriteFile("Messaging/Messaging.csproj", Csproj());
        project.WriteFile("Messaging/MessageBus.cs", "namespace App.Messaging; public class MessageBus { }");
        project.WriteFile("Messaging/Topics.cs", "namespace App.Messaging; public static class Topics { public const string Orders = \"orders\"; }");
        project.WriteFile("Messaging/Envelope.cs", "namespace App.Messaging; public class Envelope { }");
        project.WriteFile(
            "Web/Web.csproj",
            Csproj(items:
                "<ProjectReference Include=\"..\\Messaging\\Messaging.csproj\" />"
                + "<Using Include=\"App.Messaging\" />"
                + "<Using Include=\"App.Messaging.Topics\" Static=\"true\" />"
                + "<Using Include=\"App.Messaging.Envelope\" Alias=\"Letter\" />"));
        project.WriteFile(
            "Web/OrdersController.cs",
            "namespace App.Web; public class OrdersController { private MessageBus _bus; private string _topic = Orders; private Letter _letter; }");

        Graph graph = Extract(project);

        Assert.Equal(
            new[] { "Messaging/Envelope.cs", "Messaging/MessageBus.cs", "Messaging/Topics.cs" },
            InternalTargets(graph, "Web/OrdersController.cs"));
    }

    [Fact]
    public void Extract_binds_an_extension_declared_in_a_namespace_the_web_sdk_imports()
    {
        using var project = new TempProject();
        project.WriteFile(
            "Infrastructure/Infrastructure.csproj",
            Csproj(items: "<FrameworkReference Include=\"Microsoft.AspNetCore.App\" />"));
        project.WriteFile(
            "Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs",
            "namespace Microsoft.Extensions.DependencyInjection;\n"
            + "public static class InfrastructureServiceCollectionExtensions {\n"
            + "  public static IServiceCollection AddInfrastructure(this IServiceCollection services) => services;\n"
            + "}");
        project.WriteFile(
            "Web/Web.csproj",
            Csproj(
                sdk: "Microsoft.NET.Sdk.Web",
                properties: "<ImplicitUsings>enable</ImplicitUsings>",
                items: "<ProjectReference Include=\"..\\Infrastructure\\Infrastructure.csproj\" />"));
        project.WriteFile(
            "Web/Startup.cs",
            "namespace App.Web; public static class Startup { public static IServiceCollection Configure(IServiceCollection services) => services.AddInfrastructure(); }");

        Graph graph = Extract(project);

        Assert.Equal(
            new[] { "Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs" },
            InternalTargets(graph, "Web/Startup.cs"));
        Assert.Contains("Microsoft.Extensions.DependencyInjection", Targets(graph, "Web/Startup.cs"));
    }

    [Fact]
    public void Extract_binds_a_type_a_referenced_project_declares_in_the_consumers_namespace()
    {
        using var project = new TempProject();
        project.WriteFile("Legacy/Legacy.csproj", Csproj());
        project.WriteFile("Legacy/LegacyPricing.cs", "namespace App.Web.Controllers; public class LegacyPricing { public decimal Price => 1m; }");
        project.WriteFile("Web/Web.csproj", Csproj(items: "<ProjectReference Include=\"..\\Legacy\\Legacy.csproj\" />"));
        project.WriteFile(
            "Web/Controllers/PricingController.cs",
            "namespace App.Web.Controllers; public class PricingController { public decimal Get() => new LegacyPricing().Price; }");

        Graph graph = Extract(project);

        Assert.Equal(new[] { "Legacy/LegacyPricing.cs" }, InternalTargets(graph, "Web/Controllers/PricingController.cs"));
    }

    [Fact]
    public void Extract_does_not_bind_into_a_project_that_is_not_referenced()
    {
        using var project = new TempProject();
        project.WriteFile("Server/Server.csproj", Csproj());
        project.WriteFile("Server/ServerDto.cs", "namespace App.Contracts; public class ServerDto { }");
        project.WriteFile(
            "Server/OrdersApi.cs",
            "using App.Contracts; namespace App.Server; public class OrdersApi { private ServerDto _dto; private ClientOnlyDto _unbound; }");
        project.WriteFile("Client/Client.csproj", Csproj());
        project.WriteFile("Client/ClientOnlyDto.cs", "namespace App.Contracts; public class ClientOnlyDto { }");

        Graph graph = Extract(project);

        Assert.Equal(new[] { "Server/ServerDto.cs" }, InternalTargets(graph, "Server/OrdersApi.cs"));
    }

    [Fact]
    public void Extract_does_not_bind_through_an_analyzer_only_project_reference()
    {
        using var project = new TempProject();
        project.WriteFile("Generators/Generators.csproj", Csproj());
        project.WriteFile("Generators/GeneratorOnly.cs", "namespace App; public class GeneratorOnly { }");
        project.WriteFile(
            "App/App.csproj",
            Csproj(items: "<ProjectReference Include=\"..\\Generators\\Generators.csproj\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />"));
        project.WriteFile("App/Program.cs", "namespace App; public class Program { private GeneratorOnly _generated; }");

        Graph graph = Extract(project);

        Assert.Empty(InternalTargets(graph, "App/Program.cs"));
    }

    [Fact]
    public void Extract_parses_each_project_with_its_define_constants_and_framework_symbols()
    {
        using var project = new TempProject();
        project.WriteFile("App/App.csproj", Csproj(properties: "<DefineConstants>$(DefineConstants);FEATURE_FLAGS</DefineConstants>"));
        project.WriteFile("App/Flag.cs", "namespace App.Features; public class Flag { }");
        project.WriteFile(
            "App/Program.cs",
            "#if FEATURE_FLAGS\nusing App.Features;\n#endif\nnamespace App;\npublic class Program {\n#if FEATURE_FLAGS\n  private Flag _flag;\n#endif\n}");
        project.WriteFile("Std/Std.csproj", Csproj(framework: "<TargetFramework>netstandard2.0</TargetFramework>"));
        project.WriteFile("Std/Old.cs", "namespace App.Std { public class Old { } }");
        project.WriteFile("Std/New.cs", "namespace App.Std { public class New { } }");
        project.WriteFile(
            "Std/Shim.cs",
            "namespace App.Std {\npublic class Shim {\n#if NETSTANDARD2_0\n  private Old _old;\n#else\n  private New _new;\n#endif\n}\n}");

        Graph graph = Extract(project);

        Assert.Equal(new[] { "App/Flag.cs" }, InternalTargets(graph, "App/Program.cs"));
        Assert.Equal(new[] { "Std/Old.cs" }, InternalTargets(graph, "Std/Shim.cs"));
    }

    [Fact]
    public void Extract_binds_a_multi_targeted_project_against_its_newest_framework()
    {
        using var project = new TempProject();
        project.WriteFile("Multi/Multi.csproj", Csproj(framework: "<TargetFrameworks>netstandard2.0;net10.0</TargetFrameworks>"));
        project.WriteFile("Multi/Old.cs", "namespace App.Multi { public class Old { } }");
        project.WriteFile("Multi/New.cs", "namespace App.Multi { public class New { } }");
        project.WriteFile(
            "Multi/Shim.cs",
            "namespace App.Multi {\npublic class Shim {\n#if NET10_0_OR_GREATER\n  private New _new;\n#else\n  private Old _old;\n#endif\n}\n}");

        Graph graph = Extract(project);

        Assert.Equal(new[] { "Multi/New.cs" }, InternalTargets(graph, "Multi/Shim.cs"));
    }

    [Fact]
    public void Extract_does_not_bind_a_file_its_project_removes_from_compilation()
    {
        using var project = new TempProject();
        project.WriteFile("Persistence/Persistence.csproj", Csproj());
        project.WriteFile("Persistence/Db.cs", "namespace App.Persistence; public class Db { }");
        project.WriteFile(
            "Web/Web.csproj",
            Csproj(items: "<ProjectReference Include=\"..\\Persistence\\Persistence.csproj\" /><Compile Remove=\"Attic/**\" />"));
        project.WriteFile("Web/Attic/OldController.cs", "namespace App.Web; public class OldController { private App.Persistence.Db _db; }");
        project.WriteFile("Web/HomeController.cs", "namespace App.Web; public class HomeController { private App.Persistence.Db _db; }");

        Graph graph = Extract(project);

        Assert.Empty(Targets(graph, "Web/Attic/OldController.cs"));
        Assert.Contains(graph.Edges, edge => edge.Source == "Web/Attic/OldController.cs" && edge.Target == "Web/Attic/OldController.cs");
        Assert.Equal(new[] { "Persistence/Db.cs" }, InternalTargets(graph, "Web/HomeController.cs"));
    }

    [Fact]
    public void Extract_binds_a_linked_compile_item_from_outside_the_project_folder()
    {
        using var project = new TempProject();
        project.WriteFile("Shared/SharedVersion.cs", "namespace App { public static class SharedVersion { public const string Value = \"1\"; } }");
        project.WriteFile("Lib/Lib.csproj", Csproj(items: "<Compile Include=\"..\\Shared\\SharedVersion.cs\" Link=\"SharedVersion.cs\" />"));
        project.WriteFile("Lib/Info.cs", "namespace App.Lib { public class Info { public string Version => SharedVersion.Value; } }");

        Graph graph = Extract(project);

        Assert.Equal(new[] { "Shared/SharedVersion.cs" }, InternalTargets(graph, "Lib/Info.cs"));
    }

    /// <summary>
    /// Writes a package folder holding one compiled assembly and the restore output that points the
    /// project at it, the way <c>dotnet restore</c> leaves them.
    /// </summary>
    private static void WriteRestoredPackage(TempProject project, string projectFolder, bool emitAssembly)
    {
        string packages = Path.Combine(project.Root, "packages");
        string library = Path.Combine(packages, "acme.widgets", "1.0.0", "lib", "net10.0");
        Directory.CreateDirectory(library);
        if (emitAssembly)
        {
            CSharpCompilation compilation = CSharpCompilation.Create(
                "Acme.Widgets",
                new[] { CSharpSyntaxTree.ParseText("namespace Acme.Widgets { public class Widget { } }") },
                new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.True(compilation.Emit(Path.Combine(library, "Acme.Widgets.dll")).Success);
        }

        string assets =
            "{ \"version\": 3,"
            + " \"targets\": { \"net10.0\": {"
            + "   \"Acme.Widgets/1.0.0\": { \"type\": \"package\", \"compile\": { \"lib/net10.0/Acme.Widgets.dll\": {} } },"
            + "   \"Placeholder/1.0.0\": { \"type\": \"package\", \"compile\": { \"lib/net10.0/_._\": {} } } } },"
            + " \"libraries\": {"
            + "   \"Acme.Widgets/1.0.0\": { \"type\": \"package\", \"path\": \"acme.widgets/1.0.0\" },"
            + "   \"Placeholder/1.0.0\": { \"type\": \"package\", \"path\": \"placeholder/1.0.0\" } },"
            + $" \"packageFolders\": {{ {JsonSerializer.Serialize(packages + Path.DirectorySeparatorChar)}: {{}} }},"
            + " \"project\": { \"frameworks\": { \"net10.0\": {} } } }";
        project.WriteFile($"{projectFolder}/obj/project.assets.json", assets);
    }

    [Fact]
    public void Extract_binds_a_package_type_through_the_restore_output()
    {
        using var project = new TempProject();
        project.WriteFile("App/App.csproj", Csproj(items: "<PackageReference Include=\"Acme.Widgets\" Version=\"1.0.0\" />"));
        project.WriteFile("App/Program.cs", "namespace App; public class Program { private Acme.Widgets.Widget _widget; }");
        WriteRestoredPackage(project, "App", emitAssembly: true);

        Graph graph = Extract(project);

        Assert.Equal(new[] { "Acme.Widgets" }, Targets(graph, "App/Program.cs"));
        Assert.Empty(graph.Diagnostics);
    }

    [Fact]
    public void Extract_reports_package_assemblies_the_restore_lists_but_the_cache_lacks()
    {
        using var project = new TempProject();
        project.WriteFile("App/App.csproj", Csproj(items: "<PackageReference Include=\"Acme.Widgets\" Version=\"1.0.0\" />"));
        project.WriteFile("App/Program.cs", "namespace App; public class Program { private Acme.Widgets.Widget _widget; }");
        WriteRestoredPackage(project, "App", emitAssembly: false);

        Graph graph = Extract(project);

        Assert.Empty(Targets(graph, "App/Program.cs"));
        Assert.Contains("missing from the NuGet cache", Assert.Single(graph.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void Extract_reports_a_diagnostic_for_a_project_with_packages_that_was_not_restored()
    {
        using var project = new TempProject();
        project.WriteFile("App/App.csproj", Csproj(items: "<PackageReference Include=\"Some.Package\" Version=\"1.0.0\" />"));
        project.WriteFile("App/Program.cs", "namespace App; public class Program { }");

        Graph graph = Extract(project);

        string diagnostic = Assert.Single(graph.Diagnostics);
        Assert.Contains("'App/App.csproj'", diagnostic, StringComparison.Ordinal);
        Assert.Contains("dotnet restore", diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public void Extract_reports_no_diagnostics_for_a_project_that_binds_completely()
    {
        using var project = new TempProject();
        project.WriteFile("App/App.csproj", Csproj(properties: "<ImplicitUsings>enable</ImplicitUsings>"));
        project.WriteFile("App/Program.cs", "namespace App; public class Program { public List<string> Names { get; } = new(); }");

        Graph graph = Extract(project);

        Assert.Empty(graph.Diagnostics);
        Assert.Contains("System.Collections.Generic", Targets(graph, "App/Program.cs"));
    }
}
