#!/usr/bin/env bash
#
# Offline tests for maven-central-status.sh: a stub `curl` on PATH answers every probe, so no
# network and no credentials are involved. Run through `just test-maven-central-status`, which
# passes the modules `just publish-codegen` publishes.
#
#   maven-central-status-test.sh MODULE...
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
VERSION="9.9.9"
MODULES=("$@")
if [[ ${#MODULES[@]} -lt 2 ]]; then
  echo "usage: maven-central-status-test.sh MODULE..." >&2
  exit 2
fi
LAST="${MODULES[${#MODULES[@]} - 1]}"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
mkdir "$WORK/bin"

# Answers from $STUB_DIR/<module> (an HTTP status, or `fail N` for curl exit N), else
# $STUB_DIR/default. Records each probed URL.
cat > "$WORK/bin/curl" << 'STUB'
#!/usr/bin/env bash
url="${!#}"
echo "$url" >> "$STUB_DIR/probed"
module="$(basename "$(dirname "$(dirname "$url")")")"
answer="$(cat "$STUB_DIR/$module" 2>/dev/null || cat "$STUB_DIR/default")"
if [[ "$answer" == fail* ]]; then
  printf '000'
  exit "${answer#fail }"
fi
printf '%s' "$answer"
STUB
chmod +x "$WORK/bin/curl"

failures=0
cases=0

# run_case NAME EXPECTED_EXIT EXPECTED_STATE DEFAULT_ANSWER [MODULE=ANSWER...]
# EXPECTED_STATE `-` means no state may be written. Sets $output for further checks.
# $version and $expected_probes default to a valid version and one probe per module.
run_case() {
  local version="${version-$VERSION}" expected_probes="${expected_probes-${#MODULES[@]}}"
  local name="$1" expected_exit="$2" expected_state="$3" default="$4"
  shift 4
  cases=$((cases + 1))
  export STUB_DIR="$WORK/case-$cases"
  mkdir "$STUB_DIR"
  echo "$default" > "$STUB_DIR/default"
  local override
  for override in "$@"; do
    echo "${override#*=}" > "$STUB_DIR/${override%%=*}"
  done
  : > "$STUB_DIR/probed"
  : > "$STUB_DIR/github-output"

  local actual_exit=0
  output="$(PATH="$WORK/bin:$PATH" GITHUB_OUTPUT="$STUB_DIR/github-output" \
    bash "$HERE/maven-central-status.sh" "$version" "${MODULES[@]}" 2>&1)" || actual_exit=$?

  local problem=""
  if [[ "$actual_exit" -ne "$expected_exit" ]]; then
    problem="exit $actual_exit, expected $expected_exit"
  fi
  local state
  state="$(cat "$STUB_DIR/github-output")"
  if [[ "$expected_state" == "-" && -n "$state" ]]; then
    problem="${problem:+$problem; }wrote '$state', expected no state"
  elif [[ "$expected_state" != "-" && "$state" != "state=$expected_state" ]]; then
    problem="${problem:+$problem; }wrote '$state', expected state=$expected_state"
  fi
  local probes
  probes="$(wc -l < "$STUB_DIR/probed" | tr -d ' ')"
  if [[ "$probes" -ne "$expected_probes" ]]; then
    problem="${problem:+$problem; }probed $probes URLs, expected $expected_probes"
  fi
  report "$name" "$problem"
}

report() {
  if [[ -n "$2" ]]; then
    failures=$((failures + 1))
    echo "FAIL $1: $2"
    echo "     ${output//$'\n'/$'\n'     }"
  else
    echo "ok   $1"
  fi
}

# expect_output NAME PATTERN...: every pattern must appear in the last case's output.
expect_output() {
  local name="$1" pattern problem=""
  shift
  for pattern in "$@"; do
    if ! grep -qF -- "$pattern" <<< "$output"; then
      problem="${problem:+$problem; }output lacks '$pattern'"
    fi
  done
  report "$name" "$problem"
}

run_case "all present skips Maven" 0 published 200
run_case "all missing publishes" 0 unpublished 404

run_case "only $LAST missing stops" 1 - 200 "$LAST=404"
expect_output "  names the missing module" "Missing: $LAST." "$((${#MODULES[@]} - 1)) of ${#MODULES[@]}"

run_case "only ${MODULES[0]} present stops" 1 - 404 "${MODULES[0]}=200"
expect_output "  names the missing modules" "Missing: ${MODULES[*]:1}." "Present: ${MODULES[0]}."

run_case "network error is unknown" 2 - 200 "$LAST=fail 6"
expect_output "  names the module" "$LAST (curl exit 6)"
run_case "timeout on every probe is unknown" 2 - "fail 28"
run_case "throttling is unknown" 2 - 404 "${MODULES[0]}=429"
expect_output "  names the status" "${MODULES[0]} (HTTP 429)"
run_case "server error is unknown" 2 - 200 "$LAST=503"
run_case "forbidden is unknown" 2 - 404 "$LAST=403"
run_case "redirect is unknown" 2 - 200 "${MODULES[0]}=302"
run_case "unknown wins over a partial set" 2 - 200 "${MODULES[0]}=404" "$LAST=500"

# A version that is not one must not be probed: the answer would be 404s, read as unpublished.
version="" expected_probes=0 run_case "empty version is rejected" 2 - 404
version=" " expected_probes=0 run_case "blank version is rejected" 2 - 404
version="${MODULES[0]}" expected_probes=0 run_case "module name as version is rejected" 2 - 404
version="0.0.0-SNAPSHOT" run_case "prerelease version is accepted" 0 unpublished 404

# The probe must ask for this version's POM at the Central coordinates.
expected_url="https://repo1.maven.org/maven2/io/github/thomaslaich/nsmithy/$LAST/$VERSION/$LAST-$VERSION.pom"
output="$(cat "$WORK/case-1/probed")"
expect_output "probes the versioned POM URL" "$expected_url"

echo
if [[ "$failures" -gt 0 ]]; then
  echo "maven-central-status: $failures check(s) failed for ${#MODULES[@]} modules."
  exit 1
fi
echo "maven-central-status: all checks passed for ${#MODULES[@]} modules (${MODULES[*]})."
