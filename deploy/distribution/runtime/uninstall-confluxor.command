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

# Without search permission, both setup paths would appear to be absent.
library=/Library/Confluxor
if [[ ( -e $library && ! -x $library ) ||
      -e $library/chatgpt-setup.json || -L $library/chatgpt-setup.json ||
      -e $library/ChatGPT || -L $library/ChatGPT ]]; then
    printf 'Nothing was changed. Remove the ChatGPT setup first with sudo sender-setup uninstall.\n' >&2
    exit 1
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
# The label of a job gives its profile.
profile_of() {
    local name="${1#org.confluxor.local.}"
    name="${name%.*}"
    if [[ $1 == org.confluxor.local.named.* ]]; then printf '%s\n' "${name#named.}"; else printf 'default\n'; fi
}
# A loaded job ends its line in the listing. An entry for a disabled job does not.
still_listed() {
    awk -v label="$1" '$NF == label { found = 1 } END { exit !found }' <<<"$2"
}
# The loaded jobs of this installation's profiles. A profile belongs to another
# installation when its Worker or a sender runs from somewhere else. The database
# does not run from an installation, so the Worker's launch file beside its own tells
# which one it belongs to. Without that file it counts as this one.
installed_jobs() {
    local listing label details record loaded="" foreign=" "
    listing="$(/bin/launchctl print "gui/$UID")" || return 1
    while IFS= read -r label; do
        [[ -n $label ]] || continue
        if ! details="$(/bin/launchctl print "gui/$UID/$label" 2>/dev/null)"; then
            # A job that ended since the listing is gone. One still listed may be running.
            listing="$(/bin/launchctl print "gui/$UID")" || return 1
            ! still_listed "$label" "$listing" || return 1
            continue
        fi
        loaded="$loaded$label"$'\n'
        if [[ $label == *.postgres ]]; then
            record="$(sed -n 's/^[[:space:]]*path = //p' <<<"$details")"
            record="${record%.postgres.plist}.management.plist"
            [[ ! -f $record ]] || grep -qF "<string>$root/" "$record" || foreign="$foreign$(profile_of "$label") "
        else
            grep -qF "program = $root/" <<<"$details" || foreign="$foreign$(profile_of "$label") "
        fi
    done < <(grep -oE 'org\.confluxor\.local(\.named\.[^[:space:]]+)?\.(management|postgres|sender-metered|sender-subscription)' <<<"$listing" | sort -u)
    while IFS= read -r label; do
        [[ -z $label || $foreign == *" $(profile_of "$label") "* ]] || printf '%s\n' "$label"
    done <<<"$loaded"
}
unreadable() {
    printf 'Could not read the running services. Nothing was removed.\n' >&2
    exit 1
}

jobs="$(installed_jobs)" || unreadable
profiles="$(while IFS= read -r label; do [[ -z $label ]] || profile_of "$label"; done <<<"$jobs" | sort -u)"
for name in $profiles; do
    stop_profile "$name"
done

# Stop must leave no job of this installation loaded; otherwise launchd would keep
# running the services from files that are about to be removed.
jobs="$(installed_jobs)" || unreadable
if grep -qF 'org.confluxor.local' <<<"$jobs"; then
    printf 'Confluxor services are still loaded. Nothing was removed. Run local status and try again.\n' >&2
    exit 1
fi

printf 'Removing the runtime program files. An administrator password may be requested.\n'
sudo /bin/rm -rf -- "$root"
sudo /usr/sbin/pkgutil --forget "$receipt" >/dev/null 2>&1 || true
printf 'Confluxor was removed. Local data is kept in ~/.confluxor-local.\n'
