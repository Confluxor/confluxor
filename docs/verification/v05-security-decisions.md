# Security decisions and durable evidence

Migrations 13 and 1013 extend the existing tenant-sequenced operational event table. They preserve all earlier event kinds, migration bytes and grants. A security-decision event accepts only classification values 1 through 12. It contains no token, subject, account, error text, input, command, or caller-supplied label. Rejected unauthenticated and management-scope requests are recorded on the system stream. A verified job registration supplies tenant and task attribution for fenced scheduling decisions. Failed authority never opens a provider route. A denied financial replay or publication conflict can produce an audit record without advancing job version or charging an account.

Lease recovery, reconciliation-required transitions, stale fences, duplicate/conflicting financial evidence, denied publication claims, unsupported containment, denied access and incompatible transport policy have separate classifications. Membership changes and reservations continue to generate their original audit events. A system-stream sink requires a configured durable store. HTTP 401 covers several token-validation causes; it does not identify a particular signing-key revocation without further trusted evidence. High denial volume can increase audit writes; native overhead remains an acceptance gate.

SQL-only PostgreSQL 17.5 exercised fourteen progressive portable schema states, populated upgrade from the accepted earlier schema, runtime grants, rejection of unknown decision classifications and rejection of a source identity attached to a security decision. The persistence executable passed 92/92 on the working candidate. Native Npgsql installation/upgrade in both lineages and the registered regression remain separate.

The subsequent 14/1014 pair adds a C-collated stage-reference index and a partial index for historical fallback claims. The combined PostgreSQL 17.5 SQL suite passed all 15 progressive portable schema states. On each lineage the independent upgrade fixture preserved 1,011 measured effective privilege decisions while upgrading 10,000 existing job and clarification rows. Duplicate stage identities remained observable. The tested stage and fallback predicates each returned one matching job. The fixed EXPLAIN fixture counted 9,999 rows removed by each earlier filter and zero after index installation. The operating-system, Npgsql and installation lock-duration gates remain native. Run the SQL checks with the existing module as the sole argument to `node tests/independent/persistence/v05-stage-index-sql.mjs`.

## Generated-stage financial replay attribution

The candidate at `5c419e15e4731b250be9b37163782995e441e669` stored the child job identity in both the job and run columns of a generated stage's security decision. A parent-filtered event page omitted the child's financial replay.

Correction `2c3eda472513982abf1119ff121a2b4e31b01a49` resolves the run from the child reference and both durable registrations. The parent and child must agree on workspace, task, revision and requester, and both require a registered membership revision. The event retains the original child and epoch. Missing or foreign parent evidence leaves the audit decision on the child's own run. The scoped renew/wake transaction can read one immutable parent registration. Ordinary and security event projection share this rule.

The persistence executable exercises an exact delivery replay after the lease expires. The SQL fixture consumes the resulting event fields and executes the adapter's append and paged-read statements as the fixture runtime role. The parent page returned the child's replay once. A different workspace and a page filtered by the child run returned no record. The checks preserve parent correlation after completion or revocation without granting execution authority.

Run from the repository root with the installed PostgreSQL WASM entry and built test executable:

```sh
dotnet build tests/Orchestrix.Persistence.Tests --disable-build-servers -m:1 -p:NuGetAudit=false
dotnet tests/Orchestrix.Persistence.Tests/bin/Debug/net10.0/Orchestrix.Persistence.Tests.dll
node tests/independent/persistence/v04-schema-check.mjs /private/tmp/v04-sqlcheck/node_modules/@electric-sql/pglite/dist/index.js tests/Orchestrix.Persistence.Tests/bin/Debug/net10.0/Orchestrix.Persistence.Tests.dll
python3 -I -B governance/development.py check --base 5c419e15e4731b250be9b37163782995e441e669 --worktree
```

The four commands exited 0 at the correction revision. Four projects built with zero warnings and errors, 94 of 94 persistence scenarios passed, and all 15 PostgreSQL 17.5 SQL schema states passed. Development integrity found no immutable violations.

The retained audit checkout is `/private/tmp/orchestrix-v05-stage-audit`. Exact-command receipts are under `diagnostics/stage-audit/2c3eda4-*`. The first combined SQL fixture correctly classified and paged the stage decision, then affected the subsequent existing bounded pruning test by leaving the synthetic row in its database. The original failure is retained in `sql.log`. The stage experiment now rolls its transaction back after its assertions. Native PostgreSQL/Npgsql performance and multi-process qualification remain separate gates.
