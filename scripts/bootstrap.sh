#!/usr/bin/env bash
set -euo pipefail

fail() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)"
cd -- "$repo_root"
[[ -f global.json && -f EngineeringOrchestrator.slnx ]] || fail 'An existing repository checkout is required.'
[[ "$(uname -s)" == Darwin && "$(uname -m)" == arm64 ]] ||
  fail 'Automatic installation supports Apple Silicon macOS. See docs/installation.md.'

if ! command -v brew >/dev/null 2>&1; then
  if [[ ! -x /opt/homebrew/bin/brew ]]; then
    xcode-select -p >/dev/null 2>&1 ||
      fail 'Install Apple Command Line Tools with xcode-select --install, then rerun.'
    command -v curl >/dev/null 2>&1 || fail 'curl is required to download the official Homebrew installer.'
    installer="$(mktemp)" || fail 'Unable to create a temporary installer file.'
    trap 'rm -f -- "$installer"' EXIT
    curl --fail --silent --show-error --location \
      https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh -o "$installer"
    /bin/bash "$installer"
  fi
  export PATH="/opt/homebrew/bin:$PATH"
fi
command -v brew >/dev/null 2>&1 || fail 'Homebrew is unavailable.'
brew_prefix="$(brew --prefix)"
export HOMEBREW_NO_AUTO_UPDATE=1 HOMEBREW_NO_INSTALL_UPGRADE=1
export PATH="$PATH:$brew_prefix/bin:$brew_prefix/sbin"
hash -r

for tool in git jq; do
  if ! "$tool" --version >/dev/null 2>&1; then
    brew install "$tool"
    export PATH="$brew_prefix/bin:$PATH"
    hash -r
  fi
  "$tool" --version >/dev/null 2>&1 || fail "$tool failed its version check."
done

if ! codex --version >/dev/null 2>&1; then
  brew install --cask codex
  export PATH="$brew_prefix/bin:$PATH"
  hash -r
fi
codex --version >/dev/null 2>&1 || fail 'Codex failed its version check.'

selected_sdk="$(dotnet --version 2>/dev/null || true)"
if [[ ! "$selected_sdk" =~ ^10\.0\.[0-9]+$ ]]; then
  dotnet_bin="$brew_prefix/opt/dotnet@10/bin"
  if [[ ! -x "$dotnet_bin/dotnet" ]]; then
    brew install --formula dotnet@10
  fi
  export PATH="$dotnet_bin:$PATH"
  hash -r
  selected_sdk="$(dotnet --version 2>/dev/null || true)"
fi
[[ "$selected_sdk" =~ ^10\.0\.[0-9]+$ ]] || fail 'The checkout must select a stable .NET 10.0 SDK.'

postgres_tools_ready() {
  local version
  version="$(psql --version 2>/dev/null)" && [[ "$version" == 'psql (PostgreSQL) 17.'* ]] &&
    version="$(pg_isready --version 2>/dev/null)" && [[ "$version" == 'pg_isready (PostgreSQL) 17.'* ]]
}

if ! postgres_tools_ready; then
  pg_bin="$brew_prefix/opt/postgresql@17/bin"
  if [[ ! -x "$pg_bin/psql" || ! -x "$pg_bin/pg_isready" ]]; then
    brew install postgresql@17
  fi
  export PATH="$pg_bin:$PATH"
  hash -r
fi
postgres_tools_ready || fail 'PostgreSQL 17 client executables failed verification.'

printf '%s\n' 'Required executables verified in the bootstrap process.'
if ! PATH=/usr/bin:/bin:/usr/sbin:/sbin /bin/zsh -lic '
  cd -- "$1" || exit 1
  brew --version && git --version && jq --version && codex --version &&
    sdk="$(dotnet --version)" && [[ "$sdk" =~ ^10\.0\.[0-9]+$ ]] &&
    [[ "$(psql --version)" == "psql (PostgreSQL) 17."* ]] &&
    [[ "$(pg_isready --version)" == "pg_isready (PostgreSQL) 17."* ]]
' bootstrap "$repo_root" >/dev/null 2>&1; then
  fail 'Fresh zsh dependency checks failed. Configure PATH as shown in docs/installation.md and rerun.'
fi
printf '%s\n' 'Fresh zsh dependency checks passed.'
