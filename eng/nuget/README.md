# ArchUnit for .NET

Enforce architecture rules in C# and .NET projects. Check dependency directions between folders,
layers and feature slices, detect circular dependencies, enforce naming and location rules, and keep
code metrics under a threshold. Rules are fluent C# chains that read like a sentence an architect
could write, and they run as ordinary tests under xUnit, NUnit or MSTest.

## Install

```bash
dotnet add package ArchUnit
```

Add it to a .NET 10 test project. This one package is the whole library, assertions included.

## Quickstart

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

`Project.ProjectFiles()` finds your code by walking up from the test's working directory to the
nearest `.sln` or `.slnx` (or, without one, the nearest `.csproj`). When the rule fails, the test
fails with a report that names each offending dependency.

## Learn more

- [Documentation](https://dragonsec-ai.github.io/ArchUnitNET/): layers, slices, cycles, naming
  rules, metrics and graph reports
- [README on GitHub](https://github.com/dragonsec-ai/ArchUnitNET#readme): the full feature tour
- [Migration guide](https://github.com/dragonsec-ai/ArchUnitNET/blob/main/docs/guide/migration.md):
  moving from the earlier `ArchUnit` 2.4.0-alpha.2 package

ArchUnit for .NET is MIT-licensed.
