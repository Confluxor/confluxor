# Standalone engineer CLI

This source client is under active pre-release development. Issue #50's CLI help changes were merged in PR #60; they do not establish native terminal acceptance or complete CLI/portal parity. Use the [current status](../../docs/current-status.md) and [Build contract](../../docs/architecture/build-lifecycle-current.md) to interpret current commands and the independently required acceptance gates.

## Find commands before signing in

`confluxor --help` and `confluxor help` work offline. Use leading `help` to look up a group or command, for example `confluxor help run intent` or `confluxor help platform stage`. A trailing `--help` works on unambiguous topics such as `confluxor project --help`, but can be a literal operand in a full command. For offline launcher help, use `confluxor help issuer-check` or `confluxor help login`. A marker (`help`, `--help`, or `-h`) in the registration-path slot is treated as a filename, so `confluxor issuer-check --help` attempts to open a file named `--help`. Use leading `help` (before the launcher or command) whenever an operand could be mistaken for a help marker. In provider lists such as those in `platform plan`, `platform stage`, and `workspace restrict-providers`, help-shaped provider operands stay literal even when the list is invalid. A final `--poll N` is parsed as a poll option only when `N` is a valid count (1–20); writes allow only 1. Otherwise the tokens can remain operands in variadic forms. In a stop-policy disabled-provider list, for example, `--poll help` can supply two provider IDs. Use leading `help` for these forms instead of appending a marker to a complete invocation. Leaf help shows the managed form where applicable and whether it requires `--workspace`. For an approved private HTTPS management endpoint on `127.0.0.1`, put `--loopback-ca /absolute/path/to/management-ca.pem` before `--origin` (or before `login` or `local-login`). This CA is for the management endpoint; `--issuer-ca PEM` on `login` or `issuer-check` is for the issuer. Managed `run export-intent` requires both that loopback origin and the approved management CA. Offline help checks the absolute path syntax without opening the CA file. Reads can poll a waiting response; `--poll 1` on a write does not retry it.

```sh
confluxor local --profile confluxor-production --help
confluxor project --help
confluxor run intent --help
confluxor platform finance --help
```

At a signed-in `confluxor>` prompt, type `help report outcome` (or `report outcome --help`) to see the command without running it. The prompt splits arguments on spaces and does not interpret quotes. Use a path without spaces, such as `outcome.json` in the session's working directory. Shell quoting for names or paths containing spaces applies to launcher command lines, not the interactive prompt.

You can look up a topic before choosing a workspace, for example `help task show`. For help on a complete workspace-scoped command at the prompt, first run `workspace list` and select an authorized workspace with `workspace WORKSPACE`. Type `help exit` or `exit --help` to read about leaving without closing the session. At the prompt, `exit` clears the in-memory sign-in and closes the session without a command result; `logout` reports `signed-out` and also ends the session.

## First run

