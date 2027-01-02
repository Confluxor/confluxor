# Install Confluxor on Linux from the packages

This page takes you from a clean Linux machine to a working command-line client,
or to a running Confluxor runtime, using the `.tar.gz` archive or the `.deb`
package. To build Confluxor from source on Ubuntu 24.04 instead, follow the
Linux source setup page; this page does not repeat its steps.

**These packages are not published yet.** No Confluxor release exists, so there
is nothing to download today. The file names, install paths and commands below
are the ones `scripts/distribution/build.py` and
`scripts/distribution/installers.py` produce. Until publication is authorised
in issue #51, ask whoever supplies your installation for the files, their
`SHA256SUMS` and their `distribution.json`, or build them yourself as the
distribution guide describes. Do not treat any download line here as live.

> **Pending publication.** When a release is published, the files appear on the
> repository's Releases page at
> https://github.com/Confluxor/confluxor/releases, with the names used below.
> That page is empty today: it says "There aren't any releases here".

This page was written against package version `1.0.0`. Replace `1.0.0` with the
version in the file names you were given.

## Where the Linux path stops

On Linux the packaged runtime starts and answers on loopback, and the portal,
when the build includes one, stops at **Sign in to Confluxor**.

- **Why:** signing in without an identity provider is the job of the personal
  local setup, and that setup exists only for Apple Silicon Macs. On Linux,
  `host/ConfluxorHost local ...` stops with `Local setup requires Apple Silicon
  macOS.`, and this page does not configure an identity provider.
- **What to do:** stop there. It is the expected end of this page, not a mistake
  in your installation. The client, the runtime, the readiness check and the
  configuration probe all work without signing in.

Issue #8 moves the rest of the Linux qualification after V1, and issue #51 keeps
the path to a first real task open.

## Choose what to install

| File | What it is | Needs root |
| --- | --- | --- |
| `confluxor-cli-1.0.0-linux-x64.tar.gz` | Command-line client, unpacked into a folder you choose. | No |
| `confluxor-cli-1.0.0-linux-x64.deb` | The same client, installed to `/usr/lib/confluxor/cli`, with `/usr/bin/confluxor` on your `PATH`. | Yes |
| `confluxor-runtime-1.0.0-linux-x64.tar.gz` | Worker, configuration probe and database operator, unpacked into a folder you choose. | No |
| `confluxor-runtime-1.0.0-linux-x64.deb` | The same runtime, installed to `/usr/lib/confluxor/runtime`. | Yes |

There is also a `linux-arm64` file for each of the four, for ARM64 machines.

```bash
uname -m
```

`x86_64` means `linux-x64` and the Debian architecture `amd64`. `aarch64` means
`linux-arm64` and `arm64`.

Both formats are self-contained: the .NET runtime is inside the package, so you
do not install .NET, an SDK or Node.js. An archive unpacks to one top-level
folder with the same name as the file without `.tar.gz`, for example
`confluxor-cli-1.0.0-linux-x64/`.

## Verify what you received

Each format has its own checksum list and manifest. `SHA256SUMS` and
`distribution.json` cover the archives; `NATIVE-SHA256SUMS` and
`native-packages.json` cover the `.deb` files. Check the files you actually
downloaded.

### Verify the archive

Put the archives, `SHA256SUMS` and `distribution.json` in one folder, then:

```bash
sha256sum -c --ignore-missing SHA256SUMS
```

`SHA256SUMS` also lists `Confluxor.Engineer.Cli.1.0.0.nupkg`, the tool package,
which this page does not ask you to download. `--ignore-missing` skips the lines
for files you do not have instead of failing on them; every line it does print
must end in `OK`. It also skips a file you do have but saved under another name,
such as `confluxor-cli-1.0.0-linux-x64 (1).tar.gz`, even if that file is damaged,
and the command still exits `0` when another listed file passes. Every file you
are going to unpack or install must have its own `OK` line; if one is missing,
rename the file to the name in the list and run the command again. If a line
prints and does not end in `OK`, stop and ask for the files again. If you
have every file the list names, `sha256sum -c SHA256SUMS` checks all of them and
prints the same `OK` lines.

`SHA256SUMS` detects a damaged or swapped file against the manifest you were
given. It does not prove who built it. Compare the `sourceRevision` in
`distribution.json` with the revision you approved:

