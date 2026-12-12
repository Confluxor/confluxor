#!/bin/bash
set -eu
umask 077

root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
host="$root/host/ConfluxorHost"
if [[ ! -x $host || $(/usr/bin/uname -sm) != 'Darwin arm64' || $UID == 0 ]]; then
    printf 'Open Local Setup using the installed Apple Silicon runtime from your regular macOS account.\n' >&2
    exit 2
fi

profile=''
if [[ $# -eq 2 && $1 == --profile && -n $2 ]]; then
    profile=$2
elif [[ $# -ne 0 ]]; then
    printf 'Use local-setup.command [--profile NAME].\n' >&2
    exit 2
fi
run_local() {
    if [[ -n $profile ]]; then exec "$host" local --profile "$profile" "$@"; fi
    exec "$host" local "$@"
}

printf 'Confluxor Local Setup\n\n'
printf '1. Prepare a new private local database and HTTPS credentials\n'
printf '2. Start using your macOS account\n'
printf '3. Check local status\n'
printf '4. Stop local services and preserve data\n'
printf '5. Open the personal portal\n'
printf '6. Start with an operator-prepared identity profile\n'
printf '7. Start personal project setup with execution closed\n'
printf '8. Start with an approved personal engineering selection\n'
printf 'Enter a choice, or press Return to exit: '
IFS= read -r choice || exit 0
case "$choice" in
    1)
        printf 'Preparation uses PostgreSQL 17 and writes only the Confluxor local profile in your home directory. Continue? [y/N] '
        IFS= read -r confirmation || exit 0
        [[ $confirmation == y || $confirmation == Y ]] || exit 0
        run_local prepare
        ;;
    2) run_local start ;;
    5) run_local portal ;;
    6)
        printf 'Select the identity profile supplied by the administrator of your approved issuer.\n'
        identity=$(/usr/bin/osascript -e 'POSIX path of (choose file with prompt "Select the approved Confluxor identity profile")') || exit 0
        printf 'Select the approved local CLI registration template. Cancel to start without creating one.\n'
        if registration=$(/usr/bin/osascript -e 'POSIX path of (choose file with prompt "Select the approved local CLI registration template")'); then
            run_local start --identity-file "$identity" --cli-template "$registration"
        fi
        run_local start --identity-file "$identity"
        ;;
    3) run_local status ;;
    4) run_local stop ;;
    7) run_local start --engineering-setup ;;
    8)
        selection=$(/usr/bin/osascript -e 'POSIX path of (choose file with prompt "Select the approved Confluxor engineering selection")') || exit 0
        printf 'Enter the approved SHA-256 from your engineering configuration receipt: '
        IFS= read -r pin || exit 0
        run_local start --engineering-profile "$selection" --sha256 "$pin"
        ;;
    '') exit 0 ;;
    *) printf 'Enter a listed choice.\n' >&2; exit 2 ;;
esac
