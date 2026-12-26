using ArchUnitSharp.Common.Extraction;
using ArchUnitSharp.Extraction;
using ArchUnitSharp.Files;

namespace ArchUnitSharp.Tests;

/// <summary>
/// The check options that choose the graph (<see cref="CheckOptions.IgnoreTestCode"/>,
/// <see cref="CheckOptions.IgnoreGeneratedCode"/>, <see cref="CheckOptions.ClearCache"/>) reach it
/// through the rules the entry points build, and a check logs the diagnostics of the graph it runs
/// over.
/// </summary>
public class FluentCheckOptionsTests
{
    private static string Csproj(string sdk = "Microsoft.NET.Sdk", string properties = "", string items = "") =>
        $"<Project Sdk=\"{sdk}\"><PropertyGroup><TargetFramework>net10.0</TargetFramework>{properties}</PropertyGroup><ItemGroup>{items}</ItemGroup></Project>";

    [Fact]
    public void IgnoreTestCode_passed_to_a_files_check_removes_test_files_from_the_selection()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/Home.cs", "namespace App { public class Home { } }");
        project.WriteFile("tests/HomeTests.cs", "namespace App.Tests { public class HomeTests { private App.Home _home; } }");
        var location = ProjectLocator.Locate(project.Root);

        var rule = Project.Files(location).InPath("tests/**").ShouldNot().Exist();

        Assert.Equal(new Violation[] { new FileViolation("tests/HomeTests.cs") }, rule.Check());
        Assert.Empty(rule.Check(new CheckOptions { IgnoreTestCode = true, AllowEmptyTests = true }));
        Assert.IsType<EmptyTestViolation>(Assert.Single(rule.Check(new CheckOptions { IgnoreTestCode = true })));
        Assert.Equal(new Violation[] { new FileViolation("tests/HomeTests.cs") }, rule.Check());
    }

    [Fact]
    public void IgnoreGeneratedCode_passed_to_a_files_check_removes_generated_files_from_the_selection()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/App.cs", "namespace App { public class A { } }");
        project.WriteFile("src/Generated.g.cs", "namespace App { public class G { } }");
        var location = ProjectLocator.Locate(project.Root);

        var rule = Project.Files(location).WithName("*.g.cs").ShouldNot().Exist();

        Assert.Equal(new Violation[] { new FileViolation("src/Generated.g.cs") }, rule.Check());
        Assert.Empty(rule.Check(new CheckOptions { IgnoreGeneratedCode = true, AllowEmptyTests = true }));
        Assert.IsType<EmptyTestViolation>(Assert.Single(rule.Check(new CheckOptions { IgnoreGeneratedCode = true })));
    }

    [Fact]
    public void IgnoreTestCode_passed_to_a_files_check_drops_the_dependencies_of_test_code()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/Infrastructure/OrderRepository.cs", "namespace App.Infrastructure { public class OrderRepository { } }");
        project.WriteFile("src/Web/Home.cs", "namespace App.Web { public class Home { } }");
        project.WriteFile(
            "tests/Web.Tests/OrderRepositoryTests.cs",
            "using App.Infrastructure; namespace App.Tests { public class OrderRepositoryTests { private OrderRepository _subject; } }");
        var location = ProjectLocator.Locate(project.Root);

        var rule = Project.Files(location)
            .InPath("**")
            .Except("src/Infrastructure/**")
            .ShouldNot()
            .DependOn()
            .InPath("src/Infrastructure/**");

        var expected = new Violation[] { new DependencyViolation("tests/Web.Tests/OrderRepositoryTests.cs", "src/Infrastructure/OrderRepository.cs") };
        Assert.Equal(expected, rule.Check());
        Assert.Empty(rule.Check(new CheckOptions { IgnoreTestCode = true }));
        Assert.Equal(expected, rule.Check());
    }

    [Fact]
    public void IgnoreTestCode_reaches_layers_metrics_and_graph_reports()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/Infra/Db.cs", "namespace App.Infra { public class Db { } }");
        project.WriteFile("src/Domain/Order.cs", "namespace App.Domain { public class Order { } }");
        project.WriteFile(
            "src/Domain/tests/OrderTests.cs",
            "using App.Infra;\nnamespace App.Domain.Tests { public class OrderTests {\n"
            + string.Concat(Enumerable.Range(0, 30).Select(index => $"  public void M{index}() {{ }}\n"))
            + "  private Db _db;\n} }");
        var location = ProjectLocator.Locate(project.Root);
        var ignoreTests = new CheckOptions { IgnoreTestCode = true };

        var layers = Project.Layers(location)
            .Layer("Domain").DefinedBy("src/Domain/**")
            .Layer("Infra").DefinedBy("src/Infra/**")
            .WhereLayer("Domain").MayNotDependOnLayers("Infra");
        Assert.Single(layers.Check());
        Assert.Empty(layers.Check(ignoreTests));

        var metric = Project.Metrics(location).InPath("src/Domain/**").Count().MethodCount().ShouldBeBelow(20);
        Assert.Single(metric.Check());
        Assert.Empty(metric.Check(ignoreTests));

        Assert.Contains("src/Domain/tests/OrderTests.cs", Project.Graph(location).ToDot(), StringComparison.Ordinal);
        Assert.DoesNotContain("src/Domain/tests/OrderTests.cs", Project.Graph(location).WithCheckOptions(ignoreTests).ToDot(), StringComparison.Ordinal);
    }

    [Fact]
    public void ClearCache_passed_to_a_check_rebuilds_the_graph_from_source()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/Persistence/Db.cs", "namespace App.Persistence { public class Db { } }");
        project.WriteFile("src/Web/Home.cs", "namespace App.Web { public class Home { } }");
        var location = ProjectLocator.Locate(project.Root);

        var rule = Project.Files(location).InPath("src/Web/**").ShouldNot().DependOn().InPath("src/Persistence/**");
        Assert.Empty(rule.Check());

        project.WriteFile("src/Web/Home.cs", "using App.Persistence; namespace App.Web { public class Home { private Db _db; } }");

        Assert.Empty(rule.Check());
        var expected = new Violation[] { new DependencyViolation("src/Web/Home.cs", "src/Persistence/Db.cs") };
        Assert.Equal(expected, rule.Check(new CheckOptions { ClearCache = true }));
        Assert.Equal(expected, rule.Check());
        Assert.Equal(expected, Project.Files(location).InPath("src/Web/**").ShouldNot().DependOn().InPath("src/Persistence/**").Check());
    }

    [Fact]
    public void A_check_logs_the_ways_its_graph_is_incomplete_as_warnings()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/App/App.csproj", Csproj(items: "<PackageReference Include=\"Some.Package\" Version=\"1.0.0\" />"));
        project.WriteFile("src/App/Program.cs", "namespace App; public class Program { }");
        var location = ProjectLocator.Locate(project.Root);
        string directory = Path.Combine(project.Root, "logs");

        IReadOnlyList<Violation> violations = Project.Files(location).Should().Exist().Check(new CheckOptions
        {
            Logging = LoggingLevel.Warn,
            LogFile = new LogFileOptions { Directory = directory, FileNamePrefix = "arch" },
        });

        Assert.Empty(violations);
        string content = File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "arch-*.log")));
        Assert.Contains("[WARN] diagnostic: The project 'src/App/App.csproj' references NuGet packages but has not been restored", content, StringComparison.Ordinal);
    }
}
