#!/usr/bin/env bash
#
# Scaffolds every `dotnet new` template combination and builds it, the way a user does.
#
# The templates are the only consumer surface nothing else exercises: they carry a hand-written
# Program.cs against generated APIs, so a codegen rename compiles everywhere in-repo and silently
# breaks `dotnet new` until someone runs the quick start. This runs against the packages just
# packed from the working tree (not the released ones the templates pin), so drift fails in the
# pull request that causes it rather than after the next release.
#
# Set SMOKE_RELEASE_VERSION to check a release candidate instead: see "Release mode" below.
set -euo pipefail

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PACKAGES="$REPO/artifacts/packages"
# Version the template content was packed with; rewritten to the locally packed dev version below.
PINNED="$(tr -d '[:space:]' < "$REPO/VERSION")"
# Release mode builds the scaffold as packed, so the packages carry the version the templates pin.
RELEASE="${SMOKE_RELEASE_VERSION:-}"
LOCAL="${RELEASE:-0.0.0-SNAPSHOT}"
# NSmithy.SmithyCli carries the Smithy version, not the NSmithy one.
SMITHY_VERSION="$(sed -n 's/^SMITHY_VERSION="\(.*\)"$/\1/p' "$REPO/packages/NSmithy.SmithyCli/download-smithy-cli.sh")"

required=("NSmithy.Templates.$LOCAL")
[[ -z "$RELEASE" ]] || required+=("NSmithy.MSBuild.$LOCAL" "NSmithy.SmithyCli.$SMITHY_VERSION")
for package in "${required[@]}"; do
  if [[ ! -f "$PACKAGES/$package.nupkg" ]]; then
    echo "smoke-test: $PACKAGES/$package.nupkg not found — run \`${RELEASE:+VERSION=$RELEASE }just pack\` first." >&2
    exit 1
  fi
done

# `pwd -P` because macOS hands out a symlinked /var/folders path, and NSmithy.MSBuild then
# generates sources under the resolved path while MSBuild globs them under the symlinked one,
# so codegen silently contributes nothing.
WORK="$(cd "$(mktemp -d)" && pwd -P)"
# Set SMOKE_KEEP=1 to keep the scaffolded projects and build logs around for inspection.
# Set SMOKE_LANGUAGE to csharp or fsharp to build only that language's templates; CI runs them as
# separate jobs.
LANGUAGE="${SMOKE_LANGUAGE:-all}"
case "$LANGUAGE" in
  all|csharp|fsharp) ;;
  *) echo "smoke-test: SMOKE_LANGUAGE must be csharp or fsharp, not $LANGUAGE." >&2; exit 1 ;;
esac
wants() { [[ "$LANGUAGE" == all || "$LANGUAGE" == "$1" ]]; }
if [[ -z "${SMOKE_KEEP:-}" ]]; then
  trap 'rm -rf "$WORK"' EXIT
else
  echo "smoke-test: working directory $WORK"
fi

# Pin the SDK: the repo's by default, or SMOKE_SDK (a global.json version) to build the templates
# the way a consumer on a newer SDK does.
if [[ -n "${SMOKE_SDK:-}" ]]; then
  printf '{ "sdk": { "version": "%s", "rollForward": "latestFeature", "allowPrerelease": true } }\n' \
    "$SMOKE_SDK" > "$WORK/global.json"
else
  cp "$REPO/global.json" "$WORK/global.json"
fi
cd "$WORK"
echo "smoke-test: .NET SDK $(dotnet --version)"

# Keep the template store out of the developer's real one: `dotnet new install` is global state,
# and this installs a SNAPSHOT build that would shadow whatever they have installed.
export DOTNET_CLI_HOME="$WORK/cli-home"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
mkdir -p "$DOTNET_CLI_HOME"

