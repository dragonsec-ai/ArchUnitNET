namespace ArchUnitSharp.Extraction.Tests;

public class MsBuildEvaluatorTests
{
    private static MsBuildProject Evaluate(TempProject project, string relativePath, List<string>? diagnostics = null)
    {
        MsBuildProject? evaluated = MsBuildEvaluator.Evaluate(Path.Combine(project.Root, relativePath), diagnostics ?? new List<string>());
        Assert.NotNull(evaluated);
        return evaluated;
    }

    private static string Normalised(string path) => PathNormaliser.Normalise(Path.GetFullPath(path));

    [Fact]
    public void Evaluate_reads_the_basic_facts_of_an_sdk_project()
    {
        using var project = new TempProject();
        project.WriteFile(
            "src/Shop.Web/Shop.Web.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>Shop</AssemblyName></PropertyGroup></Project>");

        MsBuildProject evaluated = Evaluate(project, "src/Shop.Web/Shop.Web.csproj");

        Assert.Equal("Shop", evaluated.AssemblyName);
        Assert.Equal("Microsoft.NET.Sdk.Web", evaluated.Sdk);
        Assert.Equal("net10.0", evaluated.TargetFramework?.Moniker);
        Assert.Contains("Microsoft.AspNetCore.App", evaluated.FrameworkReferences);
        Assert.True(evaluated.EnableDefaultCompileItems);
        Assert.Equal(Normalised(Path.Combine(project.Root, "src/Shop.Web/obj/project.assets.json")), evaluated.AssetsFile);
        Assert.Contains("DEBUG", evaluated.PreprocessorSymbols);
        Assert.Contains("TRACE", evaluated.PreprocessorSymbols);
        Assert.Contains("NET10_0_OR_GREATER", evaluated.PreprocessorSymbols);
        Assert.Empty(evaluated.Usings);
    }

