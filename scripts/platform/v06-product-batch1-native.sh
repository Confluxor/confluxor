#!/usr/bin/env bash
# Run from a clean, adopted candidate in the owner's normal Mac terminal.
set -euo pipefail
umask 077
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.."
revision=${1:?usage: v06-product-batch1-native.sh FULL_REVISION [gui|user|both|none]}
domains=${2:-both}
[[ $# -le 2 && $revision =~ ^[0-9a-f]{40}$ && $(uname -s) == Darwin && $(id -u) != 0 ]]
case "$domains" in gui|user|both|none) ;; *) exit 2 ;; esac
: "${ORCHESTRIX_NATIVE_STATE:?set an existing owner-only external evidence directory}"
for tool in python3 dotnet git openssl node shasum; do command -v "$tool" >/dev/null; done
[[ $(dotnet --version) == 10.0.404 ]]
python3 -I -B - "$PWD" <<'PY'
from pathlib import Path
import os, stat, sys
path = Path(os.environ["ORCHESTRIX_NATIVE_STATE"])
checkout = Path(sys.argv[1]).resolve()
if (sys.version_info < (3, 12) or path.resolve(strict=True) != path or not path.is_dir() or
        path.stat().st_uid != os.geteuid() or stat.S_IMODE(path.stat().st_mode) != 0o700 or
        checkout == path or checkout in path.parents):
    sys.exit("Use Python 3.12+ and a canonical, external, owner-only evidence directory.")
PY
exact() {
    [[ $(git rev-parse HEAD) == "$revision" &&
       -z $(git status --porcelain=v1 --untracked-files=all) ]] &&
    git diff --check
}
exact || exit 2
evidence=$(mktemp -d "$ORCHESTRIX_NATIVE_STATE/v06-product-batch1.XXXXXXXX")
git archive --format=tar "$revision" | shasum -a 256 > "$evidence/git-tree.sha256"
printf '%s\n' "$revision" > "$evidence/revision.txt"
uname -sm > "$evidence/platform.txt"
dotnet --list-runtimes > "$evidence/runtime-versions.txt"
printf 'step\texit\tdisposition\n' > "$evidence/results.tsv"
printf 'Evidence directory %s\n' "$evidence"

export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
export PLAYWRIGHT_MODULE=${PLAYWRIGHT_MODULE:-"$HOME/Documents/Orchestrix/diagnostics/browser-tools/node_modules/playwright"}
export PLAYWRIGHT_BROWSERS_PATH=${PLAYWRIGHT_BROWSERS_PATH:-"$HOME/Documents/Orchestrix/diagnostics/browser-tools/browsers"}
unset DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK
suite() { python3 -I -B scripts/platform/v06-focused-suite.py "$@"; }
adapter() { DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK=1 suite "$@"; }
quiet() { "$@" >/dev/null 2>&1; }
browser_suite() {
    node "$1" 2>/dev/null | awk '
        /^(Portal|Reporting) browser checks: [1-9][0-9]* passed, 0 failed, 0 skipped\.$/ { print; summaries++ }
        END { if (summaries != 1) exit 1 }
    '
}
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

run cli-runtime suite tests/independent/crypto v06_cli_tls_startup.py || true
run recovery-identity suite tests/independent/identity v06_recovered_revocations.py || true
run stock-issuer suite tests/independent/identity test_issuer_lifecycle.py test_stock_https || true
run portal-workspace suite tests/independent/clients v06_workspace_switch.py || true
# Historical adapter executable retains its own defaults. Compare the two configurations explicitly.
run historical-gateway-default suite tests/independent/crypto test_gateway_transport.py || true
run framed-gateway-tls adapter tests/independent/crypto v06_framed_gateway_transport.py || true
for domain in gui user; do
    if [[ $domains == both || $domains == "$domain" ]]; then
        run "launchd-$domain" quiet env ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN="$domain"             python3 -I -B tests/independent/deployment/launchd-lifecycle.py || true
    else
        record "launchd-$domain" - not-selected
    fi
done
browser=0
if run browser-prerequisite quiet python3 -I -B scripts/browser_tools.py; then
    run browser-team browser_suite tests/independent/clients/PortalBrowserChecks.mjs || true
    run browser-reporting browser_suite tests/independent/reporting/clients/ReportingPortalBrowserChecks.mjs || true
    browser=1
else
    blocked browser-team browser-prerequisite
    blocked browser-reporting browser-prerequisite
fi
if run postgres-prerequisite python3 -I -B -c 'import sys; sys.path.insert(0,"scripts"); import postgres_fixture as p; r=p.run_preflight(); print(r["status"]); sys.exit(r["status"]!="passed")'; then
    run postgres-adapter-tls adapter tests/independent/persistence test_v06_transport_postgresql.py || true
    run postgres-portable-product suite tests/independent/persistence v06_portable_postgresql_tls.py || true
    run installed-provider-choices suite tests/independent/engineering v06_deployment_choices.py || true
    run installed-provider-profiles suite tests/independent/engineering test_installed_runtime.py test_qualified_provider_profiles || true
    run installed-prepaid suite tests/independent/engineering v06_prepaid_https_observer.py ProvisionedPrepaid || true
    if [[ $browser == 1 ]]; then
        run installed-pilot-restore suite tests/independent/engineering v06_joined_pilot_restore.py || true
        run installed-shared-clients suite tests/independent/engineering v06_shared_client_balances.py || true
    else
        blocked installed-pilot-restore browser-prerequisite
        blocked installed-shared-clients browser-prerequisite
    fi
else
    for step in postgres-adapter-tls postgres-portable-product installed-provider-choices         installed-provider-profiles installed-prepaid installed-pilot-restore installed-shared-clients; do
        blocked "$step" postgres-prerequisite
    done
fi
run final-integrity quiet python3 -I -B governance/development.py check     --base 5aa6ea07091d8eb04465baaabdf1814e978b6796 --worktree || true
run final-git quiet exact || true
exit "$result"
