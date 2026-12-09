# ADR 0034 · Rebuildable outcomes and disclosure boundaries

Status: accepted; scoped T08 offline acceptance passed.

Reporting is optional, disabled by default, and cannot grant execution, spending or
publication authority. Rebuild projections from existing immutable scheduling,
clarification, execution and review receipts. A separate append-only evidence path
supplies only missing reviewed outcomes, classification, intake metadata and reviewed
links. It is not a second ledger. Never rewrite execution/accounting history to
correct a report. Corrections retain provenance and supersede the prior signal.

A distinct task's first admitted requester, revision, owner and mode remain historical
facts across retries, later assignee changes and mode switches. A completed job or
published PR is not an accepted outcome. Build acceptance binds the exact reviewed
candidate and report; other modes need explicit authorized owner/reviewer acceptance.
Missing historical classification, model regime, template, rubric or follow-up is
unknown. Intake snapshots cannot be improved retroactively from later ticket text.

Use versioned UTC half-open weeks. The pilot interpretation of eligibility for at
least one day is at least 24 accumulated eligible hours during that week, represented
in policy and report metadata. Activity must occur within an eligible interval.
Only explicitly classified humans qualify; service, synthetic and unknown subjects
are not silently counted as humans. Sum normalized input plus output once, including
unsuccessful attempts; cached/reasoning breakdowns are not added again. Incomplete
or incompatible metering and zero accepted tasks suppress comparable ratios.

Self reporting is the default. Team aggregates, named reviews, confirmations,
corrections and aggregate export are separate configured capabilities, checked with
current workspace and resource rights. Administrator title alone cannot confer named
review. Policy must define notice, intended audience, retention and export fields
before reporting is enabled. No raw ticket, code, prompt or credential enters the
analytics contract. IDs/reference codes must not become arbitrary descriptive text.

Aggregate queries use fixed weekly partitions and stable published releases, not
arbitrary overlapping filters or client-selected cutoffs. Minimum cell checks apply
to queries and the identical export release. The first release for each week is permanently frozen; later metric or policy
changes suppress access rather than publishing a second precise view of that week.
This conservative V1 rule prevents small-group before/after inference, including
changes to unrelated people that cannot justify revealing a single-person correction. No per-user ranking or
cross-workspace aggregate is exposed. Personal counts remain available without peer
data. Disclosure configuration is not a claim of formal differential privacy.

Coaching is deterministic, versioned and capped at five suggestions, including zero.
Evidence, denominator, competing explanation and follow-up accompany each action.
Defaults are five people per comparative cell, ten tasks for rate-based coaching and
three affected tasks for recurring issues. Correct owner decisions and infrastructure
retries never imply poor intake. Confirmed linked regressions with missing checks
recommend a reproducing test before other advice. Follow-up maturity defaults to
14 days and requires positive tracking evidence; missing tracking is not zero harm.

Versioned signal/outcome/projection/metric/rule/aggregate-sink interfaces remain
provider-neutral. The offline sink fixture is not a Jellyfish protocol or a live
connector. No external analytics transmission, model-generated coaching or employee
performance score is introduced. Live deployment and public release remain separate
gates after local acceptance.

Retention expires an entire optional logical evidence stream when its oldest record
expires, including later corrections. This conservative policy avoids retaining old
payloads indefinitely; execution and accounting source history is unaffected.

A successful outcome, metadata or redaction mutation authorizes a separate receipt
only for its originating actor with current reporting and resource rights. The
database handoff matches the committed row and seals the wire body through the
existing governance journal. A redaction marker records its originating actor.
Historical markers without actor provenance still suppress reporting. The
receipt for such a marker is unavailable. [V06 evidence](../verification/v06-report-mutation-receipts.md)
