using ArchUnitSharp.Common.Extraction;
using ArchUnitSharp.Extraction;
using ArchUnitSharp.Files;
using ArchUnitSharp.Layers;

namespace ArchUnitSharp.Tests;

/// <summary>
/// End-to-end rules over projects with <c>.csproj</c> files: a dependency is a type or member a file
/// uses, bound the way the project's build compiles it, and the check options reach the graph a
/// check runs over.
/// </summary>
public class SemanticDependencyTests
{
    private static string Csproj(string sdk = "Microsoft.NET.Sdk", string properties = "", string items = "") =>
        $"<Project Sdk=\"{sdk}\"><PropertyGroup><TargetFramework>net10.0</TargetFramework>{properties}</PropertyGroup><ItemGroup>{items}</ItemGroup></Project>";

    /// <summary>
    /// A small web shop: Domain, Infrastructure (with an extension in the framework's DI namespace)
    /// and a Web project whose controllers reach Infrastructure in every way the C# build allows,
    /// next to two controllers that must not count as dependencies.
    /// </summary>
    private static TempProject Shop()
    {
        var project = new TempProject();
        project.WriteFile("Shop.sln", "");
        project.WriteFile("Directory.Build.props", "<Project><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");

        project.WriteFile("src/Shop.Domain/Shop.Domain.csproj", Csproj());
        project.WriteFile("src/Shop.Domain/Order.cs", "namespace Shop.Domain; public sealed class Order { public int Id { get; init; } }");

        project.WriteFile(
            "src/Shop.Infrastructure/Shop.Infrastructure.csproj",
            Csproj(items: "<FrameworkReference Include=\"Microsoft.AspNetCore.App\" /><ProjectReference Include=\"..\\Shop.Domain\\Shop.Domain.csproj\" />"));
        project.WriteFile("src/Shop.Infrastructure/Persistence/InMemoryStore.cs", "namespace Shop.Infrastructure.Persistence; public sealed class InMemoryStore { public int Count => 0; }");
        project.WriteFile("src/Shop.Infrastructure/Persistence/OrderRepository.cs", "namespace Shop.Infrastructure.Persistence; public sealed class OrderRepository { }");
        project.WriteFile("src/Shop.Infrastructure/Caching/CacheStore.cs", "namespace Shop.Infrastructure.Caching; public sealed class CacheStore { }");
        project.WriteFile("src/Shop.Infrastructure/Messaging/MessageBus.cs", "namespace Shop.Infrastructure.Messaging; public sealed class MessageBus { }");
        project.WriteFile(
            "src/Shop.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs",
            "namespace Microsoft.Extensions.DependencyInjection;\n"
            + "public static class InfrastructureServiceCollectionExtensions {\n"
            + "  public static IServiceCollection AddInfrastructure(this IServiceCollection services) => services;\n"
            + "}");

        project.WriteFile(
            "src/Shop.Web/Shop.Web.csproj",
            Csproj(
                sdk: "Microsoft.NET.Sdk.Web",
                items: "<ProjectReference Include=\"..\\Shop.Infrastructure\\Shop.Infrastructure.csproj\" />"
                    + "<Using Include=\"Shop.Infrastructure.Messaging\" />"));
        project.WriteFile("src/Shop.Web/GlobalUsings.cs", "global using Shop.Infrastructure.Caching;");
        project.WriteFile(
            "src/Shop.Web/Controllers/FullyQualifiedController.cs",
            "namespace Shop.Web.Controllers; public sealed class FullyQualifiedController { public int Get() => new Shop.Infrastructure.Persistence.InMemoryStore().Count; }");
        project.WriteFile(
            "src/Shop.Web/Controllers/GlobalUsingController.cs",
            "namespace Shop.Web.Controllers; public sealed class GlobalUsingController(CacheStore cache) { public CacheStore Cache => cache; }");
        project.WriteFile(
            "src/Shop.Web/Controllers/CsprojUsingController.cs",
            "namespace Shop.Web.Controllers; public sealed class CsprojUsingController(MessageBus bus) { public MessageBus Bus => bus; }");
        project.WriteFile(
            "src/Shop.Web/Controllers/DiExtensionController.cs",
            "namespace Shop.Web.Controllers; public sealed class DiExtensionController { public IServiceCollection Register(IServiceCollection services) => services.AddInfrastructure(); }");
        project.WriteFile(
            "src/Shop.Web/Controllers/HealthController.cs",
            "using Microsoft.AspNetCore.Mvc;\nusing Microsoft.Extensions.DependencyInjection;\n"
            + "namespace Shop.Web.Controllers;\n"
            + "public sealed class HealthController(IServiceProvider services) : ControllerBase {\n"
            + "  public IActionResult Get() => Ok(services.GetRequiredService<IConfiguration>() is not null);\n"
            + "}");
        project.WriteFile(
            "src/Shop.Web/Controllers/UnusedUsingController.cs",
            "using Shop.Infrastructure.Persistence;\nnamespace Shop.Web.Controllers; public sealed class UnusedUsingController { public int Get() => 42; }");
        return project;
    }

