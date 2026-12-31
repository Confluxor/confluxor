# Getting started

The repository is public pre-release source. This walkthrough requires a prepared installation; cloning the repository does not provide a hosted account or authorize inference. For contributed source changes use the [contribution guide](../CONTRIBUTING.md). For actual deployment and acceptance distinctions use [current status](current-status.md).

Use the [source verification check](../README.md#start-here) if you are
developing Confluxor. It verifies configuration without opening a database or
making a provider request. The heartbeat is a separate developer diagnostic.
The workflow below starts with an approved installed service and a scoped
account. V09 verified the reference Apple Silicon Mac installation. Other
targets and live-provider routes retain their own qualification gates.

## Connect to the approved installation

1. Install only the operator-approved CLI and runtime artifacts for your
   target. Check the pin, environment prerequisites, and settings in the
   [runtime installation guide](deployment/distribution.md#install-a-runtime).
   On the personal Apple Silicon Mac, use the bundled local setup helper
   described there. After preparation, the Confluxor app in Applications opens
   the default installation. For a configured host, follow the
   [management startup runbook](deployment/portable-hosting.md#management-candidate).
   The published Worker starts the management listener with `manage`.
   Confirm HTTPS readiness using the configured certificate trust before
   connecting the CLI. The developer heartbeat does not open this listener.
2. For the personal Mac installation, open a session with `confluxor local`.
   To select a configured named installation, add `--profile NAME`. The
   service uses your ordinary local OS account. For a managed installation,
   use `confluxor issuer-check` and then `confluxor login` with the
   administrator's public registration file. Use the
   [CLI issuer trust settings](configuration.md#private-https-issuer-trust-for-the-cli)
   when the issuer uses a private CA. The browser console uses its own
   approved public client registration and origin.
3. In the CLI session, run `workspace list`, then `workspace WORKSPACE_ID`
   using the listed workspace UUID. Run `project list` and verify the intended
   project. Run `project profiles PROJECT`
   using the project ID shown in the list. Select the profile and current
   revision tied to the intended repository and execution policy. A missing
   project can indicate absent membership or a mismatched account. Verify
   those with the administrator before changing anything.

## Try a practice run in the personal portal

In a named profile that was prepared for offline rehearsal and has no
engineering setup yet, the native portal offers a practice run once a
workspace and project exist. It needs Docker, the check image and the Confluxor
command line client (on macOS, the `confluxor-cli` package).

With the macOS runtime package, prepare and open such a profile from Terminal,
using a name of your choice:

```sh
/Applications/Confluxor/host/ConfluxorHost local --profile practice prepare --rehearsal
/Applications/Confluxor/host/ConfluxorHost local --profile practice start --engineering-setup
/Applications/Confluxor/host/ConfluxorHost local --profile practice portal
```

1. Choose **Set up a practice run** for the built-in sample repository, or
   **Use my own folder** and choose your project folder in the macOS panel.
2. For your own folder, pick up to 32 files under `src` that may receive
   proposals, and enter the check command. Setup tries it once under the same
   limits as a Build: a copy of the captured files in a container without
   network access, as an unprivileged user, on a read-only system, for at most
   30 seconds. In a Git repository the files must be committed.
3. Confirm in the macOS dialog. The service restarts and the window reopens.
4. Open **Projects**, then **Project intent from a prompt**. Record, capture
   source and execute, then read the review.

The practice run uses no provider. It accepts any wording and returns a fixed
change: for your own folder, one comment line in a proposed copy of one file.
It does not write into your folder. It does not connect a real provider.

## Review the first task

Use a short approved prompt file for a direct task, or use the ID and
revision of an authorized imported task. In the CLI session, the two forms are:

```text
run intent PROJECT PROFILE PROFILE_REVISION Build OPERATION prompt FILE
run intent PROJECT PROFILE PROFILE_REVISION Build OPERATION task TASK REVISION
```

Replace the uppercase fields with the selected product values. Use a distinct
operation ID for a new intent. An admitted intent records what may be executed.
Use the operation ID from the intent and the run ID it returned to capture
the exact source. Proceed to execution only once capture succeeds and the
configured project policy, capacity and provider authorization permit it.
Keep live or metered routes disabled until separately authorized.

```text
run capture-source OPERATION EXPECTED_RUN
run execute-intent OPERATION
```

The CLI can list clarification questions and submit a scoped answer. The
console presents task state and reviewed outputs through the same management
service. A clarification or blocked provider is a durable state. Check it
before retrying. After execution, inspect the exact reviewed candidate and
verification status before separately authorizing delivery. Where draft PR
publication is configured, it has a separate exact-revision approval and
remote reconciliation step. In a signed-in interactive CLI, inspect `candidate show TASK RUN` and `candidate manifest TASK RUN`, then use `candidate approve TASK RUN`. Only separately authorized `candidate publish TASK RUN DIGEST` creates a draft. For an uncertain publication, use `candidate reconcile TASK RUN DIGEST` rather than blindly retrying. A PR must still pass independent review and repository protection. [Publication and recovery](deployment/stock-draft-publication.md)

For isolated managed hosting, see [portable hosting](deployment/portable-hosting.md).
The approved remote worker obtains its approved source itself. A workstation
checkout or a developer's local files cannot stand in for that source. For
failures and uncertain effects use [troubleshooting](troubleshooting.md)
and [recovery](deployment/recovery.md).