```bash
python3 -c 'import json;print(json.load(open("distribution.json"))["sourceRevision"])'
```

Expect 40 hexadecimal characters.

### Verify the .deb

The `.deb` files are not in `SHA256SUMS`. The native package builder writes a
separate list and manifest for them, `NATIVE-SHA256SUMS` and
`native-packages.json`.

If you have the whole native set (both `.deb` files, both receipts,
`native-packages.json` and `NATIVE-SHA256SUMS`), put them in one folder and check
every line. The two receipts are the `<package>.deb.receipt.json` files the
builder writes beside each package:

```bash
sha256sum -c NATIVE-SHA256SUMS
```

This is the only set that passes the plain command, because the list names both
packages and both receipts. Every line must end in `OK`. If one does not, stop
and do not install the package.

If you have less than the whole set (a download usually gives you only the
`.deb` files, and you may have one package with its receipt but not the other),
the plain command exits `1`, because the list names files you do not have. Check
the packages you do have, and the list skips the rest:

```bash
sha256sum -c --ignore-missing NATIVE-SHA256SUMS
```

Every line it prints must end in `OK`; if one does not, stop and do not install
the package. Every package you are going to install must have its own `OK` line,
and so must its receipt and `native-packages.json` if you have them. A file saved
under another name is skipped instead, and the command still exits `0` when
another listed file passes, so if a file you have has no line, rename it to the
name in the list and run the command again.

Either way, compare the `sourceRevision` that `native-packages.json` records for
that `.deb` with the revision you approved. If you do not have
`native-packages.json`, ask for it: it is one small file, and it is the only
place the `.deb`'s source revision is recorded. When it arrives, put it in the
folder and run the checksum command again, so that its line is checked too.

```bash
python3 -c 'import json
m = json.load(open("native-packages.json"))
for p in m["packages"]:
    print(p["artifact"]["path"], p["sourceRevision"])'
```

**Expected:** one line per package, each ending in the revision you approved:

```text
confluxor-cli-1.0.0-linux-x64.deb 4f1c2a9e8b7d6c5a4b3f2e1d0c9b8a7f6e5d4c3b
confluxor-runtime-1.0.0-linux-x64.deb 4f1c2a9e8b7d6c5a4b3f2e1d0c9b8a7f6e5d4c3b
```

Do this for both `.deb` files before you run any `sudo apt-get install` line
below.

## Install the client from the archive

```bash
tar -xzf confluxor-cli-1.0.0-linux-x64.tar.gz
cd confluxor-cli-1.0.0-linux-x64
./confluxor --help
./confluxor --version
```

**Expected:** help text that includes a `confluxor login` line, then a version
such as `1.0.0+4f1c2a9e8b7d6c5a4b3f2e1d0c9b8a7f6e5d4c3b`. The part after `+`
is the source revision and must match the one you approved.

Nothing is installed system-wide. To use the client from other folders in this
shell:

```bash
export PATH="$PWD:$PATH"
```

### Signing in

The client talks to an existing installation and needs a public registration
file from its administrator:

```bash
confluxor login /absolute/path/to/registration.json
```

A fresh Linux machine has no installation to join, and hosted sign-in is still
open work in issue #51, so the client path stops at the offline commands above.

## Install the client from the .deb

```bash
sudo apt-get install -y ./confluxor-cli-1.0.0-linux-x64.deb
```

`apt-get` installs the local file and resolves its dependencies from your
distribution's archive. Then check what landed:

```bash
dpkg-query -W -f='${Version} ${Architecture}\n' confluxor-cli
command -v confluxor
confluxor --version
```

**Expected:** `1.0.0 amd64` (`arm64` on ARM64), `/usr/bin/confluxor`, and the
same `1.0.0+<revision>` line as the archive.

`/usr/bin/confluxor` is a symlink to `../lib/confluxor/cli/confluxor`, so
`/usr/bin` is already on your `PATH` and you do not need a new shell.

### Ubuntu 24.04: this package does not install yet

The package declares this dependency line, built from `DEBIAN_DEPENDENCIES` in
`scripts/distribution/installers.py`:

```text
ca-certificates, libc6 (>= 2.36), libgcc-s1, libgssapi-krb5-2, libicu76 | libicu72, libssl3t64 | libssl3, libstdc++6, zlib1g
```

