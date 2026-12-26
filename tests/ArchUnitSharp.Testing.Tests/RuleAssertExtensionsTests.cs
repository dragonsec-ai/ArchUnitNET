using ArchUnitSharp.Common.Extraction;

namespace ArchUnitSharp.Testing.Tests;

public class RuleAssertExtensionsTests
{
    [Fact]
    public void AssertPasses_returns_normally_for_a_passing_rule()
    {
        new ArchUnitSharp.Files.Files(Graph(Self("src/App/Program.cs"))).Should().Exist().AssertPasses();
    }

    [Fact]
    public void AssertPasses_raises_the_same_failure_as_RuleAssert()
    {
        var rule = new ArchUnitSharp.Files.Files(Graph(Self("src/App/Program.cs")))
            .Should()
            .HaveName("Car.cs");

        AssertionFailedException fluent = Assert.Throws<AssertionFailedException>(() => rule.AssertPasses());
        AssertionFailedException helper = Assert.Throws<AssertionFailedException>(() => RuleAssert.Passes(rule));

        Assert.Equal("File 'src/App/Program.cs' violates the rule.", fluent.Message);
        Assert.Equal(helper.Message, fluent.Message);
        Assert.False(fluent.Result.Passed);
    }

    [Fact]
    public void AssertFails_returns_normally_for_a_failing_rule()
    {
        new ArchUnitSharp.Files.Files(Graph(Self("src/App/Program.cs"))).Should().HaveName("Car.cs").AssertFails();
    }

    [Fact]
    public void AssertFails_raises_when_the_rule_passes()
    {
        var rule = new ArchUnitSharp.Files.Files(Graph(Self("src/App/Program.cs"))).Should().Exist();

        AssertionFailedException failure = Assert.Throws<AssertionFailedException>(() => rule.AssertFails());

        Assert.Equal("The rule passed, but the assertion expected it to fail.", failure.Message);
    }

    [Fact]
    public void The_options_reach_the_check()
    {
        var rule = new ArchUnitSharp.Files.Files(Graph(Self("src/Models/Car.cs")))
            .InPath("src/NoSuchFile.cs")
            .Should()
            .Exist();

        Assert.Throws<AssertionFailedException>(() => rule.AssertPasses());
        rule.AssertPasses(new CheckOptions { AllowEmptyTests = true });
    }

    [Fact]
    public void Both_reject_a_null_rule()
    {
        ICheckable rule = null!;

        Assert.Throws<ArgumentNullException>(() => rule.AssertPasses());
        Assert.Throws<ArgumentNullException>(() => rule.AssertFails());
    }

    private static Graph Graph(params Edge[] edges) => new(edges);

    private static Edge Self(string file) => new(file, file, external: false, ImportKind.None);
}
