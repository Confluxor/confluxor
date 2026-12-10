#!/bin/bash
set -euo pipefail
umask 077

usage() {
    printf 'Usage: %s {start|stop|restart|status|doctor} [reviewed-agent.plist]\n' "$0"
}
[[ $# -gt 0 && $# -le 2 ]] || { usage >&2; exit 2; }
[[ $1 != --help ]] || { usage; exit 0; }
[[ $(/usr/bin/uname -s) == Darwin && $UID != 0 ]] || {
    printf 'Use this command from the intended macOS user account and graphical session.\n' >&2
    exit 2
}

root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
worker="$root/Confluxor.Worker"
domain="gui/$UID"
label="org.confluxor.management"
job="$domain/$label"
profile="${2:-$HOME/Library/LaunchAgents/$label.plist}"

loaded() { /bin/launchctl print "$job" >/dev/null 2>&1; }
validate_profile() {
    [[ $profile == /* && -f $profile && ! -L $profile && -O $profile ]] &&
        /usr/bin/plutil -lint -- "$profile" >/dev/null &&
        [[ $(/usr/libexec/PlistBuddy -c 'Print :Label' "$profile") == "$label" ]] &&
        [[ $(/usr/libexec/PlistBuddy -c 'Print :ProgramArguments:0' "$profile") == "$worker" ]] &&
        [[ $(/usr/libexec/PlistBuddy -c 'Print :ProgramArguments:1' "$profile") == manage ]]
}
check_session() {
    /bin/launchctl print "$domain" >/dev/null 2>&1 || {
        printf 'The graphical launchd domain is unavailable. Sign in to the intended macOS desktop.\n' >&2
        exit 2
    }
}
check_installation() {
    [[ -x $worker && -r "$root/Confluxor.Worker.runtimeconfig.json" ]] || {
        printf 'The Worker or its runtime configuration is missing. Verify and reinstall the runtime package.\n' >&2
        exit 2
    }
    validate_profile || {
        printf 'Prepare the private LaunchAgent described in onboarding.html with this installed Worker path.\n' >&2
        exit 2
    }
}
start() {
    check_installation
    if ! loaded; then /bin/launchctl bootstrap "$domain" "$profile"; fi
}
stop() {
    if loaded; then /bin/launchctl bootout "$job"; fi
}
probe() {
    if ! loaded; then
        printf 'Confluxor is stopped in this graphical session.\n'
        return 1
    fi
    if "$worker" ready; then
        printf 'Confluxor is loaded and its TLS readiness check passed.\n'
    else
        printf 'Confluxor is loaded. Check its status, configured TLS trust and private service logs.\n' >&2
        return 1
    fi
}

case $1 in
    start) check_session; start ;;
    stop) check_session; stop ;;
    restart) check_session; check_installation; stop; start ;;
    status) check_session; probe ;;
    doctor) check_installation; check_session; probe ;;
    *) usage >&2; exit 2 ;;
esac
