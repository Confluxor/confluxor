#!/usr/bin/env bash
set -euo pipefail
umask 077
ROOT="${ORCHESTRIX_HOME:-${ORCH_HOME:-$HOME/Documents/orchestrix}}"
[[ "$(uname -s)" == Darwin ]] || { echo 'This installer targets macOS.' >&2; exit 1; }
[[ "$ROOT" = /* ]] || { echo 'ORCHESTRIX_HOME (or legacy ORCH_HOME) must be absolute.' >&2; exit 1; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
need() { command -v "$1" >/dev/null 2>&1 || die "Required executable missing: $1"; }
for tool in curl bash uname mkdir grep sleep; do need "$tool"; done
if ! xcode-select -p >/dev/null 2>&1; then
  xcode-select --install || true
  die 'Complete the macOS Command Line Tools installation dialog, then rerun this script.'
fi
if ! command -v brew >/dev/null 2>&1; then
  for candidate in /opt/homebrew/bin/brew /usr/local/bin/brew; do
    if [[ -x "$candidate" ]]; then eval "$("$candidate" shellenv)"; break; fi
  done
fi
if ! command -v brew >/dev/null 2>&1; then
  installer="$(mktemp)"
  curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh -o "$installer"
  /bin/bash "$installer" || { rm -f "$installer"; die 'Homebrew installation failed'; }
  rm -f "$installer"
  for candidate in /opt/homebrew/bin/brew /usr/local/bin/brew; do
    if [[ -x "$candidate" ]]; then eval "$("$candidate" shellenv)"; break; fi
  done
fi
need brew
BREW_BIN="$(command -v brew)"
eval "$("$BREW_BIN" shellenv)"
ZPROFILE="${ZDOTDIR:-$HOME}/.zprofile"
ZSHRC="${ZDOTDIR:-$HOME}/.zshrc"
mkdir -p "$(dirname "$ZPROFILE")"
PATH_LINE="eval \"\$(\"$BREW_BIN\" shellenv)\""
for rc in "$ZPROFILE" "$ZSHRC"; do
  touch "$rc"
  grep -Fqx "$PATH_LINE" "$rc" || printf '\n%s\n' "$PATH_LINE" >> "$rc"
done
for formula in git jq awscli postgresql@17; do
  brew list --versions "$formula" >/dev/null 2>&1 || brew install "$formula"
done
for tool in git jq aws; do need "$tool"; "$tool" --version; done
if ! command -v dotnet >/dev/null || ! dotnet --list-sdks | grep -Eq '^10\.'; then
  brew install --cask dotnet-sdk || die 'Install .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0 and rerun.'
fi
need dotnet
dotnet --list-sdks | grep -Eq '^10\.' || die '.NET 10 SDK not found; install it and rerun.'
if ! command -v codex >/dev/null 2>&1 || ! env -i PATH="$PATH" HOME="$HOME" codex --version >/dev/null 2>&1; then
  brew install --cask codex || true
  hash -r
fi
if ! command -v codex >/dev/null 2>&1 || ! env -i PATH="$PATH" HOME="$HOME" codex --version >/dev/null 2>&1; then
  if ! command -v npm >/dev/null 2>&1; then brew install node; fi
  need npm
  NPM_PREFIX="$HOME/.local/engineering-orchestrator"
  mkdir -p "$NPM_PREFIX"
  npm install --global --prefix "$NPM_PREFIX" @openai/codex
  export PATH="$NPM_PREFIX/bin:$PATH"
  hash -r
  NPM_LINE='export PATH="$HOME/.local/engineering-orchestrator/bin:$PATH"'
  for rc in "$ZPROFILE" "$ZSHRC"; do
    grep -Fqx "$NPM_LINE" "$rc" || printf '\n%s\n' "$NPM_LINE" >> "$rc"
  done
fi
need codex
env -i PATH="$PATH" HOME="$HOME" codex --version || die 'Codex installed but cannot execute.'
env -i PATH="$PATH" HOME="$HOME" codex exec --help >/dev/null || die 'Codex non-interactive execution unavailable.'
/bin/zsh -lic 'command -v codex >/dev/null && env -i PATH="$PATH" HOME="$HOME" codex --version && command -v dotnet >/dev/null && command -v aws >/dev/null && command -v jq >/dev/null && command -v git >/dev/null' || die 'Fresh zsh session failed dependency checks; inspect shell startup files.'
PG_BIN="$(brew --prefix postgresql@17)/bin"
for tool in pg_isready psql createdb pg_dump; do [[ -x "$PG_BIN/$tool" ]] || die "Missing PostgreSQL executable: $tool"; done
brew services start postgresql@17
for i in {1..30}; do "$PG_BIN/pg_isready" -q && break; sleep 1; done
"$PG_BIN/pg_isready" -q || { echo 'PostgreSQL unavailable'; exit 1; }
if ! "$PG_BIN/psql" -d postgres -Atqc "SELECT 1 FROM pg_database WHERE datname='engineering_orchestrator'" | grep -qx 1; then
  "$PG_BIN/createdb" engineering_orchestrator
fi
mkdir -p "$ROOT"/{src,tests,config,db,scripts,logs,workspaces}
cd "$ROOT"
[[ -d .git ]] || git init
if [[ ! -f .gitignore ]]; then cat > .gitignore <<'IGNORE'
**/bin/
**/obj/
.env*
logs/
workspaces/
publish/
config/providers.local.json
*.dump
IGNORE
fi
if [[ ! -f src/Orchestrix.Worker/Orchestrix.Worker.csproj ]]; then
  dotnet new worker -n Orchestrix.Worker -o src/Orchestrix.Worker
fi
if [[ ! -f config/providers.json ]]; then cat > config/providers.json <<'JSON'
{
  "maxConcurrentJobs": 2,
  "paidDailyCapUsd": 0,
  "paidMonthlyCapUsd": 0,
  "providers": {
    "codex": {"enabled": false, "authentication": "chatgpt", "model": null},
    "openai": {"enabled": false, "authentication": "keychain", "model": null},
    "bedrock": {"enabled": false, "profile": "orchestrator", "region": null, "model": null}
  }
}
JSON
fi
dotnet build src/Orchestrix.Worker
# Verify the actual project SDK and record executable paths for future workers.
dotnet --version
printf '%s\n' "$(command -v codex)" > config/codex-executable.local
printf '%s\n' "$(command -v aws)" > config/aws-executable.local
printf '\nScaffold created at %s\nPostgreSQL binaries: %s\nNo provider enabled. No paid calls made.\nOpen a new Terminal tab (or run exec zsh -l), then follow PLAN.md for authentication and implementation.\n' "$ROOT" "$PG_BIN"
