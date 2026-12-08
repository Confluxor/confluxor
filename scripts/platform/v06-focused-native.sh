#!/usr/bin/env bash
# Run only on an authorized, unprivileged native verifier with a clean exact checkout.
set -euo pipefail
umask 077
checkout=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd -P)
cd -- "$checkout"
revision=${1:?exact full revision required}
profile=${2:?reference-mac, linux-x64, linux-arm64 or intel-mac required}
domain=${3:-none}
[[ $# -ge 2 && $# -le 3 && $revision =~ ^[0-9a-f]{40}$ && "$(id -u)" != 0 ]]
[[ $domain == none || $domain == gui || $domain == user ]]
case "$profile:$(uname -s):$(uname -m)" in
    reference-mac:Darwin:arm64|intel-mac:Darwin:x86_64|linux-x64:Linux:x86_64|linux-arm64:Linux:aarch64) ;;
    *) echo 'The native OS and architecture must match the declared profile.' >&2; exit 2 ;;
esac
: "${ORCHESTRIX_NATIVE_STATE:?canonical owner-only external evidence directory required}"
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
for tool in python3 dotnet git; do command -v "$tool" >/dev/null || exit 2; done
[[ $(dotnet --version) == 10.0.404 ]]
python3 -I -B - "$checkout" <<'PY'
from pathlib import Path
import os, stat, sys
path = Path(os.environ["ORCHESTRIX_NATIVE_STATE"])
checkout = Path(sys.argv[1])
if (sys.version_info < (3, 12) or path.resolve(strict=True) != path or not path.is_dir() or
        path.stat().st_uid != os.geteuid() or stat.S_IMODE(path.stat().st_mode) != 0o700 or
        checkout == path or checkout in path.parents):
    sys.exit("Use Python 3.12+ and a canonical, external, owner-only evidence directory.")
PY
evidence=$(mktemp -d "$ORCHESTRIX_NATIVE_STATE/v06-focused.XXXXXXXX")
printf '%s\n' "$revision" > "$evidence/revision.txt"
printf '%s\n' "$profile" > "$evidence/profile.txt"
printf 'step\texit\tdisposition\n' > "$evidence/steps.tsv"
printf 'Revision %s. Evidence %s\n' "$revision" "$evidence"
result=0
record() {
    printf '%s\t%s\t%s\n' "$1" "$2" "$3" | tee -a "$evidence/steps.tsv"
}
run() {
    local step=$1 code=0
    shift
    "$@" >"$evidence/$step.receipt" 2>/dev/null || code=$?
    if [[ "$code" == 0 ]]; then
        record "$step" "$code" passed
    else
        record "$step" "$code" failed
        result=1
    fi
    return "$code"
}
run_fixed() {
    # The original commands can include file paths or exceptions. Retain the
    # exit plus named check, and identify only the outputs explicitly approved.
    local step=$1
    shift
    run "$step" quiet "$@"
}
quiet() { "$@" >/dev/null 2>&1; }
blocked() { record "$1" - "$2"; result=1; }
exact_git() {
    [[ $(git rev-parse HEAD) == "$revision" &&
       -z $(git status --porcelain=v1 --untracked-files=all) ]] &&
    git diff --check &&
    git fsck --full >/dev/null
}
suite() { python3 -I -B scripts/platform/v06-focused-suite.py "$@"; }

run_fixed initial-git exact_git || exit 2
if [[ $profile == intel-mac ]]; then
    # Intel allocation and the provenance of the unsigned archives are independent gates.
    if [[ ! ${ORCHESTRIX_INTEL_BROWSER_APPROVAL_SHA256:-} =~ ^[a-f0-9]{64}$ ||
          ! -f ${ORCHESTRIX_INTEL_BROWSER_APPROVAL_FILE:-/nonexistent} ]] ||
       ! python3 -I -B -c 'import hashlib,os; from pathlib import Path; b=Path(os.environ["ORCHESTRIX_INTEL_BROWSER_APPROVAL_FILE"]).read_bytes(); assert hashlib.sha256(b).hexdigest()==os.environ["ORCHESTRIX_INTEL_BROWSER_APPROVAL_SHA256"]; assert all(x in b for x in (b"6864109aa423785d5d52fd06bc1138e02b002fcd400955a2011358c5a8321f",b"89c56fb080ab4e9ba76656d5669af2b2dfc313c11434871e8f4e351c08a5ffca"))' 2>/dev/null; then
        blocked intel-provenance awaiting-provenance-authority
        run_fixed final-git exact_git || true
        exit 1
    fi
fi
if [[ "$profile" == *mac ]]; then
    if [[ $domain == none ]]; then
        record launchd - not-selected
    else
        export ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN=$domain
        run_fixed "launchd-$domain" python3 -I -B tests/independent/deployment/launchd-lifecycle.py || true
    fi
else
    [[ $domain == none ]] || exit 2
    run_fixed systemd-user python3 -I -B tests/independent/deployment/systemd-lifecycle.py || true
fi
run stock-https-issuer suite tests/independent/identity test_issuer_lifecycle.py || true
run cms-authority-links suite tests/independent/pilot archive_key_links.py || true
if run postgres-preflight python3 -I -B -c 'import sys; sys.path.insert(0,"scripts"); import postgres_fixture as p; r=p.run_preflight(); print(r["status"]); sys.exit(r["status"]!="passed")'; then
    run guardrail-stock suite tests/independent/persistence test_v06_guardrail_postgresql.py || true
    run guardrail-original suite tests/independent/persistence v06_guardrail_revocation_postgresql.py || true
    run guardrail-authority suite tests/independent/persistence v06_guardrail_authority_postgresql.py || true
    run prepaid-observed suite tests/independent/engineering v06_prepaid_https_observer.py ObservedPrepaid || true
    run prepaid-provisioned suite tests/independent/engineering v06_prepaid_https_observer.py ProvisionedPrepaid || true
    run installed-provider-profiles suite tests/independent/engineering test_installed_runtime.py test_qualified_provider_profiles || true
    run encrypted-recovery suite tests/independent/pilot test_v06_archive_postgresql.py || true
    if run_fixed browser-prerequisite python3 -I -B scripts/browser_tools.py; then
        run joined-pilot suite tests/independent/engineering v06_joined_pilot_refusals_postgresql.py || true
    else
        blocked joined-pilot blocked-browser-prerequisite
    fi
else
    for step in guardrail-stock guardrail-original guardrail-authority prepaid-observed prepaid-provisioned installed-provider-profiles encrypted-recovery joined-pilot; do
        blocked "$step" blocked-postgres-prerequisite
    done
fi
record performance - separate-matched-acceptance
record cumulative - implementation-gates-open
run_fixed final-git exact_git || true
exit "$result"
