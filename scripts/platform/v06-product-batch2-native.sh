#!/usr/bin/env bash
# Run the focused Batch 2 journeys from an explicitly approved normal Mac terminal.
set -euo pipefail
umask 077
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.."
revision=${1:?usage: v06-product-batch2-native.sh FULL_REVISION}
base=82b2942f985495c5d903e6f8d6c3ad3a8288eea9
main=c4088d84b8ce9f28846b138abba3ae5d2a51d727
[[ $# == 1 && $revision =~ ^[0-9a-f]{40}$ && $(uname -s) == Darwin && $(id -u) != 0 ]] || exit 2
: "${ORCHESTRIX_NATIVE_STATE:?set an existing external owner-only evidence directory}"
for tool in python3 dotnet git shasum; do command -v "$tool" >/dev/null || exit 2; done
[[ $(dotnet --version) == 10.0.404 ]] || exit 2
python3 -I -B - "$PWD" <<'PY'
from pathlib import Path
import os, stat, sys
path = Path(os.environ["ORCHESTRIX_NATIVE_STATE"])
checkout = Path(sys.argv[1]).resolve()
if (sys.version_info < (3, 12) or path.resolve(strict=True) != path or not path.is_dir() or
        path.stat().st_uid != os.geteuid() or stat.S_IMODE(path.stat().st_mode) != 0o700 or
        path == checkout or checkout in path.parents):
    sys.exit("Use Python 3.12+ and a canonical external owner-only evidence directory.")
PY

exact() {
    [[ $(git rev-parse HEAD) == "$revision" && $(git rev-parse refs/heads/main) == "$main" &&
        -z $(git status --porcelain=v1 --untracked-files=all) ]] &&
    git merge-base --is-ancestor "$base" "$revision" && git diff --check "$base" "$revision"
}
observer=tests/independent/engineering/v06_build_activity_observer.py
lifecycle=tests/independent/deployment/launchd-lifecycle.py
observer_post=9e1d93feb742b8ec6d407b7d841710452bbe527b97879fa1b80d31b6b97fa53b
lifecycle_post=348ef99877be856144123e63383231fc4a3f033cd55f900eaeaf771bb422b0bf
approved_post_image() {
    local digest
    digest=$(git show "$revision:$1" | shasum -a 256) || return 1
    [[ ${digest%% *} == "$2" ]]
}
protected() {
    local changes path
    [[ -z $(git diff --summary --diff-filter=DMTUXB "$base" "$revision" -- tests) ]] || return 1
    changes=$(git diff --no-renames --name-only --diff-filter=DMTUXB "$base" "$revision" -- tests) || return 1
    while IFS= read -r path; do
        case "$path" in
            "") ;;
            "$observer") approved_post_image "$path" "$observer_post" || return 1 ;;
            "$lifecycle") approved_post_image "$path" "$lifecycle_post" || return 1 ;;
            *) return 1 ;;
        esac
    done <<<"$changes"
    git diff --quiet "$base" "$revision" -- LICENSE .github governance scripts/verify-v02.py \
        scripts/run-postgres-tests.py src/Orchestrix.Persistence.PostgreSql/Migrations/Sql
}
exact && protected >/dev/null || exit 2
evidence=$(mktemp -d "$ORCHESTRIX_NATIVE_STATE/v06-product-batch2.XXXXXXXX")
printf '%s\n' "$revision" > "$evidence/revision.txt"
git archive --format=tar "$revision" | shasum -a 256 > "$evidence/git-tree.sha256"
uname -sm > "$evidence/platform.txt"
printf 'step\texit\tdisposition\n' > "$evidence/results.tsv"
printf 'Evidence directory %s\n' "$evidence"

