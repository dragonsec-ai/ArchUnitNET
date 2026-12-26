namespace ArchUnitSharp.Extraction.Tests;

public class TargetFrameworkTests
{
    [Theory]
    [InlineData("net10.0", ".NETCoreApp", "10.0", null)]
    [InlineData("net8.0-windows", ".NETCoreApp", "8.0", "windows")]
    [InlineData("netcoreapp3.1", ".NETCoreApp", "3.1", null)]
    [InlineData("netstandard2.0", ".NETStandard", "2.0", null)]
    [InlineData("net48", ".NETFramework", "4.8", null)]
    [InlineData("net472", ".NETFramework", "4.7.2", null)]
    public void Parse_reads_a_moniker(string moniker, string identifier, string version, string? platform)
    {
        TargetFramework? framework = TargetFramework.Parse(moniker);

        Assert.NotNull(framework);
        Assert.Equal(identifier, framework.Identifier);
        Assert.Equal(Version.Parse(version), framework.Version);
        Assert.Equal(platform, framework.Platform);
    }

    [Theory]
    [InlineData("")]
    [InlineData("$(TargetFramework)")]
    [InlineData("not-a-framework")]
    public void Parse_returns_null_for_text_that_is_not_a_moniker(string moniker)
    {
        Assert.Null(TargetFramework.Parse(moniker));
    }

    [Fact]
    public void The_symbols_of_a_modern_framework_match_the_sdk()
    {
        IReadOnlyList<string> symbols = TargetFramework.Parse("net8.0-windows")!.PreprocessorSymbols();

        Assert.Equal(
            new[]
            {
                "NET", "NETCOREAPP", "NET8_0",
                "NETCOREAPP1_0_OR_GREATER", "NETCOREAPP1_1_OR_GREATER", "NETCOREAPP2_0_OR_GREATER", "NETCOREAPP2_1_OR_GREATER",
                "NETCOREAPP2_2_OR_GREATER", "NETCOREAPP3_0_OR_GREATER", "NETCOREAPP3_1_OR_GREATER",
                "NET5_0_OR_GREATER", "NET6_0_OR_GREATER", "NET7_0_OR_GREATER", "NET8_0_OR_GREATER",
                "WINDOWS",
            },
            symbols);
    }

    [Fact]
    public void The_symbols_of_netstandard_and_net_framework_match_the_sdk()
    {
        Assert.Equal(
            new[]
            {
                "NETSTANDARD", "NETSTANDARD2_0",
                "NETSTANDARD1_0_OR_GREATER", "NETSTANDARD1_1_OR_GREATER", "NETSTANDARD1_2_OR_GREATER", "NETSTANDARD1_3_OR_GREATER",
                "NETSTANDARD1_4_OR_GREATER", "NETSTANDARD1_5_OR_GREATER", "NETSTANDARD1_6_OR_GREATER", "NETSTANDARD2_0_OR_GREATER",
            },
            TargetFramework.Parse("netstandard2.0")!.PreprocessorSymbols());

        IReadOnlyList<string> framework = TargetFramework.Parse("net472")!.PreprocessorSymbols();
        Assert.Contains("NETFRAMEWORK", framework);
        Assert.Contains("NET472", framework);
        Assert.Contains("NET462_OR_GREATER", framework);
        Assert.Contains("NET472_OR_GREATER", framework);
        Assert.DoesNotContain("NET48_OR_GREATER", framework);
    }

    [Fact]
    public void Choose_prefers_the_newest_net_then_netstandard_then_net_framework()
    {
        Assert.Equal("net8.0", TargetFramework.Choose(new[] { "net48", "netstandard2.1", "net6.0", "net8.0" })?.Moniker);
        Assert.Equal("netstandard2.1", TargetFramework.Choose(new[] { "net48", "netstandard2.0", "netstandard2.1" })?.Moniker);
        Assert.Equal("net48", TargetFramework.Choose(new[] { "net462", "net48" })?.Moniker);
        Assert.Null(TargetFramework.Choose(new[] { "unknown" }));
    }
}
