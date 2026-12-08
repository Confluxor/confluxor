#!/usr/bin/env bash
# Owner-native focused qualification over an exact V06 Batch 3 revision.
set -euo pipefail
umask 077
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.."
revision=${1:?usage: v06-product-batch3-native.sh EXACT_REVISION [ADOPTED_BATCH3_REVISION]}
product=${2:-$revision}
base=d11c45aabdb65f10b8982d9bf8fd064ce61258c0
main=c4088d84b8ce9f28846b138abba3ae5d2a51d727
[[ $# -le 2 && $revision =~ ^[0-9a-f]{40}$ && $product =~ ^[0-9a-f]{40}$ &&
   $(uname -s) == Darwin && $(id -u) != 0 ]] || exit 2
: "${ORCHESTRIX_NATIVE_STATE:?set an external owner-only evidence directory}"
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

lifecycle=tests/independent/deployment/launchd-lifecycle.py
wrapper=scripts/platform/v06-launchd-domain-probe.py
verifier=scripts/platform/v06-product-batch2-native.sh
launchd=0
approved() {
    local actual
    actual=$(git show "$revision:$1" | shasum -a 256)
    [[ ${actual%% *} == "$2" ]]
}
exact() {
    [[ $(git rev-parse HEAD) == "$revision" && $(git rev-parse refs/heads/main) == "$main" &&
        -z $(git status --porcelain=v1 --untracked-files=all) ]] &&
    git merge-base --is-ancestor "$base" "$product" &&
    git merge-base --is-ancestor "$product" "$revision" &&
    git diff --check "$base" "$revision" &&
    git diff --quiet "$base" "$revision" -- LICENSE .github governance scripts/verify-v02.py \
        scripts/run-postgres-tests.py src/Orchestrix.Persistence.PostgreSql/Migrations/Sql &&
    git diff --quiet --no-renames --diff-filter=DMTUXB "$base" "$product" -- tests
}
exact || exit 2
if [[ $revision != "$product" ]]; then
    git diff --quiet "$product" "$revision" -- . ":(exclude)$lifecycle" ":(exclude)$wrapper" ":(exclude)$verifier" || exit 2
    approved "$lifecycle" a1fb8ea6e1e4445ffa0d0aee9a1184ec716220af4fc0f320b6be2e5d51200393 &&
    approved "$wrapper" 5e8edb713d05d8c4cc04dae440b87741ff5b1ca8c15215cd5207c32af12e0372 &&
    approved "$verifier" f5dda1a154014fbb88eb1a903fabe3968eafbaea0e237e3d5cde50c038b505f2 || exit 2
    launchd=1
fi

evidence=$(mktemp -d "$ORCHESTRIX_NATIVE_STATE/v06-product-batch3.XXXXXXXX")
printf '%s\n' "$revision" > "$evidence/revision.txt"
printf '%s\n' "$product" > "$evidence/product-revision.txt"
git archive --format=tar "$revision" | shasum -a 256 > "$evidence/git-tree.sha256"
uname -sm > "$evidence/platform.txt"
printf 'Evidence directory %s\n' "$evidence"
printf 'step\texit\tdisposition\n' > "$evidence/results.tsv"

export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
unset DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK
status=0
record() { printf '%s\t%s\t%s\n' "$1" "$2" "$3" | tee -a "$evidence/results.tsv"; }
run() {
    local name=$1 category=$2 code=0
    shift 2
    "$@" > "$evidence/$name.receipt" 2>/dev/null || code=$?
    if [[ $code == 0 ]]; then record "$name" 0 passed
    else record "$name" "$code" "$category"; status=1
    fi
    return "$code"
}
blocked() { record "$1" - "$2"; status=1; }
suite() { python3 -I -B scripts/platform/v06-focused-suite.py "$@"; }
quiet() { "$@" >/dev/null 2>&1; }
domain_ready() {
    python3 -I -B - "$evidence/launchd-domain.receipt" "$1" "$2" <<'PY'
import json, sys
try:
    with open(sys.argv[1], encoding="utf-8") as receipt:
        rows = json.load(receipt)
    sys.exit(not any(row["domain"] == sys.argv[2] and row["sessionType"] == sys.argv[3]
                     and row["status"] == "passed" for row in rows))
except (OSError, ValueError, KeyError):
    sys.exit(1)
PY
}

run distribution-provenance failed suite tests/independent/crypto v06_distribution_provenance.py || true
run membership-transitions failed dotnet run --project tests/independent/recovery/V06MembershipAuthority -c Release || true
if run postgres-prerequisite unavailable-prerequisite python3 -I -B -c \
    'import sys; sys.path.insert(0,"scripts"); import postgres_fixture as p; r=p.run_preflight(); print(r["status"]); sys.exit(r["status"]!="passed")'; then
    run commit-authority failed suite tests/independent/persistence v06_commit_authority_postgresql.py || true
    run joined-monetary failed suite tests/independent/engineering v06_joined_monetary_pilot.py || true
    if command -v node >/dev/null && run browser-prerequisite unavailable-prerequisite quiet python3 -I -B scripts/browser_tools.py; then
        run recovered-membership failed suite tests/independent/engineering v06_recovery_membership_postgresql.py || true
    else
        if ! command -v node >/dev/null; then blocked browser-prerequisite unavailable-prerequisite; fi
        blocked recovered-membership unavailable-prerequisite
    fi
else
    blocked commit-authority unavailable-prerequisite
    blocked joined-monetary unavailable-prerequisite
    blocked recovered-membership unavailable-prerequisite
fi
if [[ $launchd == 1 ]]; then
    run launchd-domain unavailable-supervisor python3 -I -B "$wrapper" || true
    if domain_ready gui default; then run launchd-gui lifecycle-failed python3 -I -B "$wrapper" --lifecycle gui || true
    else blocked launchd-gui unavailable-supervisor; fi
    if domain_ready user Background; then run launchd-user-background lifecycle-failed python3 -I -B "$wrapper" --lifecycle user Background || true
    else blocked launchd-user-background unavailable-supervisor; fi
else
    blocked launchd-gui protected-post-image-pending
    blocked launchd-user-background protected-post-image-pending
fi
run final-immutable failed quiet python3 -I -B governance/development.py check --base "$base" --worktree || true
run final-core failed python3 -I -B governance/architecture.py src/Orchestrix.Core/Orchestrix.Core.csproj || true
run final-exact failed quiet exact || true
run final-git failed quiet git fsck --full --no-dangling || true
exit "$status"
