#!/bin/bash
set -euo pipefail

if [[ $# != 1 || "$1" != /* || ! -d "$1" || -L "$1" ]]; then
    printf 'Supply one absolute witness capsule directory.\n' >&2
    exit 2
fi
capsule=$1
manifest=$capsule/SHA256SUMS
if [[ ! -f "$manifest" || -L "$manifest" ]]; then
    printf 'Supply a witness capsule with a regular checksum manifest.\n' >&2
    exit 2
fi

checksum=$(/usr/bin/shasum -a 256 "$manifest")
checksum=${checksum%% *}
[[ "$checksum" =~ ^[0-9a-f]{64}$ ]]
printf '(cd %q && expected=%q && ' "$capsule" "$checksum"
printf '%s\n' 'actual=$(/usr/bin/shasum -a 256 SHA256SUMS) && test "${actual%% *}" = "$expected" && /usr/bin/shasum -a 256 -c SHA256SUMS && /bin/bash witness.sh)'
