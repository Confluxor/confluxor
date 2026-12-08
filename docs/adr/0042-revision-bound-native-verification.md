# ADR 0042 · Revision-bound native verification

A failure in one of 61 mandatory suites previously forced all 61 to run again. The previous summary lacked independent per-suite provenance. The native reference verifier now witnesses an attempt before launch and binds the completed suite receipt to private checkout-local metadata. A separate evaluation reconstructs the mandatory inventory from the candidate and rechecks its inputs and assertion evidence. File hashes stored alongside the files they describe would allow a rewritten summary to authenticate itself.

Acceptance uses exact revisions. Reusing a receipt on a different revision would require an independently verified dependency model. The current implementation invalidates all prior revisions, including documentation-only changes. Both ordered performance comparisons still belong to a single registered workload. A failure is retained and prevents automatic same-revision retesting. The host and account that own the verifier state are within the trust boundary. Independent release governance remains a separate requirement. No provider, funding or production execution contract changes. [Native procedure](../verification/native-closure.md)

The V06 registration proposal applies the same shared assertion
corroboration to a bounded unittest receipt in ordinary and witnessed
verification. Each focused registration specifies an exact count and
requires agreement among discovery, unittest's run counter and entered
bodies. The prepaid observer registers two disposable PostgreSQL class
lifecycles, each subject to the existing revision and cleanup checks.
These changes await owner adoption. [Proposal and evidence](../verification/v06-implementation-closure.md#replacement-registration-proposal)

Owner adoption was authorised on 2026-12-08 against
`35081cf6237e4dce4f1c798ebc80fda50b5d62e1`. The exact replacement patch identities and
scope are recorded in the
[fixture transition ledger](../verification/v06-migration-test-transition.md#owner-approved-replacement-registration-adoption).
Native verification remains a separate acceptance step.
