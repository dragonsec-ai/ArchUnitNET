# Building and releasing packages

One NuGet package, `ArchUnit`, ships the library (currently `3.1.0`, targeting .NET 10). It
contains every module assembly (`ArchUnitSharp`, `.Common`, `.Extraction`, `.Files`, `.Graph`,
`.Layers`, `.Metrics`, `.Projection`, `.Slices` and `.Testing`) with its XML documentation. The
modules are bundled rather than published as separate packages, so users install one package and
no `ArchUnitSharp.*` IDs exist on nuget.org. Its only dependency is `Microsoft.CodeAnalysis.CSharp`.

Only that project is packable (`src/Directory.Build.props` defaults to non-packable). The xUnit
adapter project (`ArchUnitSharp.Testing.Xunit`) stays unpacked: the package's `AssertPasses()` /
`AssertFails()` already work under every test framework. The original implementation is
attributed to Robey Beswick in the package metadata.

The package README is `eng/nuget/README.md`, not the repository README: nuget.org shows raw
HTML as text, and the repository README opens with an HTML logo block. Keep it plain Markdown with
absolute links; the verifier rejects HTML tags in it.

## Local verification

With .NET 10 and Python 3.9 or newer:

```sh
dotnet restore ArchUnitSharp.sln -p:Version=3.1.0
dotnet build ArchUnitSharp.sln -c Release --no-restore -p:Version=3.1.0
dotnet format ArchUnitSharp.sln --verify-no-changes --no-restore
dotnet test ArchUnitSharp.sln -c Release --no-build --no-restore -p:Version=3.1.0
dotnet pack ArchUnitSharp.sln -c Release --no-build --no-restore -p:Version=3.1.0 -o artifacts/packages
python eng/verify-packages.py --version 3.1.0 --require-license
```

Use an empty output directory when changing versions: the verifier rejects unexpected
or missing packages. It checks that every source project except the deliberately unpacked
adapter ships in the package, and inspects the ID, version, dependencies, the exact net10.0 DLL
and XML documentation set, repository metadata, README (present, and free of raw HTML), license and attribution. It then copies
the consumer test project outside this checkout, uses a fresh NuGet package cache, maps the
`ArchUnit` ID exclusively to the local feed, and restores external dependencies from nuget.org.
No project references or source-built DLL paths are permitted in that consumer.

The consumer tests forbidden dependencies, cycles and LOC limits through failure and
repair, plus layer/slice/graph examples. CI repeats package consumption on Linux, Windows
and macOS. This is a prerequisite for release, not a claim of complete platform coverage.

## License

The library is MIT-licensed, like the other ArchUnit ports. Shared package metadata declares the
`MIT` license expression and ships the root `LICENSE` text, and the publication job checks both.

## Workflow

The `prepare or publish packages` workflow is manual. Its default `publish=false` runs
formatting, the full test suite, package inspection and the isolated consumer, and retains
the exact package artifacts. Review these before enabling publication.

For publication, run from `main` with the approved version and `publish=true`. Configure
the repository's `nuget` environment and its `NUGET_API_KEY` with publishing rights for
`ArchUnit`. The job downloads the already-tested artifacts, checks the license, pushes them and
checks installation from public NuGet with a fresh cache. Indexing retries are bounded; inspect
failures rather than declaring a successful publication merely from a push response.

Without an API key, run the workflow with `publish=false`, upload its `nuget-packages` artifact at
<https://www.nuget.org/packages/manage/upload>, and once nuget.org has validated and indexed it,
run `python eng/verify-packages.py --version <version> --require-license --public`.

Keep historical NuGet download totals labelled as historical.
