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
