# Engineering routing

Use the Engineering routing panel or `orchestrix platform routing`.
The Worker serves the enrolled stock profile at
`GET /api/v1/configuration/installation/routing/engineering`.
Reading requires `installation.routing.read` and `platform:routing:read`.
Declaration and activation additionally require `installation.routing.manage`
and `platform:routing:manage`. Provider registration and financial grants do
not supply routing authority.

The running view reports named role bindings, eligible signed models, the
stock ranking policy, enrolled funding classes, fallback policy, recipient
binding policy and the execution profile. It keeps selected and running
generations distinct. The resolver ranks independently eligible candidates
under the configured preference. Explicit named roles retain their own
candidate sets. The stock fallback mechanism binds one exact replacement to
an enrolled predecessor and requires the existing no-effect predecessor
check before admission. This route exposes that policy and any independently
enrolled paid fallback; it does not add an ordered cross-run fallback list.

The deployment owns all variants. A routing variant may change ranking
preferences and move between named agent roles within the exact approved run
grants. Default-role eligibility stays fixed. Provider registrations, signed
model and recipient evidence, credential mechanisms, funding bounds, fallback
predecessors and paid fallback authority, containment, and reviewed
observations stay fixed. Arbitrary routing, endpoint, credential and provider
authoring remain outside this contract.

Declare a variant with the exact inventory, ledger version, selected base,
target and operation UUID. Activate the exact declaration from the same
actor and include its receipt version. The canonical generation transaction
rechecks the selected baseline and role or ranking delta. It retains the
routing consent with the effect and refuses substituted or cross-purpose
declarations. Current installation authority and any configured coordinated
credential epoch are held during commit. Exact retries return the previous
receipt. The Worker loads the selected policy on restart. Reverse a selection
with fresh declaration and activation of an approved prior routing variant.

The stock resolver still checks the current actor, exact run, task revision,
limits and selected route. Existing work bound to a different catalog
revision receives no implicit reroute. Scheduling, fallback and resource
controls retain their effect-time checks.

Focused HTTP, CLI and resolver verification used synthetic signed catalogs.
It exercised isolated grants, stale and substituted consent, rejection of a
changed fallback predecessor, actual route and role changes after restart,
denial for the wrong requester and a verified reverse selection. Portal
component checks exercised exact activation and the distinction between
selected and running profiles. Native PostgreSQL execution and provider
traffic remain unverified for this contract.
