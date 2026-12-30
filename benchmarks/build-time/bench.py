"""Time clean, no-change, and model-edit builds of a solution with several generating projects.

Usage: python3 -I benchmarks/build-time/bench.py [--runs N] [--versions V ...] [--output FILE]

Scaffolds the solution in a temporary directory against the packages `just pack` produced, or
against the released versions given with --versions. Times vary with the machine, so the script
only reports them. Which projects run the Smithy CLI or refill their Maven cache does not: it
exits 1 when other projects generate than each kind of build needs, or when a no-change build or
model edit of the local packages refills a cache.
"""

import argparse
import json
import os
import platform
import re
import shutil
import statistics
import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
PACKAGES = REPO / "artifacts" / "packages"
LOCAL = "0.0.0-SNAPSHOT"

SERVICES = ["Orders", "Payments", "Inventory"]
RESOURCES = ["Widget", "Gadget", "Bucket", "Cluster", "Queue", "Topic"]

# The projects each kind of build must run the Smithy CLI for.
ALL_GENERATING = {"Common"} | {
    f"{service}.{kind}"
    for service in SERVICES
    for kind in ("Contracts", "Client", "Server")
}
EXPECTED = {
    "clean": ALL_GENERATING,
    "no change": set(),
    # The edited contracts project and the two that generate from its model.
    "model edit": {
        f"{SERVICES[0]}.{kind}" for kind in ("Contracts", "Client", "Server")
    },
}

# Clean builds are left out: they delete obj/, where the local version keeps its cache.
KEEPS_CACHES = {"no change", "model edit"}

COMMON_MODEL = """$version: "2"
namespace bench.common

@error("client")
@httpError(404)
structure NotFound {
    @required
    message: String
}

map Tags {
    key: String
    value: String
}
"""

COMMON_BUILD_FILE = '{ "version": "1.0", "sources": ["model"] }\n'


def service_build_file(smithy_version):
    dependency = f"software.amazon.smithy:smithy-validation-model:{smithy_version}"
    return json.dumps(
        {
            "version": "1.0",
            "sources": ["model"],
            "maven": {"dependencies": [dependency]},
        }
    )


DIRECTORY_PROPS = """<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
"""


def service_model(service, revision=0):
    """A restJson1 service with four operations per resource; each revision adds a member."""
    operations = [
        f"{verb}{resource}"
        for resource in RESOURCES
        for verb in ("Create", "Get", "Delete", "List")
    ]
    parts = [
        f"""$version: "2"
namespace bench.{service.lower()}

use aws.protocols#restJson1
use bench.common#NotFound
use bench.common#Tags
use smithy.framework#ValidationException

@restJson1
service {service} {{
    version: "1"
    operations: [{", ".join(operations)}]
    errors: [ValidationException]
}}
"""
    ]
    for resource in RESOURCES:
        path = resource.lower()
        added = (
            f"    revision{revision}: String\n"
            if revision and resource == RESOURCES[0]
            else ""
        )
        parts.append(
            f"""
structure {resource} {{
    @required
    id: String
    @length(min: 1, max: 100)
    name: String
    size: Integer
    created: Timestamp
    state: {resource}State
    tags: Tags
{added}}}

enum {resource}State {{
    ACTIVE
    DELETED
}}

list {resource}List {{
    member: {resource}
}}

@http(method: "POST", uri: "/{path}", code: 201)
operation Create{resource} {{
    input := {{
        @required
        item: {resource}
    }}
    output := {{
        item: {resource}
    }}
}}

@readonly
@http(method: "GET", uri: "/{path}/{{id}}")
operation Get{resource} {{
    input := {{
        @required
        @httpLabel
        id: String
    }}
    output := {{
        item: {resource}
    }}
    errors: [NotFound]
}}

@idempotent
@http(method: "DELETE", uri: "/{path}/{{id}}", code: 204)
operation Delete{resource} {{
    input := {{
        @required
        @httpLabel
        id: String
    }}
    output := {{}}
    errors: [NotFound]
}}

@readonly
@http(method: "GET", uri: "/{path}")
operation List{resource} {{
    input := {{
        @httpQuery("limit")
        limit: Integer
    }}
    output := {{
        items: {resource}List
    }}
}}
"""
        )
    return "".join(parts)


def project_xml(packages, references=(), service=None, server=None):
    lines = ['<Project Sdk="Microsoft.NET.Sdk">']
    if service:
        lines += [
            "  <PropertyGroup>",
            f"    <SmithyService>{service}</SmithyService>",
            f"    <SmithyGenerateClient>{str(not server).lower()}</SmithyGenerateClient>",
            f"    <SmithyGenerateServer>{str(server).lower()}</SmithyGenerateServer>",
            "  </PropertyGroup>",
        ]
    lines.append("  <ItemGroup>")
    if server:
        lines.append('    <FrameworkReference Include="Microsoft.AspNetCore.App" />')
    lines += [
        f'    <PackageReference Include="{p}" Version="{v}" />' for p, v in packages
    ]
    lines += [
        f'    <ProjectReference Include="../{r}/{r}.csproj" />' for r in references
    ]
    lines += ["  </ItemGroup>", "</Project>", ""]
    return "\n".join(lines)


