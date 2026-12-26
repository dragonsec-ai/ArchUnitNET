#!/usr/bin/env python3
"""Inspect the entire package graph and test it from outside the source checkout."""

import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile


def require(condition, message):
    if not condition:
        raise SystemExit(message)


# One package ships the whole library: ArchUnit bundles every module assembly, so users
# install one package. Its AssertPasses()/AssertFails() work under every test framework.
PACKAGES = {
    "ArchUnit": {
        "assemblies": [
            "ArchUnitSharp",
            "ArchUnitSharp.Common",
            "ArchUnitSharp.Extraction",
            "ArchUnitSharp.Files",
            "ArchUnitSharp.Graph",
            "ArchUnitSharp.Layers",
            "ArchUnitSharp.Metrics",
            "ArchUnitSharp.Projection",
            "ArchUnitSharp.Slices",
            "ArchUnitSharp.Testing",
        ],
        "internal_dependencies": set(),
        "external_dependencies": {"Microsoft.CodeAnalysis.CSharp"},
    },
}

# Source projects that are deliberately not packed. The xUnit-native adapter stays in the
# repository, but the package's framework-agnostic assertions cover xUnit as well.
UNPACKED = {"ArchUnitSharp.Testing.Xunit"}


def inspect_packages(repository, feed, version, require_license):
    projects = {p.stem for p in (repository / "src").glob("*/*.csproj")}
    require(UNPACKED <= projects, f"Unknown unpacked projects: {UNPACKED - projects}")
    projects -= UNPACKED
    shipped = [assembly for package in PACKAGES.values() for assembly in package["assemblies"]]
    require(sorted(shipped) == sorted(projects), f"Every source project must ship in exactly one package. Unshipped: {projects - set(shipped)}; unknown: {set(shipped) - projects}")
    expected = {f"{identity}.{version}.nupkg" for identity in PACKAGES}
    actual = {p.name for p in feed.glob("*.nupkg")}
    require(actual == expected, f"Package set mismatch. Missing: {expected - actual}; unexpected: {actual - expected}")
    namespace = {"n": "http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"}
    for identity, spec in PACKAGES.items():
        with zipfile.ZipFile(feed / f"{identity}.{version}.nupkg") as package:
            names = package.namelist()
            nuspecs = [n for n in names if n.endswith(".nuspec")]
            require(len(nuspecs) == 1, f"{identity}: expected one manifest")
            document = ET.fromstring(package.read(nuspecs[0]))
            # NuGet's schema namespace varies with the metadata features in use.
            namespace["n"] = document.tag.partition("}")[0].removeprefix("{")
            metadata = document.find("n:metadata", namespace)
            require(metadata is not None, f"{identity}: missing metadata")
            text = lambda name: metadata.findtext(f"n:{name}", namespaces=namespace)
            require(text("id") == identity and text("version") == version, f"{identity}: wrong identity/version")
            require("Robey Beswick" in (text("authors") or ""), f"{identity}: missing original-author attribution")
            require(text("readme") == "README.md" and "README.md" in names, f"{identity}: missing README")
            readme = package.read("README.md").decode("utf-8")
            require(readme.strip(), f"{identity}: empty README")
            # nuget.org escapes raw HTML, so a tag would show as literal text. Code is exempt.
            prose = re.sub(r"`[^`\n]*`", "", re.sub(r"```.*?```", "", readme, flags=re.S))
            html = re.search(r"<!--|</?[A-Za-z][A-Za-z0-9-]*(?:\s[^<>]*)?/?>", prose)
            require(html is None, f"{identity}: the packed README contains raw HTML ({html.group(0) if html else ''}), which nuget.org shows as text")
            require(text("icon") == "icon.png" and "icon.png" in names, f"{identity}: missing package icon")
            repository_metadata = metadata.find("n:repository", namespace)
            require(repository_metadata is not None and repository_metadata.get("url") == "https://github.com/dragonsec-ai/ArchUnitNET", f"{identity}: incorrect repository")
            libraries = {n for n in names if n.startswith("lib/")}
            expected_libraries = {f"lib/net10.0/{assembly}.{extension}" for assembly in spec["assemblies"] for extension in ("dll", "xml")}
            require(libraries == expected_libraries, f"{identity}: library files differ. Missing: {expected_libraries - libraries}; unexpected: {libraries - expected_libraries}")
            require(not any(".Tests" in name for name in names), f"{identity}: test artifacts leaked")
            if require_license:
                license_node = metadata.find("n:license", namespace)
                require(license_node is not None and license_node.get("type") == "expression" and license_node.text == "MIT", f"{identity}: publication requires the MIT license expression")
                require("LICENSE" in names and package.read("LICENSE").strip(), f"{identity}: missing license text")
            groups = metadata.findall("n:dependencies/n:group", namespace)
            require(len(groups) == 1 and groups[0].get("targetFramework") == "net10.0", f"{identity}: unexpected framework groups")
            dependencies = {d.get("id"): d.get("version") for d in groups[0].findall("n:dependency", namespace)}
            internal = {name for name in dependencies if name in PACKAGES or name.startswith("ArchUnitSharp")}
            require(internal == spec["internal_dependencies"], f"{identity}: incorrect internal dependencies: {internal}")
            for dependency in internal:
                require(dependencies[dependency] in (version, f"[{version}, )", f"[{version},)"), f"{identity}: incorrect dependency version for {dependency}")
            external = set(dependencies) - internal
            require(external == spec["external_dependencies"], f"{identity}: unexpected external dependencies: {external}")
    print(f"Inspected {len(expected)} package(s) at {version}.", flush=True)
    return set(PACKAGES)


