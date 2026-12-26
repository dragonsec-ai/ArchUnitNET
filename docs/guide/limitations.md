---
title: Limitations
---

# What is not implemented yet

- **Some predicates are positive-mood only.** `should have no cycles` (files) and `should adhere to
  diagram` (slices) have no `should not` form.
- **No `functions` count metric.** C# has no file-level function distinct from a type member, so the
  metric the siblings carry is skipped rather than faked.
- **`except` is limited.** It narrows the files and metrics selectors and the depend-on objects;
  layer definitions, slice definitions and graph report options do not take it.

## What the graph sees

Each project is compiled the way the SDK would compile it (its global and implicit usings,
preprocessor symbols, and framework, package and project references), and every type and member the
code uses is bound with Roslyn. A file depends on a type when its code uses the type: names it
anywhere (a declaration, `new`, a cast, `typeof`, `nameof`, an attribute, a pattern, a generic
argument or constraint, a fully qualified name), calls or reads one of its members (constructors,
methods, extension methods, properties, fields, events, indexers, operators, enum constants), or
holds a value of it whose type the compiler infers (`var`, a lambda parameter, an inferred generic
argument). The edge goes to the file that declares the type or member (for a partial type, the part
that declares the member), or, for a framework or package type, to its namespace.

An unused `using` creates no edge, a `global using` or an SDK implicit using is charged to the files
that use it, and a project only sees the projects it references.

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
- **Razor and Blazor files are invisible**, and types that a source generator emits are not seen: a
  reference to them creates no edge rather than a guessed one.
- **Files under no project** are bound together against the running .NET's framework.
- **Cost.** Binding is a compiler pass over the code without emitting anything. The first check in
  a test run pays it once per project root; a 366,000-line solution (jellyfin, 43 projects) takes
  about 7 to 9 seconds on 18 cores and up to 1 GB of memory.

## Contributing

The implementation was built with the [ArchUnitDev](https://github.com/RobeyBeswick/ArchUnitDev)
loop. The [canonical issue queue](https://github.com/dragonsec-ai/ArchUnitNET/issues) tracks known
correctness limitations and the roadmap. Development conventions are in
[AGENTS.md](https://github.com/dragonsec-ai/ArchUnitNET/blob/main/AGENTS.md), and deviations from
them are recorded in
[NOTES.md](https://github.com/dragonsec-ai/ArchUnitNET/blob/main/NOTES.md).