    [Fact]
    public void Controllers_reaching_infrastructure_in_any_compiled_way_violate_and_only_they_do()
    {
        using TempProject project = Shop();
        var location = ProjectLocator.Locate(project.Root);

        IReadOnlyList<Violation> violations = Project.Files(location)
            .InFolder("src/Shop.Web/Controllers/**")
            .ShouldNot()
            .DependOn()
            .InPath("src/Shop.Infrastructure/**")
            .Check();

        Assert.Equal(
            new Violation[]
            {
                new DependencyViolation("src/Shop.Web/Controllers/CsprojUsingController.cs", "src/Shop.Infrastructure/Messaging/MessageBus.cs"),
                new DependencyViolation(
                    "src/Shop.Web/Controllers/DiExtensionController.cs",
                    "src/Shop.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs"),
                new DependencyViolation("src/Shop.Web/Controllers/FullyQualifiedController.cs", "src/Shop.Infrastructure/Persistence/InMemoryStore.cs"),
                new DependencyViolation("src/Shop.Web/Controllers/GlobalUsingController.cs", "src/Shop.Infrastructure/Caching/CacheStore.cs"),
            },
            violations.OrderBy(violation => ((DependencyViolation)violation).Source, StringComparer.Ordinal));
    }

    [Fact]
    public void A_ban_on_an_external_module_sees_a_type_used_through_the_sdk_implicit_usings()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/Domain/Domain.csproj", Csproj(properties: "<ImplicitUsings>enable</ImplicitUsings>"));
        project.WriteFile("src/Domain/PriceFeed.cs", "namespace Domain; public sealed class PriceFeed { private readonly HttpClient _client = new(); }");
        var location = ProjectLocator.Locate(project.Root);

        IReadOnlyList<Violation> violations = Project.Files(location)
            .InPath("src/Domain/**")
            .ShouldNot()
            .DependOnExternalModules()
            .Matching("System.Net.Http")
            .Check();

