#!/bin/bash
# Run from the disposable unprivileged verifier with private, disk-backed state.
set -euo pipefail
umask 077

fail() { printf '%s\n' "$*" >&2; exit 1; }

revision=${1:?expected full source revision}
mode=${2:-run}
[[ $# -le 2 && "$revision" =~ ^[0-9a-f]{40}$ && "$mode" =~ ^(run|--preflight)$ ]] ||
    fail 'Usage: verify-v06-intel-macos.sh <full-revision> [--preflight]'
[[ "$(uname -s)/$(uname -m)" == Darwin/x86_64 ]] || fail 'Native Intel macOS required.'
[[ "$(sysctl -in sysctl.proc_translated)" != 1 && "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" != 1 ]] ||
    fail 'Translated execution is ineligible.'
[[ "$(id -u)" != 0 ]] || fail 'Use the unprivileged verifier.'
cd -- "$(dirname "$0")/../.."
[[ "$(git rev-parse HEAD)" == "$revision" && -z "$(git status --porcelain=v1)" ]] ||
    fail 'An exact, clean checkout is required.'
git cat-file -e c4088d84b8ce9f28846b138abba3ae5d2a51d727^{commit}

export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1
export ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN=${ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN:-user}
export PLAYWRIGHT_MODULE=${PLAYWRIGHT_MODULE:-"$PWD/diagnostics/browser-tools/node_modules/playwright"}
export PLAYWRIGHT_BROWSERS_PATH=${PLAYWRIGHT_BROWSERS_PATH:-"$PWD/diagnostics/browser-tools/browsers"}
for tool in dotnet postgres initdb pg_ctl psql pg_dump pg_restore openssl python3 node plutil launchctl shasum; do
    command -v "$tool" >/dev/null || fail "Missing prerequisite: $tool"
done
[[ "$(dotnet --version)" == 10.0.404 ]] || fail '.NET SDK 10.0.404 required.'
sdk_info=$(dotnet --info)
grep -Eq 'RID:[[:space:]]+osx-x64' <<< "$sdk_info" || fail 'Native osx-x64 SDK required.'
runtimes=$(dotnet --list-runtimes)
for runtime in Microsoft.NETCore.App Microsoft.AspNetCore.App; do
    awk -v name="$runtime" '$1 == name && $2 == "10.0.15" {found=1} END {exit !found}' <<< "$runtimes" ||
        fail "Missing $runtime 10.0.15."
done
for tool in postgres initdb pg_ctl psql pg_dump pg_restore; do
    "$tool" --version | grep -Eq ' \(PostgreSQL\) 17\.12($|[[:space:]])' ||
        fail "$tool 17.12 required."
done
[[ "$(node -p 'process.platform + "/" + process.arch + "/" + process.version')" == darwin/x64/v24.23.0 ]] ||
    fail 'Native Node.js 24.23.0 required.'
openssl_version=$(openssl version)
[[ "$openssl_version" == "OpenSSL ${ORCHESTRIX_INTEL_OPENSSL_VERSION:?approved OpenSSL 3 patch required} "* &&
   "$openssl_version" == 'OpenSSL 3.'* ]] || fail 'Use the pinned, approved OpenSSL 3 build.'
python3 -I -B - <<'PYTHON'
import os
from pathlib import Path
import platform
import stat
import sys

path = Path(os.environ["TMPDIR"])
if (platform.machine() != "x86_64" or sys.version_info < (3, 12)
        or not path.is_absolute() or path.resolve(strict=True) != path
        or not path.is_dir() or path.stat().st_uid != os.geteuid()
        or stat.S_IMODE(path.stat().st_mode) != 0o700):
    sys.exit("Native Python 3.12+ and a real, owned 0700 TMPDIR are required.")
PYTHON
case "$ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN" in
    user|gui) launchctl print "$ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN/$(id -u)" >/dev/null ;;
    *) fail 'Use the verifier user or GUI launchd domain.' ;;
esac
printf 'revision=%s\nlaunchd_domain=%s\n' "$revision" "$ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN"
sw_vers
printf '%s\n' "$sdk_info" "$openssl_version"
python3 --version
plutil -lint deploy/pilot/management.launchd.plist.in
python3 -I -B scripts/browser_tools.py
[[ "$mode" != --preflight ]] || exit 0

work=$(mktemp -d "${TMPDIR}/v06-intel.XXXXXXXX")
trap 'rmdir "$work"' EXIT
overall=0
step() {
    local name=$1 rc=0
    shift
    "$@" || rc=$?
    printf 'step=%s exit=%d\n' "$name" "$rc"
    if [[ "$rc" != 0 ]]; then overall=1; fi
}
database_suite() {
    python3 -I -B scripts/run-postgres-tests.py discover -v -s "$1" -p "$2"
}
listener_checks() {
    local listener=tests/independent/platform/unix-listener-key
    dotnet build "$listener/UnixListenerKeyChecks.csproj" -c Release -m:1 --disable-build-servers &&
        dotnet "$listener/bin/Release/net10.0/UnixListenerKeyChecks.dll" "$work"
}
cli_checks() {
    dotnet build tools/OrchestrixCli/OrchestrixCli.csproj -c Release -m:1 --disable-build-servers || return
    local cli=tools/OrchestrixCli/bin/Release/net10.0/OrchestrixCli.dll rc=0
    shasum -a 256 "$cli" || return
    dotnet "$cli" --origin https://127.0.0.1:8443 --workspace 00000000-0000-4000-8000-000000000001 \
        --token-stdin --json candidate approve </dev/null || rc=$?
    [[ "$rc" == 5 ]]
}
step listener-key listener_checks
step launchd python3 -I -B tests/independent/deployment/launchd-lifecycle.py
step postgres-transport database_suite tests/independent/persistence test_v06_transport_postgresql.py
step governance-archive database_suite tests/independent/persistence test_v06_governance_archive_postgresql.py
step archive-format python3 -I -B -m unittest discover -v -s tests/independent/pilot -p test_v06_archive.py
step archive-key-rotation python3 -I -B -m unittest discover -v -s tests/independent/pilot -p test_archive_recipient_rotation.py
step encrypted-recovery database_suite tests/independent/pilot test_v06_archive_postgresql.py
step installed-clients database_suite tests/independent/engineering test_v06_clients_postgresql.py
step standalone-cli cli_checks
[[ "$(git rev-parse HEAD)" == "$revision" && -z "$(git status --porcelain=v1)" ]] ||
    fail 'The checkout changed during qualification.'
exit "$overall"