def scaffold(root, version, smithy_version):
    """Write the solution: shared contracts, and contracts, client, server, and an app per service."""

    def package(*names):
        return [(name, version) for name in names] + [
            ("NSmithy.SmithyCli", smithy_version)
        ]

    def project(name, xml, files=None):
        directory = root / name
        directory.mkdir()
        (directory / f"{name}.csproj").write_text(xml)
        for path, content in (files or {}).items():
            (directory / path).parent.mkdir(exist_ok=True)
            (directory / path).write_text(content)
        projects.append(name)

    projects = []
    # Model file names are unique: Smithy rejects two source files of the same name.
    runtime = package("NSmithy.MSBuild", "NSmithy.Core")
    project(
        "Common",
        project_xml(runtime),
        {"smithy-build.json": COMMON_BUILD_FILE, "model/common.smithy": COMMON_MODEL},
    )
    for service in SERVICES:
        contracts, client, server = (
            f"{service}.{k}" for k in ("Contracts", "Client", "Server")
        )
        shape = f"bench.{service.lower()}#{service}"
        project(
            contracts,
            project_xml(runtime, ["Common"]),
            {
                "smithy-build.json": service_build_file(smithy_version),
                f"model/{service}.smithy": service_model(service),
            },
        )
        project(
            client,
            project_xml(
                package("NSmithy.Client", "NSmithy.Protocols.RestJson"),
                [contracts],
                shape,
                server=False,
            ),
        )
        project(
            server,
            project_xml(
                package("NSmithy.Server.AspNetCore", "NSmithy.Protocols.RestJson"),
                [contracts],
                shape,
                server=True,
            ),
        )
        # Generates nothing, like most projects of a real solution.
        project(
            f"{service}.App",
            project_xml([], [client, server]),
            {"App.cs": f"namespace {service}.App;\n\npublic static class Marker;\n"},
        )

    (root / "Directory.Build.props").write_text(DIRECTORY_PROPS)
    shutil.copy(REPO / "global.json", root / "global.json")
    entries = "".join(f'  <Project Path="{p}/{p}.csproj" />\n' for p in projects)
    (root / "Bench.slnx").write_text(f"<Solution>\n{entries}</Solution>\n")
    # A private packages folder: every local pack has the same version, so the user's could be stale.
    local = f'<add key="local" value="{PACKAGES}" />' if PACKAGES.is_dir() else ""
    (root / "NuGet.config").write_text(
        f"""<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <config>
    <add key="globalPackagesFolder" value="{root / "packages"}" />
  </config>
  <packageSources>
    <clear />
    {local}
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
"""
    )
    return projects


def dotnet(root, *args):
    result = subprocess.run(
        ["dotnet", *args],
        cwd=root,
        env={**os.environ, "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_NOLOGO": "1"},
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
    )
    if result.returncode != 0:
        sys.exit(f"{result.stdout}\nbuild-time: dotnet {' '.join(args)} failed")
    return result.stdout


def snapshot(root, projects, pattern):
    """The matching files under each project's obj/, with when they last changed."""
    return {
        project: {
            path: path.stat().st_mtime_ns
            for path in (root / project / "obj").rglob(pattern)
        }
        for project in projects
    }


def timed_build(root, projects):
    """Build, and return the seconds it took with the projects that generated and resolved."""
    stamps = snapshot(root, projects, "NSmithy.Generated.stamp")
    # A deleted and refilled cache gets new directories, whatever times its JARs carry.
    caches = snapshot(root, projects, "maven-cache")
    start = time.perf_counter()
    dotnet(root, "build", "Bench.slnx", "--no-restore", "-v:q")
    seconds = time.perf_counter() - start
    stamps_after = snapshot(root, projects, "NSmithy.Generated.stamp")
    caches_after = snapshot(root, projects, "maven-cache")
    return {
        "seconds": seconds,
        "generated": {p for p in projects if stamps[p] != stamps_after[p]},
        "resolved": {p for p in projects if caches[p] != caches_after[p]},
    }


def clean(root, projects):
    for project in projects:
        for output in ("bin", "obj"):
            shutil.rmtree(root / project / output, ignore_errors=True)
    # Restoring packages is NuGet's time, not the build's.
    dotnet(root, "restore", "Bench.slnx", "-v:q")


