#!/usr/bin/env sh
# Run one exact V06.1 candidate on the owner's native terminal.
set -eu
umask 077
portal=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)

if [ "$#" -lt 1 ] || [ "${1:-}" = "--help" ]; then
    printf '%s\n' 'Usage: verify-owner-native.sh <full-frontend-commit> [--integrated] [--install-browsers]'
    printf '%s\n' 'Run from a normal native terminal with PostgreSQL 17, .NET 10, OpenSSL, Python 3.12+, Git and supported Node on PATH.'
    if [ "$#" -lt 1 ]; then exit 2; fi
    exit 0
fi
revision=$1
shift
case "$revision" in
    *[!0123456789abcdef]*|'') printf '%s\n' 'Expected a full Git commit SHA.' >&2; exit 2 ;;
esac
if [ "${#revision}" -ne 40 ]; then
    printf '%s\n' 'Expected a full Git commit SHA.' >&2
    exit 2
fi
profile=native
if [ "${1:-}" = "--integrated" ]; then
    profile=integrated
    shift
fi
if [ "$#" -gt 1 ] || { [ "$#" -eq 1 ] && [ "$1" != "--install-browsers" ]; }; then
    printf '%s\n' 'The optional argument is --install-browsers.' >&2
    exit 2
fi
export ORCHESTRIX_V061_OWNER_NATIVE=1
if [ "$profile" = integrated ]; then
    set -- --backend-revision "$revision" "$@"
fi
exec python3 -I -B "$portal/tools/verify.py" --profile "$profile" --frontend-revision "$revision" "$@"
