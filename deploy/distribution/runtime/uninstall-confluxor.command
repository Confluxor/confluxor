#!/bin/bash
set -eu
umask 077

# Stops the local Confluxor services of this macOS account, then removes the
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

"$host" local stop

# Stop must leave no Confluxor job loaded; otherwise launchd would keep running
# the Worker from files that are about to be removed.
if /bin/launchctl print "gui/$UID" 2>/dev/null | grep -qF 'org.confluxor.local'; then
    printf 'Confluxor services are still loaded. Nothing was removed. Run local status and try again.\n' >&2
    exit 1
fi

printf 'Removing the runtime program files. An administrator password may be requested.\n'
sudo /bin/rm -rf -- "$root"
sudo /usr/sbin/pkgutil --forget "$receipt" >/dev/null 2>&1 || true
printf 'Confluxor was removed. Local data is kept in ~/.confluxor-local.\n'
