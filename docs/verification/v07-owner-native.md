# V07 Apple Silicon owner-assisted acceptance

This is the native procedure for an exact candidate after offline checks. Record
the source commit, tree, README blob and artifact checksums from its private
release inventory. The previous Mac TLS smoke check remains failed.
The sandbox denied .NET's Apple temporary Keychain creation when importing the
fixture listener PEM key. The isolated instrumented run identified
`AppleCrypto.CreateTemporaryKeychain`. The installed standalone CLI passed
verified loopback HTTPS separately. A native run must demonstrate TLS startup
and readiness without a transport-verification workaround.

## Prerequisites and stop conditions

Use the approved reference Apple Silicon Mac, a graphical user session, a
temporary profile dedicated to this rehearsal and the candidate's Mac ARM64
PKGs. PostgreSQL 17 tools must be available from a supported distribution. The
native helper prepares a fresh private cluster under that profile and generates
its certificates. Preserve any pre-existing Confluxor flags, launchd jobs,
credentials, databases, certificates and binaries. If the intended folder or
service identity is already occupied, select an isolated profile or stop.

Accept the unsigned private build only through the verified private delivery
path and the platform's normal authorized installation flow. Record any
platform denial. Never change system trust or Gatekeeper settings, insert a
global certificate, expose credentials, or use a real provider or production
database during this rehearsal. The explicitly pinned CLI management CA is
local to the process and only for the loopback API.

A clean individual installation still lacks a supported issuer that can
perform genuine local owner reauthentication. The current Worker requires
a deployed issuer and distinct owner configuration with recent interactive
authentication, current revocation and a separate owner resource/client.
A prepared issuer can support a bounded diagnostic run, but cannot satisfy
the clean individual identity criterion. Stop acceptance at that step until
the product can establish that authority safely. The proposed minimum is
a narrowly scoped native personal identity adapter wired to the existing
issuer contract and fresh OS-backed owner reauthentication. It needs its own
withdrawal, expiry, issuance and key-custody verification. Static local
management grants do not supply owner identity.

## Record one owner-assisted run

| Step | Evidence to record |
| --- | --- |
| Package identity and install | Recalculate the candidate's SHA-256 checksums. Review both product choices in the Mac graphical installer. Install the CLI and optional runtime on the isolated profile. Record the installer result, actual locations and assistance. |
| Installed CLI | Open a clean terminal with the installed CLI and ordinary OS paths. Record `confluxor --version` and the help result, and verify no source, SDK or frontend paths participate. |
| Individual local preparation | Open the installed onboarding guide and Finder setup helper. Choose local configuration, confirm the fresh private PostgreSQL 17 preparation and wait for migration and TLS setup. Record the generated-profile status, with secret material and file contents omitted. Verify diagnostics point to the supported PostgreSQL tool distribution if the prerequisite is missing. |
| Native service and TLS | Start the local runtime under the intended unprivileged GUI account. Confirm readiness with its exact public loopback anchor. Confirm a different anchor is refused. Verify only the intended private Worker and database jobs are involved. |
| Personal workspace and funding | Sign in through the eligible issuer, perform fresh owner authentication and create the personal workspace through the bootstrap route. Reopen the ordinary session and confirm the workspace. Select supported provider authentication and a no-spend or synthetic funding path. Confirm unset funding denies paid work. |
| First task | Run one authorized synthetic task with external inference and publication disabled. Record its acknowledgement, completion and visible evidence through the existing client. |
| Seeded failure and recovery | Stop only the disposable Worker, present an unrelated trust anchor, and confirm the readiness diagnostic and TLS refusal. Restore the approved anchor and start the same profile. Verify health and the completed task evidence. |
| Upgrade and rollback | Stop admission and verify quiescence, take a private cutoff backup, then switch from the verified compatible baseline to the candidate. Check readiness and task state. Roll back only against a verified compatible schema, or restore the backed-up cutoff to a new isolated database. The separate V07 1034→1035 rehearsal supplies schema transition evidence. |
| Removal | Stop only the rehearsal's owned services, then remove the installed binaries. Confirm the profile, configuration, credentials and task evidence remain. If a destructive removal check is separately authorized, inspect the exact private test path, confirm the scope explicitly and remove only that fixture. Verify the original unrelated installation remains accessible. |

Keep the receipt private with per-step outcomes, exit codes, artifact identity,
the actual native runtime and any owner assistance. An incomplete or denied
step remains unverified or failed as observed. Owner technical acceptance and
authorization to integrate the exact candidate are separate actions. The
candidate branch may advance without changing main. V08 work and public
release remain outside this procedure.