1. **Local installation:** use the ordinary macOS account that owns the prepared profile. Confirm the name assigned during installation; `confluxor-production` is only an example. Omit `--profile` for the default installation, or set it explicitly before the command. `confluxor local --profile confluxor-production bootstrap status` reads setup readiness without starting a run. Unlike help, status needs the profile and its running Worker. If the profile is missing or onboarding is blocked, follow the approved installation/onboarding procedure (#42); do not switch to owner mode to bypass it.
2. **Managed installation:** obtain public client registration from the deployment administrator and use `confluxor login public-registration.json` in a terminal. Start with `bootstrap status` and `workspace list` in the session. For automation use `--origin HTTPS_ORIGIN [--workspace UUID] --token-stdin [--json] COMMAND`; supply the authorized credential on redirected stdin. Never put a credential in the argument list or in a help example.
3. **Select a workspace and find your work:** in a terminal session, run `workspace list`. If the intended workspace is not already selected, run `workspace WORKSPACE`, substituting its UUID from the list. Then run `project list`, `project profiles PROJECT` and `task list`. The execution profile ID and revision returned by `project profiles` are different from the local installation name used with `--profile`. A local one-shot command uses the default personal workspace when available. For managed one-shot automation, pass `--workspace UUID` before `--token-stdin` on every scoped invocation; a selection in another process does not carry over.
4. **Submit and review:** `confluxor help run intent` shows both the prompt-file and imported-task forms. Use a new operation UUID for submission and keep it with the intent receipt. Next, see `confluxor help run capture-source`: `run capture-source OPERATION EXPECTED_RUN` reuses the operation UUID from submission and takes `EXPECTED_RUN` from the receipt's `run` field. After source capture succeeds, see `confluxor help run execute-intent`: `run execute-intent OPERATION` uses the same operation UUID. Execution requires separate authority and may consume funded capacity. Use `run review-intent OPERATION` or `candidate show TASK RUN` to review results; the intent receipt supplies the task and run UUIDs. An outcome review, local apply, and publication approval are distinct actions; none substitutes for the others.
5. **Provider and funding readiness:** read `platform capabilities`, `platform providers`, `platform provider-config` and `platform finance`. If configuration or funding is missing, contact the authorized administrator. Inspect the applicable command's help and current inventory, ledger and approval records before any change. CLI and portal workflows should enforce the same authority and review boundaries (#44).

## Verification

The independent help regression takes the exact candidate CLI DLL via `CONFLUXOR_CLI` and does not require a service or credentials:

```sh
CONFLUXOR_CLI=/path/to/ConfluxorCli.dll python3 -I -B tests/independent/cli-help/test_cli_help.py
```

Run the same check with a native arm64 .NET SDK on Apple Silicon to verify the
Darwin terminal-width path. The suite clears `COLUMNS` for its 44-column PTY
checks: one attaches stdout and stderr to the PTY, and the other captures stdout
while attaching only stderr. The suite also checks the 80-column fallback when
both streams are redirected. A Linux pass does not verify the Darwin ABI.

This optional .NET 10 tool speaks only the versioned management API. It installs
without the server, database, provider SDKs or web assets. Its assembly links the
existing public-client PKCE implementation; it does not hold vendor credentials.

```sh
dotnet pack tools/ConfluxorCli/ConfluxorCli.csproj -o /tmp/confluxor-packages
dotnet tool install Confluxor.Engineer.Cli --add-source /tmp/confluxor-packages --tool-path /tmp/confluxor-tools
/tmp/confluxor-tools/confluxor help
```

Use `confluxor platform queue` before workspace selection to inspect the local Worker’s diagnostic queue. This command requires the current human installation grant and queue-read token scope. [Queue access and response](../../docs/frontend/v06.1/installation-queue.md)

Use `confluxor platform incidents` before workspace selection to read the configured installation’s active incident count and evaluation coverage. [Installation incidents](../../docs/frontend/v06.1/installation-incidents.md)

From a headless session without `--workspace`, use `platform quality` or `platform drift` for the granted operations cohort. Use `platform telemetry-profile` to read the current profile or to stage, activate or roll back an approved profile with the required operation grant. [Evaluation scopes](../../docs/frontend/v06.1/installation-evaluation.md) · [Sampling profile scopes](../../docs/frontend/v06.1/telemetry-profiles.md)

Use `confluxor platform provider-registration` to review approved single-provider changes, declare exact consent and activate the selected catalog for restart. [Provider registrations](../../docs/frontend/v06.1/provider-registration.md)

Use `confluxor platform trust` before workspace selection to inspect the installed identity policy, current request transport evidence and optional retained 401/403 counts. [Trust access and response](../../docs/frontend/v06.1/installation-trust.md)

Use `confluxor platform provider-config` and its `plan`, `stage`, `activate` and `rollback` subcommands for operator-enrolled provider and model configurations. [Provider configuration contract](../../docs/frontend/v06.1/provider-configuration.md)

The macOS tool package includes the .NET 10 outbound TLS startup setting. Keep the published runtime configuration beside the executable when using an unpacked build. [Transport prerequisites](../../docs/adr/0044-macos-client-transport-initialization.md)

Use a private deployment's pinned **public** registration JSON containing `origin`,
`issuer`, `discovery`, `authorizationEndpoint`, `tokenEndpoint`, `clientId`,
`redirectUri`, `resourceParameter`, `resource`, and `scope`. All endpoints use HTTPS
except the existing PKCE callback at `http://127.0.0.1:PORT/callback/`. Request only
the server-approved engineer scopes. No client secret or access token belongs in
this file. Live tenant sign-in is a separate deployment acceptance gate.

`confluxor login registration.json` opens the existing browser PKCE flow, then an
interactive command session. The short-lived access token remains in memory only.
`workspace UUID` validates membership and selects a workspace. Selection clears
previous context before checking the replacement. `logout` or `exit` clears the
session. A rejected token clears it automatically. Login requires a terminal;
there is no implicit refresh or stored token, no Keychain change and no token on
an argument vector or in logs.

Commands inside the session:

| Command | Operation |
| --- | --- |
| `task list` / `task show TASK` | Scoped assigned/delegated backlog |
| `task assign TASK REVISION OWNER\|none [DELEGATE]` | Confirm or clear a local assignment against the exact backlog revision; workspace administrators only |
| `run intent … Build OPERATION task TASK REVISION --supersedes RUN` | Submit a replacement Build that supersedes an earlier run |
| `platform finance personal-capacity` | Read personal subscription output capacity |
| `platform maintenance status` / `platform maintenance begin\|end OPERATION EPOCH` | Read or change installation maintenance at the exact epoch |
| `run start TASK RUN Analyze\|Assist\|Build` | Explicit caller-chosen run UUID and mode |
| `run graph TASK RUN` | Inspect authorized stage dependencies, dispatches and reservations |
| `run output TASK RUN` | Read the durable Analyze or Assist result when the engineering profile is enabled |
| `run export-intent OPERATION` | Read exact reviewed remote Build bytes over a trusted private loopback connection. The client refuses to send the candidate request to other origins. For JSON output, use a one-shot launcher with `--json` before `run export-intent`; the interactive prompt does not accept `--json`. See `confluxor help run export-intent` for the private loopback and management CA prerequisites. |
| `source status\|sync\|reconcile CONNECTION CONTAINER` | Read an enrolled issue source checkpoint or import one page with workspace administrator authority |
| `run show TASK RUN` / `run history TASK` | Current run / task run list |
| `questions list` | Current scoped questions |
| `questions answer RUN FILE` | Submit versioned JSON answer file |
| `run continue TASK RUN` / `assist continue TASK RUN` | Explicit resume; server rechecks authority |
| `balance` / `usage FROM TO` | Self balance / UTC period usage |
| `candidate show TASK RUN` | Review evidence and diff |
| `candidate manifest TASK RUN` | Exact publication manifest and digest |
| `candidate approve TASK RUN` | Display current diff/evidence and manifest; require typing exact digest |
| `candidate publish TASK RUN DIGEST` | Execute separately approved publication |
| `candidate reconcile TASK RUN DIGEST` | Look up the exact previously claimed draft and persist its confirmed receipt |
| `report self WEEK` / `report aggregate WEEK` | Authorized weekly outcome or adoption report |
| `report member PRINCIPAL WEEK` / `report task TASK` | Separately granted named report / scoped evidence |
| `report outcome TASK FILE` | Interactive reviewed outcome or correction; separate from publication |

`run history TASK` lists runs; `run history TASK RUN` reads the scoped event history.
IDs must be canonical UUIDs. FROM/TO must parse as UTC timestamps. File paths within
the interactive command session cannot contain spaces. Answer JSON uses the shared
API contract: `version`, `scope` (`workspace`, `task`, `revision`), and `values`
(object of required-fact keys to explicit answers). Maximum answer size is 8192
bytes. The CLI checks selected workspace; the server checks scope, revision, owner,
version and completeness. It never chooses missing answers.

Machine mode uses a secure upstream credential process piping one bearer line into
stdin (do not put a literal credential in shell history):

```text
credential-process | confluxor --origin https://management.example/ --workspace UUID --token-stdin --json task list
```

`credential-process` is an operator-supplied secret source, not an included command.
Credential input is capped at 8185 characters with a 15-second deadline. No environment-token or argument-token option exists. Machine mode never prompts
and rejects `candidate approve` without sending any request. Existing explicit
approval is still required by the server for `candidate publish`.

JSON command results have `{version:1,status,httpStatus,data}`; tables use field
paths and values, with terminal controls removed. Error payloads and exception
messages are not printed. Exit codes: 0 success, 2 invalid/failed/unavailable,
3 waiting, 4 conflict/cancelled approval, 5 authentication/authorization required.
Task/run/question lists accept `--after UUID --limit N` (1–100), using the last returned task/run ID to reach subsequent pages. Read commands accept `--poll N` for 1–20 attempts, bounded by 60 seconds and 15
seconds per request; mutations never retry. A waiting or uncertain publish outcome
requires read-only server reconciliation, not a blind mutation retry.

HTTPS certificate validation remains enabled, redirects/cookies are disabled,
responses are capped at 1 MiB, and nothing is cached between commands. A server
response containing the current bearer is rejected before rendering. Polling and
client validation are usability controls; authorization remains server-owned.

Before an approval prompt, the CLI binds displayed evidence to the returned manifest:
workspace, task, run, task revision, diff digest, report digest and the selected
repository base must agree. Missing or changed fields produce conflict without an
approval request. The server still independently validates current authority and
exact revision at approval/publication. Table field names and values both remove
terminal controls; JSON retains normal escaped data.

## Optional outcome reports

WEEK is a Monday `yyyy-MM-dd` in UTC. The existing table/JSON output renders server
results without client metric calculations. Reporting must be explicitly configured
on the server; unknown, suppressed and partial results are never converted to zero.
A report-only registration can request `report:read`/`report:write` and workspace
selection scope without requesting execution authority. Configured grants and current
resource rights still apply. Existing engineer scopes remain compatible.

Outcome FILE contains `operation`, `expectedRevision`, `run`, `candidateDigest`,
`reportDigest`, `disposition`, `supersedes`, and optional boolean `materialRework`.
Use current task evidence for exact revision/digest values. Submission is server-owned.
The interactive client requires an explicit confirmation; machine mode cannot submit
human outcome evidence. [Policy and API contract](../../deploy/reporting/README.md).

For a disposable IPv4 loopback server with its own private development trust root, machine mode accepts `--loopback-ca /absolute/path/to/public-ca.pem` before `--origin`. It validates the TLS chain and server name using that root only for the explicit 127.0.0.1 API connection. The client does not install the certificate, trust a remote origin with this option or use the root for identity-provider traffic.

## Operational observations

After selecting a workspace, administrators can read `observe execution FROM UNTIL`, `observe financial FROM UNTIL`, `observe quality FROM UNTIL` and `observe providers FROM UNTIL`. Active members can inspect their own charges with `observe self-financial FROM UNTIL`. Use UTC calendar dates and an exclusive end date, up to 31 days. The response identifies the cohort, window and source. Reviewed human outcomes and adoption retain their weekly `report` commands. `report self-financial WEEK` uses the T08 eligible task population and explicitly accepted denominator.

Use `observe incidents`, `observe policies` and `observe incident RULE` for durable alerts, baselines and delivery history. `observe ack RULE REVISION` acknowledges the incident at the displayed revision. An unresolved condition remains visible after acknowledgement.

An engineer investigating an authorized run uses `observe run TASK RUN`. To retrieve the next chronological event page, pass the returned cursor as the final argument. The API applies current workspace, source task, requester and revision authorization at read time. The portal uses the same routes. `--json` emits the response envelope.

Workspace administrators can use `recovery list` and `recovery resolve JOB DISPATCH VERSION` to apply an existing coordinator receipt after an interrupted settlement. The server rechecks authority, identifiers and evidence. [Operator procedure and unresolvable cases](../../docs/verification/v05-recovery.md)

With an authenticated user token, run `workspace list`, `platform capabilities`, `platform observability` or `platform configuration` before selecting a workspace. [Installation authority and configuration](../../docs/frontend/v06.1/integrated-management.md)

A principal with the installed creation grant can run
`platform create-workspace OPERATION GRANT_SHA256 DISPLAY_NAME` before
selecting a workspace. Read the revision for `installation.workspaces.create`
from `platform capabilities`. Retry an uncertain result with the identical
command. [Team creation contract](../../docs/frontend/v06.1/team-workspace-creation.md)

An authorized team Administrator uses `workspace provider-delegation PRINCIPAL`
to read the current member and installation grant revisions.
`workspace change-provider-delegation OPERATION PRINCIPAL EXPECTED_REVISION GRANT_SHA256 active|withdrawn [EXPIRES_UTC]`
applies one exact revision. The recipient runs `workspace delegated-providers`
in the same workspace. [Provider-read delegation](../../docs/frontend/v06.1/workspace-provider-delegations.md)

An installation financial administrator can use `platform finance` to read global funding accounts. For an account with managed USD ceilings enabled, use `platform ceiling OPERATION ACCOUNT EXPECTED_VERSION CEILING`. Use the account UUID and version from the funding page, a fresh operation UUID and an exact decimal amount. After a lost response, retry the same operation and values. The scheduler enforces committed exposure and the operator-declared ceiling.

In a selected workspace, an administrator can register a USD funding allowance with
`workspace allowance ALLOCATION FUNDING LIMIT_USD OPENING_USD`. Use an existing allocation UUID from the applicable metered or prepaid allocation ledger and either `MeteredMonetary` or `PrepaidMonetaryCredit`. Do not generate a new operation UUID. After an uncertain reply, check the current allowance and settlement history before replaying the same allocation and amounts. The opening consumption must cover the applicable settlement history and fit within the limit. The Worker applies the current workspace authority and scheduler rules.
