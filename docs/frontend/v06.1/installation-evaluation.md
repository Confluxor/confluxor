# Installation-purpose quality and drift

The installation panel and `platform quality` / `platform drift` CLI commands show measurements of explicitly approved operations cohorts. A deployment without enrolled evaluation rules has no installation evaluation read capability. Workspace quality and drift reporting remains membership-bound to its original workspace API.

## Approval and scope

Set `ORCHESTRIX_MANAGEMENT_INSTALLATION_EVALUATION_FILE` to an absolute path for a private enrollment and `ORCHESTRIX_MANAGEMENT_INSTALLATION_EVALUATION_SHA256` to the separately approved SHA-256 of those exact bytes. The declaration contains `version: 1`, the exact `deployment` and configured telemetry operations `workspace`, and up to 16 rule entries. A rule entry has `rule`, `version`, `policySha256` and `drift`. The digest is the approved canonical policy seal retained by the incident-policy authority. The digest binds the entire policy including its reference cohort, comparable input, metric, qualified model/runtime and validity. Deployment custody must approve only designated installation operations evidence in this workspace. A caller cannot supply a workspace, model, task, rule, or cohort override.

The dedicated `installation.telemetry.quality.read` and `installation.telemetry.drift.read` grants require their matching `platform:telemetry:quality:read` or `platform:telemetry:drift:read` scope. The actor also needs `workspace:admin` and current active administrator membership of the exact operations workspace. Installation configuration and global observability grants confer no independent workspace rights.

## Evidence

- Quality returns the exact required-check pass or first-pass verified fraction, the number of qualifying samples and the evaluation time. Each metric must come from a single enrolled, currently evaluated rule with an approved comparable baseline.
- Drift returns the canonical classification of a currently comparable evaluation and qualifying sample count. The baseline, measured value, private identifiers and other workspace evidence are withheld.
- Stale, missing, superseded and insufficient evidence are withheld. Acknowledging an incident does not refresh its measurement. Reference expiration and the current evaluation window bound freshness.

The two read paths are `GET /api/v1/platform/observability/quality` and `GET /api/v1/platform/observability/drift`. They report the `installation-purpose` scope. A durable journal binds the intended recipient and exact response bytes. The physical response handoff rechecks activated grant, credential epoch, enrollment, operations membership, latest policy and evaluation under the canonical fences.

## Headless CLI verification

The installed scenario at `708c0033755e41c5992e0fb1221954d68c5b4676` passed the initial incident and evaluation API observations before failing at the published CLI comparison in `tests/independent/installation-incidents/installed.py:254`. The published executable had a second workspace-free command list that omitted valid installation operations. It emitted exit 2 and a machine status of 0 before reading from stdin. The separate completed-response audit correction had already allowed the fixture to reach this stage.

Both CLI entry points now use the same workspace-free command grammar. The Worker continues to enforce the operation grant, token scope, enrollment and current membership for evaluation. Telemetry profile and provider evidence commands keep their existing operation-specific authority.

`dotnet build tools/OrchestrixCli/OrchestrixCli.csproj --nologo -m:1 -c Release --no-restore` exited 0 with one project, zero warnings and zero errors on macOS arm64 with .NET 10.0.404. A published-executable probe supplied an empty credential line over a pipe and checked whether the CLI consumed it. Before the correction, 7 cases passed and 15 failed. After the correction, all 22 passed with zero skipped. The probe covered quality, drift, profile selection, custody verification, model receipt and model qualification, read options and rejection of unknown and workspace-bound commands before credential input. The empty input prevented network requests. A separate in-process HTTP handler probe passed all 18 checks for exact paths and methods or malformed input rejected before dispatch. The installed Worker scenario and real Worker-backed portal qualification require their own exact native results.
