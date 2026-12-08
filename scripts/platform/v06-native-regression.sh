#!/usr/bin/env bash
# Reference Mac only. All recipients and databases used by the fixtures are disposable.
set -euo pipefail
umask 077
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.."
base=cfec79cd3282f0ff52b2ed8cdcb242ebe12be042
main=c4088d84b8ce9f28846b138abba3ae5d2a51d727
revision=${1:?usage: v06-native-regression.sh FULL_REVISION [gui|user|both|none]}
domains=${2:-both}
[[ $# -le 2 && $revision =~ ^[0-9a-f]{40}$ && $(uname -s) == Darwin && $(uname -m) == arm64 && $(id -u) != 0 ]]
case "$domains" in gui|user|both|none) ;; *) exit 2 ;; esac
: "${ORCHESTRIX_NATIVE_STATE:?set a canonical owner-only external evidence directory}"
for tool in python3 dotnet git openssl node shasum; do command -v "$tool" >/dev/null; done
[[ $(dotnet --version) == 10.0.404 ]]
python3 -I -B - "$PWD" <<'PY'
import os
from pathlib import Path
import stat
import sys

path = Path(os.environ["ORCHESTRIX_NATIVE_STATE"])
checkout = Path(sys.argv[1]).resolve()
if (sys.version_info < (3, 12) or path.resolve(strict=True) != path or not path.is_dir() or
        path.stat().st_uid != os.geteuid() or stat.S_IMODE(path.stat().st_mode) != 0o700 or
        path == checkout or checkout in path.parents):
    sys.exit("Use Python 3.12+ and an external owner-only evidence directory.")
PY
exact() {
    [[ $(git rev-parse HEAD) == "$revision" &&
       $(git rev-parse refs/heads/main) == "$main" &&
       -z $(git status --porcelain=v1 --untracked-files=all) ]] &&
        git merge-base --is-ancestor "$base" "$revision" &&
        git diff --check "$base" "$revision"
}
protected() {
    python3 -I -B scripts/platform/v06-native-regression-observations.py protected "$base" "$revision" \
        "${ORCHESTRIX_V06_APPROVED_FIXTURES:-}" &&
        git diff --quiet "$base" "$revision" -- governance LICENSE .github scripts/verify-v02.py \
            scripts/run-postgres-tests.py src/Orchestrix.Persistence.PostgreSql/Migrations/Sql
}
exact && protected >/dev/null || exit 2
evidence=$(mktemp -d "$ORCHESTRIX_NATIVE_STATE/v06-native-regression.XXXXXXXX")
printf '%s\n' "$revision" > "$evidence/revision.txt"
git archive --format=tar "$revision" | shasum -a 256 > "$evidence/git-tree.sha256"
uname -sm > "$evidence/platform.txt"
{
    dotnet --version
    dotnet --list-runtimes | awk '{print $1, $2}'
    python3 --version
    openssl version
    node --version
    git --version
} > "$evidence/toolchain.txt"
printf 'step\texit\tdisposition\n' > "$evidence/results.tsv"
printf 'Evidence directory %s\n' "$evidence"

export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
export PLAYWRIGHT_MODULE=${PLAYWRIGHT_MODULE:-"$HOME/Documents/Orchestrix/diagnostics/browser-tools/node_modules/playwright"}
export PLAYWRIGHT_BROWSERS_PATH=${PLAYWRIGHT_BROWSERS_PATH:-"$HOME/Documents/Orchestrix/diagnostics/browser-tools/browsers"}
unset DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK
suite() { python3 -I -B scripts/platform/v06-focused-suite.py "$@"; }
adapter() { DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK=1 suite "$@"; }
observe() { python3 -I -B scripts/platform/v06-native-regression-observations.py "$@"; }
quiet() { "$@" >/dev/null 2>&1; }
record() { printf '%s\t%s\t%s\n' "$1" "$2" "$3" | tee -a "$evidence/results.tsv"; }

result=0
run() {
    local step=$1 code=0
    shift
    "$@" > "$evidence/$step.receipt" 2>/dev/null || code=$?
    if [[ $code == 0 ]]; then
        record "$step" "$code" passed
    else
        record "$step" "$code" failed
        result=1
    fi
    return "$code"
}
blocked() { record "$1" - "$2"; result=1; }

run historical-gateway-default suite tests/independent/crypto test_gateway_transport.py || true
run historical-gateway-opt-in adapter tests/independent/crypto test_gateway_transport.py || true
run framed-gateway-tls adapter tests/independent/crypto v06_framed_gateway_transport.py || true
run gateway-shutdown suite tests/independent/crypto v06_gateway_shutdown.py || true
run cli-runtime suite tests/independent/crypto v06_cli_tls_startup.py || true
run recovery-identity suite tests/independent/identity v06_recovered_revocations.py || true
run stock-issuer suite tests/independent/identity test_issuer_lifecycle.py test_stock_https || true
run workspace-state suite tests/independent/clients 'v06_workspace_*.py' || true
for domain in gui user; do
    if [[ $domains == both || $domains == "$domain" ]]; then
        run "launchd-$domain" quiet env ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN="$domain" \
            python3 -I -B tests/independent/deployment/launchd-lifecycle.py || true
    else
        record "launchd-$domain" - not-selected
    fi
done

browser=0
if run browser-prerequisite quiet python3 -I -B scripts/browser_tools.py; then
    browser=1
    run browser-team observe browser team || true
    run browser-reporting observe browser reporting || true
else
    blocked browser-team browser-prerequisite
    blocked browser-reporting browser-prerequisite
fi
if run postgres-prerequisite python3 -I -B -c 'import sys; sys.path.insert(0,"scripts"); import postgres_fixture as p; r=p.run_preflight(); print(r["status"]); sys.exit(r["status"]!="passed")'; then
    run postgres-adapter-tls adapter tests/independent/persistence test_v06_transport_postgresql.py || true
    run postgres-portable-product observe fixture portable || true
    run installed-provider-choices observe fixture choices || true
    run installed-provider-profiles observe fixture profiles || true
    run installed-prepaid observe fixture prepaid || true
    run installed-pilot-restore observe fixture joined || true
    if [[ $browser == 1 ]]; then
        run installed-shared-clients observe fixture shared || true
    else
        blocked installed-shared-clients browser-prerequisite
    fi
else
    for step in postgres-adapter-tls postgres-portable-product installed-provider-choices \
        installed-provider-profiles installed-prepaid installed-pilot-restore installed-shared-clients; do
        blocked "$step" postgres-prerequisite
    done
fi
run final-immutable quiet python3 -I -B governance/development.py check --base "$base" --worktree || true
run final-protected protected || true
run final-core python3 -I -B governance/architecture.py src/Orchestrix.Core/Orchestrix.Core.csproj || true
run final-git quiet exact || true
run final-objects quiet git fsck --full --no-dangling || true
observe consolidate "$evidence" > "$evidence/consolidated-native.json"
exit "$result"
