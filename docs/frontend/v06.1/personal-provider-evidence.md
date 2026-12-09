# Provider evidence for an assigned run

Open an assigned run in User mode and select **Provider evidence**. The same read is available with the authenticated engineer CLI.

    observe run-provider-evidence TASK RUN

Call `GET /api/v1/workspaces/{workspace}/self/provider-evidence?task={task}&run={run}` using the interactive `workspace:read` scope. All three IDs are exact. The response is `{ workspace, task, run, rows, coverage, suppression, watermark, nextAfter }`. Coverage is `operational-window-personal-run-provider-evidence` and suppression is `unattributed-and-other-recipients-excluded`. The database supplies the UTC watermark. `nextAfter` is always null and the route takes no paging parameters.

Each row contains the job and dispatch UUIDs, provider, qualified model, model revision, provider outcome and UTC observation time. The timestamp is the scheduler dispatch observation. The Worker seeks an attributed retained dispatch event in the selected workspace, task and run. The event binds an immutable dispatch checkpoint, requester and lease epoch. The linked execution must match the scheduled task and provider for the Worker to expose a recorded provider outcome or provider identifier. The model and revision also require a qualified runtime receipt bound to the dispatch policy. The model is the qualified route identity recorded at dispatch. Remote runtime attestation has its own qualification requirements. Identifiers with pathname separators, colon, whitespace or non-ASCII characters are withheld. The shared credential-pattern check also screens candidate labels. Missing, unsafe or unverified facts are null and appear as **Unknown** in the portal.

The exact run must belong to the current requester and task revision. The projection omits other recipients, installation and privileged evidence, and provider payloads, repository paths, traces, credential references and policy digests. Active membership, current assignment, revision, immutable registration, HTTP identity and the complete selected row snapshot are checked again by the scoped disclosure service. That service records the response digest and releases bytes only through the bounded Worker handoff. The final hot-window selection holds the retention and workspace stream locks through the bounded write. The execution outcome is the fact visible at the database observation time. A completion receipt follows delivery. The read has no provider invocation or financial effect.

An empty result means no eligible dispatch evidence remains in the operational window. The scan accepts the parent and up to 64 candidate stages. HTTP 429 withholds the entire result if that bound is exhausted. HTTP 404 means the requested scope or current snapshot is unavailable. The portal clears previous rows when a refresh fails. This view also works with console assets and optional runtime telemetry disabled because its sources are the durable scheduler and execution records.

## Focused offline evidence

- Build and run `tests/independent/personal-provider-evidence/ProviderEvidenceChecks.csproj`. The loopback Kestrel fixture covers request scope, redaction, explicit unknowns, the bounded response and CLI parity. It uses an in-process storage double for withdrawal and snapshot changes.
- Run `node tests/independent/personal-provider-evidence/projection.mjs ABSOLUTE_PGLITE_MODULE`. PostgreSQL 17 in WebAssembly executes the production statements against disposable synthetic records, including mismatched attribution, registration, expiry, path redaction and indexed scans against 10,000 unrelated records.
- Run `npm test -- tests/personal-provider-evidence.unit.tsx` and `npm run typecheck` in `frontend/portal`. These checks cover exact response decoding, missing evidence, the empty result and UI withdrawal through a fixture.

The focused development run built eight .NET projects (exit 0, zero compiler errors and the existing NU1510 restore warning). The Kestrel and CLI fixture passed 18 checks, the PostgreSQL 17.5 WebAssembly fixture passed 32, and the portal component passed 24. The existing personal governance and unresolved HTTP suites passed 16 and 14 checks respectively. TypeScript, targeted ESLint and the private development integrity check exited 0.

Native PostgreSQL with the production role and an integrated Worker/browser journey still require exact-candidate verification. This change adds no dependency, deployment setting or provider assumption. The subscription-first reference remains configurable under the existing policy.

The delivery transaction obtains the current source deadline for every distinct task and revision. The earliest deadline applies to the complete response. The Worker uses the database observation and a monotonic elapsed-time measurement to check that deadline before each HTTP response chunk. A partially delivered response retains its uncertain intent.
