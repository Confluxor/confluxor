# V05 PostgreSQL runtime checkout

The portable runtime caller on `0050e2cd5a3f61189488068c6f11128716dc6408` omitted two optional stage parameters. Their false defaults required the absence of the security-decision constraint and stage-reference indexes. A correct 1012 catalog passed. Correct 1013 and 1014 catalogs failed. The migrator already knew their versions from validated, owner-only history.

The repair in `07ab5959f8c1bde0977738ff4c4e5bf1cf5af4da` makes stage selection explicit. Migration validation checks the contiguous catalog prefix, names and checksums, then verifies the exact corresponding schema. During runtime checkout PostgreSQL checks the complete 1013 and 1014 witnesses inside the existing read-only repeatable-read transaction. Selecting a generation from one schema-qualified witness does not authorize the connection. The corresponding event vocabulary, security constraint, indexes, roles, owners, relations, effective grants and stage prerequisites must agree. The adapter still validates each logical portable checkout, including reuse of a physical connection.

| Portable migration state | Migration validation | Runtime eligibility |
|---|---|---|
| Uninitialised, bootstrapped or 1001 | Checks the objects appropriate to each state | Execution tables required |
| 1002 | Execution persistence | Eligible |
| 1003–1004 | Scheduling then clarification | Membership required for scheduling runtime group |
| 1005 | Workspace membership | Eligible |
| 1006 | Work sources | Member credits required for this runtime group |
| 1007–1012 | Credits, draft intents, draft events, reporting, operational events, incidents in sequence | Eligible at each completed stage |
| 1013 | Restricted security-decision rows, extended closed event vocabulary and four supporting indexes | Eligible when all witnesses match |
| 1014 | Two additional stage-reference indexes with validated definitions | Eligible when both indexes and all preceding witnesses match |

Stages 1013 and 1014 grant no additional runtime privileges. Owner, migrator, runtime and other-environment role separation remain mandatory. An unsupported mixed signature, replaced check, missing individual index, missing required table, unexpected table, unauthorized grant, owner or session mismatch denies a portable checkout. PostgreSQL 17 deparses constraint and index definitions in the fixed catalog search path.

The runtime role has no privilege to read migration history. An exact physical reversion to a supported earlier catalog, such as removal of both 1014 indexes together, has that earlier catalog's runtime signature. The migrator's separate exact-history validation detects a recorded 1014 with that reversion. These checks require different authorities. Preserve migration validation in deployment and recovery.

Legacy stages 1–14 use the fixed legacy database and login mappings. Versions 13 and 14 add the same constraints and indexes as their portable counterparts without changing effective grants. The legacy adapter retains its established migration authority and runtime pool behavior. Full portable per-checkout catalog validation applies specifically to the portable lineage.

## Focused evidence

Local checks used the code tree at `07ab5959f8c1bde0977738ff4c4e5bf1cf5af4da`, .NET 10 and the retained PostgreSQL 17.5 PGlite package. The two catalog suites exercise the actual SQL and role-specific effective privilege checks. PGlite executes catalog inspection as its fixture login. Multi-process Npgsql authentication and pool reuse require the separate native suite.

| Command or executable | Exit | Evidence |
|---|---:|---|
| `node tests/independent/persistence/v05-runtime-boundary.mjs <pglite-esm>` | 0 | 31 passed, 0 failed, 0 skipped, including intermediate stages, identity, grant/owner drift, index or constraint substitution and exact reversion |
| `node tests/independent/persistence/v04-schema-check.mjs <pglite-esm>` | 0 | All 15 migration boundary states plus existing SQL privilege and runtime assertions passed |
| `node tests/independent/persistence/v05-stage-index-sql.mjs <pglite-esm>` | 0 | Existing both-lineage privilege parity, stage indexes and runtime query-plan fixture passed |
| Release builds of V05Checkouts, RelationResults and Orchestrix.Persistence.Tests | 0 each | 3, 3 and 4 project outputs respectively, 6 distinct projects, zero warnings and errors |
| `RelationResults.dll` | 0 | 28 passed, 0 failed, 0 skipped |
| `Orchestrix.Persistence.Tests.dll` | 0 | 94 of 94 passed |
| Registered native `tests-independent-persistence-test_v05_crash_postgresql` (includes the pooled checkout case) | Pending | Requires disposable PostgreSQL 17 with loopback and IPC. Builds both full lineages, exercises concurrent Npgsql connections, confirms physical pool reuse and denies committed grant, constraint and index drift. |

An initial build of the new fixture exited 1 with CS4007 because its array comparison spanned an await. Storing the awaited result before comparison fixed the fixture. An initial PGlite test attempted restricted system-catalog reads as the fixture owner and exited 1. The corrected fixture performs DDL as the owner and reads the catalog as the PGlite login while checking effective runtime privileges. Neither failure changed a product assertion.

Two supplementary V04.1 fixtures are revision-specific. The preserved V04.1 relation-SQL fixture supplies 15 parameters to a schema query which requires 17 in V05. The preserved V04.1 native pool fixture expects 12 migrations in each lineage. Their historical results belong to their historical revisions. Use the V05 catalog and registered persistence suite above for current stage-specific evidence. Native acceptance and the cumulative registered inventory remain outstanding until supported by an exact-candidate receipt.

The registry checks that its V05 persistence discovery pattern matches exactly the checkout and crash modules. Both run within the existing mandatory V05 database suite, each with its own fixture and teardown. A proposed second database suite failed the protected registration-contract test (1 of 7 failed) and was replaced with this grouped registration. The original crash-journal witness still binds to the same suite.