# Outside the repo, so the root Directory.Build.props / Directory.Packages.props do not leak in.
SRC="$WORK/src"
mkdir -p "$SRC"
FEED="$PACKAGES"
if [[ -n "$RELEASE" ]]; then
  # Only the candidate: artifacts/packages may still hold packages from an earlier pack.
  FEED="$WORK/feed"
  mkdir -p "$FEED"
  ln -s "$PACKAGES"/*."$RELEASE".nupkg "$PACKAGES/NSmithy.SmithyCli.$SMITHY_VERSION.nupkg" "$FEED/"
  # These override NuGet.config, and a fallback folder serves packages no source has.
  unset NUGET_PACKAGES NUGET_FALLBACK_PACKAGES RestorePackagesPath RestoreFallbackFolders \
    RestoreAdditionalProjectFallbackFolders RestoreSources RestoreAdditionalProjectSources
  # Not the user's cache: it may hold plugins of an earlier pack of this version.
  export SmithyMavenCachePath="$WORK/maven-cache"
fi

# nuget_config <dir> <feed> [packages-folder]
# With a packages folder, NSmithy packages restore into it and from the feed alone: a version the
# feed lacks cannot come from the machine's package cache, a fallback folder, or nuget.org.
nuget_config() {
  local isolation="" mapping=""
  if [[ -n "${3:-}" ]]; then
    isolation="<config><add key=\"globalPackagesFolder\" value=\"$3\" /></config>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>"
    mapping="<packageSourceMapping>
    <clear />
    <packageSource key=\"local\">
      <package pattern=\"NSmithy.*\" />
      <package pattern=\"dotnet-nsmithy\" />
    </packageSource>
    <packageSource key=\"nuget.org\"><package pattern=\"*\" /></packageSource>
  </packageSourceMapping>"
  fi
  cat > "$1/NuGet.config" <<XML
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  $isolation
  <packageSources>
    <clear />
    <add key="local" value="$2" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  $mapping
</configuration>
XML
}
nuget_config "$SRC" "$FEED" ${RELEASE:+"$WORK/packages"}

dotnet new install "$FEED/NSmithy.Templates.$LOCAL.nupkg" > /dev/null

# Repoint the scaffolded project at the locally packed packages and codegen plugin.
localize() {
  find "$1" \( -name '*.csproj' -o -name '*.fsproj' -o -name 'smithy-build.json' \) -type f -print0 |
    while IFS= read -r -d '' f; do
      sed -i.bak "s/$PINNED/$LOCAL/g" "$f" && rm -f "$f.bak"
    done
}

failed=()
build() { # build <label> <project-dir>
  if dotnet build "$2" --verbosity quiet --nologo > "$WORK/$1.log" 2>&1; then
    echo "  PASS  $1"
  else
    echo "  FAIL  $1"
    tail -n 30 "$WORK/$1.log"
    failed+=("$1")
  fi
}

# Verify the restored consumer graph, not just compilation: unrelated protocol/codec
# dependencies on the host would still let every template build successfully.
check_server_dependencies() { # check_server_dependencies <label> <project-dir> <protocol>
  local label="$1" assets="$2/obj/project.assets.json" protocol="$3"
  local expected_protocol expected_codec package
  case "$protocol" in
    restJson1|simpleRestJson) expected_protocol=RestJson; expected_codec=Json ;;
    rpcv2Cbor) expected_protocol=RpcV2Cbor; expected_codec=Cbor ;;
    grpc) expected_protocol=Grpc; expected_codec=Proto ;;
  esac
  if [[ ! -f "$assets" ]]; then
    echo "  FAIL  $label-dependencies: restore assets missing"
    failed+=("$label-dependencies")
    return
  fi
  for package in "NSmithy.Protocols.$expected_protocol" "NSmithy.Codecs.$expected_codec"; do
    if ! grep -Fq "\"$package/" "$assets"; then
      echo "  FAIL  $label-dependencies: missing $package"
      failed+=("$label-dependencies")
      return
    fi
  done
  for package in RestJson RpcV2Cbor Grpc; do
    if [[ "$package" != "$expected_protocol" ]] && grep -Fq "\"NSmithy.Protocols.$package/" "$assets"; then
      echo "  FAIL  $label-dependencies: unexpected NSmithy.Protocols.$package"
      failed+=("$label-dependencies")
      return
    fi
  done
  for package in Json Cbor Proto; do
    if [[ "$package" != "$expected_codec" ]] && grep -Fq "\"NSmithy.Codecs.$package/" "$assets"; then
      echo "  FAIL  $label-dependencies: unexpected NSmithy.Codecs.$package"
      failed+=("$label-dependencies")
      return
    fi
  done
  echo "  PASS  $label-dependencies"
}

# PATH without any smithy, for the builds that must run the NSmithy.SmithyCli package.
NO_SMITHY_PATH=""
IFS=: read -ra path_entries <<< "$PATH"
for entry in "${path_entries[@]}"; do
  [[ -x "$entry/smithy" ]] || NO_SMITHY_PATH="$NO_SMITHY_PATH${NO_SMITHY_PATH:+:}$entry"
done

# ---- Release mode ----------------------------------------------------------------------------
#
# The matrix below rewrites the pins to the dev version, so it cannot tell whether the packages of
# a release work together as published. Release mode builds one quick start per language exactly
# as scaffolded, against nothing but the candidate packages, before anything is published.

fail() { # fail <label> <reason>
  echo "  FAIL  $1: $2"
  failed+=("$1")
}

lower() { tr '[:upper:]' '[:lower:]' <<< "$1"; }

# The scaffold pins every NSmithy package at the candidate, and NSmithy.SmithyCli at the Smithy
# version. NuGet resolves a lower pin to the candidate with only a warning, so check the files.
stale_pins() { # stale_pins <dir>: the NSmithy package references pinned at anything else
  grep -rhoE --include='*.csproj' --include='*.fsproj' \
    'Include="(NSmithy\.[A-Za-z.]+|dotnet-nsmithy)" Version="[^"]*"' "$1" |
    grep -vxF -e "Include=\"NSmithy.SmithyCli\" Version=\"$SMITHY_VERSION\"" |
    grep -vE "^Include=\"[^\"]*\" Version=\"${RELEASE//./\\.}\"\$" | sort -u || true
}
check_pins() { # check_pins <label> <dir>
  local stale
  stale="$(stale_pins "$2")"
  if [[ -n "$stale" ]]; then
    fail "$1-pins" "not pinned at $RELEASE: $(tr '\n' ' ' <<< "$stale")"
  elif ! grep -rqF --include='*.csproj' --include='*.fsproj' "Version=\"$RELEASE\"" "$2"; then
    fail "$1-pins" "no NSmithy package reference found"
  else
    echo "  PASS  $1-pins"
  fi
}

# What the build used, not what the scaffold asked for: the restored NSmithy packages and the
# codegen plugins the Smithy CLI loaded.
check_resolved() { # check_resolved <label> <project-dir> <plugin>
  local label="$1-resolved" dir="$2" plugin="$3" assets="$2/obj/project.assets.json"
  # A failed build already reported itself.
  [[ " ${failed[*]-} " != *" $1 "* ]] || return 0
  if grep -q 'warning NU16' "$WORK/$1.log"; then
    fail "$label" "NuGet resolved a version other than the pinned one"
    return
  fi
  if [[ ! -f "$assets" ]]; then
    fail "$label" "restore assets missing"
    return
  fi
  local packages unexpected
  packages="$(grep -oE '"(NSmithy\.[A-Za-z.]+|dotnet-nsmithy)/[^"]+"' "$assets" | tr -d '"' | sort -u)"
  unexpected="$(grep -vxF -e "NSmithy.SmithyCli/$SMITHY_VERSION" <<< "$packages" |
    grep -vE "/${RELEASE//./\\.}\$" || true)"
  if [[ -n "$unexpected" ]]; then
    fail "$label" "restored $(tr '\n' ' ' <<< "$unexpected")"
    return
  fi
  for package in "NSmithy.Core/$RELEASE" "NSmithy.MSBuild/$RELEASE" "NSmithy.SmithyCli/$SMITHY_VERSION"; do
    if ! grep -qxF "$package" <<< "$packages"; then
      fail "$label" "$package not restored"
      return
    fi
  done
  # Each one from the isolated folder, whose archives restored-packages compares to the candidates.
  local archive
  while IFS= read -r package; do
    archive="$(lower "${package%%/*}")"
    archive="$WORK/packages/$archive/$(lower "${package#*/}")/$archive.$(lower "${package#*/}").nupkg"
    if [[ ! -f "$archive" ]]; then
      fail "$label" "$package was not restored into $WORK/packages"
      return
    fi
  done <<< "$packages"

  # The effective build file names the plugins, and the run's Maven cache holds the ones the CLI loaded.
  # They must be the jars NSmithy.MSBuild bundles: the build file also lists Maven Central.
  local build_file bundled cache coordinates jar module
  build_file="$(find "$dir/obj" -name smithy-build.json -not -path '*/Smithy/*' | head -n 1)"
  coordinates="$(grep -oE 'io\.github\.thomaslaich\.nsmithy:[a-z-]+:[^"]+' "${build_file:-/dev/null}" || true)"
  if ! grep -qxF "io.github.thomaslaich.nsmithy:$plugin:$RELEASE" <<< "$coordinates"; then
    fail "$label" "the effective smithy-build.json does not use $plugin $RELEASE"
    return
  fi
  if grep -qvE ":${RELEASE//./\\.}\$" <<< "$coordinates"; then
    fail "$label" "the effective smithy-build.json uses $(tr '\n' ' ' <<< "$coordinates")"
    return
  fi
  bundled="$WORK/packages/nsmithy.msbuild/$(lower "$RELEASE")/tools/maven-repo/io/github/thomaslaich/nsmithy"
  cache="$SmithyMavenCachePath/io/github/thomaslaich/nsmithy"
  if [[ ! -f "$cache/$plugin/$RELEASE/$plugin-$RELEASE.jar" ]]; then
    fail "$label" "the Smithy CLI did not load $plugin $RELEASE"
    return
  fi
  # Every module, also the ones only a plugin's POM names, such as smithy-dotnet-codegen-core.
  while IFS= read -r jar; do
    module="${jar#"$cache/"}"
    if [[ "$module" != */"$RELEASE"/* ]]; then
      fail "$label" "codegen ran ${module##*/}, not $RELEASE"
      return
    fi
    if ! cmp -s "$jar" "$bundled/$module"; then
      fail "$label" "codegen ran ${module##*/}, which is not the jar NSmithy.MSBuild $RELEASE bundles"
      return
    fi
  done < <(find "$cache" -name '*.jar')
  echo "  PASS  $label"
}

