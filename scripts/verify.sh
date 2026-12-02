#!/usr/bin/env bash
set -u

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)" || exit 1
cd -- "$repo_root" || exit 1
solution=EngineeringOrchestrator.slnx
if ! command -v awk >/dev/null 2>&1; then
  printf '%s\n' 'Verification requires awk to confirm offline test execution.' >&2
  exit 1
fi
if ! sdk="$(dotnet --version 2>/dev/null)" || [[ ! "$sdk" =~ ^10\.0\.[0-9]+$ ]]; then
  printf '%s\n' 'Verification requires a .NET 10.0 SDK selected by global.json.' >&2
  exit 1
fi

# Disable persistent build servers and keep MSBuild inside a single process.
flags=(--disable-build-servers -m:1 -p:UseSharedCompilation=false)
dotnet build "$solution" "${flags[@]}" -p:NuGetAudit=true -p:NuGetAuditMode=all
build_status=$?
printf 'Build exit status: %d\n' "$build_status"
if (( build_status != 0 )); then
  printf '%s\n' 'Offline tests skipped because the solution did not build.' >&2
  exit "$build_status"
fi

test_output="$(dotnet test "$solution" --no-build --no-restore "${flags[@]}" 2>&1)"
test_status=$?
printf '%s\n' "$test_output"
printf 'Offline test command exit status: %d\n' "$test_status"
if (( test_status != 0 )); then
  exit "$test_status"
fi

# Require both suites and corroborate each summary with that suite's distinct test passes.
if ! printf '%s\n' "$test_output" | awk '
  /^[[:space:]]*PASS [[:alnum:]_]+[[:space:]]*$/ { if (!appSeen[$2]++) appPasses++ }
  /^[[:space:]]*PERSISTENCE PASS [[:alnum:]_]+[[:space:]]*$/ {
    if (!persistenceSeen[$3]++) persistencePasses++
  }
  /^[[:space:]]*[0-9]+\/[0-9]+ tests passed\.[[:space:]]*$/ {
    appSummaries++
    split($1, appCounts, "/")
  }
  /^[[:space:]]*[0-9]+\/[0-9]+ persistence tests passed\.[[:space:]]*$/ {
    persistenceSummaries++
    split($1, persistenceCounts, "/")
  }
  END {
    appComplete = appSummaries == 1 && appCounts[2] >= 222 && appCounts[1] == appCounts[2] && appPasses == appCounts[2]
    persistenceComplete = persistenceSummaries == 1 && persistenceCounts[2] > 0 && persistenceCounts[1] == persistenceCounts[2] && persistencePasses == persistenceCounts[2]
    exit !(appComplete && persistenceComplete)
  }
'; then
  printf '%s\n' 'Offline test execution was not confirmed by the harness output.' >&2
  exit 1
fi
printf '%s\n' 'Offline test execution confirmed.'
