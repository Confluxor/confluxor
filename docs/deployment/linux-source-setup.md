# Linux source setup (Ubuntu 24.04 x64, including WSL2)

> **Draft for issue #51. Not reviewed.** Steps were run on 28 December 2026 at
> `dev` commit `f0dc1ba684dc6b24fa7927f760b3902f1795e348`. Step 1 was then
> rewritten, and all steps were run again on 30 December 2026 at
> `0d69ded23f22f699a47da30e1e79c9fe9644e8f7`. The
> [verification table](#what-was-verified) says what was and was not tested.

This page takes a contributor from a clean Ubuntu machine to a built checkout,
passing offline tests, a running local service with the portal, and a
disposable test database. It is not a product installation. It does not enable
sign-in, model providers, spending or publishing.

For other targets see [developer installation](../installation.md). For
packaged builds see the [private distribution guide](distribution.md).

## Where Linux setup stops

**On Linux, this setup currently ends at the portal sign-in page.** After step 5
the service runs and the portal opens, but you cannot sign in, create a workspace
or run an engineering task.

- **Why:** the personal local setup, which signs you in with your computer
  account, works only on Apple Silicon Macs. On Linux the portal needs an identity
  provider, and this page does not configure one.
- **What to do:** stop there. It is the expected end of this page, not a mistake
  in your setup. The build, the offline tests, the service and the test database
  all work without signing in.

## Before you start

| You need | Notes |
| --- | --- |
| Ubuntu 24.04 x64 | Native or WSL2. On WSL2, keep the checkout in the Linux home folder, not under `/mnt/c` or `/mnt/d`. |
| About 2 GB of free disk space | SDK, packages, checkout and builds. The PostgreSQL image needs about 0.7 GB more. |
| Administrator (`sudo`) access | For the system packages and the .NET SDK. |
| Docker | Only for the [test database](#6-optional-create-a-disposable-test-database). |

Install the system packages:

```bash
sudo apt-get update
sudo apt-get install -y git curl ca-certificates python3 gawk openssl libicu74
```

On a minimal system, such as a container, `apt` can stop and ask for your time
zone. Type a number from the list and press Enter.

## 1. Install the .NET 10 SDK

The solution needs a stable .NET SDK, version 10.0.300 or later in the 10.0
line. This step installs it in `/usr/share/dotnet`, owned by root, so normal
users can run it but not change it.

**The folder matters.** Confluxor clears the environment before it starts Codex,
so the child process never sees `DOTNET_ROOT`. The offline tests use a .NET
program in place of Codex, and it finds a runtime in `/usr/share/dotnet` because
.NET looks there by default.

### Look for an existing .NET

```bash
grep -H . /etc/dotnet/install_location* 2>/dev/null
ls -ld /usr/share/dotnet /usr/local/bin/dotnet 2>/dev/null
command -v dotnet
```

**Expected** on a clean machine: no output. Continue with
[Install the SDK](#install-the-sdk). If you see something, use this table first.
These locations apply to every user, so on a shared machine ask whoever set up
.NET before you change or remove any of them.

| What you see | What to do |
| --- | --- |
| `install_location` names a home folder, such as `/home/you/.dotnet` | An earlier version of this guide wrote this file. While it exists, .NET does not look in `/usr/share/dotnet`. If only you use that folder, run `sudo rm /etc/dotnet/install_location`, delete the old `export DOTNET_ROOT=...` line from `~/.bashrc`, open a new terminal and install the SDK. |
| `install_location` and `install_location_x64` name `/usr/lib/dotnet` | .NET comes from Ubuntu packages. Leave the files alone. Ubuntu's SDK is 10.0.1xx, which is too old here. Run `sudo apt-get install -y dotnet-runtime-10.0` so that the child process finds .NET 10. If .NET 8 is installed, `apt` replaces `dotnet-host-8.0` with `dotnet-host-10.0`, and the .NET 8 SDK and runtime stay. Then install the SDK, but instead of the `ln` line run `export PATH="/usr/share/dotnet:$PATH"` in each new terminal. Other users keep Ubuntu's `dotnet`. |
| `install_location` names any other folder except `/usr/share/dotnet` | Leave it. The child process needs a .NET 10 runtime in that folder, so ask its owner to add one, or use a separate WSL distribution or container. |
| `/usr/share/dotnet` exists | If `/usr/share/dotnet/dotnet --version` shows 10.0.300 or later in the 10.0 line, skip the installation. If `dotnet` is not found, run only the `ln` line. Otherwise ask its owner to update it. If you installed it with this guide, see [Update or remove the SDK](#update-or-remove-the-sdk). |

### Install the SDK

These commands download Microsoft's latest 10.0 SDK as your normal user and stop
if the checksum does not match. They use `sudo` only to unpack it and to put
`dotnet` on the `PATH`.

```bash
(
  set -euo pipefail
  work=$(mktemp -d)
  curl -fsSL https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json -o "$work/releases.json"
  read -r version url hash < <(python3 -I - "$work/releases.json" <<'PY'
import json, sys
data = json.load(open(sys.argv[1]))
wanted = data["latest-sdk"]
for release in data["releases"]:
    for sdk in release.get("sdks") or [release["sdk"]]:
        if sdk["version"] == wanted:
            for item in sdk["files"]:
                if item["rid"] == "linux-x64" and item["name"].endswith(".tar.gz"):
                    print(wanted, item["url"], item["hash"])
                    sys.exit()
sys.exit("SDK not found in the release list")
PY
)
  curl -fsSL "$url" -o "$work/sdk.tar.gz"
  echo "$hash  $work/sdk.tar.gz" | sha512sum -c -
  sudo install -d -o root -g root -m 0755 /usr/share/dotnet
  sudo tar -xzf "$work/sdk.tar.gz" -C /usr/share/dotnet --no-same-owner
  rm -r "$work"
)
sudo ln -s /usr/share/dotnet/dotnet /usr/local/bin/dotnet
dotnet --version
stat -c '%U:%G %a' /usr/share/dotnet
```

**Expected:** `sdk.tar.gz: OK`, a version such as `10.0.405`, then
`root:root 755`.

### Update or remove the SDK

**Update:** run the block in `( ... )` above again, without the `ln` line. The new
version goes next to the old one, and the newest is used. `dotnet --list-sdks`
shows them all.

**Remove:** only if you installed it with this guide and nobody else uses it.

```bash
sudo rm /usr/local/bin/dotnet
sudo rm -r /usr/share/dotnet
```

If an earlier version of this guide put an SDK in `~/.dotnet`, you can delete that
folder too. Look inside first, because .NET also keeps your own tools and settings
there.

## 2. Get the source

```bash
mkdir -p ~/code && cd ~/code
git clone --branch dev https://github.com/Confluxor/confluxor.git
cd confluxor
bash scripts/doctor.sh --offline
```

**Expected:** five `OK` lines. `Host: outside the Apple Silicon macOS bootstrap
target` is normal on Linux. Do not run `scripts/bootstrap.sh` or
`bootstrap-confluxor.sh`. Both are for macOS.

## 3. Check the configuration

```bash
python3 -I -B scripts/check-portable.py check
```

**Expected**, after about a minute:

```text
Profile Portable, Native, Linux, X64
Configuration valid. 0 registered, 0 enabled. Startup check is static.
```

## 4. Build and run the offline tests

```bash
bash scripts/verify-milestone-offline.sh
```

This builds the solution, runs the offline tests and checks two migration
checksums. It uses no database, provider or credentials.

**Expected:**

```text
Application offline tests: 231 passed, 0 failed, 0 skipped.
Persistence offline tests: 94 passed, 0 failed, 0 skipped.
PostgreSQL script tests: 74 passed, 0 failed, 0 skipped.
Milestone A offline verification passed. Live acceptance requires the separately authorised test command.
```

A first build reports 3 warnings and 0 errors.

## 5. Run the service and the portal

### Build them

The portal needs Node.js 24 or 26. These commands use
[nvm](https://github.com/nvm-sh/nvm#installing-and-updating). If you do not have
it, install it, open a new terminal and go back to the checkout with
`cd ~/code/confluxor`.

```bash
nvm install 24 && nvm use 24
(cd frontend/portal && npm ci --ignore-scripts && npm test && npm run build)

(
  umask 077
  mkdir -p ~/confluxor-run/state
  dotnet publish src/Confluxor.Worker/Confluxor.Worker.csproj -c Release \
    --no-self-contained -o ~/confluxor-run/worker --disable-build-servers
)
```

**Expected:** 913 portal tests pass, and `frontend/portal/dist` and
`~/confluxor-run/worker` exist.

### Start them

Run this from the checkout. It creates a 30-day self-signed certificate and new
random tokens for this run only. New work, model calls and publishing stay off.

```bash
(
  umask 077
  run="$HOME/confluxor-run"
  [ -f "$run/cert.pem" ] || openssl req -x509 -newkey rsa:2048 -nodes -days 30 \
    -subj /CN=127.0.0.1 -addext subjectAltName=IP:127.0.0.1 \
    -keyout "$run/key.pem" -out "$run/cert.pem"
  export CONFLUXOR_MANAGEMENT_CREDENTIAL_BACKEND=environment
  export CONFLUXOR_MANAGEMENT_READ_TOKEN="$(openssl rand -hex 32)"
  export CONFLUXOR_MANAGEMENT_SUBMIT_TOKEN="$(openssl rand -hex 32)"
  export CONFLUXOR_MANAGEMENT_PORT=8443
  export CONFLUXOR_MANAGEMENT_CERT_PEM="$run/cert.pem"
  export CONFLUXOR_MANAGEMENT_KEY_PEM="$run/key.pem"
  export CONFLUXOR_MANAGEMENT_STATE_DIR="$run/state"
  export CONFLUXOR_MANAGEMENT_PORTAL=operations
  export CONFLUXOR_MANAGEMENT_CONSOLE_ASSETS="$PWD/frontend/portal/dist"
  export CONFLUXOR_MANAGEMENT_ADMISSION=disabled
  export CONFLUXOR_MANAGEMENT_DISPATCH=disabled
  export CONFLUXOR_MANAGEMENT_PUBLICATION=disabled
  cd "$run/worker" && exec dotnet Confluxor.Worker.dll manage
)
```

The first run prints dots while it creates the certificate. After that, a healthy
service prints nothing, so the terminal looks stuck. That is expected. Leave it
running, and check it from a second terminal:

```bash
curl --cacert ~/confluxor-run/cert.pem -o /dev/null -w '%{http_code}\n' \
  https://127.0.0.1:8443/health/ready
```

**Expected:** `200`. The portal is at `https://127.0.0.1:8443/console/admin`,
also from a Windows browser when you use WSL2. The browser warns about the
certificate because it is self-signed. Use `127.0.0.1`, because the service
rejects other host names. Stop the service with Ctrl+C.

This shows that the service and portal run. The portal stops at **Sign in to
Confluxor**, because no identity provider is configured. This is
[where Linux setup stops](#where-linux-setup-stops). This page does not set
up an account, a workspace or a project. See [management settings](../configuration.md#management-draft).

## 6. Optional: create a disposable test database

Follow [Disposable local PostgreSQL with Docker](portable-postgresql.md#disposable-local-postgresql-with-docker),
then [the migration and runtime checks](portable-postgresql.md#run-authorised-test-migration-and-runtime-checks).
Use synthetic passwords only.

- If `pg_isready` answers `no response`, the database is still starting. Repeat
  the command until it reports `accepting connections`.
- The Docker section ends with the commands that remove the container. Run them
  last, after the migration and runtime checks, in the same terminal.

At this commit, expect two differences from that page:

- `provision-portable.psql` asks for the administrator password twice: at the
  start, and again when it connects to the new database. It then asks for the
  migrator and runtime passwords, twice each.
- The first plan lists 61 pending migrations, not two.

**Expected:** `apply` commits 61 migrations, `validate` reports 61 applied and 0
pending, a second `apply` commits nothing, and the last check prints
`Portable test runtime identity and privilege boundary verified.`

## Troubleshooting

| What you see | Cause and fix |
| --- | --- |
| `You must install .NET to run this application`, or many `FAIL` lines with `Codex app-server exited` or `AuthenticationUnavailable` | The child process finds no .NET 10 runtime. Either .NET is not in `/usr/share/dotnet`, or a file in `/etc/dotnet` points to another folder. [Look for an existing .NET](#look-for-an-existing-net). |
| `A stable .NET 10 SDK (10.0.300 or later in the 10.0 line) is required` | `dotnet` is missing from `PATH` or too old. Check `command -v dotnet` and `dotnet --version`, then see [step 1](#1-install-the-net-10-sdk). |
| One application test fails with `System.TimeoutException` | Each test has a 15-second limit, and a busy or slow disk can exceed it. Close other heavy work and run the suite again. |
| `scripts/check-portable-p2.py` stops with `error CS0234` in `CandidateExportOriginChecks.cs` | A problem at this commit, not your setup. The runner does not load the project that this test needs, and it stops at the first failure. Run one suite by name instead, for example `python3 -I -B scripts/check-portable-p2.py MilestoneP2Checks`. 14 of the 37 suites do not compile through this runner. |
| The portal stops at **Sign in to Confluxor** | Expected on Linux. See [where Linux setup stops](#where-linux-setup-stops). |
| The service exits at startup | Check that the key file has mode 0600, the state folder has mode 0700 and port 8443 is free (`ss -ltn`). To use another port, change `CONFLUXOR_MANAGEMENT_PORT` and the addresses in step 5. |
| `confluxor local` says to check that the profile is prepared, or `ConfluxorHost local` says it requires Apple Silicon macOS | The personal local setup exists only for Apple Silicon Macs. It cannot be prepared on Linux. |
| `password authentication failed` while provisioning the database | The second administrator password prompt got a different value. Remove the container and start again. |

## What was verified

All rows are for x64.

**30 December 2026**, `dev` commit `0d69ded2`, SDK 10.0.405 in
`/usr/share/dotnet`, clean `ubuntu:24.04` containers on WSL2:

| Step | Result |
| --- | --- |
| Steps 1 to 4 as written, pasted into a terminal by an ordinary user whose `sudo` asks for a password | Passed. Offline tests: 231, 94 and 74 passed, 0 failed. |
| Ownership of `/usr/share/dotnet` | Everything belongs to `root:root`. The ordinary user cannot write to any of it. |
| .NET child process with an empty environment (`env -i`), no file in `/etc/dotnet` | Starts |
| `install_location` still names a home folder without .NET | The child process does not start, and 186 of 231 application tests pass. After the file is removed, it starts and 231 pass. |
| Ubuntu's .NET 8 packages already installed | The child process does not start. After `dotnet-runtime-10.0` is added, it starts and 231 application tests pass. Other users still get Ubuntu's SDK 8.0.134. |
| Ubuntu's .NET 10 packages already installed | Steps 1 to 4 passed with the changes from the table in step 1, with the same test counts. Other users still get Ubuntu's SDK 10.0.116. |
| Step 5, portal | 913 unit tests, type check, lint and build passed, Node.js 24.24.0 |
| Step 5, service | Passed. `/health/ready` and the portal page return 200, and Ctrl+C stops the service. |
| Step 6, test database | Passed, PostgreSQL 17.12. 61 migrations, and the privilege check. |
| Update and remove | Passed. 10.0.405 was installed next to 10.0.404 and is the one used. After the removal, no part of it is left. |

**28 December 2026**, `dev` commit `f0dc1ba6`, with the SDK in a home folder:

| Step | Result | Where |
| --- | --- | --- |
| Repeated runs of the 231 application tests | Passed in 4 of 4 runs on a quiet machine. One earlier run, under heavy load, had one timeout. | Clean container |
| Developer checks from the installation page (integrity, architecture, schema contract, portable tests) | Passed, 25 portable tests | WSL2 |
| Portable suites, run one at a time by name | 21 of 37 passed, 14 did not compile, 2 need database settings. `T05ExactApprovalChecks` passes on fast storage and times out on a slow hard disk. | WSL2 |
| Service reached from Windows, and portal pages in a browser | The sign-in page opens | WSL2, headless Chrome on Windows |

**Not tested:** ARM64, other distributions for this source setup, native
(non-WSL) Ubuntu, signing in, workspaces, engineering tasks, model providers,
and running as a systemd service.