    [Fact]
    public void Evaluate_imports_the_nearest_directory_build_props_and_the_parents_it_imports()
    {
        using var project = new TempProject();
        project.WriteFile(
            "Directory.Build.props",
            "<Project><PropertyGroup><ImplicitUsings>enable</ImplicitUsings><DefineConstants>$(DefineConstants);ROOT_FLAG</DefineConstants></PropertyGroup></Project>");
        project.WriteFile(
            "src/Directory.Build.props",
            "<Project><Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />"
            + "<PropertyGroup><DefineConstants>$(DefineConstants);SRC_FLAG</DefineConstants></PropertyGroup></Project>");
        project.WriteFile("src/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

        MsBuildProject evaluated = Evaluate(project, "src/App/App.csproj");

        Assert.Contains("ROOT_FLAG", evaluated.PreprocessorSymbols);
        Assert.Contains("SRC_FLAG", evaluated.PreprocessorSymbols);
        Assert.Contains(evaluated.Usings, entry => entry.Name == "System.Linq");
    }

    [Fact]
    public void Evaluate_applies_conditions_and_choose_blocks()
    {
        using var project = new TempProject();
        project.WriteFile(
            "App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">"
            + "<PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>"
            + "<PropertyGroup Condition=\"'$(Configuration)' == 'Debug'\"><DefineConstants>$(DefineConstants);DEBUG_ONLY</DefineConstants></PropertyGroup>"
            + "<PropertyGroup Condition=\"'$(Configuration)' == 'Release'\"><DefineConstants>$(DefineConstants);RELEASE_ONLY</DefineConstants></PropertyGroup>"
            + "<Choose><When Condition=\"$(TargetFramework.StartsWith('net1'))\"><PropertyGroup><DefineConstants>$(DefineConstants);MODERN</DefineConstants></PropertyGroup></When>"
            + "<Otherwise><PropertyGroup><DefineConstants>$(DefineConstants);LEGACY</DefineConstants></PropertyGroup></Otherwise></Choose>"
            + "</Project>");

        MsBuildProject evaluated = Evaluate(project, "App/App.csproj");

        Assert.Contains("DEBUG_ONLY", evaluated.PreprocessorSymbols);
        Assert.Contains("MODERN", evaluated.PreprocessorSymbols);
        Assert.DoesNotContain("RELEASE_ONLY", evaluated.PreprocessorSymbols);
        Assert.DoesNotContain("LEGACY", evaluated.PreprocessorSymbols);
    }

    [Fact]
    public void Evaluate_reads_using_items_with_aliases_statics_and_removals()
    {
        using var project = new TempProject();
        project.WriteFile(
            "App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>"
            + "<ItemGroup><Using Include=\"App.Messaging\" /><Using Include=\"System.Math\" Static=\"true\" />"
            + "<Using Include=\"App.Models.Car\" Alias=\"Vehicle\" /><Using Remove=\"System.Net.Http\" /></ItemGroup></Project>");

        MsBuildProject evaluated = Evaluate(project, "App/App.csproj");

        Assert.Contains(new GlobalUsing("App.Messaging", null, false), evaluated.Usings);
        Assert.Contains(new GlobalUsing("System.Math", null, true), evaluated.Usings);
        Assert.Contains(new GlobalUsing("App.Models.Car", "Vehicle", false), evaluated.Usings);
        Assert.Contains(new GlobalUsing("System.IO", null, false), evaluated.Usings);
        Assert.DoesNotContain(evaluated.Usings, entry => entry.Name == "System.Net.Http");
    }

    [Fact]
    public void Evaluate_reads_project_references_and_skips_analyzer_only_ones()
    {
        using var project = new TempProject();
        project.WriteFile(
            "src/App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup>"
            + "<ProjectReference Include=\"..\\Domain\\Domain.csproj\" />"
            + "<ProjectReference Include=\"../Generators/Generators.csproj\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />"
            + "</ItemGroup></Project>");

        MsBuildProject evaluated = Evaluate(project, "src/App/App.csproj");

        Assert.Equal(new[] { Normalised(Path.Combine(project.Root, "src/Domain/Domain.csproj")) }, evaluated.ProjectReferences);
    }

    [Fact]
    public void Evaluate_reads_compile_includes_and_removes()
    {
        using var project = new TempProject();
        project.WriteFile(
            "src/App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup>"
            + "<Compile Include=\"..\\Shared\\Version.cs\" Link=\"Version.cs\" /><Compile Include=\"../Generated/**/*.cs\" /><Compile Remove=\"Attic/**\" />"
            + "</ItemGroup></Project>");

        MsBuildProject evaluated = Evaluate(project, "src/App/App.csproj");

        Assert.Equal(new[] { Normalised(Path.Combine(project.Root, "src/Shared/Version.cs")) }, evaluated.CompileIncludes);
        Assert.Equal(new[] { Normalised(Path.Combine(project.Root, "src/Generated")) + "/**/*.cs" }, evaluated.CompileIncludeGlobs);
        Assert.Equal(new[] { Normalised(Path.Combine(project.Root, "src/App/Attic")) + "/**" }, evaluated.CompileRemoves);
    }

    [Fact]
    public void Evaluate_picks_the_newest_framework_of_a_multi_targeted_project_and_evaluates_with_it()
    {
        using var project = new TempProject();
        project.WriteFile(
            "App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>netstandard2.0;net8.0;net48</TargetFrameworks></PropertyGroup>"
            + "<PropertyGroup Condition=\"'$(TargetFramework)' == 'net8.0'\"><DefineConstants>$(DefineConstants);PICKED</DefineConstants></PropertyGroup></Project>");

        MsBuildProject evaluated = Evaluate(project, "App/App.csproj");

        Assert.Equal("net8.0", evaluated.TargetFramework?.Moniker);
        Assert.Contains("PICKED", evaluated.PreprocessorSymbols);
        Assert.Contains("NET8_0_OR_GREATER", evaluated.PreprocessorSymbols);
        Assert.DoesNotContain("NET9_0_OR_GREATER", evaluated.PreprocessorSymbols);
    }

    [Fact]
    public void Evaluate_reports_a_project_file_that_is_not_xml()
    {
        using var project = new TempProject();
        project.WriteFile("App/App.csproj", "this is not a project");
        var diagnostics = new List<string>();

        MsBuildProject? evaluated = MsBuildEvaluator.Evaluate(Path.Combine(project.Root, "App/App.csproj"), diagnostics);

        Assert.Null(evaluated);
        Assert.Contains("App/App.csproj", Assert.Single(diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_reports_a_project_without_a_target_framework_it_understands()
    {
        using var project = new TempProject();
        project.WriteFile("App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>$(SomethingUndefined)</TargetFramework></PropertyGroup></Project>");
        var diagnostics = new List<string>();

        MsBuildProject evaluated = Evaluate(project, "App/App.csproj", diagnostics);

        Assert.Null(evaluated.TargetFramework);
        Assert.Contains("names no target framework", Assert.Single(diagnostics), StringComparison.Ordinal);
    }
}
