# V09 and V09.1 defect-to-regression traceability

This ledger supplements the [requirements matrix](../audit/v1-requirements-matrix.csv)
and [cumulative verification inventory](../audit/v1-test-inventory.md#cumulative-v1-regression-baseline).
A path or historical receipt is not permanent coverage. The current inventory and
passing exact-input receipt must independently corroborate the result. V09 and
V09.1 were open at this ledger's checkpoint. The owner later closed all applicable
V09 local obligations at commit `3c3a4f367ce426e0d1c22ced21dfa5b4b3dee8f1`
(tree `7e79d2635660e585d4fc7320b49e9f2ada548b4e`). This defect ledger preserves
its earlier per-finding evidence and scope. V09.1–V09.3 remain separate open gates;
reconcile any new deployed defect under the applicable gate.

| Finding, cause and corrective lineage | Production contract and assertions | Runner, platform, evidence and remaining gap |
|---|---|---|
| Personal engineering was blocked by mandatory interactive native authentication and catalog/dispatch restrictions. ADR 0049 and `651e78e8`. | Transparent OS-account attribution, durable principal and revocable session custody. Ordinary Build uses the canonical pipeline. Foreign identity, forged local session, unauthorized origin, funding and privilege denials remain mandatory. | `v09-personal-account-boundary` (35), `v09-personal-portal-session` (2), `v09-native-listener-import` (20) and `v09-native-rehearsal-postgresql` (12). `python3 -I -B scripts/verify-v02.py --v09-required --only ID`. Apple Silicon plus applicable native TLS/PostgreSQL or Node. Original native evidence at `651e78e8`; later installed personal Build and portal provide separate evidence. Full automatic package-install through portal-and-Build composition and foreign OS account remain open. |
| Separate named profile paths, service labels and trust custody were missing. `651e78e8`. | Exact profile selection, private settings, role and TLS isolation, marker/label ownership and rejection of ambiguous, copied or foreign inputs. | `v09-named-profile-boundary` (10), same registered command, macOS ARM64. Installed named profile and PostgreSQL validation remain separate evidence. No future installed upgrade-to-isolated-profile regression yet. |
| Allowed personal runs could not obtain allowance or compute capacity. Startup composition omitted the records. `a68ff07e`. | Positive zero-dollar accounting and bounded provision, replay and restart; deny missing policy, unauthorized actor, conflict and over-limit scheduling. | `v09-personal-execution-provisioning` (16), same registered command, PostgreSQL 17 Docker fixture with VerifyFull. Historical `a901f1c9` native receipt and installed non-Git Build. Integrated CLI/portal admission through settlement is not a permanent installed regression yet. |
| Direct runs were omitted from portal activity and run reports because imported backlog membership was used as visibility. `a26386b4`. | Direct and imported run evidence, workspace and requester filtering, pagination and valid UTC interval, disabled integrations shown as unavailable. | `v09-workspace-run-projection` (8), V09-required selector, .NET 10. All eight passed at `d9cfee1c`. Separately, the production-backed Playwright HTTP test checks the installed direct run and denied foreign scope. Full automated graphical portal coverage remains open. |
| Member activity counted legacy settlement identifiers only. Canonical author attempts and verified Builds were omitted. `a901f1c9`. | Exact dispatch/execution lineage and protected successful review, legacy compatibility; deny missing, mismatched and failed review, incomplete evidence and foreign scope; deduplicate. | `v09-member-build-activity` (16), V09-required selector, .NET 10. All sixteen passed at `d9cfee1c`. Production-backed Playwright HTTP coverage checks protected review evidence and actual zero-dollar activity for the delivered run. The original eight visual observations retain their scope. |
| V04 telemetry export treated a contradictory OTLP acknowledgement as success and advanced the durable cursor. Fixed in V09 commit `0eed0ca9` and V09.1 commit `349b5dd8`. | A duplicate or malformed acknowledgement leaves the export unconfirmed and the cursor unchanged. Valid acknowledgement, explicit zero rejection and partial-rejection quarantine retain their established behavior. | `v04-telemetry-acknowledgement` (4) is mandatory. The sealed `64511983` Worker includes this correction and its exact exporter passed the native loopback TLS receiver checks. Independent stock runtime export with the final installed service and database remains required. The accepted `d9cfee1c` managed journey ran with telemetry export disabled. |
| OpenSSL could exit 0 without archive bytes. The caller trusted status only. `471e1e01`. | Require output bytes before publishing, reject empty artifact with exit 1, no digest or destination. Existing positive round trip and custody assertions remain. | `tests-independent-pilot-test_v09_archive_output` (1), `python3 -I -B scripts/verify-v02.py --only tests-independent-pilot-test_v09_archive_output`; POSIX executable scratch with Python 3.11+. Registered and passed on the approved V09 registration revision `d958150c`. |
| Managed startup did not provision global/provider compute. `a8190455`, commit-time identity fence `aa77c62b`. | Exact authorized bounded compute, scope and restart/replay; atomic conflict, withdrawal, denied USD and concurrent limits. | `v09-managed-execution-capacity` (12), V09-required selector, reference Mac, pinned PostgreSQL 17, VerifyFull and owned cleanup. Registered pass at `d958150c`; installed capacity at `18e65743`. |
| Scoped Keychain trust did not satisfy the installed CLI issuer transport. `18e65743`. | Explicit private CA scoped to issuer authority, genuine PKCE, platform trust by default; wrong issuer, hostname, anchor or time denied; redirects and client trust separation. | `v09-private-issuer-transport` (6) exercises the stock CLI issuer client against verified and denied disposable HTTPS peers, including a redirect trap and exact endpoint exchange. It makes no changes to system trust and neither reads nor reuses a Keycloak account. The genuine installed CLI/Safari receipts retain their distinct scope. |
| Managed fixture management TLS used a CA-signed leaf with no revocation data. Installed CLI synthesized 503 before HTTP. Fixture uses supported direct loopback Worker identity for CLI and restores the browser credential. No product code change. | Keep offline management revocation and verified hostname. Prove real HTTP 401 before using a bearer. Report transport separately from actual endpoint HTTP. | Guarded native CLI witness at `18e65743`; no new mandatory registration. Scrubbed TLS status, exact peer and trust cleanup remain required. Add a repeatable installed transport fixture and improve synthetic CLI 503 diagnostics. |
| Managed source sync stalled before GitHub fixture received the first GET with Network.framework and production PostgreSQL in one Worker. Explicit alternate backend selection pending installed verification. | Same pinned TLS peer and physical-write authority. Three bounded request writes advance the mapped checkpoint once. Missing or hybrid work-source configuration refuses selection. No fallback on failed verification. | `v09-managed-work-source-transport` (3), V09-required selector, ordinary Apple Silicon account, canonical private scratch, exact local SCM fixture and already cached PostgreSQL 17 VerifyFull. All three passed at `d9cfee1c` after resolving the macOS scratch path physically. The first invocation retained exit 134 from the symlink-rejecting credential loader. The installed dump contains the allowed decision, no import, no task or engineering effects. Installed requalification remains open. |
| Restored managed source verification mistook the checkpoint revision for an import counter. The source-free startup disabled the existing source and the next startup re-enabled it. | Source registration and mapping lineage are independent of checkpoint revision. Source-enabled restart preserves exact state. Disable and re-enable invalidates the checkpoint without importing, a stale compare-and-swap is refused, and a fresh or paginated import has independent durable evidence. | Additive `tests/independent/governance/V09ManagedSourceCheckpoint` (6), .NET 10. Both actual dumps were separately restored on PostgreSQL 17 VerifyFull. Production work-source composition with pinned TLS SCM reproduced the transition and imported one exact fixture issue. Installed API, client and execution qualification remain open. |
| V09.1 metered personal installation lacked paired monetary ceilings. `bbcfecf7`; native mandate wire limit binding `f3e7ee69`. | Approved paired USD ceilings, denial of partial and over-cap plans, atomic reservations, uncertain exposure, exact settlement and signed one-request/byte/token limits. | `v09.1-personal-metered-capacity` (7), registered on V09.1, Apple Silicon and PostgreSQL 17 VerifyFull. Broader Workflows suite passed six synthetic native financial cases at `f3e7ee69`. Exact-intent management grant and an independently enforced upstream instrument remain open. |
| Portal visual checks previously inferred success from process exit. Corrected owner procedure captures explicit observations. | Require actual portal run, details, verification, candidate state and accounting. Disabled integration is appropriately shown. | Historical owner receipt at `a901f1c9`. `frontend/portal/tests/installed-reporting.native.ts` runs against actual installed TLS and API, loads real portal HTML and uses existing OS-account proof to issue and revoke an ordinary session. It checks an outstanding exact completed Build, disabled features, foreign origin with the correct proof, foreign workspace and revoked-session denial. This is an HTTP test, and it supplies neither WebKit bridge rendering nor independent Installer observation. |
| Owner-native procedures failed on unsafe PostgreSQL scratch ancestry, display-name assumption, stale custody hashes/PID, and partial shutdown. Procedure corrections retained failed receipts and exact continuation. | Private owner scratch, actual workspace identity, current mapped executable/listener, exact marker and safe clean shutdown, no action before an explicit gate. | Existing native PostgreSQL and profile registrations cover product pieces. Package/continuation and failure-resumption procedure coverage is not permanent. Propose isolated fixture-only receipt mutation and recovery tests. |
| Build fixture source selection, stale apply and transcript issues. Unsupported files are rejected, stale writes refuse, uppercase EXIT is treated as a command. | Explicit supported paths, freeze source, refuse intervening edits, no duplicate effects. Reconcile valid command results separately from local input errors. | V08 local/remote installed suites and V09 manual delivery plus stale HTTP 409. The next CLI candidate recognizes the interactive exit keyword without case sensitivity. Final installed transcript evidence and a registered check remain open. Actual installed replay and stale-source journey remains to be registered. |
| macOS tar produced AppleDouble sidecars in the artifact restoration packet. Procedure selects portable artifact contents. A later review identified that the procedure omitted the candidate output directory. | Exact checksum, path and byte inventory for frozen sources and reviewed candidates. Reject missing review or diff, empty output inventory, duplicate or escaping paths, sidecars and links. | Additive `scripts/platform/v09-managed-artifact-custody-checks.py` (7), Python with system tar. Tests passed and a separate read-only copy of the previously accepted installed Build's exact source, candidate, review reference and diff survived a disposable archive round trip. Populated managed database and artifact restore passed separately. The exact installed native restart at the staged acknowledgement cut passed and was independently reconciled. |

## Closure work

- Build one immutable, repeatable installed witness that records exact package,
  Worker and role identity and executes personal CLI and logged-in Playwright
  journeys against actual endpoints. Exercise admission, scoped reporting,
  delivery replay, stale refusal and denial under ordinary privileges.
- Run managed source and both repository concurrency cases from a retained,
  isolated checkpoint. Include parallel authors, protected integration,
  zero-dollar settlement, real containment and privilege refusal. Compare
  effect, lease and artifact identities before and after cancellation and
  restart, then restore into a fresh target and reconcile exact state.
- Treat Installer interaction, foreign OS login and genuine external provider
  consent as explicit operator checkpoints where no safe automatic authority
  is available. Automate verification after those steps. Reuse accepted
  ordinary identity evidence only within matching behavioral scope.
- Derive V11 enforcement from the approved cumulative and explicit native
  inventories. Protect the results, exact reachability and tested inputs.
  Do not activate CI during V09.

## Installed acceptance reconciliation

| Ledger | Current disposition |
| --- | --- |
| L09-01 | Named installation, TLS DB, ordinary graphical owner and transparent CLI/portal accepted within their observed scope. Foreign OS-account witness open. |
| L09-02 | Partial. Personal direct journey and managed interactive identity and capacity retain acceptance. The installed managed CLI/API passed six exact direct/imported admissions, replay, stale workspace-profile and imported-revision denial, and queued/in-flight cancellation. Managed browser engineering is outside this CLI/API receipt. |
| L09-03 | Accepted deterministic non-Git Build, protected review, exact local delivery and identical replay. |
| L09-04 | Accepted dirty Git frozen provenance and stale apply refusal. |
| L09-05 | Passed on installed d9cfee1c within its scope. Managed CLI/API passed both independent subjects, genuine pinned TLS Git acquisition, actual same- and different-repository global/provider overlap, cross-profile and requester denial, and moved-base refusal with unchanged candidate evidence. |
| L09-06 | Passed on installed d9cfee1c within its scope. Protected integration passed with actual overlapping independent authors and review ordered after both settlements. The negative fixture failed protected checking and disclosed no candidate. The exact packaged executor scoped probe refused effective UID 0 and had no effective or permitted capabilities, no host or credential access, and no new privileges. |
| L09-07 | Closed for installed `d9cfee1c` with the accepted V08 bounded-pressure and scoped-cleanup predicates. Installed pre-dispatch and in-flight cancellation, held-to-settled reconciliation, populated database and both artifact restores, and the exact stopped/restarted Worker at the staged protected acknowledgement cut passed. Final payload lineage remains part of L09-08. |
| L09-08 | Cumulative local installed verification and regression coverage incomplete. |

### Sealed payload and browser distinctions

The sealed Apple Silicon payload source is
`645119830b48cb2f938fd18049b8de39015766b5`, tree
`c8245654bb8350e417b6ae8199353bd251a4a2b3`. Later V09 verification and
documentation changes leave the production payload unchanged. The sealed
CLI and runtime passed independent inventory and manifest verification.
The portal compressed transfer is 145,133 bytes against the original
150,000-byte limit. The exact packaged Worker assembly passed six OTLP
acknowledgement checks with a private TLS receiver. Native export from the
final installed Worker still requires qualification.

Historical `browser-PortalBrowserChecks` and
`browser-ReportingPortalBrowserChecks` corroborated 23 and 14 passing
assertions respectively on the pinned Linux ARM64 Chromium runtime with
network disabled. The earlier macOS sandbox failures remain preserved.
These selectors use synthetic transport by design. They do not qualify
the installed managed portal. Its separate registered Playwright journey
requires a fresh disposable public S256 client on the exact test origin,
current scoped source and membership, and native browser access.

The original foreign-account witness preparer failed while printing its
command. Unquoted nesting expanded an absent positional parameter under
Bash nounset after creating the capsule. The corrected renderer is covered by
`v09-foreign-witness-command-rendering` on stock macOS Bash and zsh. The
prepared capsule passed checksum readback and correctly denied same-account
execution. The distinct Standard account witness remains outstanding.

### Native follow-up evidence

The archive restore and scheduling structure each passed once with exit 0 at
`1c3eb1fed5d82a2d2dfb76a7ce6607287e24ccf9`, tree
`a11d0c07b4d9a2708fadbadc65bdecb263e7aea8`. Both isolated PostgreSQL instances
stopped, their scratch directories were removed, and IPC allocation remained
13 before and after. The independently reconciled native receipt
`verification-upy6nrgb/summary.json` has SHA-256
`62da7f25e5f08c8f0933497906d3323f7d53260b3b0764e03ed44a847777d1c1`.
Together with the prior targeted pass receipts, all eight failures in the
original 65-selector batch now have scoped passing follow-ups. Final installed,
hybrid source transport and external obligations keep their separate acceptance status.

The exact approved hybrid fixture bridge was recovered from the retained
protected C42 input and its recorded SHA-256 was corroborated. The native receipt
driver previously forwarded the legacy environment names only, so the renamed
transport fixture could not load the reviewed bridge. The driver now forwards
both supported spellings after validating the original pin, and rejects conflicting
inputs, writable bridges and changed bytes. `v09-hybrid-bridge-receipt` exercises
these three checks.

The first native hybrid run then reached both protected bodies and completed
PostgreSQL setup and teardown. Both bodies timed out waiting for the first
HTTPS connection. Independent reproduction found that each child aborted on
the rotation lock before TLS when the stock Terminal passed the `/var` alias
in `TMPDIR`. The production no-follow custody policy correctly refused the
alias. The Python listener had hidden the earlier child error behind its
accept timeout. The two native verification entry points now supply the
physical spelling of the same scratch directory for this selector. Neither
the security policy nor the protected wire assertions changed.
`v09-hybrid-native-scratch` covers alias resolution and invalid-path denial.

A controlled replay with the exact native-built driver and reviewed bridge,
using an owned disposable PostgreSQL 17 container, passed both original
protected test bodies. The six legacy/portable cases completed, with eight
observed connections negotiating TLS 1.3 and X25519MLKEM768 in the separate
transport-observed replay. The container was removed. The failed native
receipt `verification-jiliery9/summary.json` is preserved. Native hybrid
qualification remains open for the consolidated installed session.

### Reference-Mac cumulative failure reconciliation

The exact `d57e926f` reference run completed 65 registered selectors.
It passed 57 and retained eight failures. The receipt recorded stable inputs.
The two stock TLS selectors and the guardrail-commit-custody selector passed
natively. Preserve those receipts without repeating the batch.

| Failing selector or case | Cause and disposition |
| --- | --- |
| V06 clarification-credit attribution | The failing body is the inherited source-proposal observer. A run projection returned HTTP 409 during an asynchronous state transition. Approval is required for the bounded bodyless-conflict test predicate. The clarification-credit assertions did not fail. |
| V06 effect attribution | The atomic resolved receipt now records reconciliation stage 7. The protected test expected a null stage and would conflate the resulting resolved and replayed receipts. The proposed fixture distinguishes both outcomes and preserves exact attribution and multiplicity. |
| V06 encrypted archive | The current archive fixture requested renamed source paths from an older pinned tree. Historical path, project and assembly references now use the original identities. The approved protected projection now requires the later remote-draft evidence field to be empty while preserving all legacy digest and field checks. The exact native encrypted round trip passed. |
| V04.1 scheduling structure | The reference project predates the Confluxor rename. The benchmark now builds its historical project names from the pinned archive. The classifier recognizes the exact bounded remote-review existence query and retains the scoped SQL, row-lock and mutation assertions. The native 100-history structural check passed. |
| V06 installed trust | The fixture used the obsolete ingress header namespace. The corrected fixture sends the production header and keeps all response, revocation, audit and counter expectations. The exact Worker header predicate passed the focused legacy/current controls. |
| V08 local directory delivery | Product review now reports exact guarded delivery completion. The fixture compares the full response before and after a real delivery, including the changing completion field. The proposed assertion verifies the false-to-true transition and keeps exact equality for every other field. |
| V08 browser admission AT04 | Installing Playwright alone did not supply the selected checkout's locked TypeScript and Vite. The original build failed before launching the Worker. Restored locked dependencies build successfully. The registered prerequisite regression requires the correct local tools and fails closed if they are missing or replaced. |
| V08 execution boundary AT10 | The expected Build returned 422. The persisted receipt withheld the scheduling reason and confirmed disposable state removal. The exact protected check passed in isolation on the product Docker backend. A focused native reproduction needs scoped durable-state observation before teardown. No authorization or containment predicate changed. |

### Source replacement diagnostic custody

The first source-package replacement stopped before installation confirmation.
The original reproduction still mapped its exact assembly and held both
original log descriptors. The earlier procedure treated every IP descriptor
as a possible live service. The remaining descriptors consisted of closed
loopback TCP connections and loopback UDP to port 42. The updated procedure
discovers the process through its recorded assembly and log identities,
checks open sockets and accounts for a disappeared or reused historical
PID. An unexpected connection, a changed witness, or a surviving exact
process after bounded graceful shutdown prevents package replacement. The
diagnostic's separate SCM listener is outside the termination operation.

`python3 -I -B scripts/platform/v09-diagnostic-custody-checks.py` exercises
current-PID discovery, absent and unrelated processes, ambiguous identity,
the observed closed loopback descriptor forms and rejection of active or
foreign endpoints. It also checks the no-signal paths and bounded TERM.
The nine cases include a native exit witness for a disposable child and await exact
registration approval. The guarded read-only native preflight separately
verifies actual process, LaunchAgent, PostgreSQL and installed payload
custody. Historical receipts and sealed packages retain their original bytes.

The V3 owner run then delivered TERM to the original diagnostic. The
post-exit open-file verification returned an inconclusive result and stopped
before touching the installed product. The original process and its
separate SCM listener were later verified absent. Its PostgreSQL container
had already been removed. Since these resources were private to a
standalone reproduction, the replacement no longer depends on their
cleanup. The shortened continuation keeps all product package, profile,
service, source and accounting checks. Retain the isolated diagnostic helper
and its tests as scoped procedure evidence. The proposed diagnostic
selector is unnecessary as a standalone mandatory gate for this
replacement. Historical scratch and receipts stay retained.

### Managed restore launcher compatibility

The next owner run completed both package installations and restored the
three installed Workers. The child journey restored the exact backup over
VerifyFull and verified its original lineage. Apple Bash 3.2.57 then
rejected an empty `opts[@]` expansion under nounset in the baseline phase,
before running the disposable Worker. The separate child container was
stopped and removed. Installation and service restoration remain accepted.

The standalone continuation sources `scripts/platform/v09-managed-processes.sh`.
The Worker argument builder uses function-scoped positional parameters
so it preserves exact quoting with zero or many optional arguments.
Failure cleanup checks the owned container label and records a conclusive
Docker listing after removal. It retains the disposable database if
Worker shutdown or the failure backup cannot be confirmed.

`python3 -I -B scripts/platform/v09-managed-processes-checks.py` passed
ten cases under the actual system Bash. The tests use real loopback HTTPS
for the control Worker and exercise the shared launcher, early exit,
cleanup and ownership refusals. A disposable Docker smoke confirmed
the normal stop and remove path. An installed-Worker baseline check
stopped at the sandbox's macOS Keychain lookup restriction, before
creating PostgreSQL. The native graphical continuation supplies the
installed startup evidence. The control fixtures do not replace it.

### Managed source checkpoint failure and procedure readiness

The installed replacement remains accepted. The restored engineering run
stopped in the capture phase before the first profile update or SCM sync.
The original retained database and the latest failure backup have the same
enabled registration, binding, mapping revision, mapping, and history.
The source checkpoint advances from revision 1 through disabled revision 2
to enabled revision 3. Both persisted snapshots have cycle 0, no tasks, no
sync cursor or freshness evidence, two unchanged revision-1 profiles, and
zero intents, baselines, jobs, reservations or settlements.

The procedure restored the database correctly, then launched a Worker with
workspaces enabled and without the retained work-source registration. The
production host reconciles source omission by disabling existing sources,
and configures the source on the next source-enabled startup. The capture
assertion equated the numeric checkpoint revision with successful
synchronization. Earlier shell controls exercised process startup and
cleanup, and the prior database check ran before either Worker started.
Neither exercised the state transition across the two startup modes.

An independent PostgreSQL 17 `VerifyFull` restore compared both retained
snapshots under the production role grants. The production source adapter
and persistence also reproduced omission and re-enable, refused a foreign
principal before SCM access, imported one exact issue from the pinned TLS
fixture, and preserved its checkpoint and task on reinitialization with
the same registration without another request. This supplies durable-source
prequalification. The installed capture, execution and reporting gates
remain unchanged.

Keep the exact source registration configured from the first restored
startup. Prepare private pinned configuration before that startup and
validate current membership and API state before effects. Persist the
requested operation identities before sending changes. Reconcile each
profile, source mapping and exact imported task, intent, source baseline,
job, and settlement individually before continuation. For source sync use
the exact registration identity, checkpoint status, cycle, fresh task and
invocation evidence together. Keep dispatch fenced until source custody,
authorized allowance and compute plan are verified. The released
procedure is suspended pending full runtime and independent review under
the [owner-native readiness gate](../operating-rules.md#owner-native-procedure-readiness).

The old recovery packet archived frozen source blobs while omitting the
separate candidate output directory. Restore must include candidate
metadata, review and diff bytes, as well as exact database and accounting
lineage. The old packet also lacked durable overlap proof, different
repository concurrency, parallel authors, executor containment,
privilege refusal, cancellation and interruption. Those gates remain open.

A separate disposable restored-state run verified the current two profile
revisions and their exact replay through the production store, then
captured three distinct source baselines using genuine pinned HTTPS Git.
The real two-worker production pump and owned Docker verifier completed
all three reviewed candidates. Actual shared global and provider holds
overlapped for two same-repository jobs. Three settlements were confirmed,
all reservations released, output token consumption was positive and
financial consumption was zero. The PostgreSQL 17 terminal backup restored
under production grants and an independent `VerifyFull` reader matched 12
table fingerprints. The first combined restore correctly rejected
AppleDouble records from system tar. Re-archiving the retained source
and reviewed output roots with `COPYFILE_DISABLE=1` then restored all 23
exact regular-file fingerprints without rerunning the Builds. These
observations qualify the production-composition preflight. The installed
client and Worker, additional concurrency and interruption scenarios still
require their matching evidence.

The independent cancellation control used separate direct intents derived
from the restored checkpoint. A queued job and a job held before dispatch
both denied foreign workspace and requester cancellation. Owner cancellation
and exact replay converged to the same terminal versions. The interrupted
continuation then refused its stale lease. The initial reviewer assertion
compared in-memory record identity across database deserializations and
reported failure after those operations. The retained terminal dump was
restored to a fresh PostgreSQL instance, and an independent `VerifyFull`
read verified canonical job values before and after production reconciliation
and a scheduler poll. Both jobs remained cancelled with no dispatch or
settlement, all five holds were released, and the cancelled jobs had no
protected candidate. Installed cancellation and post-dispatch interruption
remain open.

The separate different-repository control used the latest retained v3
checkpoint and two genuine, distinct loopback SCM TLS peers. Production
denied cross-repository profile selection and source substitution. The
two exact authorized jobs had overlapping attempts and bounded held
capacity on both global and provider accounts, separate protected reviews,
positive token use, zero financial consumption and no residual holds.
The runtime and separate terminal archive checks passed.

A third disposable control used the version-2 Build policy and a pinned
two-file Git fixture. The production two-worker pump ran separate author
and coauthor dispatches with independently measured overlap. Review
started after both author settlements, and protected Docker checks
validated both integrated changes. The verifier ran with a non-root UID,
no Docker socket, no active non-loopback interface and no access to
seeded management credential variables or the host fixture canary.
The initial check incorrectly treated a regular sysfs entry as a network
interface and correctly blocked candidate release. The corrected check
reuses the existing V08 directory predicate and passed in a fresh
disposable run. The scope remains production-composition preflight.
Installed clients, installed containment and native interruption
after dispatch require separate evidence.


### Installed managed engineering on the corrected payload

The independently verified graphical startup receipt and installed Worker
mapped image, listener, TLS and credential boundaries agreed at payload
`d9cfee1c948de642fd6c908c98eb0a3fde5981ed`. The previous outcome remains
durable after the first autonomous verifier failed because sandboxed macOS
denied invoking `/bin/ps`. The exact mapped image inode, same-account UID,
disposable process directory and exclusive local listener independently
established process custody. The installed CLI obtained HTTP 401 on a
transport witness before genuine PKCE managed identities were used.

Production synchronized the original v3 source to the expected exact
import, advanced the four policy slots, and froze six independent source
baselines. Four execution groups completed on the same Worker. Real
overlapping global and provider reservations were observed for the two
same-repository and the two different-repository jobs. Database launch and
settlement times establish that both authors overlapped and protected
review followed both terminal author receipts. An imported Build completed
protected verification through the same pipeline. The seeded incorrect
integration separately failed the protected predicate and yielded no
candidate or SCM write.

The installed CLI returned the same run for exact replay and refused
another principal's scope, a stale profile and a stale imported revision.
An altered request using the same operation produced a conflict. A moved
remote base temporarily withheld the existing review, and restoring the
fixture descriptor made the identical candidate visible. No authorized
source or candidate bytes were overwritten. The initial stale-profile
test expected HTTP 409. The production profile authority returned HTTP 404
before reserve work. Targeted verification corroborated the HTTP 404
zero-effect disposition and independently observed the real HTTP 409 for
changed-payload replay.

The installed Worker refused a foreign cancellation and preserved exact
pre-dispatch cancellation on replay. In the separate post-dispatch case,
the native hosted pipeline entered reconciliation with actual holds and
later settled its two authoritative late receipts once. It disclosed no
candidate from that cancelled parent. The installed CLI refused stale
resolution and the API refused foreign discovery. The backup of the
populated managed cuts included both source and reviewed output roots and
was successfully restored under independent PostgreSQL VerifyFull roles.
The reconciled cut has eight intents and baselines, thirteen jobs, eleven
confirmed settlements, no outstanding holds and zero monetary or usage
credit effects. All twelve table fingerprints and 48 artifact files matched.
An additional verified negative Build was recorded separately after that cut.

The accepted primary remained running. A separate disposable installed
`d9cfee1c948de642fd6c908c98eb0a3fde5981ed` Worker was stopped at the
staged, unacknowledged protected review cut and replaced by a new owned
child using the same configuration, binary, verified TLS and database.
The stop exited zero and the independent row fence rolled back while the
original cut remained durable. The protected review moved from pending to
verified for the exact original dispatch and candidate. The installed
requester read returned HTTP 200 and the foreign requester returned 404.
The native coordinator and the supplemental read-only VerifyFull check
both exited zero. There is still one job, one attempt, one execution, one
settlement and five released reservations. Execution and accounting match
the pre-stop records. No SCM writes, monetary charges or credit
consumption occurred. The staged cut SHA-256 is
`768c4608bc100b44e9bfac7e382cd792da669d00443ac758f74cde1464611bdd`.

AT11's previously accepted source-reserve and scoped scratch-cleanup
checks remain applicable at their original revision. The source custody
and scratch implementations, local runtime history implementation, and
managed capacity-guard and scratch startup predicates were reconciled.
The V09 payload updates include the separate exporter acknowledgement
parser. The new exporter requires its own isolated receiver qualification.
The exact cumulative suite, final artifact qualification and V09.1
provider qualification remain open.

### Final-candidate presentation and CLI fixes

V09-UX-01 through V09-UX-03 split activity into labeled outcome, attempt
and rate tables with readable column widths, and show the named execution
mode. The existing API, authorization, numeric values and UTC range are
unchanged. V09-UX-04 reads the same exact protected receipt codec as
guarded delivery. Single-file and manifest completion are correlated to
the frozen workspace, run, source, candidate and report. The read-only
view creates no write locks or receipts. An unreadable or contradictory
marker supplies no confirmation. The portal keeps protected review
evidence visible after delivery and removes the apply instruction.

The interactive CLI accepts case-insensitive `exit` and supplies fixed
transport guidance on caught client errors while preserving the machine
status contract. The read-only candidate projection and presentation
have additive local tests. The exact installed package and browser
carry-forward still need qualification. The protected overview route
inventory has a separately reproduced discrepancy because it predates
the authenticated engineering-feature read. Preserve its failure and
obtain approval for the exact fixture adjustment before final qualification.

### Imported Build protected review in the portal

The imported run page previously offered the historical candidate and
publication flow, while the exact read-only intent candidate was rendered
only for a direct run. A current imported Build now shares that exact
review panel for the recorded, active requester. The exact run response
binds operation, repository and source digest. PostgreSQL verifies the
current project, profile and assignment and the exact completed dispatch
and protected acknowledgement before exposing the binding. The same
authority is rechecked at disclosure. Stale, unrelated, incomplete and
failed records cannot supply the binding. Existing source
membership and freshness gates, protected candidate endpoint authorization,
and historical draft-publication controls remain in force.

In the installed evidence replay, the retained imported source checkpoint
had already expired. Both read APIs correctly returned HTTP 404. The
historical endpoints requiring publication or review scope returned 401.
That negative is retained. An actual managed browser acceptance run needs
a currently authorized refreshed disposable source and the exact project
and reviewed run. Preserve the historical successful Build and never
redispatch it for a browser read. Additive C# projector and portal tests
prove the exact scope and the fail-closed behavior before packaging.

### Final native cutover and strict listener certificate

The official native hybrid selector passed both assertions at
`8a5d444940eb5e1519fbf0c4ff8f07147a1ed568`. The sealed CLI and Worker
packages built at `645119830b48cb2f938fd18049b8de39015766b5` were installed
and byte-verified. Both personal Workers resumed. The installed CLI
refusals, executor privilege refusal and personal reporting passed all
seven checks across three selectors (exit 0).

The managed Worker bound port 58441 with the expected loopback SAN and
approved fixture CA. Its staged leaf lacked the Authority Key Identifier
extension. The original non-strict certificate check accepted that
leaf, but the readiness client failed with OpenSSL verification code 85.
A same-key reissue under the same CA passed strict server-purpose and
IP-address verification and a real loopback HTTPS handshake. The
original leaf and wrong-address requests were rejected. The additive
`v09-strict-listener-certificate` selector reproduces the fixture defect
and requires those three outcomes.

Read-only PostgreSQL VerifyFull queries matched all six pre-cutover
accounting snapshots. The three completed disposable Workers remained
stopped. The managed-only continuation fences the exact listener and
rechecks the accounting before and after graceful replacement. Native
private-key attachment and the strict readiness receipt remain pending.

The managed-only native recovery exited 0. The original Worker exit
was observed by the kernel, and the exact stock replacement answered
readiness using strict HTTPS and the pinned reissued leaf. Independent
readback verified all stock manifest bytes, the same two personal
Worker PIDs, absence of the three disposable listeners, and exact
pre-cutover versus post-recovery accounting on all six PostgreSQL
VerifyFull scopes. This closes the final installation cutover lifecycle
obligation. No repeat of installation or native hybrid is required.

The separately executed exporter check used the exact installed Worker
assembly, an isolated PostgreSQL 17 database with 40 packaged migrations,
a real production workspace event, and an independent HTTPS receiver.
The initial HTTP/1.0 receiver hit Network.framework socket teardown on
replay after a malformed acknowledgement. The HTTP/1.1 fixture kept the
connection alive and passed all nine checks, including three identical
wire payloads, one acknowledged durable cursor advance, and a distinct
quarantined destination which stayed unacknowledged after reconnect.
The stock management host composition with its own isolated native
listener remains a separate installed acceptance predicate.


### Managed browser acceptance follow-up

The installed managed browser passed protected direct and imported candidate
readback and genuine foreign-subject denial. The provisional admission case
stopped before authentication at the Projects deep link. The server shell
allowlist omitted Projects even though the navigation and client route exposed
it. The correction adds only that engineering page to the exact HTTPS shell
allowlist. Workspace membership, project authority and admission remain checked
by the existing APIs. The additive console route regression exercises both
engineering namespaces, unrelated paths and mismatched HTTPS authority.

Both dashboard cases timed out before their results could be credited. Their
keyboard helper can press Enter while local identity detection still disables
Sign in. Wait for the actual control to be enabled before pressing Enter. The
existing keyboard navigation, API correlation, strict TLS and authorization
assertions remain unchanged. Native acceptance of the three affected cases
remains necessary. The two individual browser passes retain their original
installed scope.

After the route correction, both managed dashboard cases passed on the
expanded sealed Worker. The provisional case authenticated and opened the
Projects page, then stalled before sending an admission request. Native
WebKit reproduced the stall with the original locator and data read from
the actual authenticated Worker. The wrapping select label included the
loaded option text in Playwright's label lookup, so the exact Project
label could not be resolved. Give the selector a stable accessible name
matching its visible label. The native WebKit diagnostic passed through
confirmation and its isolated synthetic receipt after this change. The
registered browser case still requires real provisionally accepted
direct and imported intents from the installed management API.

### Historical activity after remote grant expiry

A native installed CLI request and an independently verified HTTPS API
request returned the same activity projection but reported zero completed
Builds for two durable reviewed runs after the remote source grant expired.
Historical activity selected the effect-time source credential check.
The historical lookup still checks the pinned policy, recorded requester
and repository, matching dispatch, exact protected receipt, required
checks and current disclosure authority. It does not require a current
SCM credential to count a previously verified result. Acquisition,
execution and delivery retain their current-source checks.

### Delayed reporting and mandatory clarification

The installed reference runtime held the scheduler write fence while a
report request waited to prune its reporting table. An authorized Analyze
request then timed out behind maintenance on the reporting table. Acquire
the reporting-table write-intent lock before the scheduler fence in the
prune path. The transaction still prunes complete expired chains and
advances the scheduling version only when rows change.

The additive `v09-delayed-reporting-admission` check uses PostgreSQL 17
VerifyFull and the production management listener. It observes the report
waiting in PostgreSQL, admits an authorized run, answers its required
clarification and observes terminal success while the report still waits.
It requires the stale report to return an empty conflict and a fresh read
to succeed, and retains foreign-workspace denial. Run it on the native
Apple Silicon reference host with
`python3 -I -B scripts/verify-v02.py --cumulative --only v09-delayed-reporting-admission`.
The gate requires one passing case. Missing database or native prerequisites
leave the gate outstanding.
