# T07 · Pilot package and isolated recovery rehearsal

Status: offline implementation and integrated pilot checks passed; integrated privately at `a855461`. Baseline `584354adc2721bfb7fcb4aeab22e1b1389be3cda`.
No deployment, hosted product publication, live issuer/provider call or spending.

## Bounded work

- Reviewable EC2-oriented manifests and concrete service/config templates using the
  existing loopback HTTPS host. A strict public-settings planner never resolves a
  secret, contacts a service or provisions infrastructure.
- Standalone API, optional team client and no-paid-provider rehearsal profiles.
  Artifact pins and target-specific live evidence remain explicit readiness gates.
- Server-owned admission/drain, dispatch/freeze, publication and provider stops at
  existing effect checks. They never confer execution authority, release unresolved
  reservations, remove publication claims or bypass human approval.
- Full synthetic workflow on disposable PostgreSQL portable lineage: import/map,
  allowance and scope pause, restart, answer/check/review, uncertain publication,
  backup into a different isolated cluster and reconciliation with revocation checks.
- Restore, rollback, queue draining and unresolved effect runbooks with an evidence
  matrix identifying every unrun live item and its responsible human role.

## Existing seams and gaps

| Area | Reuse | T07 disposition |
| --- | --- | --- |
| API/CLI/portal | T01–T06 management APIs and scoped clients | Preserve independent access and existing product controls. |
| PostgreSQL | Both immutable lineages and T05 real storage acceptance | Full portable workflow backup/restore rehearsal, no migration changes. |
| Execution | B leases/accounting, Core final dispatch authorization, T04 Build checkpoints | Add only operational stop predicates; retain settlement and uncertainty. |
| Publication | T05 durable claim, still-approved callbacks, receipt reconciliation | Stop new effects without deleting claim history or inventing retry authority. |
| EC2 composition | Current Worker `manage` is loopback-only; real workflow plans/estimates are supplied through trusted composition | Explicit open production catalog/ingress and Linux containment gates. No claim of turnkey EC2 workflow deployment from fixtures. |
| Live scope | Region/model/price, tenant identity, projects/repos, IAM/network/backup ownership | Named deployment evidence gates; no live configuration is guessed. |

An offline rehearsal establishes only its executed synthetic scope. It cannot
certify production service composition, IAM, remote TLS paths, backup encryption,
Linux containment, physical failure behavior, SLA or security compliance.

[Verification and failed-check ledger](../verification/t07-pilot.md) · [Reviewable package](../../deploy/pilot/README.md).