def measure(version, smithy_version, runs, keep):
    # Resolved, because macOS hands out a symlinked path that breaks MSBuild's globs: see
    # templates/smoke-test.sh.
    root = Path(tempfile.mkdtemp(prefix="nsmithy-build-time-")).resolve()
    try:
        projects = scaffold(root, version, smithy_version)
        print(f"build-time: NSmithy {version}: warming up", file=sys.stderr)
        clean(root, projects)
        timed_build(root, projects)

        model = root / f"{SERVICES[0]}.Contracts" / "model" / f"{SERVICES[0]}.smithy"
        results = {scenario: [] for scenario in EXPECTED}
        for run in range(1, runs + 1):
            clean(root, projects)
            results["clean"].append(timed_build(root, projects))
            results["no change"].append(timed_build(root, projects))
            model.write_text(service_model(SERVICES[0], revision=run))
            results["model edit"].append(timed_build(root, projects))
            times = ", ".join(
                f"{s} {r[-1]['seconds']:.1f} s" for s, r in results.items()
            )
            print(f"build-time: run {run}/{runs}: {times}", file=sys.stderr)
        return results
    finally:
        if keep:
            print(f"build-time: kept {root}", file=sys.stderr)
        else:
            shutil.rmtree(root, ignore_errors=True)


def failures(version, results):
    found = []
    for scenario, builds in results.items():
        for run, build in enumerate(builds, 1):
            prefix = f"NSmithy {version}, {scenario} build, run {run}: "
            if build["generated"] != EXPECTED[scenario]:
                unexpected = sorted(build["generated"] - EXPECTED[scenario])
                missing = sorted(EXPECTED[scenario] - build["generated"])
                found.append(
                    f"{prefix}generated without need: {', '.join(unexpected) or 'none'}; "
                    f"did not generate: {', '.join(missing) or 'none'}"
                )
            # Releases up to 0.25.0 refill on a model edit; later ones have no cache in obj/.
            if version == LOCAL and scenario in KEEPS_CACHES and build["resolved"]:
                found.append(
                    f"{prefix}refilled the Maven cache without need: "
                    f"{', '.join(sorted(build['resolved']))}"
                )
    return found


def report(all_results, runs):
    sdk = subprocess.run(
        ["dotnet", "--version"], cwd=REPO, capture_output=True, text=True, check=True
    ).stdout.strip()
    lines = [
        "# Build time",
        "",
        f"{len(ALL_GENERATING) + len(SERVICES)} projects, {len(ALL_GENERATING)} of which generate "
        f"code. {runs} runs per build.",
        f"{platform.system()} {platform.machine()}, {os.cpu_count()} CPUs, .NET SDK {sdk}.",
        "",
        "| NSmithy | Build | Median | Min | Max | Smithy CLI runs | Maven caches filled |",
        "| --- | --- | ---: | ---: | ---: | ---: | ---: |",
    ]
    for version, results in all_results.items():
        for scenario, builds in results.items():
            seconds = [build["seconds"] for build in builds]
            # Counts do not vary between runs; if they ever do, the worst one matters.
            generated, resolved = (
                max(len(build[key]) for build in builds)
                for key in ("generated", "resolved")
            )
            lines.append(
                f"| {version} | {scenario} | {statistics.median(seconds):.1f} s "
                f"| {min(seconds):.1f} s | {max(seconds):.1f} s | {generated} | {resolved} |"
            )
    return "\n".join(lines) + "\n"


def positive(value):
    number = int(value)
    if number < 1:
        raise argparse.ArgumentTypeError("must be at least 1")
    return number


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument(
        "--runs", type=positive, default=3, help="timed builds of each kind"
    )
    parser.add_argument(
        "--versions",
        nargs="+",
        default=[LOCAL],
        help=f"NSmithy versions to compare; {LOCAL} is what `just pack` produced",
    )
    parser.add_argument(
        "--output", type=Path, help="also write the report to this file"
    )
    parser.add_argument(
        "--keep", action="store_true", help="keep the scaffolded solutions"
    )
    args = parser.parse_args()

    if (
        LOCAL in args.versions
        and not (PACKAGES / f"NSmithy.MSBuild.{LOCAL}.nupkg").is_file()
    ):
        sys.exit(
            f"build-time: no {LOCAL} packages in {PACKAGES}; run `just pack` first."
        )
    download_script = (
        REPO / "packages/NSmithy.SmithyCli/download-smithy-cli.sh"
    ).read_text()
    smithy_version = re.search(r'^SMITHY_VERSION="(.*)"$', download_script, re.M).group(
        1
    )

    all_results = {
        version: measure(version, smithy_version, args.runs, args.keep)
        for version in dict.fromkeys(args.versions)
    }
    text = report(all_results, args.runs)
    print(text)
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(text)

    problems = [
        p
        for version, results in all_results.items()
        for p in failures(version, results)
    ]
    for problem in problems:
        print(f"build-time: {problem}", file=sys.stderr)
    sys.exit(1 if problems else 0)


if __name__ == "__main__":
    main()