Debian 13 ships `libicu76`, so both packages install there. Ubuntu 24.04 ships
`libicu74`, which the line does not accept. On Ubuntu 24.04.5 x64 the install
stops before anything is written:

```text
The following packages have unmet dependencies:
 confluxor-cli : Depends: libicu76 but it is not installable or
E: Unable to correct problems, you have held broken packages.
```

That is issue #99, not your setup. Check without changing the system:

```bash
apt-get install -s --no-install-recommends ./confluxor-cli-1.0.0-linux-x64.deb
```

Until #99 is fixed, **use the `.tar.gz` archive on Ubuntu 24.04**. It needs
`libicu` (`libicu74` on Ubuntu 24.04): without it, `confluxor --help`,
`ConfluxorHost check`, `Confluxor.Worker manage` and `ready` stop with
`Couldn't find a valid ICU package`. With `libicu74` installed, the archive runs
on Ubuntu 24.04 today. Ubuntu 26.04 lists `libicu78`, which the line does not
accept either; nobody has tested that release.

## Install the runtime

The runtime is the part that serves the management API and, in a build that
includes it, the portal. It is separate from the client.

If you are still in the client folder from the steps above, leave it first with
`cd ..`, because the runtime archive sits beside the client archive. From the
archive:

```bash
(umask 022; tar -xzf confluxor-runtime-1.0.0-linux-x64.tar.gz)
cd confluxor-runtime-1.0.0-linux-x64
./host/ConfluxorHost check
```

The `umask` matters here. With `0002`, which a regular user gets in a plain
Ubuntu container, the unpacked folders are group-writable and the Worker stops
with `Management startup stage [console].` when the portal is enabled. The
runtime folder and every folder above it must not be group- or other-writable.
The `(umask 022; ...)` form above sets the modes on the folders it creates. On a
tree you already unpacked, `chmod -R go-w .` fixes it; if a folder above it is
group-writable, fix that one with `chmod go-w`.

