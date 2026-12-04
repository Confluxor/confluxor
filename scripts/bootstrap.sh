#!/usr/bin/env bash
set -euo pipefail

fail() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
usage() { printf '%s\n' 'Usage: bash scripts/bootstrap.sh [--offline] [--check]'; }
offline=0
check_only=0
for argument in "$@"; do
  case "$argument" in
    --offline) offline=1 ;;
    --check) check_only=1 ;;
    --help) usage; exit 0 ;;
    *) usage >&2; fail "Unknown argument: $argument" ;;
  esac
done

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"
cd -- "$repo_root"
[[ -f global.json && -f Orchestrix.slnx ]] || fail 'An existing repository checkout is required.'
[[ "$(uname -s)" == Darwin && "$(uname -m)" == arm64 ]] ||
  fail 'Automatic installation supports native Apple Silicon macOS. See docs/installation.md.'
git --version >/dev/null 2>&1 ||
  fail 'Git is required. Install Apple Command Line Tools with xcode-select --install.'

# Resolve Homebrew in this process only. The caller controls their login-shell PATH.
if ! command -v brew >/dev/null 2>&1 && [[ -x /opt/homebrew/bin/brew ]]; then
  export PATH="/opt/homebrew/bin:$PATH"
fi
export HOMEBREW_NO_AUTO_UPDATE=1 HOMEBREW_NO_INSTALL_UPGRADE=1

install_homebrew() (
  xcode-select -p >/dev/null 2>&1 ||
    fail 'Install Apple Command Line Tools with xcode-select --install, then rerun.'
  command -v curl >/dev/null 2>&1 || fail 'curl is required to download the official Homebrew installer.'
  installer="$(mktemp)" || fail 'Unable to create a temporary installer file.'
  trap 'rm -f -- "$installer"' EXIT
  curl --fail --silent --show-error --location \
    https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh -o "$installer" ||
    fail 'Unable to download the Homebrew installer.'
  /bin/bash "$installer" || fail 'Homebrew installation failed.'
)

homebrew_prefix() {
  if ! command -v brew >/dev/null 2>&1; then
    (( check_only == 0 )) || return 1
    install_homebrew || exit 1
    export PATH="/opt/homebrew/bin:$PATH"
  fi
  brew_prefix="$(brew --prefix)" || fail 'Unable to resolve the Homebrew prefix.'
}

selects_dotnet_10() {
  local sdk
  sdk="$(dotnet --version 2>/dev/null)" && [[ "$sdk" =~ ^10\.0\.[0-9]+$ ]]
}

has_python() {
  python3 -I -B -c 'import sys; sys.exit(sys.version_info < (3, 9))' >/dev/null 2>&1
}

has_codex() { env -i PATH="$PATH" HOME="$HOME" codex --version >/dev/null 2>&1; }

postgres_tools_ready() {
  local directory="$1" tool version
  for tool in postgres psql pg_isready pg_ctl pg_config; do
    version="$("$directory/$tool" --version 2>/dev/null)" || return 1
    if [[ "$tool" == pg_config ]]; then
      [[ "$version" == 'PostgreSQL 17.'* ]] || return 1
    else
      [[ "$version" == "$tool (PostgreSQL) 17."* ]] || return 1
    fi
  done
}

find_postgres_tools() {
  local directory
  local -a path_directories
  IFS=: read -r -a path_directories <<< "$PATH"
  for directory in "${path_directories[@]}"; do
    if [[ -n "$directory" ]] && postgres_tools_ready "$directory"; then
      export PATH="$directory:$PATH"
      hash -r
      return 0
    fi
  done
  return 1
}

if ! selects_dotnet_10; then
  homebrew_prefix || fail 'No compatible .NET 10 SDK found on PATH or in Homebrew.'
  dotnet_bin="$brew_prefix/opt/dotnet@10/bin"
  if [[ ! -x "$dotnet_bin/dotnet" && "$check_only" == 0 ]]; then
    brew install --formula dotnet@10 || fail 'Homebrew could not install the .NET 10 SDK.'
  fi
  export PATH="$dotnet_bin:$PATH"
  hash -r
  selects_dotnet_10 || fail 'The checkout must select a stable .NET 10 SDK. See docs/installation.md.'
fi

if ! has_python; then
  homebrew_prefix || fail 'Python 3.9 or later is required.'
  export PATH="$brew_prefix/bin:$PATH"
  hash -r
  if ! has_python && (( check_only == 0 )); then
    brew install --formula python || fail 'Homebrew could not install Python 3.'
    hash -r
  fi
  has_python || fail 'Python 3.9 or later is required.'
fi

if (( offline == 0 )); then
  if ! find_postgres_tools; then
    homebrew_prefix || fail 'A PostgreSQL 17 tool directory is required.'
    pg_bin="$brew_prefix/opt/postgresql@17/bin"
    if ! postgres_tools_ready "$pg_bin" && (( check_only == 0 )); then
      brew install --formula postgresql@17 || fail 'Homebrew could not install PostgreSQL 17.'
    fi
    postgres_tools_ready "$pg_bin" || fail 'PostgreSQL 17 tools are missing or incompatible. See docs/installation.md.'
  fi
  if ! has_codex; then
    homebrew_prefix || fail 'Codex CLI is required for the full bootstrap profile.'
    export PATH="$brew_prefix/bin:$PATH"
    hash -r
    if ! has_codex && (( check_only == 0 )); then
      brew install --cask codex || fail 'Homebrew could not install the Codex CLI.'
      hash -r
    fi
    has_codex || fail 'Codex CLI is unavailable. See docs/installation.md.'
  fi
fi

printf '%s\n' 'Dependency checks passed in this process. For caller PATH setup, see docs/installation.md.'
