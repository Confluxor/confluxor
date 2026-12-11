# V07 Apple Silicon owner-assisted acceptance

Use the private release inventory and the exact candidate's
`scripts/distribution/owner-native-v07.sh` from a regular graphical account
on the reference Apple Silicon Mac. The release handoff supplies the full
candidate revision, release directory and trusted inventory SHA-256. The
single command verifies all 21 artifact digests before opening Installer.

Use a disposable GUI account on a Mac with no existing product installed at
the package destinations. The script refuses an existing local profile, package
receipt, installation path or matching service label. It uses the Homebrew
PostgreSQL 17 binaries and the regular account's private home to create a fresh
cluster. It never starts or changes a pre-existing PostgreSQL service. Accept
the two unsigned private PKGs through Installer's normal authorized flow. A
platform denial remains a failed step. Maintain the Mac's ordinary trust and
security settings.

The rehearsal verifies the installed CLI with a minimal PATH. It prepares the
private database and TLS, requires a protected device-owner prompt, opens the
pinned native portal and guides the owner through personal workspace creation.
The owner verifies workspace visibility in the standalone CLI. Leave any paid
funding and provider credentials unset. The script checks refusal under an
unrelated trust anchor and refusal to submit the diagnostic in normal mode.
Separate terminal confirmations enable and admit one stock nonbillable queue
record. The run restarts the original private service and compares its durable
completion snapshot. Package removal requires a separate confirmation and
administrative approval. It leaves the isolated database, credentials, TLS,
configuration and completed task record in place.

The Secure Enclave capability probe passed on the reference Mac with owner
assistance and exit 0. It created no permanent key or role. The previous
native product attempts failed when the execution sandbox denied PostgreSQL
shared memory and temporary Apple Keychain creation. Those results remain
historical failed attempts until corrected by the exact installed run. The
owner-assisted run also supplies the native WebKit result. Existing Linux
binary replacement/rollback and isolated PostgreSQL 1034 to 1035 recovery
retain their original scope. This procedure does not run an older binary
against the migrated schema or make a provider call.

The private receipt lists check outcomes, exact revision and inventory, and
records owner-assisted steps. A failure records its stage and attempts to stop
only the rehearsal's services, retaining the fixture for diagnosis. Successful
completion ends with `COMPLETE exit=0`. The owner can independently accept
the candidate after inspecting the receipt. Integration requires a separate,
explicit authorization for the exact candidate.

## Resume the recorded native startup failure

The reference Mac installed both graphical PKGs and passed the standalone CLI
check at `757b52509ab18008eadedcc46010ab5070178795`. Its database preparation
completed through verified TLS, migration history validation and the
purpose-bound runtime checkout. After Secure Enclave enrollment, the
PostgreSQL launchd job exited before accepting connections. Its private log
reported that the postmaster became multithreaded and requested a valid
`LC_ALL`. Read-only inspection confirmed the preparation child used
`LC_ALL=C` and the generated launchd job supplied no locale.

The correction makes the PostgreSQL launchd job use the preparation locale.
Runtime diagnostics distinguish listener startup, TLS verification, login,
session privileges and portable catalog rejection. The existing migration
and runtime predicates still run. This candidate introduces no migration.

Use the corrected bundle's owner procedure with `--resume` and the original
failed receipt. The replacement inventory records the failure receipt and
the public enrollment and trust-anchor identities. The script verifies an
idle disposable cluster, preserves its failed logs and cold cutoff in a
private directory, and installs only the corrected runtime PKG. It retains
the already verified CLI and provider-free profile. The rehearsal resumes at
native service startup, rechecks TLS and runs protected sign-in, workspace
creation, diagnostics, restart and data-preserving removal. The corrected
launchd job and subsequent steps require a fresh successful native receipt.

### Second continuation

The resumed candidate `31a534cc6241560c683e34a787c9271f834eeba5`
passed PostgreSQL listener, TLS and runtime privilege verification before
launching the Worker. Database preparation had previously validated the
migration history. The Worker log recorded `[io]` at `[console]`, before
the listener loaded its HTTPS certificate or bound the port. Read-only
execution of the installed asset loader reproduced the filesystem failure:
the deployment reader rejected the admin-writable system Applications
directory on the path to the root-owned installed console.

The fixed reader handles the exact macOS PKG console subtree. Descriptor
checks require root ownership, ordinary unlinked files and non-writable
metadata for other users throughout the bundle. Only the system Applications
directory may be writable by the admin group. Configured registration files,
credentials and other asset locations continue to use their existing checks.
The Worker reports separate stages for console, queue state, listener key
loading and listener startup.

The private continuation inventory identifies the retained CLI and current
runtime separately and binds the second failed receipt. Only the replacement
Apple Silicon runtime PKG is needed. Earlier receipts and cold cutoffs remain
available. Native HTTPS binding, portal authentication and subsequent owner
steps still require a successful receipt. Software-only verification cannot
exercise native Apple temporary Keychain creation in the agent sandbox.

