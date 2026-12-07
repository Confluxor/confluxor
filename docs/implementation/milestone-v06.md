# V06 development report

V06 started on 7 December 2026 from clean private main at `c4088d84b8ce9f28846b138abba3ae5d2a51d727`. Local and remote main matched. The remote had one branch, zero open pull requests and three manually disabled verification workflows. GitHub also listed its separate active Copilot workflow. The managed sandbox rejected a write to the primary Git index. A task-owned local clone holds branch `milestone/v06` and its development commits. V06 has no frozen release candidate or integrated revision.

The [39 individual dispositions](../audit/v06-requirement-dispositions.md) cover all 29 original requirements and ten additions. The canonical inventory remains at 248 distinct IDs. Each result below records an intermediate revision. A pass on that revision cannot authorize integration of a later tree.

## Workstreams

- **Architecture and governance.** The [enforcement map](../audit/v06-enforcement-map.md) identifies the trusted authorities for authorization, credentials, finance, Git, execution, security decisions and review. New pre-admission failures flow through the existing mandatory store. Owner-sensitive requests require independently configured issuer/client binding and recent interactive authentication. Production exception activation requires a designated non-foundational policy with exact scope, maximum exposure and expiry. The deployed rule registry currently denies every proposed exception. Complete mediation and an independently held, tamper-evident governance history remain open.
- **Cryptography and credentials.** Npgsql verifies hostname, certificate and SCRAM identity, an explicit transport policy rejects unprovable hybrid negotiation, and the management service shares the portable checked database mount. The developer scanner uses SDK Roslyn, assembly metadata, dependency manifests and runtime backend inspection. The pinned upstream MIT scanner/probe were reviewed; no upstream implementation was imported. [Cryptographic inventory and provenance](../architecture/cryptographic-inventory.md)
- **Deployment and recovery.** Migration 15/1015 protects security-decision deletion independently of volatile telemetry retention. The new CMS archive utility requires a pinned recipient for encryption and a trusted digest for recovery. ARM64 recovery used a fresh cluster and replacement logins. Management service checks exposed a real legacy queue stop bypass. Rootless container interruption exercises exact-resource cleanup. The same private management container passed native ARM64 and x64 startup and restart. Windows source adds SCM lifetime, private grant and state ACL checks and LocalMachine listener key selection. Native coverage is recorded separately. [Lifecycle evidence](../verification/v06-deployment-lifecycle.md) · [Platform matrix](../verification/v06-native-platforms.md)
- **Clients and pilot.** At `21e4d11c6da48a7460c71dea0cd5f0b83e87c48e`, the Linux x64 API admitted a Build with the portal disabled. After restart against the same database, Chromium authenticated with a synthetic issuer, answered the pending question, reviewed and approved the digest by keyboard, and logged out. The CLI and API returned the same review. Python reported one test passed, zero failed/skipped, exit 0 in 114.242 seconds. The T07 encrypted-restore rehearsal separately exercised a simulated draft acknowledgement loss and reconciliation. One installed, fully joined import-to-publication financial journey remains open.
- **Persistence.** The members route reads authorized tenant membership history. The final authority check for run details uses the task-scoped reader. A clock-precision defect found during Linux testing affected snapshot reads in several routes. The read paths normalize the clock to storage precision while the scheduling constructor still rejects invalid input. [Measurements](#database-costs)
- **Closure.** The existing native verifier now accepts `milestone/v06`, checks immutable SQL against the trusted V06 base, retains both benchmark orders and V05 crash checks, and validates member-list growth evidence. The previously integrated performance exceptions apply to their named candidates only. The current branch requires fresh cumulative correctness and performance results.

## Database costs

Native x64 PostgreSQL 17.12, exact revision `a591fdaf7744e226ddf736192804473ebab4e340`. Each arm used the same fixture database, two seeded tenants, one process and one lookup of the same administrator. The comparison exercises the actual persistence calls behind the member-list route. Counts include catalog/boundary results and application rows.

| Historical jobs | Snapshot SQL rows | Scoped SQL rows | Statements, snapshot / scoped | Verified logical checkouts per arm | Explicit transactions / rollbacks per arm |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 0 | 198 | 179 | 25 / 13 | 1 | 2 / 2 |
| 100 | 898 | 179 | 25 / 13 | 1 | 2 / 2 |
| 1,000 | 7,198 | 179 | 25 / 13 | 1 | 2 / 2 |
| 10,000 | 70,198 | 179 | 25 / 13 | 1 | 2 / 2 |

The scoped query accessed the scheduler format and workspace membership tables. The same principal received the same single membership under both paths. At 10,000 jobs the change removed 70,019 returned rows and 12 SQL statements from this operation. PostgreSQL reported 20.158 ms of statement CPU for the snapshot and 18.434 ms for the scoped read at that size. These are single samples on a burstable instance. The experiment establishes row and statement counts. It supplies no throughput budget verdict. The complete paired workload, other API/polling paths and target capacity remain open.

The paired harness now records fixture initialization time, time to readiness and CPU/RSS samples of application-database backends during idle and load. CPU deltas include only backends present at both endpoints. Summed RSS can double-count shared pages. The probe omits terminated backends, auxiliary processes and host-wide unique memory. These additions have no whole-system result yet.

## Failures and remaining gates

1. The primary checkout rejected `.git/index.lock` with exit 128. Implementation used the allowed temporary-checkout lifecycle. Primary main was preserved.
2. A preliminary Linux browser hash command used an incorrect relative source path and exited 1. The corrected measurement verified each previously recorded baseline manifest before deriving the Chromium and headless-shell tree hashes. The development verifier at `f51d1bc51d6dc72fe81676fc444cda12c2a2d759` matched both artifacts on both architectures. No dependency reinstall was required.
3. Native Mac PostgreSQL preflight was denied by the managed sandbox. The stock HTTPS identity test also failed before readiness in this host context. Linux verification covers the recorded paths. Neither outcome counts as a native Mac acceptance pass.
4. Startup under the default Linux shell umask exposed a fixture directory with excessive permissions. The product rejected it. The identical Workflows revision passed under the designated private umask. An empty archive-key input and a service stop bypass were corrected and retested. [Deployment evidence](../verification/v06-deployment-lifecycle.md)
5. The initial member-read comparison exited 1 at zero history. The snapshot constructor rejected finer-than-microsecond UTC. After correcting the actual read paths, all four sizes passed on the fixed development revision.
6. Registered historical fixtures pin 14 migrations and the previous exact database suite list. The schema and runner additions require specific protected expectation updates. Existing assertions remain intact pending owner approval. The P.2 suite reported 12 passes and three failures on the first migration draft; the final policy now binds the runtime role. The regression runner reported six passes and one failed inventory assertion. [Proposed exact changes](../verification/v06-migration-test-transition.md)
7. The first V06 wrapper edit broke the legacy zero-argument migration verifier test double. After restoring the historical invocation, both V05 receipt compatibility tests passed. Fifteen independent receipt integrity tests, nine growth scorer tests and five browser prerequisite tests passed. No historical receipt was imported.
8. Full native qualification on the exact candidate, remaining platform fixtures, positive bounded exceptions, full governance journal coverage, joined pilot and matched whole-workflow cost attribution are still open. R-OBS-026 and the exact-release-candidate qualification remain binding. No V06 exception was assumed.

The consolidated native command, once the eligible implementation and protected assertions are ready and one clean candidate has been frozen, is:

```sh
python3 -I -B scripts/verify-native-candidate.py milestone/v06 "$(git rev-parse HEAD)"
```

Run it in the candidate checkout on the designated native reference host with its verified PostgreSQL and browser paths. New native fixtures must pass independently first. A successful native receipt covers its registered categories. Platform, containment and live evidence have separate authorities and records.

## Architectural review

No concrete provider SDK entered Core. PostgreSQL, Windows ACL/certificate store and service lifetime, Linux rootless Docker, OpenSSL CMS and launchd/systemd remain adapter or deployment choices. The Worker adds Microsoft’s Windows service lifetime package and its ServiceController dependency. No Windows service was installed. The existing Codex-specific reset observation discriminator remains in Core for compatibility. Reference subscription-first routing and default financial authority are preserved. New secure transport, service identity and archive profiles require explicit configuration. Global provider/platform independence still needs cumulative verification. Reviewed ADRs 0016, 0020, 0032, 0033 and the V1 qualification contracts. Changes to deployment and governance status are reflected in the architecture overview, diagrams, configuration, recovery, platform matrix and project context. No live provider calls, hosted publication, cloud provisioning, production database operations or public release occurred.
