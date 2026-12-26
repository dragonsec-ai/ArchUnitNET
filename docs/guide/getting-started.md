---
title: Getting started
---

# Getting started

## Requirements

The .NET 10 SDK. Every project targets `net10.0`.

## Install

The library is on NuGet as [`ArchUnit`](https://www.nuget.org/packages/ArchUnit). Add it to your
test project:

```
dotnet add package ArchUnit
```

`ArchUnit` contains the whole library: the entry point `Project.ProjectFiles()` and the other
`Project.*` nouns, plus the assertions. End a rule with `.AssertPasses()` or `.AssertFails()`
(namespace `ArchUnitSharp.Testing`). They work with every test framework and need no
configuration; `RuleAssert.Passes(rule)` / `RuleAssert.Fails(rule)` are the same assertions as
static calls.

## A first rule in ten lines

A rule is checked from a test. The entry point locates your project by walking up from the current
working directory to the nearest `.sln`, `.slnx` or `.csproj`, so a test under the repository root sees the
whole repository:

```csharp
using ArchUnitSharp;
using ArchUnitSharp.Extraction;
using ArchUnitSharp.Testing;
using Xunit;

public class ArchitectureTests
{
    [Fact]
    public void Web_must_not_depend_on_Persistence()
    {
        Project.ProjectFiles()
            .InFolder("src/Web/**")
            .ShouldNot()
            .DependOn()
            .InFolder("src/Persistence/**")
            .AssertPasses();
    }
}
```

The chain reads as one sentence: *project files in folder 'src/Web/\*\*' should not depend on files
in folder 'src/Persistence/\*\*'*. `src/Web/**` is the folder and everything below it; `src/Web`
alone selects only the files directly in that folder. When the rule fails, the assertion throws with
a report naming each offending dependency, and `dotnet test` shows it as a failed test.

A dependency is a type or member the code actually uses, bound by the compiler: a fully qualified
name, a type of the same namespace, a `global using` or an SDK implicit using all count, and an
unused `using` does not. See [What the graph sees](limitations.md#what-the-graph-sees).

To analyse a repository other than the current one, pass an explicit location:

```csharp
var location = ProjectLocator.Locate("/path/to/repo");
Project.ProjectFiles(location).Should().Exist().AssertPasses();
```

Next: [The fluent grammar](fluent-grammar.md).
