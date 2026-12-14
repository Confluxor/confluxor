#!/bin/bash
set -euo pipefail
umask 077
root=$(cd -P "$(dirname "$0")/../../../.." && pwd)
project="$root/tests/independent/distribution/ManagedWorkSourceTransport"
[ "$#" = 1 ] && [[ "$1" == /* && -d "$1" && ! -L "$1" && -z $(ls -A "$1") ]] || exit 2
[ "$(uname -sm)" = "Darwin arm64" ] && [ "$(id -u)" != 0 ] || exit 77
for tool in python3 dotnet docker openssl; do command -v "$tool" >/dev/null || exit 77; done
evidence=$1
mkdir -m 700 "$evidence/peer" "$evidence/database"
dotnet build "$project/ManagedWorkSourceTransport.csproj" -m:1 > "$evidence/build.log" 2>&1
(
    cd "$evidence/peer"
    exec python3 -I -B "$root/tests/independent/v08/remote_scm_fixture.py" --cleanup         --git /usr/bin/git --openssl /usr/bin/openssl
) > "$evidence/peer.log" 2>&1 &
peer=$!
finish() {
    rc=$?
    trap - EXIT
    if kill -0 "$peer" 2>/dev/null; then kill -TERM "$peer" || rc=1; fi
    wait "$peer" || rc=1
    exit "$rc"
}
trap finish EXIT
for ((attempt=0; attempt<20; attempt++)); do
    if [ -s "$evidence/peer/endpoint-at03.json" ]; then break; fi
    kill -0 "$peer" 2>/dev/null || exit 1
    sleep 1
done
[ -s "$evidence/peer/endpoint-at03.json" ] || exit 1
V09_SYNC_ENDPOINT="$evidence/peer/endpoint-at03.json"     /bin/bash "$root/tests/independent/distribution/PersonalExecutionProvisioning/run-postgresql.sh"     "$evidence/database" "$project/bin/Debug/net10.0/Confluxor.Workflows.Tests.dll"
