---
title: Releasing
description: How to publish a new NSmithy release.
---

NSmithy releases are published by creating a GitHub release.

## Version

The published NuGet package and codegen JAR versions are derived from the GitHub
release tag. The release workflow strips the leading `v` and passes the result to the
build (`-p:Version` / `-Pversion`), overriding the `0.0.0-SNAPSHOT` dev placeholders
that local builds use (`VersionPrefix` in `Directory.Build.props`, the default in
`codegen/build.gradle.kts`).

The repo-root `VERSION` file is separate: it holds the real, user-facing version and
feeds the two surfaces the tag does **not** reach — the docs site (deployed from `main`,
not from tags) and the `NSmithy.Templates` package (whose scaffolded projects must
reference published versions). **Bump `VERSION` to the release version and commit it
before tagging.** If the tag and `VERSION` disagree, the templates pack fails with a
guard error.

## Tag Format

GitHub release tags should match the package version with a `v` prefix.

Example:

- release tag: `v0.6.0`
- package version: `0.6.0`

## GitHub Release Flow

1. Prepare the release commit on `main` (e.g. `chore: prepare 0.6.0 release`):
   - Bump the repo-root `VERSION` file to the release version (e.g. `0.6.0`). This
     updates the docs site and the templates package.
   - Update `CHANGELOG.md`: rename the `[Unreleased]` section to the new version and
     start a fresh, empty `[Unreleased]` above it.
2. In GitHub, create a new release.
3. Create a new tag using the `v<package-version>` format (e.g. `v0.6.0`), matching
   `VERSION`.
4. Write the release notes — reuse the new `CHANGELOG.md` section for that version so
   the GitHub release and the changelog stay in sync.
5. Publish the release.

Publishing the GitHub release triggers the workflow in `.github/workflows/release.yml`,
which builds, tests, packs, and pushes the NuGet packages using the version from the tag.

## Template smoke test

After packing and before anything is published, the workflow runs
`just smoke-templates-release`. It scaffolds the C# and F# quick starts (contracts, server,
and client) from the packed `NSmithy.Templates` and builds them unchanged, outside the
repository. NSmithy packages restore into an empty packages folder from the packed
candidates alone, so a stale template pin or a missing package fails instead of resolving
from a package cache or nuget.org. It also checks that every restored NSmithy package and
loaded codegen plugin is the candidate (`NSmithy.SmithyCli` carries the Smithy version).
Other dependencies, such as `smithy-validation-model`, still come from nuget.org and Maven
Central.

To run it before tagging, set `VERSION` to the candidate, with the repo-root `VERSION` file
on the same release line:

```sh
VERSION=0.6.0 just release-ci smoke-templates-release
```

A failure here publishes nothing: fix the cause and rerun.

## Retrying a Failed Release

A Maven Central coordinate cannot be replaced or withdrawn, so the workflow builds, tests,
and packs before it publishes anything, then asks Maven Central for the POM of every
module `just publish-codegen` publishes (the `codegen_modules` list in the `justfile`):

| Maven Central has | The workflow |
| --- | --- |
| every module | skips the Maven publish and goes on to NuGet |
| no module | publishes the modules, then goes on to NuGet |
| some modules | stops and names the missing ones |
| no clear answer (network error, throttling, unexpected status) | stops without publishing |

To retry, first check what each registry already has: `just maven-central-status <version>`
runs the same read-only check locally, and NuGet shows the packages per version. Then:

Maven Central lists a fresh publish module by module over a few minutes. If the failed
run got as far as the Maven publish, "nothing" or "some modules" may only mean the listing
is behind: check the deployment in the Central Portal, wait, and run the check again
before acting on either answer.

- **Nothing on Maven Central, or everything:** rerun the failed job, or run the Release
  workflow from `main` with the release's tag if the fix is in the workflow itself. The
  NuGet push skips packages that are already there. A rerun while a completed publish is
  still unlisted attempts it again and Central rejects it; wait for the check to report
  every module and rerun.
- **No clear answer:** nothing was published by that run. Rerun once Maven Central
  responds.
- **Some modules:** if the set is still partial after waiting and the Central Portal shows
  no deployment in progress, that version cannot be completed. Never try to overwrite a
  coordinate. Fix the cause and release a new patch version.

`just test-maven-central-status` exercises these decisions against stubbed responses,
without network access or credentials; `just test` runs it.
