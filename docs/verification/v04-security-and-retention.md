# Operational evidence access, privacy and retention

| Boundary | Enforcement |
| --- | --- |
| Process and host | The instance operations identity protects the management view and fixed-name Prometheus scrape. A workspace grant never implies raw backend access. |
| Workspace aggregate | The API verifies the current workspace administrator for workspace finance, execution, comparison and quality views. Personal finance uses current active membership and the authorized requester. Time filters are bounded; expensive historical requests have a concurrency and time limit. |
| Task and run | The engineering workflow checks the current backlog authority, task revision, requester and run. The event query includes exact workspace, task and parent run. Unbound historical jobs cannot be adopted by a tenant based on a matching string. |
| Storage and migration | Purpose-bound roles, remote verified TLS and isolated loopback test credentials use the existing PostgreSQL connection boundary. A migrator applies 11/12 or 1011/1012. The runtime role has column-scoped progress and delivery updates. The portable validator checks table sets, grantors, owners and privileges at each migration stage. |
| Export | The operator configures a destination ID, exact workspace, HTTPS endpoint and dedicated bearer credential. A recipient needs its own authorization and access policy. Each retained business batch is scoped before transmission. The profile defaults to local-only reads. |
| Outcome reporting | T08 continues to evaluate adoption, human outcomes, follow-up, compatible token coverage, suppression and frozen releases behind its existing grants. Operational task access uses the existing workflow authorization. Aggregated quality and provider views require their privacy checks. |

Keep database credentials and raw backend access with service or deployment operators. The runtime SQL role needs cross-workspace access to schedule jobs; workspace authorization resides in the product. An unrestricted database user, filesystem reader or OTLP backend administrator can observe deployment data. Deploy these roles behind an independently qualified access boundary. Do not assign the management runtime login or operating-system identity to an engineer for dashboard access.

## Allowed data

The scheduler emits a closed event kind, integer codes, opaque scoped identities, timestamps and applicable decimal reservation values. The database enforces schema version, allowed kinds, nonnegative finite financial quantities and typed trace IDs. Upstream provider account names, access tokens, lease tokens, headers, prompts, messages, source paths, diffs and model outputs have no destination field. A reviewer records one dispatch-bound digest, disposition and counts by severity. A separate authorized task route can serve artifacts under the existing product policy. No chart, span or event grants execution or publication rights.

The bounded Prometheus dictionary uses named numeric instruments. Identifiers used in investigation belong in scoped event and span attributes. Include a deployment-specific identifier in a copied profile to distinguish independent exports. A workspace destination is authorized for the disclosed data and transport; rate, retention, authentication and TLS qualification of the external backend remain deployment responsibilities.

## Resource and deletion policy

| Data | Bound / action |
| --- | --- |
| Operational event queries | Indexed positive sequence ordered per workspace. At most 512 committed records per adapter read. Task investigation paginates. High cardinality is indexed investigation data only. |
| Sample history | Lightweight defaults to 120 retained samples at 30 seconds and 512 spans. Hosted defaults to 240 samples at 15 seconds and 2,048 spans. Configuration limits are 2–1,024 samples and 16–4,096 spans. The host counts evictions and failed samples. |
| Export | Default batch 64 lightweight and 256 hosted. Maximum 512. The optional trace queue is bounded by configured trace capacity. Samples and spans can expire; gaps remain gaps. Business records stay in the durable stream until retention expiry. |
| Event retention | Lightweight uses 14 days; hosted uses 30. Configuration accepts 1–365 days. Without optional observation, the managed PostgreSQL host prunes with its 30-day default. Each prune call removes at most 1,024 oldest eligible rows. The database also prevents deletion of events younger than an hour. Pruning is continuous while the managed host is running. |
| Lost delivery | An expired unacknowledged record increments the corresponding registered consumer's durable counter. An acknowledgement commits after receiver acceptance. Malformed replies and duplicate JSON fields leave the cursor unchanged and report a protocol failure. After a crash or ambiguous response the same retained event may arrive again. A new consumer can replay retained history. Its loss count begins on registration. |
| Mandatory records | Operational expiry never deletes scheduler jobs, accounting settlements, membership records, immutable policy versions, or task input evidence. T08 redaction and retention continue through T08's own service. Optional receiver retention, remote backups and snapshots need an explicit operator policy. |

The retained stream has a time window and bounded work per tick. Its size depends on write rate, index growth, acknowledgement lag and database vacuum. Time-based retention provides no absolute byte ceiling for a burst. Set a target-environment storage budget and monitor available space and cleanup lag. If the durable store cannot acknowledge a mandatory transition, its database transaction fails and the scheduler's existing uncertain-commit rules remain in force. Optional exporter failure affects delivery and its health counters. The operator can use existing stop controls when required. Observability does not automatically stop or reroute work.

## Fault investigation

- For a blank timeline, check the workspace, task revision, exact run, cursor and retention window. A conditional stage may have no job. Work committed before the outbox migration lacks transition history.
- If read latency rises, narrow the time range, select the individual run and inspect query throttling and database readiness. An unknown value means the source has insufficient evidence. It does not imply a zero-dollar or successful outcome.
- If receiver progress stalls, inspect pending batch, acknowledgement, export failures and unacknowledged expiry. Repair the endpoint or its independently configured access. Reusing the destination's identity resumes its stored progress.
- If the schema fails validation, inspect the authorized migrator's plan and runtime grants against the exact lineage. Never grant blanket UPDATE, TRUNCATE or table ownership to make startup succeed.
- After restore, reconcile accounting first and expect receiver duplicates where a persisted cursor predates a remote acknowledgement. Verify event and cursor tables were restored in the same database snapshot. Re-using a stream identity after reverting authoritative history requires an explicit deployment/export epoch decision to avoid receiver key collisions.

SQL-only verification exercised a malformed trace attribute, unknown kind, duplicate identity, invalid version, foreign-workspace reads, excessive grants and retained cursor/loss accounting. The native fixture adds transactional evidence failure, rollback, physical restart coverage from the existing database journeys, and independent accounting checks. External telemetry access and target infrastructure remain V08 acceptance items. [Commands and exact scope](v04-observability-contracts.md#verification)

Each interval still writes a complete, atomically replaced version-one cache under the configured byte ceiling. The writer reuses the serialized representation of retained samples and spans. Removing an observation from the retained history allows its encoded bytes to be reclaimed. Existing version-one caches use the same strict read path. The PostgreSQL ledger, transactional event capture, durable export cursor and disclosure rules remain independent of this process-local cache.