From the `.deb` (subject to the same #99 dependency on Ubuntu 24.04):

```bash
sudo apt-get install -y ./confluxor-runtime-1.0.0-linux-x64.deb
cd /usr/lib/confluxor/runtime
./host/ConfluxorHost check
```

**Expected**, on x64:

```text
Profile Portable, Native, Linux, X64
Configuration valid. 0 registered, 0 enabled. Startup check is static.
```

On ARM64 the third field reads `Arm64`. This is a static check: it opens no
database, contacts no provider and starts no listener.

### What the runtime folder contains

| Path | What it is |
| --- | --- |
| `Confluxor.Worker` | The self-contained Worker. `manage` serves the management API, `ready` probes it. |
| `host/ConfluxorHost` | Configuration probe. `local` is macOS only. |
| `database/DatabaseOperations` | Migration and database operations, for the separate migration identity. |
| `onboarding.html` | The bundled onboarding page. |
| `deployment-guide.txt` | The bundled deployment guide, including its Linux section. |
| `management.service.in` | Review-only systemd template. Not installed, not enabled. |
| `management-public.env.example` | The public settings the template reads. |
| `LICENSE`, `LICENSE-BASE.txt`, `NOTICE`, `COPYRIGHT`, `THIRD-PARTY-NOTICES.md` | Notices. |
| `distribution.json` | Version, source revision and a SHA-256 for every file in the folder. |
| `management.launch-agent.plist.in`, `local-setup.command`, `macos-service.sh` | macOS helpers. They do nothing on Linux. |

### Start it in the foreground

The package installs no service and starts nothing on install. For a first run,
start the Worker in your own terminal, as your own user, with a state folder and
a self-signed certificate of your own:

```bash
(
  umask 077
  run="$HOME/confluxor-run"
  mkdir -p "$run/state"
  openssl req -x509 -newkey rsa:2048 -nodes -days 30 \
    -subj /CN=127.0.0.1 -addext subjectAltName=IP:127.0.0.1 \
    -keyout "$run/key.pem" -out "$run/cert.pem"
  printf '%s\n%s\n' "$(openssl rand -hex 32)" "$(openssl rand -hex 32)" > "$run/grants"
  export CONFLUXOR_MANAGEMENT_CREDENTIAL_BACKEND=stdin
  export CONFLUXOR_MANAGEMENT_PORT=8443
  export CONFLUXOR_MANAGEMENT_CERT_PEM="$run/cert.pem"
  export CONFLUXOR_MANAGEMENT_KEY_PEM="$run/key.pem"
  export CONFLUXOR_MANAGEMENT_PROBE_CA_PEM="$run/cert.pem"
  export CONFLUXOR_MANAGEMENT_STATE_DIR="$run/state"
  export CONFLUXOR_MANAGEMENT_PORTAL=disabled
  export CONFLUXOR_MANAGEMENT_ADMISSION=disabled
  export CONFLUXOR_MANAGEMENT_DISPATCH=disabled
  export CONFLUXOR_MANAGEMENT_PUBLICATION=disabled
  exec ./Confluxor.Worker manage < "$run/grants"
)
```

Run it from the runtime folder: the folder you unpacked, or
`/usr/lib/confluxor/runtime` after the `.deb`. Do not run it as root.

**Expected:** the certificate step prints dots and pluses. After that a healthy
management host prints nothing, so the terminal looks stuck. Leave it running
and check it from a second terminal.

```bash
cd confluxor-runtime-1.0.0-linux-x64   # unpacked archive
# cd /usr/lib/confluxor/runtime        # after the .deb
CONFLUXOR_MANAGEMENT_PROBE_CA_PEM="$HOME/confluxor-run/cert.pem" ./Confluxor.Worker ready; echo "exit $?"
curl --cacert "$HOME/confluxor-run/cert.pem" -o /dev/null -w '%{http_code}\n' \
  https://127.0.0.1:8443/health/ready
```

The readiness command is the `./Confluxor.Worker` file in the runtime folder with
`ready` as its argument, so the second terminal has to be in that folder as well.
From anywhere else the shell reports `./Confluxor.Worker` as not found, while the
`curl` line still prints `200`.

**Expected:** `exit 0`, then `200`. The start block exports
`CONFLUXOR_MANAGEMENT_PROBE_CA_PEM` inside its own subshell, so a second terminal
does not have it, and `ready` exits `1` there: it does not trust the self-signed
certificate. Pass the variable on the command line, as above. `ready` exits `1`
when nothing answers and `2` when `CONFLUXOR_MANAGEMENT_PORT` is not a usable
port. Stop the Worker with Ctrl+C; `ready` then exits `1`.

This shows the runtime is up. It does not enable inference, funding or
publishing, and it does not sign you in.

### The portal, if your build includes one

The portal is an optional build input, so a package may not contain it. If your
runtime folder has a `console` folder, set
`CONFLUXOR_MANAGEMENT_PORTAL=operations` instead of `disabled` in the block
above, and point `CONFLUXOR_MANAGEMENT_CONSOLE_ASSETS` at that folder's absolute
path: `/usr/lib/confluxor/runtime/console` for the `.deb`, or the full path of
the unpacked folder's `console` folder for the archive. A relative path stops
with `Management startup stage [console].`, the same message as the folder
permissions case in Troubleshooting. Then open
`https://127.0.0.1:8443/console/admin`.

Your browser warns about the certificate because it is self-signed. Use
`127.0.0.1`, because the service rejects other host names. The page stops at
**Sign in to Confluxor**. That is where Linux stops, for the reason at the top
of this page.

### Running it as a service

`management.service.in` is a review template for an operator-owned systemd
unit. It has no `[Install]` section, the package does not install or enable it,
and it is not a supported turnkey service. Commissioning one needs the
deployment's own non-root service identity, TLS files, state directory and
management grant file, and an approved unit reviewed against the target host.
That work is outside this page: see `deployment-guide.txt` in the runtime
folder, the distribution guide, and `deploy/pilot/README.md`. Live commissioning
on a host needs its own authorisation.

### PostgreSQL

The packages install binaries only. They create no database, run no migration
and write no service-owned directory. Anything beyond the loopback management
API needs a prepared PostgreSQL 17 database, so follow the portable PostgreSQL
procedure and run schema changes with `database/DatabaseOperations` under the
separate migration identity. Never run migrations from the installer or at
service start.

## Upgrade

Keep the previous archive or package and its digest.

- **Client, `.deb`:** install the newer file over the old one. **Archive:**
  unpack the newer folder beside the old one and point `PATH` at it.
- **Runtime:** stop the Worker, install the newer package or unpack the newer
  folder, start again. If the new version changed the database schema, follow
  the recovery runbook instead of restarting the older binaries.

Upgrading between package versions has not been tested. Treat the first upgrade
as an unverified step and record what you see.

## Remove

```bash
dpkg -L confluxor-runtime
sudo apt-get remove confluxor-runtime
sudo apt-get remove confluxor-cli
```

For an archive, delete the folder you unpacked.

Removing a package removes the files it owns and nothing else. Your state
directory, grants, certificates, configuration and any database stay where they
are. Delete those only if you want to lose them.

## Troubleshooting

| What you see | What to do |
| --- | --- |
| `Depends: libicu76 but it is not installable` on Ubuntu 24.04 | Issue #99. Use the `.tar.gz` archive, which needs `libicu` (`libicu74`). |
| `Local setup requires Apple Silicon macOS.` | Expected on Linux. The personal local setup is macOS only; see where the Linux path stops. |
| The portal shows **Sign in to Confluxor** | Expected on Linux. No identity provider is configured, and this page does not add one. |
| `Exec format error` when you run a binary | You unpacked the wrong architecture. `uname -m` against `linux-x64` or `linux-arm64`. |
| `Confluxor.Worker manage` exits `2` with `The work-source TLS backend selection requires a macOS compatible work-source configuration.` | Do not set `CONFLUXOR_MANAGEMENT_WORK_SOURCE_TLS_BACKEND=platform` on Linux. Leave it unset. |
| `Confluxor.Worker manage` exits `1` after `Management startup stage [stage].` | The stage in brackets names the step that failed. Read the line above it, and check that the certificate, key and state paths are absolute and that the state folder exists. |
| `Management startup stage [console].` with the portal enabled | `CONFLUXOR_MANAGEMENT_CONSOLE_ASSETS` is a relative path, or the runtime folder, or a folder above it, is group- or other-writable. Use the absolute path of the `console` folder, re-extract with `(umask 022; tar -xzf ...)`, or run `chmod -R go-w .` and `chmod go-w` on the parent folder. |
| `ready` exits `1` while the Worker runs | The second terminal does not have `CONFLUXOR_MANAGEMENT_PROBE_CA_PEM`, or the port, certificate or trust anchor differs. Pass the variable on the command line, as the readiness step shows. |
| A permission error on the key file or the state folder | The key file must be mode `0600` and the state folder `0700`. The `umask 077` in the start block sets both. |

## What was checked

Package version `1.0.0`, x64, packages built from `dev` at `f0dc1ba6` on
28 and 29 December 2026. The results come from the package tests recorded in
issue #51 and issue #99; this page only rearranges them.

| Check | Where | Result |
| --- | --- | --- |
| Archives run without .NET installed | Ubuntu 24.04 | Ran |
| Both `.deb` packages install, run and can be removed | Debian 13 x64 | Passed, with `libicu76` present. "Run" means `confluxor --version` and `ConfluxorHost check` worked |
| Both `.deb` packages install | Ubuntu 24.04.5 x64 | Failed on the ICU dependency (#99) |
| Both `.deb` packages install, run and can be removed | Ubuntu 24.04.5 x64 | Passed with `libicu74` added to the dependency line |
| Dependency simulation, no install | Clean `ubuntu:24.04` container | Failed as in #99 |

**Not tested:** ARM64 packages, Debian 12, Ubuntu 26.04, starting the service
from a `.deb`, readiness from a `.deb`, the portal from a `.deb`, upgrading
between versions, and the systemd template. The start, readiness and portal
steps on this page come from the shipped Worker and from the source-setup guide
in #95, where they were run on Ubuntu 24.04 under WSL2. A reviewer also ran them
from the `.tar.gz` of packages built from `057b717d`, on Ubuntu 24.04.5 x64,
with the portal up to **Sign in to Confluxor**. None of them has been run from a
`.deb`.

## What this page does not cover

- Building from source on Linux. That is the Linux source setup page in PR #95.
- Signing in, creating a workspace, providers, funding, limits and the first
  engineering task. Those need work that is still open in #51.
- Hosted installations and the ARM64 hosted route.
- An installer that creates a service, a database or TLS material.
