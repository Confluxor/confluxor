# Install Confluxor on Apple Silicon macOS

This guide takes a Mac from nothing to a claimed personal workspace using the native packages. It stops there: see [what this guide does not cover](#what-this-guide-does-not-cover). For other platforms and channels see the [distribution guide](distribution.md).

## Before you start

- A Mac with Apple Silicon (`uname -m` prints `arm64`) and macOS 14 or later.
- A regular macOS account. Do not run Confluxor as root. An administrator password is needed only to install or remove the packages.
- PostgreSQL 17 tools. With Homebrew: `brew install postgresql@17`. Confluxor creates its own private database and does not use a running PostgreSQL service.
- The packages and their `SHA256SUMS`, received over your trusted private channel, with the source revision you approved.

The packages are private, unsigned builds. Signing and public distribution are not available yet. Do not switch off Gatekeeper to work around this; if macOS refuses a package, stop and ask whoever supplied it. A maintainer builds them as described in the [distribution guide](distribution.md).

## Verify what you received

In the folder with the files and their `SHA256SUMS`:

```bash
shasum -a 256 -c SHA256SUMS
```

Every line must end with `OK`. If one does not, do not install. Compare the revision in `distribution.json` with the one you approved.

## Install

Open the runtime package (`confluxor-runtime-VERSION-osx-arm64.pkg`) and follow the installer. It puts the program in `/Applications/Confluxor`. Installing does not start anything.

The command line client is a separate package (`confluxor-cli-VERSION-osx-arm64.pkg`). It installs into `/usr/local/lib/confluxor/cli` and adds `/private/etc/paths.d/confluxor-cli`. Open a new Terminal window afterwards, then:

```bash
confluxor --version
```

The revision after `+` must match the approved one. Without the package, extract `confluxor-cli-VERSION-osx-arm64.tar.gz` and run `./confluxor` from that folder.

## Prepare and start

Open `/Applications/Confluxor/local-setup.command` in Finder, or run it in Terminal.

1. In the menu, choose **1. Prepare a new private local database and HTTPS credentials** and answer `y`. Expect `The isolated PostgreSQL database is prepared`. Your data is in `~/.confluxor-local`.
2. Open it again and choose **2. Start using your macOS account**. Approve the macOS prompt if one appears. Expect `Confluxor is ready at https://127.0.0.1:PORT`. Inference and publication stay disabled.
3. At any time, choose **3. Check local status**, or **4. Stop local services and preserve data** to stop.

If preparation reports that PostgreSQL 17 was not found, install it and run step 1 again, or give its folder:

```bash
/Applications/Confluxor/host/ConfluxorHost local prepare --postgres-bin /absolute/path/to/postgresql@17/bin
```

### A second, separate installation

A named profile has its own database and data in `~/.confluxor-local-profiles/NAME`. Names use lower case letters, digits and single dashes.

```bash
/Applications/Confluxor/local-setup.command --profile trial
```

## Claim your personal workspace

With Confluxor running (add `--profile NAME` after `local` for a named profile):

```bash
confluxor local --owner bootstrap bootstrap status
```

A new installation shows `state unclaimed` and an `owner` identifier. Create the workspace, with a new identifier from `uuidgen` as the operation, the owner shown above, and a name:

```bash
confluxor local --owner bootstrap bootstrap personal-workspace "$(uuidgen | tr A-Z a-z)" OWNER "My workspace"
```

Expect `state claimed` and a `workspace` identifier. Check it:

```bash
confluxor local workspace list
```

In the portal, choose **5. Open the personal portal** in Local Setup while Confluxor is running.

## Upgrade

An installed upgrade does not stop a running installation by itself. First stop the default installation and every named profile you started:

```bash
/Applications/Confluxor/host/ConfluxorHost local stop
/Applications/Confluxor/host/ConfluxorHost local --profile trial stop
```

Then install the newer package and start again. Your data is kept. To go back, stop, install the previous package and start. If the newer release changed the database schema, follow the [recovery runbook](recovery.md) instead.

## Remove

Stop the default installation and every named profile as above. There is no uninstaller yet, so remove the program and its package receipts yourself:

```bash
sudo rm -rf /Applications/Confluxor
sudo pkgutil --forget io.github.mmeshref.confluxor.runtime
```

For the command line client:

```bash
sudo rm -rf /usr/local/lib/confluxor/cli /private/etc/paths.d/confluxor-cli
sudo pkgutil --forget io.github.mmeshref.confluxor.cli
```

Your data stays in `~/.confluxor-local` and `~/.confluxor-local-profiles`. Installing again reuses it. Delete those folders only if you want to lose the database and keys for good.

## Troubleshooting

| What you see | What to do |
| --- | --- |
| `PostgreSQL 17 was not found` | Install it, or pass `--postgres-bin` as above. |
| `Confluxor is already loaded` | Check status, or stop before starting again. |
| `An existing local process has not stopped` | Run stop, then start. |
| `not-found-or-denied` | The answer is the same for missing and for forbidden. Check the workspace with `workspace list` and the profile name. |

## What this guide does not cover

- Opening Confluxor from Applications or Spotlight, and an uninstaller: not available yet.
- Creating a project, connecting a provider, funding, limits and the first engineering task: these depend on open release work ([issue 51](https://github.com/Confluxor/confluxor/issues/51)).
- Homebrew and hosted installations.

## What was checked

On 28 December 2026, at source revision `0d69ded2`, on macOS 27.2.1 (Apple Silicon), with a locally built unsigned build and a new named profile:

- run: checksum verification, the CLI from its archive (`--version`, `--help`), Local Setup choices 1 to 4 from the runtime archive, `bootstrap status`, `bootstrap personal-workspace` and `workspace list`;
- inspected only: the contents and install paths of the CLI package;
- not run at this revision: installing through the installer, the default profile, the portal, upgrade, rollback and removal.