# Every NSmithy package in a packages folder is a candidate, byte for byte.
only_candidates() { # only_candidates <packages-folder>: prints the count, or fails naming a stranger
  local count=0 nupkg candidate found
  while IFS= read -r nupkg; do
    found=""
    for candidate in "$FEED"/*.nupkg; do
      if [[ "$(lower "${candidate##*/}")" == "${nupkg##*/}" ]]; then
        found="$candidate"
        break
      fi
    done
    if [[ -z "$found" ]] || ! cmp -s "$nupkg" "$found"; then
      echo "${nupkg##*/}"
      return 1
    fi
    count=$((count + 1))
  done < <(find "$1" -maxdepth 3 \( -name 'nsmithy.*.nupkg' -o -name 'dotnet-nsmithy.*.nupkg' \) 2> /dev/null)
  echo "$count"
}

# The checks above mean nothing if a restore can find NSmithy packages elsewhere, so run two
# restores that must not get what they ask for. Each starts from an empty packages folder.
# expect_no_fallback <label> <project-dir> <feed> <NuGet codes> <package>...
# The restore must report one of the codes for each package.
expect_no_fallback() {
  local label="$1" dir="$2" codes="$4" log="$WORK/$1.log" restored package unreported=""
  nuget_config "$dir" "$3" "$WORK/packages-$label"
  shift 4
  if dotnet restore "$dir" --verbosity quiet --nologo > "$log" 2>&1 && ! grep -q 'warning NU16' "$log"; then
    fail "$label" "restore succeeded"
    return
  fi
  for package in "$@"; do
    grep -qE "($codes): .* ${package//./\\.}[ .]" "$log" || unreported="$unreported $package"
  done
  if [[ -n "$unreported" ]]; then
    fail "$label" "restore did not report $codes for$unreported"
    tail -n 20 "$log"
  elif ! restored="$(only_candidates "$WORK/packages-$label")"; then
    fail "$label" "restored $restored, which is not a candidate package"
  else
    echo "  PASS  $label"
  fi
}