export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
export PLAYWRIGHT_MODULE=${PLAYWRIGHT_MODULE:-"$HOME/Documents/Orchestrix/diagnostics/browser-tools/node_modules/playwright"}
export PLAYWRIGHT_BROWSERS_PATH=${PLAYWRIGHT_BROWSERS_PATH:-"$HOME/Documents/Orchestrix/diagnostics/browser-tools/browsers"}
export ORCHESTRIX_BUILD_ACTIVITY_OBSERVATION="$evidence/build-activity-observation.json"
unset DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK
suite() { python3 -I -B scripts/platform/v06-focused-suite.py "$@"; }
quiet() { "$@" >/dev/null 2>&1; }
record() { printf '%s\t%s\t%s\n' "$1" "$2" "$3" | tee -a "$evidence/results.tsv"; }
result=0
run() {
    local step=$1 failed=$2 code=0
    shift 2
    "$@" > "$evidence/$step.receipt" 2>/dev/null || code=$?
    if [[ $code == 0 ]]; then
        record "$step" "$code" passed
    else
        record "$step" "$code" "$failed"
        result=1
    fi
    return "$code"
}
blocked() { record "$1" - "$2"; result=1; }
domain_ready() {
    python3 -I -B - "$evidence/launchd-domain.receipt" "$1" "$2" <<'PY'
import json, sys
try:
    rows = json.load(open(sys.argv[1], encoding="utf-8"))
    sys.exit(not any(r["domain"] == sys.argv[2] and r["sessionType"] == sys.argv[3] and r["status"] == "passed" for r in rows))
except (OSError, ValueError, KeyError):
    sys.exit(1)
PY
}
run launchd-domain unavailable-supervisor python3 -I -B scripts/platform/v06-launchd-domain-probe.py || true
if domain_ready gui default; then
    run launchd-gui lifecycle-failed python3 -I -B scripts/platform/v06-launchd-domain-probe.py --lifecycle gui || true
else
    blocked launchd-gui unavailable-supervisor
fi
if ! domain_ready user Background; then
    blocked launchd-user-background unavailable-supervisor
elif ! approved_post_image "$lifecycle" "$lifecycle_post"; then
    blocked launchd-user-background protected-post-image-pending
else
    run launchd-user-background lifecycle-failed python3 -I -B scripts/platform/v06-launchd-domain-probe.py \
        --lifecycle user Background || true
fi

browser=0
if command -v node >/dev/null && run browser-prerequisite unavailable-prerequisite quiet \
    python3 -I -B scripts/browser_tools.py; then
    browser=1
    run browser-reporting failed python3 -I -B scripts/platform/v06-native-regression-observations.py browser reporting || true
elif ! command -v node >/dev/null; then
    blocked browser-prerequisite unavailable-prerequisite
fi
if run postgres-prerequisite unavailable-prerequisite python3 -I -B -c \
    'import sys; sys.path.insert(0,"scripts"); import postgres_fixture as p; r=p.run_preflight(); print(r["status"]); sys.exit(r["status"]!="passed")'; then
    if [[ $browser == 1 ]]; then
        run installed-shared-clients failed suite tests/independent/engineering v06_shared_client_balances.py || true
        if approved_post_image "$observer" "$observer_post"; then
            run reporting-observer failed suite tests/independent/engineering v06_build_activity_observer.py || true
        else
            blocked reporting-observer protected-post-image-pending
        fi
        run installed-joined-pilot failed suite tests/independent/engineering v06_joined_pilot_restore.py || true
    else
        blocked installed-shared-clients unavailable-prerequisite
        blocked reporting-observer unavailable-prerequisite
        blocked installed-joined-pilot unavailable-prerequisite
    fi
else
    blocked installed-shared-clients unavailable-prerequisite
    blocked reporting-observer unavailable-prerequisite
    blocked installed-joined-pilot unavailable-prerequisite
fi
run reporting-server failed suite tests/independent/reporting/server test_reporting_server.py || true
run final-immutable failed quiet python3 -I -B governance/development.py check --base "$base" --worktree || true
run final-protected failed protected || true
run final-core failed python3 -I -B governance/architecture.py src/Orchestrix.Core/Orchestrix.Core.csproj || true
run final-exact failed quiet exact || true
run final-git failed quiet git fsck --full --no-dangling || true
python3 -I -B scripts/platform/v06-native-regression-observations.py consolidate "$evidence" > "$evidence/consolidated-native.json"
exit "$result"
