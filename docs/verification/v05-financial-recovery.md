# V05 worker settlement and crash evidence

The worker settlement entry point checks the job, worker, lease token and epoch before consulting previously committed settlement evidence. A matching worker can recover the acknowledgement of the identical committed event after completion or expiry. Sending fresh evidence through the worker entry point still requires a current lease and dispatch. A stale or unrelated worker receives no job in the returned result. The trusted reconciliation entry point remains available for attributable late evidence. Neither path invokes a provider.

The focused regression first failed at the wrong-worker replay assertion on the unchanged V04 source. The underlying problem was the order of checks in `SchedulingTransaction.Settle`. The previous order returned the acknowledged event and its job before examining the caller's lease. The corrected domain sequence preserves valid lost-acknowledgement recovery.

## Effect and accounting boundaries

| Interruption point | Durable state | Recovery and independent observation |
| --- | --- | --- |
| Process dies in the reservation transaction | The owned PostgreSQL session still has a transaction open. No committed claim exists. | A separate connection checks claims, state and provider balance, then two new processes compete for one job. |
| After dispatch commit, before request | Exact fenced dispatch exists. Its absence from the controlled receiver journal determines zero synthetic consumption only for this fixture. | Concurrent admission or an identical dispatch acknowledgement grants no second invocation. Cancellation and unknown evidence retain the hold until an explicit reconciliation. |
| After the synthetic charge, before response or settlement | The receiver appends every charge, including duplicates, and synchronizes its own journal. The scheduler has the original dispatch. | A restarted stock scheduled-execution entry point must deny the job before request resolution. The operator fixture submits the receiver's observed USD 12. |
| After settlement commit, before its acknowledgement | The settlement event identity, charge and release share one storage commit. | Two new clients redeliver the same event. Both recover its existing result. A changed amount and another lease are rejected. Restart the database and compare independent balance and event queries. |

Three independently binding contention cases exercise a USD 50 provider ceiling shared by workspaces, a USD 50 global prepaid ceiling shared by workspaces, and a member's USD 50 allowance under USD 100 funding limits. Each case uses two USD 30 admissions. Provider and workspace balances represent overlapping constraints on the same effect. A second charge would also appear in the independent receiver journal. Only synthetic internal units and grants are used.

## Scope and reproducibility

| Requirement / gap | Local evidence and remaining gate |
| --- | --- |
| R-T03-001 / G-T03-001; R-SEC-016 / G-SEC-016 | MemberCredits arithmetic covers enrolment, USD 10 top-up, USD 20 hold, USD 12 settlement, USD 8 release, USD 5 revocation and replay. |
| R-T03-002 / G-T03-002; R-SEC-008 / G-SEC-008 | The new domain scenario checks competing admissions, separate tenant balances and release before dispatch. The native fixture races independent processes and queries shared accounts directly. |
| R-SEC-009 / G-SEC-009; R-SEC-010 / G-SEC-010 | Domain coverage includes expiry after dispatch, unknown exposure, matching late replay, stale/foreign fences and conflicting evidence. Native interruption and restart require local PostgreSQL acceptance. |
| R-SEC-011 / G-SEC-011; R-SEC-014 / G-SEC-014 | The new fixture exercises separately binding prepaid and direct-monetary limits. Calendar windows and paid fallback have separate checks. |
| R-T03-003 / G-T03-003; R-T03-004 / G-T03-004 | Existing MemberCredits scenarios check price denial, unrated work, deduplicated ticket counts and scoped member reports. Live billing and external enforcement remain separately gated. |

Run `python3 -I -B scripts/verify-v02.py --only v05-financial-recovery --only sdk-MemberCredits --only portable-MilestoneB --only portable-MilestoneBDatabase --only portable-MilestoneBDispatch`. For native acceptance add `--only tests-independent-persistence-test_v05_crash_postgresql` with the installed PostgreSQL 17 tools in PATH. The native test creates only private fixture databases and synthetic principals. Process termination uses the exact child handle. A stop failure retains the fixture. The Python suite and class cleanup validate the order of effects before reporting success. Native receipts include `diagnostics/v05/crash-*/summary.json` and the registered verification summary.

The initial red regression exited 134 on the expected foreign-fence assertion. The corrected development tree built three projects with zero warnings and errors. Its new domain scenario, MemberCredits, 26 B domain cases, 3 offline database cases and 10 dispatch cases passed. Native sandbox setup exited 1 with zero native cases executed because Darwin IPC inspection was denied. The first inventory attempt failed on the unregistered new suite, then registration was added. A development run with concurrent test-source edits recorded unstable inputs. Exact revision receipts are required for acceptance.

This evidence covers the accounting and worker boundaries above. The native fixture simulates the initial provider effect using a local journal. It supplies no evidence of real provider billing, hosted issuer interoperability, management API resolution, candidate containment, exact publication or deployment security. Registration alone closes no release gate.

The focused registered run at `f0789c2b9131012672c79ff02e14042411c551fc` used clean, stable inputs. Receipt `diagnostics/v02/verification-i1os4ur4/summary.json` in the V05 crash candidate checkout records five passed suites with individual exit codes 0, zero failed suites and one unavailable native suite. The combined runner exited 1. The B cases contributed 26 domain, three offline database and ten dispatch checks. MemberCredits and the new multi-tenant recovery scenario each emitted their registered success marker. Development integrity against the V04 integration revision and Git whitespace validation both exited 0. This focused receipt precedes integration with the separate V04.1 scheduling implementation.

For resumable verification the native evaluator checks the original per-attempt log, its receipt hash and the ordered nine-boundary journal. A later resume cannot supply a journal from another suite or revision. Both are independently rechecked when reading a sealed native decision.
