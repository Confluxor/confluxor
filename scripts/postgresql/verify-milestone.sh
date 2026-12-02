#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
command -v python3 >/dev/null 2>&1 || { printf '%s\n' 'ERROR: Python 3 is required.' >&2; exit 1; }
cd -- "$script_dir/../.."
exec python3 -I -B "$script_dir/setup.py" verify-milestone "$@"