### Personal workspace continuation

The subsequent native run reached the portal and recorded verified readiness.
The owner successfully signed in with macOS and created a personal workspace.
The retained journal records an authenticated `401` for the engineering runs
read. Matching the audit digest to the registered route established that the
engineering overview requested `workflow:run` and discarded the valid personal
session after the request was refused. Personal setup had also displayed an
optional raw workspace ID from the general directory workflow. The name field
was only a human-readable label for the first workspace.

The native portal now presents a dedicated personal workspace view. A first
installation has one explained, prefilled workspace name and an explicit fresh
owner confirmation. The returning owner enters the retained workspace directly
after ordinary authentication and current membership verification. The personal
view keeps provider and funding selection inactive by default, and offers
restricted history only on request under its existing authority checks. The
approved Confluxor symbol is served from the installed console.

For this continuation use the latest partial receipt. It confirms native
startup, but the owner closed the terminal during the portal step. Resume
recognizes only launchd jobs whose source is the recorded private profile,
stops those jobs after confirmation, records a cold cutoff, and updates only
the runtime package. The existing workspace remains available.

### Shutdown completion before replacement

The next continuation stopped at the cold-backup guard. The old stop command
reported completion after launchd accepted unregistration. The private
PostgreSQL log records one smart shutdown, followed by its shutdown checkpoint
and clean exit. The PID file was still present at the script's immediate check
and subsequently disappeared. Both jobs are now absent and PostgreSQL reports
the cluster as cleanly shut down.

The corrected Host waits for the previously observed Worker process and its
state lock to release. It matches the PostgreSQL launchd process to the
private cluster PID file, asks PostgreSQL for a bounded smart shutdown,
and verifies the observed process exits and the PID file is removed before
unregistering the idle job. A timeout leaves the database intact and fails
the stop command. The continuation independently checks the offline cluster
before copying it. It replaces the already-stopped earlier runtime without
invoking its asynchronous stop command.

### Diagnostic checkpoint

The owner accepted the native portal and standalone CLI journey in
`owner-native.hNQeXdhD`. The first diagnostics-mode launch then attempted
the PostgreSQL runtime connection while the new postmaster was still
accepting only startup traffic. PostgreSQL recorded a startup refusal
(SQLSTATE `57P03`) before role authentication or catalog checks. The normal
and diagnostic launches share the database, trust root and credential mount.
Only admission, dispatch and the fixed local diagnostics selection change.
Publication remains closed.

The Mac host now verifies that the exact private cluster PID file reports
`ready` within a bounded startup window before attempting the same verified
TLS and runtime checks. The continuation accepts the prior native evidence
only with the sealed diagnostics failure receipt. It updates the affected
runtime, starts directly in diagnostics mode, and verifies the task, clean
stop, ordinary restart, denial in ordinary mode and data-preserving removal.
It retains the earlier portal, workspace, CLI and no-paid-funding evidence.

## Final owner-native acceptance

The owner accepted the completed provider-free and unfunded native journey.
The final receipt `owner-native.NbgvdA89` ends with `COMPLETE exit=0` and
binds the immediately preceding successful portal and CLI evidence from
`owner-native.hNQeXdhD`. The final continuation verified the nonbillable
diagnostic, byte-preserved completed task after ordinary restart, diagnostic
admission denied in ordinary mode, graceful shutdown, package removal and
database, configuration and credential preservation. Independent read-only
reconciliation found both jobs unregistered, both package receipts removed,
the database cleanly shut down and one completed diagnostic record retained.

| Evidence | Exact identity |
| --- | --- |
| Tested implementation | `570000e4d779523a1bd709f3615419bf38124390` |
| Tested implementation tree | `0174871a075989588c99ef43fdac9919c75863b8` |
| Authoritative main incorporated | `fa003acdb1d953cb38286fb2ccfc4fd955d4e940` |
| Apple Silicon runtime PKG SHA-256 | `eb7fd44cb22eca23a54811ff2345f4cc692f274e3b6374a512c8c8733c446c20` |
| Runtime inventory SHA-256 | `820ba64b8031b778a3c0d0ea9f8edde8f709cb1a06701400242f95b1887e5d82` |
| Final owner-native receipt SHA-256 | `448c91876920be1204c2326818883d1e9285d62d629e03e4162811d172c79808` |
| Bound portal and CLI receipt SHA-256 | `d869a24a02bc1aa63898d40b34a9fd631eb4f13cce22e5e8f887efe9ec507b61` |

The earlier failed native attempts retain their original status and evidence.
The native PKG retains the tested implementation commit as its source.
Actual provider authentication and explicit funding selection remain open in
V08.1. Production signing, notarization and external distribution retain
their separate release prerequisites. Exact private integration still requires
separate authorization.
[Requirement dispositions](../audit/v07-requirement-dispositions.md)