release_smoke() {
  local language flag plugin label qs project restored stale
  for language in csharp fsharp; do
    wants "$language" || continue
    case "$language" in
      csharp) flag="C#"; plugin=smithy-csharp-codegen ;;
      fsharp) flag="F#"; plugin=smithy-fsharp-codegen ;;
    esac
    echo "== $RELEASE, $flag =="
    # --smithy-cli-package and no smithy on PATH: the candidate NSmithy.SmithyCli runs codegen.
    qs="$SRC/release-$language"
    mkdir -p "$qs"
    dotnet new nsmithy-contracts -lang "$flag" -o "$qs/Hello.Contracts" -n Hello.Contracts \
      --smithy-cli-package > /dev/null
    dotnet new nsmithy-server -lang "$flag" -o "$qs/Hello.Server" -n Hello.Server \
      --contracts-project Hello.Contracts --smithy-cli-package > /dev/null
    dotnet new nsmithy-client -lang "$flag" -o "$qs/Hello.Client" -n Hello.Client \
      --contracts-project Hello.Contracts --smithy-cli-package > /dev/null
    check_pins "$language" "$qs"
    for project in Contracts Server Client; do
      label="$language-$(lower "$project")"
      PATH="$NO_SMITHY_PATH" build "$label" "$qs/Hello.$project"
      check_resolved "$label" "$qs/Hello.$project" "$plugin"
    done
    check_server_dependencies "$language-server" "$qs/Hello.Server" restJson1
  done
  if ! restored="$(only_candidates "$WORK/packages")"; then
    fail restored-packages "$restored is not a candidate package"
  elif ((restored == 0)); then
    fail restored-packages "no NSmithy package was restored into $WORK/packages"
  else
    echo "  PASS  restored-packages ($restored)"
  fi

  echo "== no fallback =="
  # A released version, which nuget.org and most package caches have.
  stale=0.24.0
  [[ "$RELEASE" != "$stale" ]] || stale=0.23.0
  dotnet new nsmithy-contracts -o "$SRC/stale-pin" -n Hello.Contracts --smithy-cli-package > /dev/null
  cp -R "$SRC/stale-pin" "$SRC/missing-candidate"
  sed -i.bak "s/\"${RELEASE//./\\.}\"/\"$stale\"/g" "$SRC/stale-pin/Hello.Contracts.csproj"
  rm -f "$SRC/stale-pin/Hello.Contracts.csproj.bak"
  # Pinned at a released version: the pin check sees it, and NuGet cannot restore that version. It
  # offers a stable candidate instead (NU1603) and finds no stable match for a preview (NU1103).
  if [[ -z "$(stale_pins "$SRC/stale-pin")" ]]; then
    fail stale-pin "the pin check accepted $stale"
  else
    expect_no_fallback stale-pin "$SRC/stale-pin" "$FEED" 'NU1603|NU1103|NU1102' NSmithy.Core NSmithy.MSBuild
  fi
  # Candidate missing from the feed: nuget.org is not asked for it.
  mkdir -p "$WORK/feed-empty"
  expect_no_fallback missing-candidate "$SRC/missing-candidate" "$WORK/feed-empty" NU1101 \
    NSmithy.Core NSmithy.MSBuild NSmithy.SmithyCli
}

