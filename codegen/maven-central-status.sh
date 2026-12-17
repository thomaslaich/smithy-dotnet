#!/usr/bin/env bash
#
# Decides whether a release may publish the codegen modules to Maven Central.
#
#   maven-central-status.sh VERSION MODULE...
#
# Probes each module's POM and writes `state=published` (all present: skip Maven, go on to NuGet)
# or `state=unpublished` (all confirmed missing: publish) to stdout and $GITHUB_OUTPUT. Anything
# else fails, because a Central coordinate cannot be replaced: exit 1 for a partial set, exit 2
# when a probe gave no clear answer. Only 200 counts as present and only 404 as missing.
#
# `just maven-central-status` passes the modules that `just publish-codegen` publishes.
set -euo pipefail

if [[ $# -lt 2 || -z "$1" ]]; then
  echo "usage: maven-central-status.sh VERSION MODULE..." >&2
  exit 2
fi

version="$1"
shift
base="https://repo1.maven.org/maven2/io/github/thomaslaich/nsmithy"

present=()
missing=()
unknown=()
for module in "$@"; do
  url="$base/$module/$version/$module-$version.pom"
  # curl retries timeouts, 429 and 5xx itself; whatever is left after that is unknown.
  if status="$(curl --silent --head --output /dev/null --write-out '%{http_code}' \
    --retry 3 --retry-delay 2 --max-time 30 "$url")"; then
    case "$status" in
      200) present+=("$module") ;;
      404) missing+=("$module") ;;
      *) unknown+=("$module (HTTP $status)") ;;
    esac
  else
    unknown+=("$module (curl exit $?)")
  fi
done

error() {
  echo "::error::$1" >&2
}

if [[ ${#unknown[@]} -gt 0 ]]; then
  error "Could not tell whether Maven Central has $version of: ${unknown[*]}. Nothing was published; rerun once Central answers."
  exit 2
fi

if [[ ${#present[@]} -gt 0 && ${#missing[@]} -gt 0 ]]; then
  error "Maven Central has only ${#present[@]} of $# codegen modules at $version. Missing: ${missing[*]}. Present: ${present[*]}."
  exit 1
fi

if [[ ${#missing[@]} -eq 0 ]]; then
  state=published
  echo "Maven Central already has all $# codegen modules at $version; skipping the Maven publish."
else
  state=unpublished
  echo "Maven Central has none of the $# codegen modules at $version; publishing."
fi
echo "state=$state"
if [[ -n "${GITHUB_OUTPUT:-}" ]]; then
  echo "state=$state" >> "$GITHUB_OUTPUT"
fi
