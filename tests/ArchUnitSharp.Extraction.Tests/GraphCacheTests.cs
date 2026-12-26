namespace ArchUnitSharp.Extraction.Tests;

using ArchUnitSharp.Common.Extraction;

[Collection(GraphCacheCollection.Name)]
public class GraphCacheTests
{
    public GraphCacheTests()
    {
        GraphCache.Clear();
    }

    private static ProjectLocation Location(TempProject project) =>
        new(project.Root, Path.Combine(project.Root, "App.sln"), null);

    [Fact]
    public void Get_returns_the_same_graph_for_the_same_inputs()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/App/Program.cs", "namespace App { public class Program { } }");

        Graph first = GraphCache.Get(Location(project));
        Graph second = GraphCache.Get(Location(project));

        Assert.Same(first, second);
    }

    [Fact]
    public void Get_does_not_reread_the_source_until_the_cache_is_bypassed()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/Models/Car.cs", "namespace App.Models { public class Car { } }");
        project.WriteFile("src/App/Program.cs", "using App.Models; namespace App { public class Program { private Car _car; } }");

        Graph cached = GraphCache.Get(Location(project));
        Assert.Single(cached.Edges, edge => edge.Source != edge.Target);

        project.WriteFile("src/App/Program.cs", "namespace App { public class Program { } }");

        Graph again = GraphCache.Get(Location(project));
        Assert.Same(cached, again);
        Assert.Single(again.Edges, edge => edge.Source != edge.Target);

        Graph refreshed = GraphCache.Get(Location(project), checkOptions: new CheckOptions { ClearCache = true });
        Assert.NotSame(cached, refreshed);
        Assert.DoesNotContain(refreshed.Edges, edge => edge.Source != edge.Target);

        Assert.Same(refreshed, GraphCache.Get(Location(project)));
    }

    [Fact]
    public void Clear_empties_the_cache_so_the_next_get_rebuilds()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/App/Program.cs", "namespace App { public class Program { private System.Uri _uri; } }");

        Graph cached = GraphCache.Get(Location(project));
        Assert.Contains(cached.Edges, edge => edge.Target == "System");

        GraphCache.Clear();

        project.WriteFile("src/App/Program.cs", "namespace App { public class Program { } }");
        Graph rebuilt = GraphCache.Get(Location(project));

        Assert.NotSame(cached, rebuilt);
        Assert.DoesNotContain(rebuilt.Edges, edge => edge.Source != edge.Target);
    }

    [Fact]
    public void Get_keys_on_the_project_location()
    {
        using var firstProject = new TempProject();
        firstProject.WriteFile("App.sln", "");
        firstProject.WriteFile("src/App/Program.cs", "namespace App { public class Program { private System.Uri _uri; } }");

        using var secondProject = new TempProject();
        secondProject.WriteFile("App.sln", "");
        secondProject.WriteFile("src/App/Program.cs", "namespace App { public class Program { private System.Text.StringBuilder _builder; } }");

        Graph first = GraphCache.Get(Location(firstProject));
        Graph second = GraphCache.Get(Location(secondProject));

        Assert.NotSame(first, second);
        Assert.Contains(first.Edges, edge => edge.Target == "System");
        Assert.Contains(second.Edges, edge => edge.Target == "System.Text");
        Assert.Same(first, GraphCache.Get(Location(firstProject)));
        Assert.Same(second, GraphCache.Get(Location(secondProject)));
    }

    [Fact]
    public void Get_keys_on_the_excluded_directories()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/App/Program.cs", "namespace App { public class Program { } }");
        project.WriteFile("vendor/Lib.cs", "namespace Vendor { public class Lib { } }");

        Graph withDefaults = GraphCache.Get(Location(project));
        Graph withoutExclusions = GraphCache.Get(Location(project), new SourceEnumerationOptions(Array.Empty<string>()));

        Assert.NotSame(withDefaults, withoutExclusions);
        Assert.DoesNotContain(withDefaults.Edges, edge => edge.Source == "vendor/Lib.cs");
        Assert.Contains(withoutExclusions.Edges, edge => edge.Source == "vendor/Lib.cs" && edge.Target == "vendor/Lib.cs");
    }

    [Fact]
    public void Get_keys_on_the_analysis_toggles()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/App/Program.cs", "namespace App { public class Program { } }");
        project.WriteFile("src/tests/ProgramTests.cs", "namespace App.Tests { public class ProgramTests { } }");

        Graph includingTests = GraphCache.Get(Location(project));
        Graph ignoringTests = GraphCache.Get(Location(project), checkOptions: new CheckOptions { IgnoreTestCode = true });

        Assert.NotSame(includingTests, ignoringTests);
        Assert.Contains(includingTests.Edges, edge => edge.Source == "src/tests/ProgramTests.cs");
        Assert.DoesNotContain(ignoringTests.Edges, edge => edge.Source == "src/tests/ProgramTests.cs");
    }

    [Fact]
    public void Get_keys_on_the_ignore_generated_code_toggle()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/App/Program.cs", "namespace App { public class Program { } }");
        project.WriteFile("src/App/Designer.g.cs", "namespace App { public partial class Designer { } }");

        Graph includingGenerated = GraphCache.Get(Location(project));
        Graph ignoringGenerated = GraphCache.Get(Location(project), checkOptions: new CheckOptions { IgnoreGeneratedCode = true });

        Assert.NotSame(includingGenerated, ignoringGenerated);
        Assert.Contains(includingGenerated.Edges, edge => edge.Source == "src/App/Designer.g.cs");
        Assert.DoesNotContain(ignoringGenerated.Edges, edge => edge.Source == "src/App/Designer.g.cs");
    }

    [Fact]
    public void Get_builds_a_graph_once_for_concurrent_first_calls()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        for (int index = 0; index < 40; index++)
        {
            project.WriteFile(
                $"src/App/Type{index}.cs",
                $"namespace App {{ public class Type{index} {{ private Type{(index + 1) % 40} _next; }} }}");
        }

        ProjectLocation location = Location(project);
        const int callers = 8;
        using var barrier = new Barrier(callers);
        long before = GraphCache.Builds;

        Graph[] graphs = Enumerable.Range(0, callers)
            .Select(_ => Task.Factory.StartNew(
                () =>
                {
                    barrier.SignalAndWait();
                    return GraphCache.Get(location);
                },
                TaskCreationOptions.LongRunning))
            .ToArray()
            .Select(task => task.GetAwaiter().GetResult())
            .ToArray();

        Assert.Equal(1, GraphCache.Builds - before);
        Assert.All(graphs, graph => Assert.Same(graphs[0], graph));
    }

    [Fact]
    public void Get_filters_test_code_from_the_one_full_graph_without_rebuilding()
    {
        using var project = new TempProject();
        project.WriteFile("App.sln", "");
        project.WriteFile("src/App/Repository.cs", "namespace App { public class Repository { } }");
        project.WriteFile("tests/App.Tests/RepositoryTests.cs", "namespace App.Tests { public class RepositoryTests { private App.Repository _subject; } }");

        long before = GraphCache.Builds;
        Graph full = GraphCache.Get(Location(project));
        Graph withoutTests = GraphCache.Get(Location(project), checkOptions: new CheckOptions { IgnoreTestCode = true });

        Assert.Equal(1, GraphCache.Builds - before);
        Assert.Contains(full.Edges, edge => edge.Source == "tests/App.Tests/RepositoryTests.cs" && edge.Target == "src/App/Repository.cs");
        Assert.DoesNotContain(withoutTests.Edges, edge => edge.Source.StartsWith("tests/", StringComparison.Ordinal));
        Assert.Contains(withoutTests.Edges, edge => edge.Source == "src/App/Repository.cs");
        Assert.Same(withoutTests, GraphCache.Get(Location(project), checkOptions: new CheckOptions { IgnoreTestCode = true }));
    }

    [Fact]
    public void Get_rejects_a_null_location()
    {
        Assert.Throws<ArgumentNullException>(() => GraphCache.Get(null!));
    }

    [Fact]
    public void Get_throws_technical_error_when_the_project_root_does_not_exist()
    {
        var missing = new ProjectLocation("/nonexistent/root", "/nonexistent/root/App.sln", null);

        Assert.Throws<TechnicalError>(() => GraphCache.Get(missing));
    }
}

/// <summary>
/// The graph cache is process-wide, and <see cref="GraphCache.Builds"/> counts every build in the
/// process, so the cache tests run alone rather than alongside other test classes.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GraphCacheCollection
{
    /// <summary>The collection's name.</summary>
    public const string Name = "Graph cache";
}