        Assert.Equal(new Violation[] { new DependencyViolation("src/Domain/PriceFeed.cs", "System.Net.Http") }, violations);
    }

    [Fact]
    public void A_global_using_reaches_only_the_files_of_its_own_project_that_use_it()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/Lib/Lib.csproj", Csproj());
        project.WriteFile("src/Lib/Repo.cs", "namespace Lib; public sealed class Repo { }");
        project.WriteFile("src/App/App.csproj", Csproj(items: "<ProjectReference Include=\"..\\Lib\\Lib.csproj\" />"));
        project.WriteFile("src/App/Usings.cs", "global using Lib;");
        project.WriteFile("src/App/Consumer.cs", "namespace App; public sealed class Consumer { public Repo Store = new(); }");
        project.WriteFile("src/App/Bystander.cs", "namespace App; public sealed class Bystander { }");
        project.WriteFile("src/Other/Other.csproj", Csproj(items: "<ProjectReference Include=\"..\\Lib\\Lib.csproj\" />"));
        project.WriteFile("src/Other/Consumer.cs", "namespace Other; public sealed class Consumer { public Repo Store = new(); }");
        var location = ProjectLocator.Locate(project.Root);

        IReadOnlyList<Violation> violations = Project.Files(location)
            .InPath("src/**")
            .Except("src/Lib/**")
            .ShouldNot()
            .DependOn()
            .InPath("src/Lib/**")
            .Check();

        Assert.Equal(new Violation[] { new DependencyViolation("src/App/Consumer.cs", "src/Lib/Repo.cs") }, violations);
    }

    [Fact]
    public void Aliases_to_tuples_arrays_and_predefined_types_keep_checks_working_and_count_the_project_types_they_name()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/Domain/Record.cs", "namespace Domain { public class Record { } }");
        project.WriteFile("src/Web/Plot.cs", "using Point = (int X, int Y);\nnamespace Web { public class Plot { public Point P; } }");
        project.WriteFile("src/Web/Io.cs", "using Buffer = byte[];\nusing Number = int;\nnamespace Web { public class Io { public Buffer B; public Number N; } }");
        project.WriteFile("src/Web/Catalog.cs", "using Items = Domain.Record[];\nnamespace Web { public class Catalog { public Items All; } }");
        project.WriteFile("src/Web/Match.cs", "using Pair = (Domain.Record First, Domain.Record Second);\nnamespace Web { public class Match { public Pair Both; } }");
        var location = ProjectLocator.Locate(project.Root);

        Assert.Empty(Project.Files(location).Should().Exist().Check());
        Assert.Equal(
            new Violation[]
            {
                new DependencyViolation("src/Web/Catalog.cs", "src/Domain/Record.cs"),
                new DependencyViolation("src/Web/Match.cs", "src/Domain/Record.cs"),
            },
            Project.Files(location).InPath("src/Web/**").ShouldNot().DependOn().InPath("src/Domain/**").Check());
    }

    [Fact]
    public void The_readme_rule_with_recursive_folder_globs_covers_a_folder_and_everything_below_it()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/Persistence/Db.cs", "namespace App.Persistence { public class Db { } }");
        project.WriteFile("src/Persistence/Repositories/OrderRepository.cs", "namespace App.Persistence.Repositories { public class OrderRepository { } }");
        project.WriteFile("src/Web/Program.cs", "namespace App.Web { public class Program { private App.Persistence.Db _db; } }");
        project.WriteFile(
            "src/Web/Controllers/OrdersController.cs",
            "using App.Persistence.Repositories; namespace App.Web.Controllers { public class OrdersController { private OrderRepository _orders; } }");
        var location = ProjectLocator.Locate(project.Root);

        IReadOnlyList<Violation> files = Project.ProjectFiles(location)
            .InFolder("src/Web/**")
            .ShouldNot()
            .DependOn()
            .InFolder("src/Persistence/**")
            .Check();
        IReadOnlyList<Violation> layers = Project.Layers(location)
            .Layer("Web").DefinedByFolder("src/Web/**")
            .Layer("Persistence").DefinedByFolder("src/Persistence/**")
            .WhereLayer("Web").MayNotDependOnLayers("Persistence")
            .Check();

        Assert.Equal(
            new Violation[]
            {
                new DependencyViolation("src/Web/Controllers/OrdersController.cs", "src/Persistence/Repositories/OrderRepository.cs"),
                new DependencyViolation("src/Web/Program.cs", "src/Persistence/Db.cs"),
            },
            files);
        Assert.Equal(
            new Violation[]
            {
                new LayerViolation("Web", "Persistence", "src/Web/Controllers/OrdersController.cs", "src/Persistence/Repositories/OrderRepository.cs"),
                new LayerViolation("Web", "Persistence", "src/Web/Program.cs", "src/Persistence/Db.cs"),
            },
            layers);
    }
}
