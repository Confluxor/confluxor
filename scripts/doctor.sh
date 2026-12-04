#!/usr/bin/env bash
set -u

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)" || exit 1
cd -- "$repo_root" || exit 1

case "${1:-}" in
  '') offline=0 ;;
  --offline) offline=1 ;;
  *) printf '%s\n' 'Usage: bash scripts/doctor.sh [--offline]' >&2; exit 2 ;;
esac
if (( $# > 1 )); then
  printf '%s\n' 'Usage: bash scripts/doctor.sh [--offline]' >&2
  exit 2
fi

failed=0
check() {
  local label="$1"
  shift
  if "$@" >/dev/null 2>&1; then
    printf 'OK   %s\n' "$label"
  else
    printf 'FAIL %s\n' "$label"
    failed=1
  fi
}

has_file() { [[ -f "$1" && -r "$1" ]]; }
selects_dotnet_10() {
  local sdk
  sdk="$(dotnet --version)" && [[ "$sdk" =~ ^10\.0\.[0-9]+$ ]]
}
postgres_17() {
  local version
  version="$("$1" --version)" && [[ "$version" == "$1 (PostgreSQL) 17."* ]]
}
chatgpt_login() {
  local status_output line
  status_output="$(env -i PATH="$PATH" HOME="$HOME" ${CODEX_HOME:+"CODEX_HOME=$CODEX_HOME"} codex login status </dev/null 2>&1)" || return 1
  while IFS= read -r line; do
    [[ "$line" == 'Logged in using ChatGPT' ]] && return 0
  done <<< "$status_output"
  return 1
}
postgres_ready() {
  local probe
  probe="$(command -v pg_isready)" || return 1
  env -i PGPASSFILE=/dev/null PGSSLMODE=disable PGGSSENCMODE=disable \
    "$probe" -q -h 127.0.0.1 -p 5432 -U postgres -d postgres -t 3
}

case "$(uname -s)/$(uname -m)" in
  Darwin/arm64)
    printf '%s\n' 'Host: Apple Silicon macOS'
    if (( offline == 0 )); then
      check 'Homebrew executable' brew --version
    fi
    ;;
  *) printf '%s\n' 'Host: outside the Apple Silicon macOS bootstrap target' ;;
esac
check 'Git executable' git --version
check 'Python 3.9 or later' python3 -I -B -c 'import sys; sys.exit(sys.version_info < (3, 9))'
check 'checkout selects .NET 10 SDK' selects_dotnet_10
check 'global.json' has_file global.json
check 'solution file' has_file Orchestrix.slnx

if (( offline )); then
  exit "$failed"
fi

check 'Codex executable' env -i PATH="$PATH" HOME="$HOME" codex --version
check 'Codex ChatGPT authentication status' chatgpt_login
check 'PostgreSQL 17 psql executable' postgres_17 psql
check 'PostgreSQL 17 pg_isready executable' postgres_17 pg_isready
check 'PostgreSQL accepts connections on 127.0.0.1:5432' postgres_ready

if command -v aws >/dev/null 2>&1; then
  printf '%s\n' 'INFO AWS CLI available (optional; no cloud check)'
else
  printf '%s\n' 'INFO AWS CLI unavailable (optional)'
fi
printf '%s\n' 'INFO OpenAI API, Bedrock/Ergo, and local inference integrations are planned.'
exit "$failed"
