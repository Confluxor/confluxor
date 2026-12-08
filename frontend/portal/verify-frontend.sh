#!/usr/bin/env sh
set -eu
portal=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
exec python3 -I -B "$portal/tools/verify.py" "$@"
