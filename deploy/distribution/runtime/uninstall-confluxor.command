#!/bin/bash
set -eu
umask 077

# Stops the local services of this installation for this macOS account, then removes the
# runtime program files and forgets the runtime package receipt. The local
# database and private state in ~/.confluxor-local are kept.

root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
host="$root/host/ConfluxorHost"
receipt="io.github.mmeshref.confluxor.runtime"
if [[ $root == /Applications/Confluxor ]] && [[ -x $host && $(/usr/bin/uname -sm) == 'Darwin arm64' && $UID != 0 ]]; then
    :
else
    printf 'Run the uninstaller from the installed Apple Silicon runtime, using your regular macOS account.\n' >&2
    exit 2
fi

printf 'Confluxor uninstaller\n\n'
printf 'This stops Confluxor services and removes %s.\n' "$root"
printf 'Your local database and private state are kept in ~/.confluxor-local.\n'
printf 'Continue? [y/N] '
IFS= read -r confirmation || exit 0
[[ $confirmation == y || $confirmation == Y ]] || exit 0

stop_profile() {
    if [[ $1 == default ]]; then
        "$host" local stop
    else
        "$host" local --profile "$1" stop
    fi
}
# The org.confluxor.local jobs whose Worker runs from this installation.
installed_jobs() {
    /bin/launchctl print "gui/$UID" 2>/dev/null |
        grep -oE 'org\.confluxor\.local(\.named\.[^[:space:]]+)?\.management' | sort -u |
        while IFS= read -r label; do
            /bin/launchctl print "gui/$UID/$label" 2>/dev/null | grep -qF "program = $root/" && printf '%s\n' "$label"
        done || true
}

for label in $(installed_jobs); do
    name="${label#org.confluxor.local.}"
    name="${name%management}"
    name="${name#named.}"
    name="${name%.}"
    stop_profile "${name:-default}"
done

# Stop must leave no job of this installation loaded; otherwise launchd would keep
# running the Worker from files that are about to be removed.
if installed_jobs | grep -qF 'org.confluxor.local'; then
    printf 'Confluxor services are still loaded. Nothing was removed. Run local status and try again.\n' >&2
    exit 1
fi

printf 'Removing the runtime program files. An administrator password may be requested.\n'
sudo /bin/rm -rf -- "$root"
sudo /usr/sbin/pkgutil --forget "$receipt" >/dev/null 2>&1 || true
printf 'Confluxor was removed. Local data is kept in ~/.confluxor-local.\n'
