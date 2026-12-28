# Linux source setup (Ubuntu 24.04 x64, including WSL2)

> **Draft for issue #51. Not reviewed.** Steps were run on 28 December 2026 at
> `dev` commit `f0dc1ba684dc6b24fa7927f760b3902f1795e348`. The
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
| Administrator (`sudo`) access | For the system packages and one small .NET settings file. |
| Docker | Only for the [test database](#6-optional-create-a-disposable-test-database). |

Install the system packages:

```bash
sudo apt-get update
sudo apt-get install -y git curl ca-certificates python3 gawk openssl libicu74
```

## 1. Install the .NET 10 SDK

The solution needs a stable .NET SDK, version 10.0.300 or later in the 10.0
line. These commands install Microsoft's latest 10.0 SDK in `~/.dotnet` and
stop if the checksum does not match.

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
  mkdir -p ~/.dotnet
  tar -xzf "$work/sdk.tar.gz" -C ~/.dotnet
  rm -r "$work"
)
export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
dotnet --version
```

**Expected:** `sdk.tar.gz: OK`, then a version such as `10.0.405`. Run the
`export` line again in each new terminal, or add it to `~/.bashrc`.

### Register the install location

This file applies to every user, and the command below replaces what is in it.
On a shared machine, run `cat /etc/dotnet/install_location` first. If it already
shows another path, ask whoever set it up before you continue.

```bash
sudo mkdir -p /etc/dotnet
echo "$HOME/.dotnet" | sudo tee /etc/dotnet/install_location
```

**Do not skip this.** Confluxor clears the environment before it starts Codex,
so the child process never sees `DOTNET_ROOT`. The offline tests use a .NET
program in place of Codex. Without this file it cannot find a runtime in your
home folder, and 45 of the 231 application tests fail. An SDK in the default
`/usr/share/dotnet` folder does not need the file.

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
it, install it, open a new terminal, go back to the checkout with
`cd ~/code/confluxor`, and repeat the `export` line from step 1.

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
| `You must install .NET to run this application`, or many `FAIL` lines with `Codex app-server exited` or `AuthenticationUnavailable` | .NET is installed in your home folder but not registered. [Register the install location](#register-the-install-location). |
| `A stable .NET 10 SDK (10.0.300 or later in the 10.0 line) is required` | `dotnet` is missing from `PATH` or too old. Repeat the `export` line in step 1 and check `dotnet --version`. |
| One application test fails with `System.TimeoutException` | Each test has a 15-second limit, and a busy or slow disk can exceed it. Close other heavy work and run the suite again. |
| `scripts/check-portable-p2.py` stops with `error CS0234` in `CandidateExportOriginChecks.cs` | A problem at this commit, not your setup. The runner does not load the project that this test needs, and it stops at the first failure. Run one suite by name instead, for example `python3 -I -B scripts/check-portable-p2.py MilestoneP2Checks`. 14 of the 37 suites do not compile through this runner. |
| The portal stops at **Sign in to Confluxor** | Expected on Linux. See [where Linux setup stops](#where-linux-setup-stops). |
| The service exits at startup | Check that the key file has mode 0600, the state folder has mode 0700 and port 8443 is free (`ss -ltn`). To use another port, change `CONFLUXOR_MANAGEMENT_PORT` and the addresses in step 5. |
| `confluxor local` says to check that the profile is prepared, or `ConfluxorHost local` says it requires Apple Silicon macOS | The personal local setup exists only for Apple Silicon Macs. It cannot be prepared on Linux. |
| `password authentication failed` while provisioning the database | The second administrator password prompt got a different value. Remove the container and start again. |

## What was verified

All rows are for `dev` commit `f0dc1ba6`, 28 December 2026, x64.

| Step | Result | Where |
| --- | --- | --- |
| Steps 1 to 4 as written, by an ordinary user with `sudo` | Passed | Clean `ubuntu:24.04` container |
| Offline suite without the registered location | 186 of 231 application tests passed | Clean container |
| Offline suite with the registered location | 231, 94 and 74 passed, 0 failed. The 231 application tests passed in 4 of 4 runs on a quiet machine. One earlier run, under heavy load, had one timeout. | Clean container |
| Developer checks from the installation page (integrity, architecture, schema contract, portable tests) | Passed, 25 portable tests | WSL2 |
| Portable suites, run one at a time by name | 21 of 37 passed, 14 did not compile, 2 need database settings. `T05ExactApprovalChecks` passes on fast storage and times out on a slow hard disk. | WSL2 |
| Portal type check, lint, 913 unit tests and build | Passed, Node.js 24.24.0 | WSL2 |
| Service and portal start, health checks | Passed | WSL2, also reached from Windows |
| Portal pages in a browser | The sign-in page opens | Headless Chrome on Windows |
| Test database, 61 migrations and privilege check | Passed, PostgreSQL 17.12 | Disposable Docker container |

The container's `apt-get` packages were installed with disk syncing turned off to
save time.

**Not tested:** ARM64, other distributions for this source setup, native
(non-WSL) Ubuntu, signing in, workspaces, engineering tasks, model providers,
and running as a systemd service.
