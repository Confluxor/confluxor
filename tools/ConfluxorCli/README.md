# Standalone engineer CLI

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

Use `confluxor platform provider-config` and its `plan`, `stage`, `activate` and `rollback` subcommands for operator-enrolled provider and model configurations. Use `platform provider-config input-limits` to read subscription input limits and add `set OP REV PROVIDER WORDS BYTES` to change a route. Use `workspace providers` to read workspace limits and `workspace provider-input-limits OP REV INSTALLATION_SHA256 EFFECTIVE_PROVIDERS_CSV_OR_DASH [PROVIDER WORDS BYTES]...` to replace the complete override list without changing provider eligibility. [Provider configuration and authority](../../docs/frontend/v06.1/provider-configuration.md#subscription-request-limits)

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
| `run start TASK RUN Analyze\|Assist\|Build` | Explicit caller-chosen run UUID and mode |
| `run graph TASK RUN` | Inspect authorized stage dependencies, dispatches and reservations |
| `run output TASK RUN` | Read the durable Analyze or Assist result when the engineering profile is enabled |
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
`workspace allowance OPERATION FUNDING LIMIT_USD OPENING_CONSUMED_USD`. Use a nonempty operation UUID and either `MeteredMonetary` or `PrepaidMonetaryCredit`. After an uncertain reply, replay the same operation and amounts. The opening consumption must cover the applicable settlement history and fit within the limit. The Worker applies the current workspace authority and scheduler rules.
