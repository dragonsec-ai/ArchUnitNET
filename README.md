# ArchUnit.NET - Architecture Testing

<div align="center" name="top">
  <img align="center" src="assets/logo-rounded.png" width="150" height="150" alt="ArchUnit.NET Logo">

<!-- spacer -->
<p></p>

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT) [![Build & tests](https://img.shields.io/github/actions/workflow/status/dragonsec-ai/ArchUnitNET/ci.yml?branch=main&label=build%20%26%20tests)](https://github.com/dragonsec-ai/ArchUnitNET/actions/workflows/ci.yml) [![GitHub stars](https://img.shields.io/github/stars/dragonsec-ai/ArchUnitNET.svg)](https://github.com/dragonsec-ai/ArchUnitNET)<br>
[![NuGet version](https://img.shields.io/nuget/v/ArchUnit.svg?color=007ec6)](https://www.nuget.org/packages/ArchUnit) [![NuGet total downloads](https://img.shields.io/nuget/dt/ArchUnit.svg?label=total%20downloads&color=007ec6)](https://www.nuget.org/packages/ArchUnit)

</div>

Enforce architecture rules in C# and .NET projects. Check dependency directions between folders,
layers and feature slices, detect circular dependencies, enforce naming and location rules, and keep
code metrics under a threshold. Rules are fluent C# chains that read like a sentence an architect
could write, and they run as ordinary tests under xUnit, NUnit or MSTest. One NuGet package, no
configuration.

_Inspired by the amazing ArchUnit library but we are not affiliated with ArchUnit._

[Setup](#-setup) • [Use Cases](#-use-cases) • [Used By](#-used-by) • [Features](#-features) • [Error Messages](#-informative-error-messages) • [Limitations](#-limitations) • [Contributing](#-contributing) • [Migration Guide](docs/guide/migration.md) • [Documentation](https://dragonsec-ai.github.io/ArchUnitNET/)

## ⚡ 5 min Quickstart

### Installation

```bash
dotnet add package ArchUnit
```

Add it to a .NET 10 test project. That one package is the whole library, assertions included.

### Add tests

Add a test class to your test project. This example uses xUnit; the assertions work the same way
under NUnit and MSTest. The entry point locates your project by walking up from the current working
directory to the nearest `.sln` or `.slnx` (or, if there is none, the nearest `.csproj`), so a
test in a repository with a solution at its root sees the whole repository:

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
in folder 'src/Persistence/\*\*'*. When the rule fails, the assertion throws with a report naming each
offending dependency, and `dotnet test` shows it as a failed test.

Globs are anchored: `InFolder("src/Web")` selects the files directly in `src/Web`, and
`InFolder("src/Web/**")` selects its subfolders too (see [Pattern Matching](#-pattern-matching-system)).

Next, keep the source free of cycles and the files short:

```csharp
[Fact]
public void Source_has_no_cycles()
{
    Project.ProjectFiles()
        .InPath("src/**")
        .Should()
        .HaveNoCycles()
        .AssertPasses();
}

[Fact]
public void Files_have_at_most_300_lines_of_code()
{
    Project.Metrics()
        .InFolder("src/**")
        .Count()
        .LinesOfCode()
        .ShouldBeBelowOrEqual(300)
        .AssertPasses();
}
```

`LinesOfCode` counts non-blank source lines.

### CI Integration

The rules run with the rest of your test suite, locally and in your CI pipeline:

```bash
dotnet test
```

A change that breaks a rule fails the test run like any other failing test, so that's basically it.

### Architecture Tests and Coding Agents

A coding agent sees a failing rule like any failing test: the assertion message names every
offending file and dependency (see [Informative Error Messages](#-informative-error-messages)). To
make an agent aware of your rules _before_ it writes code, add a note to your `AGENTS.md` (or
`CLAUDE.md`, ...), for example:

```markdown
## Architecture rules

- Architecture tests (ArchUnit.NET) in `tests/ArchitectureTests/ArchitectureTests.cs` record deliberate design decisions, such as which folders may depend on which. They run with the normal test suite (`dotnet test`).
- If one fails, change the code to satisfy it. Change, skip or loosen a rule only if your task includes that.
```

Adapt the path and the command to your project.

## 🚐 Setup

### Requirements

- The .NET 10 SDK (every project targets `net10.0`).

Your test project must target .NET 10; a .NET 8 or 9 test project cannot reference the package. The
code you analyse is read as a C# source tree and does not need to target .NET 10 itself.

### Installation

The library is on NuGet as [`ArchUnit`](https://www.nuget.org/packages/ArchUnit). Add it to a
.NET 10 test project:

```bash
dotnet add package ArchUnit
```

That one package is the whole library: the entry point `Project.ProjectFiles()` and the other
`Project.*` nouns, plus the assertions. End a rule with `.AssertPasses()` or `.AssertFails()`
(namespace `ArchUnitSharp.Testing`). They work under xUnit, NUnit and MSTest and need no
configuration; `RuleAssert.Passes(rule)` / `RuleAssert.Fails(rule)` are the same assertions as
static calls. The namespaces are `ArchUnitSharp`.

Version 3 replaces the earlier `ArchUnit` 2.4.0-alpha.2 package with a new implementation. It is a
breaking .NET 10 and API transition, not an in-place upgrade: see the
[migration guide](docs/guide/migration.md).

### xUnit, NUnit, MSTest and other frameworks

A passing rule returns normally; a failing one throws `AssertionFailedException`, which every test
framework reports as a failed test. That is the whole integration, so there is no adapter to install
or configure for any framework. The static form works the same way everywhere:

```csharp
RuleAssert.Passes(
    Project.ProjectFiles().InFolder("src/Web/**").ShouldNot().DependOn().InFolder("src/Persistence/**"));
```

`.AssertFails()` / `RuleAssert.Fails(rule)` assert the opposite, which helps when you test a rule
itself. To inspect the outcome yourself, call `Check()`: it returns `IReadOnlyList<Violation>`, and an
empty list means the rule passed.

### Choosing the project root

To analyse a repository other than the current one, pass an explicit location:

```csharp
var location = ProjectLocator.Locate("/path/to/repo");
Project.ProjectFiles(location).Should().Exist().AssertPasses();
```

`ProjectLocator` is in `ArchUnitSharp.Extraction`. `Project.Layers`, `Project.Slices`,
`Project.Graph` and `Project.Metrics` take a location the same way. See
[Getting started](docs/guide/getting-started.md) and [Testing and configuration](docs/guide/testing.md)
for more.

## 🐹 Use Cases

- **Keep a layered application layered.** Name the layers by folder and say which layers each one
  may use. A controller that reaches straight into persistence fails the test.
  [Layers](#layers--a-named-layer-policy)
- **Keep features apart.** Give each feature folder its own slice and forbid dependencies from one
  slice to another, or check every dependency against the arrows of a PlantUML component diagram.
  [Slices](#slices--architecture-by-feature-not-by-layer)
- **Keep frameworks at the edge.** Forbid the domain from using a package namespace such as
  `Newtonsoft.Json`. [Files](#files--what-your-files-may-and-may-not-do)
- **Plan a refactor.** Render the files around a folder as a Mermaid, DOT, D2 or HTML graph and
  share it in code review. [Graph](#graph--a-report-not-a-rule)
- **Keep classes small.** Put a ceiling on method count or lines of code, or measure cohesion and
  the distance from the main sequence before you decide where to split.
  [Metrics](#metrics--thresholds-not-moods)

## 🐲 Example Projects

- **[A test project that uses the NuGet package](eng/package-consumer/ArchitectureTests.cs)**:
  xUnit tests in which a forbidden dependency, a cycle and a long file each fail first and pass
  once the code is fixed. CI packs the library and runs them against that package, outside the
  repository.
- **[ArchUnit.NET's own architecture tests](tests/ArchUnitSharp.Dogfood.Tests/DogfoodArchitectureTests.cs)**:
  the library checks its module rules from [AGENTS.md](AGENTS.md): the kernel stays isolated, the
  domain modules stay apart, and the module graph has no cycles.

## 🏢 Used By

Organizations whose public repositories use the ArchUnit family of libraries:

- **Neo4j Labs** (ArchUnitTS): [neo4j-labs/nams-plugins](https://github.com/neo4j-labs/nams-plugins)
- **ICTU** (ArchUnitPython): [ICTU/quality-time](https://github.com/ICTU/quality-time)
- **GRAIL lab, Université Laval** (ArchUnitPython): [GRAAL-Research/deepparse](https://github.com/GRAAL-Research/deepparse)
- **Intealth** (ArchUnitTS): [intealth-mda/axc](https://github.com/intealth-mda/axc)
- **agridata.ch** (ArchUnitTS): [agridata-ch/frontend](https://github.com/agridata-ch/frontend)
- **Hikari Systems** (ArchUnitRust): [Hikari-Systems/payment-data-service](https://github.com/Hikari-Systems/payment-data-service)

See the [full list in the ArchUnitTS README](https://github.com/LukasNiessen/ArchUnitTS#-used-by).

_Not exhaustive: based only on public GitHub repositories, compiled in December 2026. A listing does not imply endorsement. To be added or removed, please open an issue._

## 🐣 Features

This is an overview of what you can do with ArchUnit.NET: one fluent surface over five modules. The
full documentation — this guide plus a searchable, source-generated API reference for every
public module, class and method — is published at
[dragonsec-ai.github.io/ArchUnitNET](https://dragonsec-ai.github.io/ArchUnitNET/). Its sources are in [docs](docs/index.md).

### Files — what your files may and may not do

```csharp
Project.ProjectFiles()
    .InPath("src/**")
    .Except("src/**/generated/**")
    .Should()
    .HaveNoCycles()
    .AssertPasses();
```

The scope is the subject of the rule. The object of `should depend on files` is the file selection
the subject may or must not depend on; `should depend on external modules` matches the targets of
external edges by module name, the namespace of the framework or package type the code uses
(`System.Net.Http` for `HttpClient`, however the file imports it), so a third-party policy is one
chain:

```csharp
Project.ProjectFiles()
    .InFolder("src/domain/**")
    .ShouldNot()
    .DependOnExternalModules()
    .Matching("Newtonsoft.Json")
    .AssertPasses();
```

`AdhereTo` is a custom rule: a predicate over each selected file's path, name, extension, directory,
full source text and non-blank line count:

```csharp
Project.ProjectFiles()
    .InFolder("src/services/**")
    .Should()
    .AdhereTo(file => file.NonBlankLineCount < 300, "services must stay below 300 non-blank lines")
    .AssertPasses();
```

Naming and location rules use `HaveName`, `BeInFolder` and `BeInPath`. Guide:
[Files](docs/guide/files.md).

### Layers — a named-layer policy

```csharp
Project.Layers()
    .Layer("App").DefinedByFolder("src/App/**")
    .Layer("Models").DefinedByFolder("src/Models/**")
    .WhereLayer("App").MayOnlyDependOnLayers("Models")
    .AssertPasses();
```

A policy accumulates declarations and rules and is checked as a whole. The allowlist
`may only depend on layers(...)` permits exactly the named layers — intra-layer dependencies are
always allowed, and with no arguments the layer is sealed. The blocklist `may not depend on
layers(...)` forbids the named layers. Guide: [Layers](docs/guide/layers.md).

### Slices — architecture by feature, not by layer

```csharp
Project.Slices()
    .DefinedBy("src/features/(**)/*.cs")
    .ShouldNot()
    .ContainDependency("src/features/**", "src/legacy/**")
    .AssertPasses();
```

`defined by` names each file's slice from the text a `(**)` capture matches. Rules assert
dependencies between slices, and `adhere to diagram` checks the actual slicing against a PlantUML
component diagram:

```csharp
Project.Slices()
    .DefinedBy("src/features/(**)/*.cs")
    .Should()
    .IgnoringExternalSlices()
    .AdhereToDiagram("""
        @startuml
        component [auth]
        component [search]
        [auth] --> [search]
        @enduml
        """)
    .AssertPasses();
```

`AdhereToDiagramInFile(path)` reads the diagram from a file instead (a relative path is resolved
against the current working directory). `ToPlantUml()` and `ExportAsPlantUml(path)` render the
slicing itself as a PlantUML component diagram. Guide: [Slices](docs/guide/slices.md).

### Graph — a report, not a rule

```csharp
string mermaid = Project.Graph()
    .FocusingOn("src/Web/**", depth: 2)
    .CollapsedToFolderDepth(2)
    .Titled("Web and its neighbourhood")
    .ToMermaid();
```

Build a snapshot with `Build()`, render it with `to dot`, `to mermaid`, `to d2`, `to csv`, `to json`
or `to html`, or write a format to disk with `export as dot(path)` and its siblings. The options
narrow the scope (`focusing on`, `reachable from`, `dependents of`), include external or self
dependencies, and collapse file labels. Guide: [Graph](docs/guide/graph.md).

### Metrics — thresholds, not moods

```csharp
Project.Metrics()
    .InFolder("src/**")
    .Count()
    .MethodCount()
    .ShouldBeBelow(20)
    .AssertPasses();
```

A metric rule reads each selected file's source to measure it: the count section (`method count`,
`field count`, `lines of code`, `statements`, `imports`, `classes`, `interfaces`), the cohesion
section (the `lcom96a` … `lcom*` family), the distance section (Robert C. Martin's `abstractness`,
`instability`, `distance from main sequence`, `coupling factor`, `normalised distance`, plus the
`not in zone of pain` / `not in zone of uselessness` guards), and `custom metric(name, description,
calculation)` for a rule over a value of your own. Each section also exports its measurements as an
HTML report: `export as html(path)`. Guide: [Metrics](docs/guide/metrics.md).

## 🔎 Pattern Matching System

Selectors take globs. Each selector matches a different part of a file's project-relative path,
which always uses forward slashes:

| Selector | Matches | For `src/Models/Car.cs` |
| --- | --- | --- |
| `WithName(glob)` | the file's name, no directory part | `Car.cs` |
| `InFolder(glob)` | the file's path with its name removed | `src/Models` |
| `InPath(glob)` | the whole path, folders and name | `src/Models/Car.cs` |
| `InFile(glob)` | the path without its extension, every separator turned into a dot | `src.Models.Car` |

### Glob syntax

- `*` matches any run of characters within one path segment.
- `**` matches any number of path segments, including none.
- `?` matches exactly one character within a segment.
- `[...]` is a character class; `[!...]` negates it.
- `(**)` is the capturing form of `**`. Slices use it to name each slice.

A glob matches the whole candidate, not a substring, and matching is case-sensitive. A trailing `/**`
includes the base path itself, so `InFolder("src/Web/**")` selects `src/Web` and everything beneath
it, while `InFolder("src/Web")` selects only the files directly in `src/Web`. A backslash in a glob
counts as a forward slash, so a rule behaves the same on every operating system.

### Combining and excluding

Selectors combine with AND. Each selector's `Except("glob")` (or `Except(Filter)`) companion narrows
that one selector, as in `.InPath("src/**").Except("src/**/generated/**")`. External modules are
matched by name with `Matching(glob)`, and repeated `Matching` calls combine with OR. Slices are
defined with a `(**)` capture, as in `DefinedBy("src/features/(**)/*.cs")`, or with the first capture
group of a regular expression, `DefinedByRegex(pattern)`.

A selection that matches nothing fails the rule instead of passing (see
[The Fluent Grammar](#-the-fluent-grammar)), so a typo in a glob is caught. Glob, exclusion and
slice-pattern semantics are not yet aligned with ArchUnitTS in every detail
([issue #54](https://github.com/dragonsec-ai/ArchUnitNET/issues/54)).

## 🧩 The Fluent Grammar

A rule reads as a sentence an architect could write:

```
project files in folder 'src/Web' should not depend on files in folder 'src/Persistence'
```

Every rule is one chain: `ENTRY → SCOPE → MOOD → PREDICATE → OBJECT → TERMINAL`. Exactly one entry,
one mood, one predicate and one terminal; scopes and objects chainable.

- **Entry.** `project files` / `files`, `project layers` / `layers`, `project slices` / `slices`,
  `project graph` / `graph`, `project metrics` / `metrics`.
- **Scope.** The selectors are prepositional: `with name`, `in folder`, `in path`, `in file`, and the
  metrics module's `for classes matching`. Selectors combine with AND; the `except` companion
  excludes from the most recently applied selector.
- **Mood.** `should` and `should not` on the files and slices surfaces; `may only depend on layers`
  and `may not depend on layers` on the layers surface; the metrics threshold predicates carry the
  mood themselves.
- **Predicate.** `should exist`, `should have name`, `should be in folder`, `should be in path`,
  `should depend on files`, `should depend on external modules`, `should adhere to`,
  `should have no cycles`, `should contain dependency`, `should adhere to diagram`.
- **Object.** A file selection with the scope's selectors, or an external-module selection with
  `matching` (repeats combine with OR).
- **Terminal.** `Check(CheckOptions?)` returns `IReadOnlyList<Violation>` — an empty list means the
  rule passed — or the report terminals `to ...()` / `export as ...(path)` render data.

Two properties every rule inherits:

- **A rule that matches nothing is a violation, not a pass.** The empty-test guard reports an
  `EmptyTestViolation` unless `CheckOptions.AllowEmptyTests` is set, so a typo in a glob is a
  failure, never a silent pass.
- **Builders are immutable.** A half-built chain can be stored in a variable and branched, and two
  branches never see each other's selectors.

The word choice is fixed: a `should equal` or `should be at most` is a defect. The six threshold
predicates are exactly `should be below`, `should be above`, `should be`,
`should be below or equal to`, `should be above or equal to`, and `should satisfy`.

Guide: [The fluent grammar](docs/guide/fluent-grammar.md).

## 📢 Informative Error Messages

When a rule fails, `.AssertPasses()` throws `AssertionFailedException`. Its message has one line per
violation and names the files involved, so you or a coding agent know where to look. This is
`dotnet test` with the quickstart rule failing:

```
  Failed ArchitectureTests.Web_must_not_depend_on_Persistence [132 ms]
  Error Message:
   ArchUnitSharp.Testing.AssertionFailedException : File 'src/Web/CheckoutController.cs' must not depend on 'src/Persistence/OrderRepository.cs'.
File 'src/Web/OrdersController.cs' must not depend on 'src/Persistence/OrderRepository.cs'.
```

Each kind of rule has its own sentence. A cycle, a layer violation and a metric read like this:

```
Cycle: src/Orders/Order.cs → src/Receipts/Receipt.cs → src/Orders/Order.cs
Layer 'Web' must not depend on layer 'Persistence': 'src/Web/OrdersController.cs' depends on 'src/Persistence/OrderRepository.cs'.
File 'src/Web/OrdersController.cs': lines of code is 6; should be below 5.
```

A rule whose selection matched nothing fails with the empty-test message, so a typo such as
`src/Wbe` does not pass silently:

```
The rule matched nothing: project files in folder 'src/Wbe' should not depend on files in folder 'src/Persistence'.
```

Messages name files, not line numbers. They are plain text without colour codes, so they read the
same in a terminal, a CI log or an agent's context; `Colouriser` (in `ArchUnitSharp.Testing`) colours
a result if you want ANSI colour. To work with violations as data instead, call `Check()`: each
`Violation` carries the offending files, edge, cycle or value.

## 📝 Debug Logging & Configuration

`.AssertPasses()`, `.AssertFails()` and `Check()` take an optional `CheckOptions` (namespace
`ArchUnitSharp.Common.Extraction`); `null` means the defaults.

| Property | Default | What it controls |
| --- | --- | --- |
| `AllowEmptyTests` | `false` | whether a rule that matches nothing is allowed to pass; when `false` it is an `EmptyTestViolation` |
| `Logging` | `None` | how much a check logs while it runs; levels are `None`, `Debug`, `Info`, `Warn`, `Error`. With `Warn`, `Info` or `Debug` the log also lists the graph's diagnostics: what the analysis could not resolve, such as an unrestored project |
| `LogFile` | `null` | the optional file a check's log is written to, so a CI run can archive the log as a build artifact |
| `ClearCache` | `false` | whether the extraction cache is bypassed so the graph is rebuilt from source |
| `IgnoreTestCode` | `false` | whether files in test folders, and their dependencies, are excluded from the analysis |
| `IgnoreGeneratedCode` | `false` | whether generated source files (such as `*.g.cs` and `*.designer.cs`), and their dependencies, are excluded |

```csharp
var options = new CheckOptions
{
    Logging = LoggingLevel.Debug,
    LogFile = new LogFileOptions { Directory = "logs" },
};

Project.ProjectFiles()
    .InFolder("src/Web/**")
    .ShouldNot()
    .DependOn()
    .InFolder("src/Persistence/**")
    .AssertPasses(options);
```

Logging is off by default, and a check writes its log only to a file: with `LogFile` set, each check
writes a timestamped file such as `logs/archunit-20260831-214630.log`, creating the directory. Allow
empty tests only when an empty result is genuinely valid.

The dependency graph is extracted once per project and cached for the rest of the process. If your
tests edit source files between checks, call `GraphCache.Clear()` (namespace `ArchUnitSharp.Extraction`)
to rebuild it, or set `ClearCache` for one check. `ClearCache`, `IgnoreTestCode` and
`IgnoreGeneratedCode` choose the graph a check runs against, for every rule an entry point
(`Project.*`) builds; a graph report takes them from `WithCheckOptions(options)`. The two toggles
filter the one cached graph rather than rebuilding it.

Failures that are not rule outcomes throw: `TechnicalError` for a project that cannot be located or a
file that cannot be read or written, `UserError` for a malformed pattern or diagram. Guide:
[Testing and configuration](docs/guide/testing.md).

## 🔲 Core Modules

ArchUnit.NET has the following modules. All of them ship in the one `ArchUnit` package.

| Module | Description | Links |
| --- | --- | --- |
| **Files** | File and folder based rules: cycles, naming, location, dependencies, custom predicates | [`src/ArchUnitSharp.Files/`](src/ArchUnitSharp.Files/) • [Guide](docs/guide/files.md) |
| **Layers** | A named-layer policy: allowlists and blocklists over groups of files | [`src/ArchUnitSharp.Layers/`](src/ArchUnitSharp.Layers/) • [Guide](docs/guide/layers.md) |
| **Slices** | Architecture by feature: slicing patterns, forbidden dependencies, PlantUML adherence | [`src/ArchUnitSharp.Slices/`](src/ArchUnitSharp.Slices/) • [Guide](docs/guide/slices.md) |
| **Graph** | Dependency-graph reports in six output formats | [`src/ArchUnitSharp.Graph/`](src/ArchUnitSharp.Graph/) • [Guide](docs/guide/graph.md) |
| **Metrics** | Count, cohesion (LCOM), distance and custom metrics, with threshold rules and HTML reports | [`src/ArchUnitSharp.Metrics/`](src/ArchUnitSharp.Metrics/) • [Guide](docs/guide/metrics.md) |
| **Testing** | `.AssertPasses()` / `.AssertFails()` and the static `RuleAssert` helper | [`src/ArchUnitSharp.Testing/`](src/ArchUnitSharp.Testing/) • [Guide](docs/guide/testing.md) |

Beneath them, `ArchUnitSharp.Extraction` reads the C# source tree, `ArchUnitSharp.Projection` does
the pure graph work and `ArchUnitSharp.Common` is the shared kernel. `ArchUnitSharp` is the public
surface with the `Project.*` entry points. [AGENTS.md](AGENTS.md) describes the layout and its
dependency rules.

## 🕵️ Technical Deep Dive

ArchUnit.NET is a fluent, chainable rule DSL over a graph of your project's files and their
dependencies, in the spirit of ArchUnit. The library analyses a project's C# source tree into a
file-to-file dependency graph and lets a test project assert rules over that graph — that files sit
where they should, that layers only depend on the layers they may, that slices stay free of
forbidden cross-feature edges, that metrics stay under a threshold. It compiles each project the way
the SDK would (its global and implicit usings, preprocessor symbols, and framework, package and
project references) and binds every type and member the code uses with Roslyn, so an edge runs from
the file that uses a type to the file that declares it. [What the graph sees](#what-the-graph-sees)
has the details.

Every file gets a self-edge, so a file with no dependencies still appears in the graph, and parallel
edges are merged. Globs compile to a regular expression in exactly one place. Violations carry data,
not prose; the message text is built in `ArchUnitSharp.Testing`. [AGENTS.md](AGENTS.md) lists these
invariants.

### What the graph sees

A file depends on a type when its code uses the type: names it anywhere (a declaration, `new`, a
cast, `typeof`, `nameof`, an attribute, a pattern, a generic argument or constraint, a fully
qualified name), calls or reads one of its members (constructors, methods, extension methods,
properties, fields, events, indexers, operators, enum constants), or holds a value of it whose type
the compiler infers (`var`, a lambda parameter, an inferred generic argument). The edge goes to the
file that declares the type or member (for a partial type, the part that declares the member), or,
for a framework or package type, to its namespace. An unused `using` creates no edge, a `global
using` or an SDK implicit using is charged to the files that use it, and a project only sees the
projects it references.

- **Restore before you test.** Package types come from the project's last restore
  (`obj/project.assets.json`); `dotnet test` restores first. When something cannot be resolved (an
  unrestored project, a missing reference assembly, a file that cannot be bound completely), the
  graph keeps every edge it can and reports a diagnostic: set `CheckOptions.Logging` to
  `LoggingLevel.Warn` or lower to see them in the log.
- **MSBuild is evaluated, not run.** The library reads project files, `Directory.Build.props` /
  `.targets` and their imports itself (properties, conditions, `Choose`, `Using`, `Compile`,
  `ProjectReference`, `PackageReference` and `FrameworkReference` items). Targets that add sources
  or usings while building are not run. A multi-targeting project is bound for its newest target
  framework.
- **Razor and Blazor files are invisible**, and types that a source generator emits are not seen:
  a reference to them creates no edge rather than a guessed one.
- **Files under no project** are bound together against the running .NET's framework.
- **Ignore comments.** `// archunit: ignore` at the end of a line, or alone on the line above it,
  leaves that line's references out of the graph; `// archunit: ignore MyApp.Legacy` leaves out only
  the references into that namespace or below it.

### ArchUnit.NET uses ArchUnit.NET

The [dogfood suite](tests/ArchUnitSharp.Dogfood.Tests/DogfoodArchitectureTests.cs) runs the library
against its own source and enforces the module rules from [AGENTS.md](AGENTS.md): the kernel stays
isolated, the domain modules stay apart, nothing depends on the public surface, and the module
dependency graph is acyclic. CI runs it as a separate job.

## 🚧 Limitations

What is not implemented yet:

- **Some predicates are positive-mood only.** `should have no cycles` (files) and `should adhere to
  diagram` (slices) have no `should not` form.
- **No `functions` count metric.** C# has no file-level function distinct from a type member, so the
  metric the siblings carry is skipped rather than faked.
- **`Metrics<T>()` is not supported.** The type-scoped entry points (`Project.Metrics<T>()` /
  `Project.ProjectMetrics<T>()`) are not implemented and reject the call with a `UserError` naming the
  type, so a rule written against a type can never silently pass without measuring it. Measure a
  class's source file instead: `Project.Metrics().ForClassesMatching("*.OrderService")`.
- **`except` is limited.** It narrows the files and metrics selectors and the depend-on objects;
  layer definitions, slice definitions and graph report options do not take it.

See also the [limitations guide](docs/guide/limitations.md). Features of the previous
implementation that are deferred, such as slice-level cycles, architecture presets, JSON
configuration and baselines, are listed in the
[migration guide](docs/guide/migration.md#legacy-feature-status).

## 🦊 Contributing

The implementation was built with the [ArchUnitDev](https://github.com/RobeyBeswick/ArchUnitDev)
loop. Development conventions are in [AGENTS.md](AGENTS.md). Known correctness limitations and
the migration work are tracked in [this repository's issues](https://github.com/dragonsec-ai/ArchUnitNET/issues).
Deviations from the conventions are recorded in [NOTES.md](NOTES.md).

With the .NET 10 SDK, these are the build, lint and test steps CI runs:

```bash
dotnet restore ArchUnitSharp.sln
dotnet build ArchUnitSharp.sln --no-restore
dotnet format ArchUnitSharp.sln --verify-no-changes --no-restore
dotnet test ArchUnitSharp.sln --no-restore
```

`dotnet test tests/ArchUnitSharp.Dogfood.Tests` runs the dogfood suite on its own.
[Building and releasing packages](docs/guide/release.md) covers packing and the release workflow.

## 💟 Community

### Contributors

<a href="https://github.com/dragonsec-ai/ArchUnitNET/graphs/contributors">
  <img src="https://contrib.rocks/image?repo=dragonsec-ai/ArchUnitNET" />
</a>

### Questions

Found a bug? Want to discuss a feature? Open an [issue on GitHub](https://github.com/dragonsec-ai/ArchUnitNET/issues).

If ArchUnit.NET helps your project, please consider starring the repository 💚

## 📄 License

MIT. See [LICENSE](LICENSE).
