# Delegated provider handoff verification

A workspace policy or membership change can commit after a standalone authority
read and before a queued provider callback starts. A multi-stage adapter also
has a window after an issuer mandate or credential response and before
submitting inference. The corrected Worker orders each start against current
scheduler authority and keeps the existing durable dispatch identity.

The handoff uses an exact job, lease, epoch and dispatch ID. PostgreSQL locks the
scheduler authority row before evaluating a current provider restriction, membership,
work source, governance inputs and held exposure. The database clock and elapsed
launch time govern expiry. The lease has a two-second application budget and a
three-second server idle bound. The lease is released after the synchronous
handoff. In-flight withdrawal requests cancellation and ambiguous effects keep
the original reservations. The enabled stock gateway applies this contract to
issuer authorization, OpenAI Responses and signed Bedrock transport, including
Bedrock credential operations.

| Offline command | Evidence |
| --- | --- |
| `dotnet build src/Orchestrix.Worker/Orchestrix.Worker.csproj -m:1 -v:minimal` | Exit 0. Six projects built, zero compiler errors or warnings. NuGet reported existing package-pruning and advisory-cache warnings. |
| `dotnet run --project tests/independent/provider-dispatch-handoff` | Exit 0, eight passed, zero failed or skipped. The synthetic cases cover permitted launch, membership withdrawal before factory acquisition, allowlist withdrawal before invocation and after adapter preparation, mutation ordering during launch, cancellation after transport starts, a stalled launch deadline, and refusal for a store with pure transitions alone. |

The independent fixture uses a controlled storage lease and a manually triggered
watcher. It does not certify physical PostgreSQL lock expiry, driver cancellation
or provider-side acceptance. Those checks, measured contention and other native
targets are pending. No live inference or external spending occurred.

Existing protected full Workflows checks need an exact synthetic store adaptation
to expose the new storage interface. The unapproved qualification proposal retains
their original assertions. Registration and fixture adoption await owner authority.