snapshot_matrix() {
for protocol in restJson1 simpleRestJson rpcv2Cbor grpc; do
  echo "== $protocol =="

  if wants csharp; then
  # Quick start: contracts owns the model, server and client consume it by project reference.
  qs="$SRC/qs-$protocol"
  mkdir -p "$qs"
  cp "$SRC/NuGet.config" "$qs/"
  dotnet new nsmithy-contracts -o "$qs/Hello.Contracts" -n Hello.Contracts --protocol "$protocol" > /dev/null
  dotnet new nsmithy-server -o "$qs/Hello.Server" -n Hello.Server --protocol "$protocol" \
    --contracts-project Hello.Contracts --with-docs > /dev/null
  dotnet new nsmithy-client -o "$qs/Hello.Client" -n Hello.Client --protocol "$protocol" \
    --contracts-project Hello.Contracts > /dev/null
  localize "$qs"
  build "$protocol-contracts" "$qs/Hello.Contracts"
  build "$protocol-server" "$qs/Hello.Server"
  check_server_dependencies "$protocol-server" "$qs/Hello.Server" "$protocol"
  build "$protocol-client" "$qs/Hello.Client"

  # Standalone server: owns model/ and smithy-build.json itself, and no docs endpoints.
  solo="$SRC/solo-$protocol"
  mkdir -p "$solo"
  cp "$SRC/NuGet.config" "$solo/"
  dotnet new nsmithy-server -o "$solo/Hello.Server" -n Hello.Server --protocol "$protocol" > /dev/null
  localize "$solo"
  build "$protocol-server-standalone" "$solo/Hello.Server"
  check_server_dependencies "$protocol-server-standalone" "$solo/Hello.Server" "$protocol"
  fi

  if wants fsharp; then
  # The same two layouts in F# (`-lang F#`): the server and client share the F# contracts' types.
  fqs="$SRC/qs-fsharp-$protocol"
  mkdir -p "$fqs"
  cp "$SRC/NuGet.config" "$fqs/"
  dotnet new nsmithy-contracts -lang F# -o "$fqs/Hello.Contracts" -n Hello.Contracts --protocol "$protocol" > /dev/null
  dotnet new nsmithy-server -lang F# -o "$fqs/Hello.Server" -n Hello.Server --protocol "$protocol" \
    --contracts-project Hello.Contracts --with-docs > /dev/null
  dotnet new nsmithy-client -lang F# -o "$fqs/Hello.Client" -n Hello.Client --protocol "$protocol" \
    --contracts-project Hello.Contracts > /dev/null
  localize "$fqs"
  build "$protocol-fsharp-server" "$fqs/Hello.Server"
  check_server_dependencies "$protocol-fsharp-server" "$fqs/Hello.Server" "$protocol"
  build "$protocol-fsharp-client" "$fqs/Hello.Client"

  fsolo="$SRC/solo-fsharp-$protocol"
  mkdir -p "$fsolo"
  cp "$SRC/NuGet.config" "$fsolo/"
  dotnet new nsmithy-server -lang F# -o "$fsolo/Hello.Server" -n Hello.Server --protocol "$protocol" > /dev/null
  localize "$fsolo"
  build "$protocol-fsharp-server-standalone" "$fsolo/Hello.Server"
  check_server_dependencies "$protocol-fsharp-server-standalone" "$fsolo/Hello.Server" "$protocol"
  fi
done

# The default scaffolds above run smithy from PATH. --smithy-cli-package references
# NSmithy.SmithyCli instead, so it builds with smithy taken off PATH.
if wants csharp; then
echo "== --smithy-cli-package =="
pkg="$SRC/smithy-cli-package"
mkdir -p "$pkg"
cp "$SRC/NuGet.config" "$pkg/"
dotnet new nsmithy-server -o "$pkg/Hello.Server" -n Hello.Server --smithy-cli-package > /dev/null
localize "$pkg"
if ! grep -q 'NSmithy.SmithyCli' "$pkg/Hello.Server/Hello.Server.csproj"; then
  echo "  FAIL  server-smithy-cli-package: NSmithy.SmithyCli is not referenced"
  failed+=("server-smithy-cli-package")
else
  PATH="$NO_SMITHY_PATH" build "server-smithy-cli-package" "$pkg/Hello.Server"
fi
fi
}

if [[ -n "$RELEASE" ]]; then
  release_smoke
else
  snapshot_matrix
fi

if (( ${#failed[@]} > 0 )); then
  echo "smoke-test: ${#failed[@]} template check(s) failed: ${failed[*]}" >&2
  exit 1
fi
if [[ -n "$RELEASE" ]]; then
  echo "smoke-test: the $RELEASE packages build the templates as scaffolded."
else
  echo "smoke-test: all template combinations built."
fi
