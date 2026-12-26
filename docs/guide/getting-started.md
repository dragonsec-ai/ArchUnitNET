---
title: Getting started
---

# Getting started

## Requirements

The .NET 10 SDK. Every project targets `net10.0`.

## Install

The library is on NuGet as [`ArchUnit`](https://www.nuget.org/packages/ArchUnit). Add it to your
test project, plus the xUnit adapter if you use xUnit:

```
dotnet add package ArchUnit --prerelease
dotnet add package ArchUnit.Xunit --prerelease
```

`ArchUnit` contains the whole library: the entry point `Project.ProjectFiles()` and the other
`Project.*` nouns, and the framework-agnostic helper `ArchUnitSharp.Testing.RuleAssert.Passes(rule)` /
`RuleAssert.Fails(rule)`, which works with every framework and needs no configuration.
`ArchUnit.Xunit` makes a rule terminal assert natively under xUnit through `.AssertPasses()` and
`.AssertFails()`. It builds on `xunit.assert` 2.x, so in an xUnit v3 project use `RuleAssert` instead.

## A first rule in ten lines

A rule is checked from a test. The entry point locates your project by walking up from the current
working directory to the nearest `.sln` or `.csproj`, so a test under the repository root sees the
whole repository:

```csharp
using ArchUnitSharp;
using ArchUnitSharp.Extraction;
using ArchUnitSharp.Testing.Xunit;
using Xunit;

public class ArchitectureTests
{
    [Fact]
    public void Web_must_not_depend_on_Persistence()
    {
        Project.ProjectFiles()
            .InFolder("src/Web")
            .ShouldNot()
            .DependOn()
            .InFolder("src/Persistence")
            .AssertPasses();
    }
}
```

The chain reads as one sentence: *project files in folder 'src/Web' should not depend on files in
folder 'src/Persistence'*. When the rule fails, the assertion throws with a report naming each
offending dependency, and `dotnet test` shows it as a failed test.

To analyse a repository other than the current one, pass an explicit location:

```csharp
var location = ProjectLocator.Locate("/path/to/repo");
Project.ProjectFiles(location).Should().Exist().AssertPasses();
```

Next: [The fluent grammar](fluent-grammar.md).