def test_consumer(repository, feed, version, identities, public):
    with tempfile.TemporaryDirectory(prefix="archunit-package-consumer-") as temporary:
        root = Path(temporary).resolve()
        require(not root.is_relative_to(repository), "Consumer must be outside the repository.")
        consumer = root / "consumer"
        shutil.copytree(repository / "eng/package-consumer", consumer, ignore=shutil.ignore_patterns("bin", "obj"))
        configuration = ET.Element("configuration")
        sources = ET.SubElement(configuration, "packageSources")
        ET.SubElement(sources, "clear")
        if not public:
            ET.SubElement(sources, "add", key="local", value=str(feed))
        ET.SubElement(sources, "add", key="nuget", value="https://api.nuget.org/v3/index.json")
        mapping = ET.SubElement(configuration, "packageSourceMapping")
        if not public:
            local = ET.SubElement(mapping, "packageSource", key="local")
            ET.SubElement(local, "package", pattern="ArchUnit")
        remote = ET.SubElement(mapping, "packageSource", key="nuget")
        ET.SubElement(remote, "package", pattern="*")
        fallback = ET.SubElement(configuration, "fallbackPackageFolders")
        ET.SubElement(fallback, "clear")
        config_path = root / "NuGet.config"
        ET.ElementTree(configuration).write(config_path, encoding="unicode")
        environment = dict(os.environ, NUGET_PACKAGES=str(root / "packages"))
        common = [f"-p:ArchUnitPackageVersion={version}"]
        dotnet = os.environ.get("DOTNET", "dotnet")
        subprocess.run([dotnet, "restore", "PackageConsumer.csproj", "--configfile", str(config_path), "--no-cache", "-p:RestoreFallbackFolders=", *common], cwd=consumer, env=environment, check=True)
        assets = json.loads((consumer / "obj/project.assets.json").read_text())
        require(all(library["type"] == "package" for library in assets["libraries"].values()), "Consumer restored a project reference.")
        for identity in identities:
            require(f"{identity}/{version}" in assets["libraries"], f"Consumer is missing {identity}/{version}")
        subprocess.run([dotnet, "test", "PackageConsumer.csproj", "-c", "Release", "--no-restore", *common], cwd=consumer, env=environment, check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--packages", type=Path, default=Path("artifacts/packages"))
    parser.add_argument("--version", required=True)
    parser.add_argument("--require-license", action="store_true")
    parser.add_argument("--inspect-only", action="store_true")
    parser.add_argument("--public", action="store_true", help="Restore from public NuGet after publication instead of the local feed.")
    args = parser.parse_args()
    require(re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?", args.version), "Expected a plain SemVer release version.")
    repository = Path(__file__).resolve().parent.parent
    feed = args.packages.resolve()
    identities = inspect_packages(repository, feed, args.version, args.require_license)
    if not args.inspect_only:
        test_consumer(repository, feed, args.version, identities, args.public)


if __name__ == "__main__":
    main()
