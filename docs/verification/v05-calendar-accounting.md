# V05 calendar accounting

R-SEC-011 / G-SEC-011 covers funding type, reset windows and cross-scope ceilings. Before the first dispatch intent, Core checks that the exact lease epoch holds the applicable capacity windows active at the transaction clock. A window ending at midnight excludes midnight. A newly active overlapping limit also requires a reservation. If either condition changes while the job is leased, Core releases the undispatched epoch's holds together, fences the token and makes the job eligible for fresh admission within its existing claim limit. A missing replacement period denies that admission. Previously recorded dispatch identities retain their replay and reconciliation semantics.

Settlement uses the originally reserved account IDs. Expiry of an already dispatched lease retains unresolved spend in the original windows and the shared accounts. When attributable terminal evidence arrives, the full actual accrues there, including any overrun. A new calendar period gets its own explicitly configured capacity and remains subject to global and provider balances. The implementation uses the existing transaction clock, reservation identities and domain state. It adds no migrations or provider dependencies.

The registered MemberCredits executable runs a synthetic metered USD workload at the final microsecond of 29 February 2028 and at midnight on 1 March. It checks rollover for a held lease, a missing replacement month, late unknown spend, restart, settlement replay, conflicting evidence and an overlapping provider window. The independent expected balances after a late USD 48 charge against a USD 20 reservation are USD 48 consumed in each old calendar account, zero consumed in the new day and month, and USD 2 remaining at the shared provider ceiling of USD 50. All monetary effects in this test are internal ledger transitions.

Run the focused regression from the repository root:

```sh
python3 -I -B scripts/verify-v02.py --only sdk-MemberCredits --only portable-MilestoneB --only portable-MilestoneBDispatch
```

The initial new test failed at the midnight dispatch assertion on base `95fd5297e183c0a47dc432ed2ef592c599516dda`. The verification process exited 1 and the failed executable exited 134. The retained isolated checkout has `diagnostics/v02/verification-u92cbg28/summary.json`. After correction all three suites passed at `diagnostics/v02/verification-35mbawtq/summary.json` with 26 scheduler cases, 10 dispatch cases and one MemberCredits executable. Native PostgreSQL, external provider enforcement and production reset evidence remain separate qualifications. See the [atomic scheduling contract](../adr/0021-atomic-accounting-and-durable-scheduling.md).
