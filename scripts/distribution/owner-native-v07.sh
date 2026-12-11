#!/bin/bash
# Run interactively on the reference Mac as the owner of a disposable GUI account.
set -euo pipefail
umask 077
fail() { printf 'FAIL: %s\n' "$*" >&2; exit 1; }
confirm() {
  printf '%s\nType %s to continue: ' "$1" "$2"
  read -r response
  [[ "$response" == "$2" ]] || fail "Confirmation was declined."
}
[[ ( $# == 3 || ( $# == 5 && ( $4 == --resume || $4 == --diagnostics ) ) ) && -t 0 && -t 1 &&
   $(uname -s) == Darwin && $(uname -m) == arm64 && $(id -u) != 0 ]] ||
  fail 'Use an interactive Apple Silicon desktop account and provide the release directory, revision and inventory digest.'
artifact=$(cd -P "$1" && pwd)
revision=$2
inventory_digest=$3
failed_receipt=${5:-}
mode=${4:-}
python=$(command -v python3) || fail 'Python 3 is required for the private rehearsal receipt verifier.'
profile="$HOME/.confluxor-local/profile"
runtime=/Applications/Confluxor
cli_root=/usr/local/lib/confluxor/cli
cli="$cli_root/confluxor"
host="$runtime/host/ConfluxorHost"
worker="$runtime/Confluxor.Worker"
path_file=/private/etc/paths.d/confluxor-cli
postgres=/opt/homebrew/opt/postgresql@17/bin
prefix=io.github.mmeshref.confluxor
domain="gui/$(id -u)"
sha() { /usr/bin/shasum -a 256 < "$1" | /usr/bin/awk '{print $1}'; }
installed_source() {
  "$python" -I -B -c 'import json,sys; print(json.load(open(sys.argv[1]))["sourceRevision"])' "$runtime/distribution.json"
}
if [[ -z "$failed_receipt" ]]; then
  for path in "$HOME/.confluxor-local" "$runtime" "$cli_root" "$path_file"; do
    [[ ! -e "$path" && ! -L "$path" ]] || fail "Destination already occupied: $path"
  done
  for id in cli runtime; do
    if /usr/sbin/pkgutil --pkg-info "$prefix.$id" >/dev/null 2>&1; then fail "Existing package receipt: $id"; fi
  done
else
  [[ -f "$failed_receipt" && ! -L "$failed_receipt" && $(sha "$artifact/release-assets.json") == "$inventory_digest" ]] ||
    fail 'The retained failure receipt or replacement release inventory is unavailable.'
  [[ -d "$profile" && ! -L "$profile" && -O "$profile" &&
     $(/usr/bin/stat -f %Lp "$profile") == 700 && ! -L "$profile/postgres/postmaster.pid" ]] ||
    fail 'The retained disposable profile must be private.'
  revisions=$("$python" -I -B - "$artifact/release-assets.json" "$failed_receipt" "$profile" "$mode" <<'PY'
import hashlib
import json
import pathlib
import re
import sys

inventory, receipt, profile = map(pathlib.Path, sys.argv[1:4])
retained = json.loads(inventory.read_bytes())["retainedNative"]
assert re.fullmatch(r"[0-9a-f]{40}", retained["sourceRevision"])
files = retained["profileEvidence"]
assert set(files) == {"identity-public", "postgres-ca.pem", "management-ca.pem", "postgres-setup.log"}
assert not any(path.is_symlink() for path in profile.parents)
for path, expected in [(receipt, retained["failedReceiptSha256"]), *((profile / name, digest) for name, digest in files.items())]:
    assert not path.is_symlink() and path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == expected
checkpoint = retained.get("checkpoint")
assert (sys.argv[4] == "--diagnostics") == (checkpoint == "diagnostics")
if checkpoint == "diagnostics":
    lines = receipt.read_text().splitlines()
    assert "PASS owner-observed portal enrollment and workspace; standalone CLI verified" in lines
    assert any(line.startswith("FAILED step=diagnostics exit=") for line in lines)
print(retained["sourceRevision"])
cli_revision = retained.get("cliRevision", retained["sourceRevision"])
assert re.fullmatch(r"[0-9a-f]{40}", cli_revision)
print(cli_revision)
PY
  ) || fail 'The failed receipt, enrollment or public trust anchors differ from the retained rehearsal.'
  previous=${revisions%%$'\n'*}
  previous_cli=${revisions#*$'\n'}
  [[ "$revision" != "$previous" ]] || fail 'Select the corrected replacement candidate.'
  for id in cli runtime; do /usr/sbin/pkgutil --pkg-info "$prefix.$id" >/dev/null; done
  installed=$(installed_source)
  [[ "$installed" == "$previous" || "$installed" == "$revision" ]] || fail 'An unrelated runtime is installed.'
fi
/usr/bin/sw_vers -productVersion | /usr/bin/awk -F. '$1 >= 14 { ok=1 } END { exit !ok }' || fail 'macOS 14 or later is required.'
[[ -x "$postgres/postgres" ]] && "$postgres/postgres" --version | /usr/bin/awk '/PostgreSQL\) 17\./ { ok=1 } END { exit !ok }' ||
  fail 'Make the supported PostgreSQL 17 executables available from Homebrew before starting. Leave existing services alone.'
/bin/launchctl print "$domain" >/dev/null || fail 'Use the logged-in graphical session.'
for label in management postgres; do
  if job=$(/bin/launchctl print "$domain/org.confluxor.local.$label" 2>/dev/null); then
    [[ -n "$failed_receipt" ]] || fail "Service label already occupied: $label"
    printf '%s\n' "$job" | /usr/bin/awk -v expected="path = $profile/org.confluxor.local.$label.plist" '
      { sub(/^[[:space:]]+/, "") } $0 == expected { found=1 } END { exit !found }' ||
      fail "The service label belongs to a different installation: $label"
  fi
done
tree=$("$python" -I -B - "$artifact" "$revision" "$inventory_digest" "$failed_receipt" <<'PY'
import hashlib
import json
import pathlib
import re
import sys

root = pathlib.Path(sys.argv[1]).resolve()
revision, digest, prior = sys.argv[2:]
assert re.fullmatch(r"[0-9a-f]{40}", revision)
assert re.fullmatch(r"[0-9a-f]{64}", digest)
manifest = root / "release-assets.json"
assert not manifest.is_symlink() and hashlib.sha256(manifest.read_bytes()).hexdigest() == digest
inventory = json.loads(manifest.read_bytes())
assert inventory["sourceRevision"] == revision and inventory["version"] == "0.7.0"
assert inventory["signature"] == "unsigned-private-development"
rows = inventory["artifacts"]
paths = {row["path"] for row in rows}
runtime = "native/confluxor-runtime-0.7.0-osx-arm64.pkg"
if inventory.get("scope") == "native-runtime-continuation":
    assert prior and len(rows) == 1 and paths == {runtime}
else:
    assert len(rows) == len(paths) == 21
    assert {runtime, "native/confluxor-cli-0.7.0-osx-arm64.pkg"} <= paths
for row in rows:
    path = root / row["path"]
    assert path.resolve().is_relative_to(root) and path.is_file() and not path.is_symlink()
    with path.open("rb") as stream:
        assert path.stat().st_size == row["size"] and hashlib.file_digest(stream, "sha256").hexdigest() == row["sha256"], row["path"]
assert re.fullmatch(r"[0-9a-f]{40}", inventory["sourceTree"])
print(inventory["sourceTree"])
PY
) || fail 'The exact release inventory or an artifact digest failed verification.'
receipt=$(/usr/bin/mktemp "$artifact/owner-native.XXXXXXXX")
step=preflight
owns_lifecycle=0
record() { printf '%s\n' "$*" >> "$receipt"; }
cleanup() {
  code=$?
  trap - EXIT
  if [[ $code != 0 ]]; then
    record "FAILED step=$step exit=$code"
    if [[ "$owns_lifecycle" == 1 && -x "$host" && -f "$profile/org.confluxor.local.management.plist" ]]; then
      "$host" local stop || record 'Cleanup stop failed. Use the installed local status and stop commands for this profile.'
    fi
    printf 'Incomplete receipt saved to %s. The disposable profile is retained.\n' "$receipt" >&2
  fi
  exit "$code"
}
trap cleanup EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM
record "candidate=$revision tree=$tree inventory_sha256=$inventory_digest"
record 'PASS preflight and all inventoried artifacts'
step=install
if [[ -z "$failed_receipt" ]]; then
  confirm 'Install the two private PKGs. Enter administrative approval in Installer and close its window after each installation.' INSTALL
  products=(cli runtime)
else
  confirm 'Retain the existing CLI and workspace. Stop this rehearsal’s services, back up the cluster, then replace the runtime through Installer. Close Installer when it finishes.' RESUME
  if [[ "$installed" == "$revision" ]]; then
    owns_lifecycle=1
    "$host" local stop
  else
    # An older runtime may return from bootout before PostgreSQL has exited.
    # Use the clean cutoff from the prior rehearsal, without its stop command.
    for label in management postgres; do
      if /bin/launchctl print "$domain/org.confluxor.local.$label" >/dev/null 2>&1; then
        fail 'The retained older runtime is still registered. A cold replacement is unavailable.'
      fi
    done
  fi
  [[ ! -e "$profile/postgres/postmaster.pid" && ! -L "$profile/postgres/postmaster.pid" ]] ||
    fail 'The disposable PostgreSQL process is still active.'
  LC_ALL=C "$postgres/pg_controldata" "$profile/postgres" | /usr/bin/awk '/^Database cluster state:/ { ok = ($NF == "down" && $(NF-1) == "shut") } END { exit !ok }' ||
    fail 'The disposable PostgreSQL cluster is not cleanly stopped.'
  evidence=$(/usr/bin/mktemp -d "$artifact/retained-native.XXXXXXXX")
  /bin/cp "$failed_receipt" "$evidence/failed-receipt"
  /bin/cp "$profile/postgres-setup.log" "$profile/org.confluxor.local.postgres.log" "$evidence/"
  if [[ -f "$profile/org.confluxor.local.management.log" ]]; then
    /bin/cp "$profile/org.confluxor.local.management.log" "$evidence/"
  fi
  /usr/bin/ditto "$profile/postgres" "$evidence/postgres-cutoff"
  record "PASS retained failure receipt and clean PostgreSQL cutoff preserved at $evidence"
  products=(runtime)
fi
for product in "${products[@]}"; do
  if [[ -n "$failed_receipt" && "$installed" == "$revision" ]]; then break; fi
  /usr/bin/open -W -a Installer "$artifact/native/confluxor-$product-0.7.0-osx-arm64.pkg"
  /usr/sbin/pkgutil --pkg-info "$prefix.$product" >/dev/null
done
[[ -x "$host" && -x "$worker" && -x "$cli" && -x "$runtime/local-identity-signer" && -x "$runtime/local-portal" ]]
version=$(/usr/bin/env -i HOME="$HOME" PATH=/usr/bin:/bin "$cli" --version)
cli_revision=$revision
if [[ -n "$failed_receipt" ]]; then cli_revision=$previous_cli; fi
[[ "$version" == "0.7.0+$cli_revision" && $(installed_source) == "$revision" ]] || fail "Unexpected installed CLI or runtime revision."
/usr/bin/env -i HOME="$HOME" PATH=/usr/bin:/bin "$cli" --help >/dev/null
record 'PASS graphical installation and standalone CLI version/help'
owns_lifecycle=1
ca="$profile/management-ca.pem"
verify_start() {
  "$host" local status
  [[ $(/usr/libexec/PlistBuddy -c 'Print :EnvironmentVariables:LC_ALL' "$profile/org.confluxor.local.postgres.plist") == C ]] ||
    fail 'The running PostgreSQL job does not declare the supported locale.'
  port=$(/usr/libexec/PlistBuddy -c 'Print :EnvironmentVariables:CONFLUXOR_MANAGEMENT_PORT' "$profile/org.confluxor.local.management.plist")
  [[ "$port" =~ ^[0-9]+$ ]]
  probe "$ca"
}
probe() {
  CONFLUXOR_MANAGEMENT_PORT="$port" CONFLUXOR_MANAGEMENT_PROBE_CA_PEM="$1" "$worker" ready
}
if [[ "$mode" == --diagnostics ]]; then
  record 'RETAINED prior native readiness, owner-observed portal authentication and workspace, standalone CLI and no paid funding'
else
  step=prepare
  if [[ -z "$failed_receipt" ]]; then "$host" local prepare --postgres-bin "$postgres"; fi
  "$host" local start
  verify_start
  record 'PASS private postgres/TLS preparation, protected enrollment and readiness'
  step=personal-workspace
  printf 'In the portal, sign in with your Mac account. If creating a new workspace, keep the suggested name or enter a label. For a resumed run, verify that the existing workspace opens. Close the window to continue.\n'
  "$host" local portal
  confirm 'Confirm the personal workspace opened and paid execution is still disabled.' WORKSPACE
  printf 'Authenticate in the standalone CLI. Run workspace list and confirm the same personal workspace appears, then type exit.\n'
  "$cli" --loopback-ca "$ca" local-login "https://127.0.0.1:$port/"
  confirm 'Confirm the CLI showed the workspace and no billable execution was configured.' VERIFIED
  record 'PASS owner-observed portal enrollment and workspace; standalone CLI verified'
  "$host" local stop
fi
step=diagnostics
"$host" local start --diagnostics
verify_start
"$host" local diagnostic
"$host" local stop
queue="$profile/state/tasks-v1.json"
[[ -s "$queue" ]] || fail 'The completed diagnostic snapshot was unavailable.'
before=$(/usr/bin/shasum -a 256 "$queue" | /usr/bin/awk '{print $1}')
"$host" local start
verify_start
set +e
probe "$profile/postgres-ca.pem"
wrong_ca=$?
set -e
[[ "$wrong_ca" == 1 ]] || fail "Wrong-anchor readiness had exit $wrong_ca."
if "$host" local diagnostic; then fail 'The diagnostic task was enabled in ordinary mode.'; fi
"$host" local stop
after=$(/usr/bin/shasum -a 256 "$queue" | /usr/bin/awk '{print $1}')
[[ "$before" == "$after" ]] || fail 'The diagnostic snapshot changed on restart.'
record 'PASS wrong trust anchor exit 1, normal diagnostic denial, nonbillable task, restart and durable snapshot'
step=removal
confirm 'Remove the two packages installed during this run. Keep the disposable database, configuration and credential files. The next prompt may require macOS administrative approval.' REMOVE
/usr/bin/sudo /bin/rm -rf -- "$runtime" "$cli_root"
/usr/bin/sudo /bin/rm -- "$path_file"
for product in cli runtime; do
  /usr/bin/sudo /usr/sbin/pkgutil --forget "$prefix.$product" >/dev/null
done
[[ ! -e "$runtime" && ! -e "$cli_root" && ! -e "$path_file" && -d "$profile/postgres" &&
   -f "$profile/identity-key" && -f "$profile/identity-public" && -f "$profile/management.key" ]]
[[ "$before" == "$(/usr/bin/shasum -a 256 "$queue" | /usr/bin/awk '{print $1}')" ]]
for label in management postgres; do
  if /bin/launchctl print "$domain/org.confluxor.local.$label" >/dev/null 2>&1; then fail "Service remains loaded: $label"; fi
done
record 'PASS data-preserving package removal and both private services stopped'
record 'COMPLETE exit=0; owner assisted with installation and explicit diagnostics'
printf 'Native receipt saved to %s. The disposable profile is retained in %s.\n' "$receipt" "$profile"
