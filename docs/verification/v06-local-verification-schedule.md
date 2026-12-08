# V06 remaining verification schedule

The [39-row closure ledger](../audit/v06-closure-ledger.csv) carries the
unchanged acceptance predicates. This schedule identifies what each existing
test can establish on the reference Mac and the remaining conditions that
need other work. The two [owner batches at 8dad2175](v06-implementation-closure.md#owner-executed-mac-evidence-at-8dad2175)
already cover their individual passing workloads on that revision. The
corrected authority bodies separately passed at
`35081cf6237e4dce4f1c798ebc80fda50b5d62e1`.
Repeat the applicable checks when the candidate changes or a combined
scenario calls for the same host and state. [Corrected native receipt](v06-implementation-closure.md#corrected-native-authority-evidence-at-35081cf)

Use an exact clean candidate on the approved Apple Silicon Mac in the
designated owner's normal unprivileged terminal. Keep the evidence in an
existing canonical owner-only (0700) directory outside the checkout, recorded
as `ORCHESTRIX_NATIVE_STATE`. Use Python 3.12+, .NET SDK 10.0.404 and the
matching .NET/ASP.NET Core runtimes, and the already staged PostgreSQL 17
tools, OpenSSL, Git and pinned Node/Chromium as applicable. PostgreSQL
workloads use disposable test clusters and local IPC, with at least two
available System V identifiers and private disk-backed fixture state.
Archive recovery also needs PostgreSQL 17 `pg_dump` and `pg_restore` and
the exact integrated V05 source revision retained in the checkout. Run
database workloads sequentially. Capture each invocation's source revision,
host/tool versions, actual exit and counts in private evidence. The
[proportional verification rule](../operating-rules.md#proportional-engineering-verification)
governs promotion from scoped to cumulative evidence.

## 1. Local focused checks

The lettered commands below use these shell functions and preflights. Run
the browser preflight before the browser/client and pilot commands. The
functions execute the repository's existing fixtures with their explicit
loaders or the existing registry.

```bash
suite() { python3 -I -B scripts/platform/v06-focused-suite.py "$@"; }
regression() { python3 -I -B scripts/verify-v02.py "$@"; }
python3 -I -B -c 'import sys; sys.path.insert(0,"scripts"); import postgres_fixture as p; r=p.run_preflight(); print(r["status"]); sys.exit(r["status"]!="passed")'
python3 -I -B scripts/browser_tools.py
```

| Command group | Requirements and outstanding criteria the local check can exercise |
| --- | --- |
| A. Guardrail authority | R-GOV-003 requires exact owner action, rejected stale/replayed authority and fresh authority after restoration. The focused rerun must pass both lineages, including exact scope, concurrent one-winner restoration, rejected old authority on restart and automatic expiry. Its denial must also prove the required journal is unavailable before authority returns. For R-GOV-005 it must retain seven correlated repeated denials and two kind-5 rows, one early. R-GOV-006 gains the before-effect refusal from this test. The production policy and acknowledgement-loss paths remain separate. |
| B. Foundations and governance | R-GOV-004 requires denying every foundational override under the isolated exact exception and denying ordinary credentials at the protected boundary. The tests exercise configured owner versus ordinary credentials and foundation denial. The host administrator trust boundary is documented separately. R-GOV-005 and R-GOV-006 require stable actor/request correlation, audit with telemetry off, retained evidence and failure before effects. The selected native suites assert archived attribution, retention, archive failure fencing and the stock governance effect/cancellation/refusal cases. The complete enabled-path joint proof and independent custody remain open. R-GOV-002 gains scoped refusal and local control evidence. |
| C. Funding, purpose and transport | R-ARC-001 requires independently selected provider/auth/funding/host/execution/OS/hardware/topology and denial of missing capabilities and implicit purchases. The existing local suite can exercise synthetic installed subscription, metered, mixed, local and separately prepaid funding and accounting. R-SEC-036 can exercise actual local peers, wrong chain/host, revoked credentials and minimum transport on provider, database and management paths within fixture scope. R-SEC-040 can exercise local rotation and retired credentials and readers. R-SEC-043 and R-DEP-003 can exercise purpose-specific secret boundaries, local restricted service, missing/revoked credentials. R-SEC-044 can exercise actual POSIX path/ownership/mode and denial, including listener and mounted input checks. R-DEP-001 can exercise exact clean 1–18 and 1001–1018 under separate roles plus original migration integrity. R-DEP-004 gains the stock issuer and authenticated loopback part of its remote ingress/callback/client predicate. |
| D. Lifecycle, isolation and recovery | R-PLT-001 requires native ARM64 installation, startup, supervised restart/shutdown and secure unattended use. Run both launchd domains separately. R-DEP-006 can exercise drain, shutdown and restart within the supervised queue fixture. R-SEC-047 can exercise local uncertain-effect fences, independent-process crash/replay and receipt isolation. R-DEP-002, R-DEP-005, R-SEC-048 and R-T07-003 can exercise authenticated encrypted backup, isolated restore with fresh migration/runtime credentials, portable V05 upgrade, rollback to the original cutoff, and preserved workflow ownership/accounting and uncertainty. Preserve the elapsed isolated restore measurement and the actual recoverable cutoff in the owner receipt. Independent custody, failed-upgrade and post-cutoff recovery remain open. |
| E. Clients and pilot | R-T06-001 requires one exact run across API, portal and CLI, through restart and with the portal absent. R-T06-002 requires direct engineer-admin denial and revoked-session denial plus cached-state invalidation. R-T06-003 requires version conflicts, before/after quota balances, chart totals and keyboard controls. Existing fixtures run the shared-client, keyboard, logout, membership and narrow reporting cases. The full matrix on one run remains open. R-T06-004 can exercise the standalone authenticated no-portal CLI, waiting/conflict and noninteractive approval refusal and token-handling cases. R-T07-001 can exercise the joined synthetic import, ownership, reservation, clarification/restart, exact review, simulated draft and usage with redacted evidence. R-T07-002 can exercise no-portal access, provider-disablement, member removal and replay. Joined quota exhaustion, lost acknowledgement and recovery remain open. |
| F. Inventory and performance | R-SEC-050 requires synthetic secret redaction, reproducible discovery and rejection of stale/tampered policy. Run the existing independent corpus for those predicates. R-SEC-051 can exercise the adapted probe negatives for missing or unacceptable transport evidence. Independent provenance, notices and shipped-bytes reconciliation remain open. R-SCL-010 requires actual SQL/transaction and verified-checkout attribution by workload and tenant and worker/database resource measurement at 0/100/1,000/10,000 histories. Existing commands exercise matched orders, checkout resilience, growth and bounded samples. Final per-route and whole-system attribution remains open. R-OBS-026 retains its separate unchanged verdict and thresholds. |

Use this index to select fixtures for an individual open predicate. Each
entry refers to the exact invocation in the lettered command block.

| Requirement | Existing fixture or registered suite |
| --- | --- |
| R-ARC-001 | C. `test_qualified_provider_profiles`, installed prepaid HTTPS and observers. |
| R-GOV-002 | B. `v06-managed-tool-governance`, guardrail and adapter refusal. D. Launcher receipt isolation. |
| R-GOV-003 | A. `v06_guardrail_authority_postgresql.py`. B. Original revocation, stock lifecycle and `v06-owner-guardrails`. |
| R-GOV-004 | B. `v06-owner-guardrails` and stock guardrail lifecycle. |
| R-GOV-005 | A. Exact repeated-denial archive. B. Governance retention, archive, attribution, effect and cancellation fixtures. |
| R-GOV-006 | A. Mandatory journal refusal. B. Archive failure and governance effect/cancellation. D. Native crash and financial recovery. |
| R-SEC-036 | C. `test_qualified_tls.py`, `test_gateway_transport.py`, PostgreSQL transport and issuer lifecycle. |
| R-SEC-040 | C. PostgreSQL transport and mounted secret cases. D. CMS recipient rotation and encrypted recovery. |
| R-SEC-043 | C. `portable-MilestoneP2` and PostgreSQL transport. D. Encrypted recovery role separation. |
| R-SEC-044 | C. Unix listener-key executable, mounted secret and transport cases. D. CMS key-link fixture. |
| R-SEC-047 | D. Combined checkout/crash entry point, financial recovery, launchd and launcher receipts. |
| R-SEC-048 | D. Archive policy, recipient rotation, key-link fixture and native encrypted recovery. |
| R-SEC-050 | F. `test_inventory.py` and the separate managed collector invocation. |
| R-SEC-051 | F. `test_gateway_transport.py` for product transport-evidence negatives. |
| R-PLT-001 | D. GUI/user launchd. C. Installed provider and issuer tests. E. Installed clients. |
| R-DEP-001 | B. `test_v06_governance_postgresql.py`. C. `portable-MilestoneP2` and `immutable-migrations`. |
| R-DEP-002 | D. Archive policy, key links and native encrypted recovery. |
| R-DEP-003 | C. Mounted secret and PostgreSQL transport. D. Launchd restricted identity and revocation. |
| R-DEP-004 | C. Stock issuer. E. Installed clients and pilot on loopback. |
| R-DEP-005 | D. `test_v06_archive_postgresql.py`, including predecessor, isolated upgrade and cutoff rollback. |
| R-DEP-006 | D. Launchd interruption/restart and the native crash suite. |
| R-T06-001 | E. `test_v06_clients_postgresql.py` and `v06_joined_pilot_refusals_postgresql.py`. |
| R-T06-002 | E. Membership attribution, installed client and portal browser checks. |
| R-T06-003 | E. Installed client journey, CLI and both browser checks. |
| R-T06-004 | E. CLI contract and tool install, installed clients and no-portal joined refusals. |
| R-T07-001 | E. Integrated pilot and joined refusals. D. The encrypted journey adds restore evidence. |
| R-T07-002 | E. Joined refusals and integrated pilot. D. Financial recovery supplies separate evidence. |
| R-T07-003 | D. `test_v06_archive_postgresql.py`. |
| R-SCL-010 | D. Pooled checkout in the combined crash entry point. F. Poll discovery, paired runtime and scheduling growth. |

### A. Guardrail authority

The owner completed this group on the corrected base. Repeat it on the
adopted candidate. Expect 2 selected cases, 2 unittest runs and 2 entered
bodies with zero failures, errors or skips. Retain one of each legacy
and portable refusal marker. The owner's earlier receipt reports the
selected and entered counts in the preceding format.

```bash
suite tests/independent/persistence v06_guardrail_authority_postgresql.py
```

### B. Foundations, journal and effect fence

```bash
regression --only v06-owner-guardrails --only v06-managed-tool-governance
suite tests/independent/persistence v06_guardrail_revocation_postgresql.py
suite tests/independent/persistence test_v06_guardrail_postgresql.py
suite tests/independent/persistence test_v06_governance_postgresql.py
suite tests/independent/persistence test_v06_governance_archive_postgresql.py
suite tests/independent/persistence test_v06_governance_attribution_postgresql.py
suite tests/independent/engineering test_v06_governance_effect_postgresql.py
suite tests/independent/engineering test_v06_governance_cancellation_postgresql.py
suite tests/independent/engineering test_v06_refusal_receipt_postgresql.py
suite tests/independent/engineering test_v06_adapter_refusals_postgresql.py
```

### C. Provider, transport and credential scope

```bash
suite tests/independent/engineering test_installed_runtime.py test_qualified_provider_profiles
suite tests/independent/engineering v06_prepaid_https_postgresql.py
suite tests/independent/engineering v06_prepaid_https_observer.py
suite tests/independent/engineering test_qualified_tls.py
suite tests/independent/crypto test_gateway_transport.py
suite tests/independent/persistence test_v06_transport_postgresql.py
suite tests/independent/identity test_issuer_lifecycle.py
regression --only portable-MilestoneP2 --only immutable-migrations --only core-dependencies
dotnet build tests/independent/platform/unix-listener-key/UnixListenerKeyChecks.csproj -c Release -m:1 --disable-build-servers
listener_state="$(mktemp -d "$ORCHESTRIX_NATIVE_STATE/unix-listener.XXXXXXXX")"
dotnet tests/independent/platform/unix-listener-key/bin/Release/net10.0/UnixListenerKeyChecks.dll "$listener_state"
```

Use the governance retention command in group B for the independent
two-lineage native migration check. The optional in-process capacity
diagnostic covers the wrong revision, wrong version, missing local verifier
capacity and corrected local verifier slot via HTTP 404/409/202/204.

```bash
dotnet run --project tests/independent/engineering-clarification/V06ClarificationCapacity.csproj
```

### D. Native lifecycle, crash and encrypted recovery

Run each launchd command in the domain named by the environment setting.
The GUI and unattended user receipts have independent dispositions.

```bash
ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN=gui python3 -I -B tests/independent/deployment/launchd-lifecycle.py
ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN=user python3 -I -B tests/independent/deployment/launchd-lifecycle.py
regression --only tests-independent-persistence-test_v05_crash_postgresql --only v05-financial-recovery
suite tests/independent/containers launcher_receipt_isolation.py
suite tests/independent/pilot test_v06_archive.py
suite tests/independent/pilot test_archive_recipient_rotation.py
suite tests/independent/pilot archive_key_links.py
python3 -I -B scripts/run-postgres-tests.py discover -v -s tests/independent/pilot -p test_v06_archive_postgresql.py
```

The normal sanitized PostgreSQL runner retains the existing recovery output.
Retain the recoverable cutoff and timing in the operator record, since the
focused counter does not project those values. Recovery uses the exact
historical V05 predecessor and synthetic data.

### E. Client and pilot scope

```bash
suite tests/independent/engineering test_v06_clients_postgresql.py
suite tests/independent/engineering test_v06_membership_attribution_postgresql.py
suite tests/independent/engineering test_v06_pilot_postgresql.py
suite tests/independent/engineering v06_joined_pilot_refusals_postgresql.py
regression --only tests-independent-clients-test_cli --only browser-PortalBrowserChecks --only browser-ReportingPortalBrowserChecks
```

Run the encrypted recovery fixture in group D for the isolated T07 branch.

### F. Cryptographic inventory and matched measurements

```bash
suite tests/independent/crypto test_inventory.py
suite tests/independent/crypto test_gateway_transport.py
regression --only engineering-poll-discovery --only v04-qualified-runtime-probe
python3 -I -B benchmarks/observability_runtime.py --both-orders --idle-seconds 60 --runs 100
python3 -I -B benchmarks/scheduling_growth.py
```

For R-SEC-050, the separate [managed collector command](v06-implementation-closure.md#scoped-verification-and-remaining-work)
requires the exact Release build, the resolved inputs and the independent
policy file and digests. Use the [matched measurement protocol](overnight-performance.md)
for idle and load windows, both orders and required repetitions. Retain
worker and PostgreSQL samples under the binding thresholds. Treat observed
turnover and sampled backend CPU and memory as scoped observations.

## 2. Work requiring other implementation, infrastructure or authority

| Requirement | Dependency or decision before full acceptance |
| --- | --- |
| R-ARC-001 | Full eight-axis installed variation across applicable hosts, including non-Apple/non-Codex and missing capability/purchase denials. Live provider qualification remains in its separately authorized gates. |
| R-GOV-001/002 | Complete the mandatory rule/effect map for all enabled direct, indirect and delegated paths, finish applicable containment and bind independent review to the exact rule, mechanism, test and evidence artifacts. |
| R-GOV-003/004/005/006 | Record the corrected scoped authority receipt. Add targeted commit-before-acknowledgement fault injection and check exact restart reconciliation. Verify the full telemetry-off lifecycle and all foundation denials on the final applicable profiles. Any production exception rule needs a separate eligibility and warning decision. Independent custody and definitive attribution for the two S3 denials remain governed by the existing private-integration exception and mandatory release gates. |
| R-SEC-036/040 | Complete actual-connection named-group proof where applicable, all enabled nested transport tests and interrupted key migration on applicable backends and formats. Preserve strict refusal when trusted proof is unavailable. |
| R-SEC-043/044, R-DEP-003 | Qualify Windows restricted SCM PostgreSQL credential delivery, rotation and denial on both architectures, and finish applicable Git/recovery path isolation. Service-account and host actions require applicable operator authority. |
| R-SEC-050/051 | Independent policy and licence/provenance review, actual resolved/shipped/native input coverage, and exact-artifact approval. |
| R-PLT-001 | Finish the applicable stock engineering supervisor/secret composition and prove the unattended user-domain, installed service and engineering journey on the accepted candidate. |
| R-PLT-002/003/004 | Native Intel macOS requires approved host allocation and browser provenance. Native Linux ARM64/x64 require their designated hosts and exact installed engineering service and unattended lifecycle checks. |
| R-PLT-005/006 | Native Windows ARM64 and x64 need restricted SCM credentials and checkout, trusted Git scratch/object paths, preventive execution/drain, authenticated CLI and an approved protected recovery path. Qualify the implemented NTFS candidate fixture on both native hosts. Any narrower advertised profile requires an explicit decision. |
| R-PLT-007/008, R-DEP-004/007 | Qualify the native Linux container lifecycle, private remote ingress, issuer/callback/client coverage and synthetic private topology on designated infrastructure. Actual EC2 acceptance is V08.2. |
| R-DEP-001 | Repeat the complete applicable migration and integrity predicates at the cumulative candidate. |
| R-DEP-002/005, R-SEC-048 | Support Windows encrypted recovery or qualify the isolated operator transfer equivalent. Add applicable failed-upgrade and post-cutoff state evidence. Verify independent recovery material and digest custody. Owner selects RTO/RPO after measured isolated recovery at a representative cutoff and size. |
| R-DEP-006, R-SEC-047 | Finish and qualify full applicable engineering admission stop, drain, restart, launcher fencing and uncertain-effect reconciliation across supervisors and executors. |
| R-T06-001/002/003/004 | Complete the same-run API/portal/CLI matrix, stale session/direct admin/workspace-switch cache coverage and matched cross-client conflict, balance and reporting totals. Run independent authenticated CLI on Windows and applicable remote targets. |
| R-T07-001/002/003 | Join exhausted quota and lost acknowledgement to the same installed pilot and restore. Recheck revocations issued after the backup cutoff against their authoritative source before reopening access. |
| R-T07-004 | V06 documentation disposition is complete. Its listed live checks require separate V08.1/V08.2 authority. |
| R-SCL-010 | Finish matched per-tenant and per-route SQL, checkout and whole-system attribution. Use the reference Mac with an idle verification window, retaining incomplete sample accounting and the historical performance failures. |

## Registration proposal

The updated proposal keeps the existing focused filenames and their
explicit loaders. Seven Python entries use the V06 focused runner. Each
requires one successful bounded receipt, zero failures, errors and skips,
and equality of its registered count, discovery count, unittest runs
and entered bodies. The ordinary and witnessed native verifiers use the
same corroboration. The five PostgreSQL entries retain shared preflight,
redacted diagnostics and native class lifecycle evidence. The prepaid
observer requires two fixture lifecycle records. Existing registrations
keep their current contracts. The former patch 03 remains deferred.

| Registration | Expected count | Prerequisites beyond Python and private fixture state |
| --- | ---: | --- |
| `tests-independent-containers-launcher_receipt_isolation` | 1 body | POSIX permissions for intended custody checks. Uses synthetic Docker responses. |
| `tests-independent-engineering-v06_joined_pilot_refusals_postgresql` | 1 body | .NET, Git, OpenSSL, disposable PostgreSQL 17, Node and pinned browser. |
| `tests-independent-engineering-v06_prepaid_https_postgresql` | 1 body | .NET, Git, OpenSSL and disposable PostgreSQL 17. |
| `tests-independent-engineering-v06_prepaid_https_observer` | 2 bodies | Same installed prepaid prerequisites. |
| `tests-independent-persistence-v06_guardrail_revocation_postgresql` | 1 body | .NET and disposable PostgreSQL 17. |
| `tests-independent-persistence-v06_guardrail_authority_postgresql` | 2 bodies | .NET, disposable PostgreSQL 17 and the corrected fixture pair, already applied at the proposal base. |
| `tests-independent-pilot-archive_key_links` | 1 body | OpenSSL and POSIX hard links. |
| `v06-clarification-capacity` | 4 HTTP status checks in 1 executable | .NET with existing restored dependencies. Additional fixture assertions still gate executable success. |

The registry grows from 104 to 112 entries, with PostgreSQL-dependent suites
from 31 to 36 and browser-dependent suites from 4 to 5. The default Python
glob inventory remains 63 entries. The two POSIX custody fixtures are listed as platform exclusions where
POSIX filesystem custody semantics are unavailable. On the reference Mac,
the seven added Python registrations collect nine bodies. The independent clarification executable checks four
HTTP outcomes. The stand-alone PGlite mirror and restricted Windows
candidate-store executable stay in their separate verification lanes. The
PGlite command expects eight assertions and a supplied pinned module path.
The Windows target must run five checks under the restricted verifier on
native NTFS.

```bash
node tests/independent/persistence/v06-guardrail-sql.mjs /absolute/path/to/pglite/dist/index.js
```

After explicit approval, use a clean isolated checkout of the exact base.
The working branch already contains both approved fixture fixes. Verify
the digests against the [replacement proposal table](v06-implementation-closure.md#replacement-registration-proposal).
Apply the three new patches in order. Use an exact clean local revision
for native focused receipts and the approved tool and fixture-state paths
listed above.

```bash
# Set PATCH_DIR to the directory containing the approved A/B/C files.
test "$(git rev-parse HEAD)" = 35081cf6237e4dce4f1c798ebc80fda50b5d62e1 || exit 1
test -z "$(git status --porcelain)" || exit 1
(cd "$PATCH_DIR" && shasum -a 256 -c SHA256SUMS) || exit 1
for patch in A-focused-execution.patch B-mandatory-registrations.patch C-independent-verification.patch; do
  git apply --check --index "$PATCH_DIR/$patch" &&
    git apply --index "$PATCH_DIR/$patch" || exit 1
done
git diff --cached --check || exit 1

python3 -I -B scripts/verify-v02.py --list
regression --only tests-independent-governance-test_regression_runner \
  --only tests-independent-governance-test_verification_receipts
```

On the approved reference host, check the prerequisites above and run the
focused registered workloads on the clean adopted revision. The four
clarification status checks and process exit must all pass. Successful
focused runs remain scoped to their exact revision.

```bash
regression --only tests-independent-containers-launcher_receipt_isolation \
  --only tests-independent-engineering-v06_joined_pilot_refusals_postgresql \
  --only tests-independent-engineering-v06_prepaid_https_postgresql \
  --only tests-independent-engineering-v06_prepaid_https_observer \
  --only tests-independent-persistence-v06_guardrail_revocation_postgresql \
  --only tests-independent-persistence-v06_guardrail_authority_postgresql \
  --only tests-independent-pilot-archive_key_links --only v06-clarification-capacity
```

## 3. Cumulative acceptance

When applicable implementation, fixture adoption and focused verification
are complete, freeze one clean `milestone/v06` candidate and run the native
gate there with the approved paths to PostgreSQL and browser tooling.
Capture previously required independent reviewer receipts separately. Local
candidate integrity, successful focused execution, independent acceptance,
private integration and public-release authority remain separate.

```bash
python3 -I -B scripts/verify-native-candidate.py milestone/v06 "$(git rev-parse HEAD)" \
  --postgres-bin "$ORCHESTRIX_POSTGRES_BIN" --browser-tools "$ORCHESTRIX_BROWSER_TOOLS"
```

## Product batch 1 normal-terminal verification

Use the adopted clean candidate, .NET SDK 10.0.404, its supported .NET 10 servicing runtime, PostgreSQL 17 tools, OpenSSL, Python 3.12 or newer and staged browser tools. Point `ORCHESTRIX_NATIVE_STATE` to a canonical existing owner-only directory outside the checkout. The script records its revision and Git archive digest and invokes the existing prerequisite checker for staged Playwright and Chromium. It carries the historical adapter environment only for that child process.

```sh
export ORCHESTRIX_NATIVE_STATE=/absolute/private/native-evidence
bash scripts/platform/v06-product-batch1-native.sh "$(git rev-parse HEAD)" both
```

Use `gui`, `user` or `none` to select supervised launchd scope. Run the installed profile and hosted/container obligations on already-authorized non-Apple targets separately. The focused batch leaves the cumulative and performance gates for the exact integration candidate.
