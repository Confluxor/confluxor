# Provider registration from signed deployment envelopes

Use Provider registrations in the Admin console or
`orchestrix platform provider-registration`. Both read
`GET /api/v1/platform/provider-registrations` with the active
`installation.providers.registration.read` grant and
`platform:providers:registration:read` scope. A change additionally requires
`installation.providers.registration.manage` and
`platform:providers:registration:manage`. Broader provider configuration,
discovery, credential and engineering APIs retain their existing authority.

The deployment operator enrolls signed qualification evidence and pins complete
stock catalogs through the existing engineering generation inventory. To offer
a provider-specific transition, both variants must retain the same settings,
execution containment, routing preferences, recipient and funding authorities
for every other provider. The Worker compares the exact non-target evidence
digests and grants. The focused operation selects an approved variant. It
accepts no model text, credential, endpoint, executable, recipient or file
path. Independent enrollment and credential custody are necessary for new
upstream endpoints and adapters.

| Transition | Effect after activation and Worker restart |
| --- | --- |
| Register | Add a signed, currently qualified registration named in the exact enrolled variant. |
| Disable | Remove the enabled selection from the running registry. Stock dispatch rejects its absence before adapter acquisition. |
| Re-enable | Restore the exact signed provider evidence from the enrolled deployment default or an earlier selection retained by the canonical ledger. |

An operator can declare a transition for the selected baseline, then activate
that exact declaration. General engineering activation cannot consume a
provider registration declaration. Use a unique operation UUID at each step. Both steps
require the expected canonical ledger version, inventory digest, exact base,
provider alias, action and target. Activation additionally takes the
declaration operation UUID and its stored version. Declaration commits consent
without changing the selection. Activation commits the startup selection.
Existing workers retain their registrations until restart. Independent
provider stop policy, workspace eligibility, bearer/credential controls and
funding limits still govern whether a run may dispatch.

The receipt contains the original operation UUID, actor, provider alias,
action, effect, generation version, target and revision, exact inventory and
baseline, and the declaration/source version for activation. The canonical
generation store seals each request with its durable effect in the same
transaction. A duplicate exact command returns its earlier receipt, and a reuse
with altered consent returns a conflict. Registration changes hold the current
installation activation and, for a configured credential epoch, the shared
rotation lease while committing. Acquire or provision credentials separately.

To reverse a selection, declare and activate the offered converse transition
against the current selected version. Keep both receipts and restart the
Worker when ready. The broader generation rollback command still selects a
complete approved historical catalog under its existing separate grants.
Registration management does not grant that broader operation. If a single
provider cannot change independently within the enrolled variants, the focused
control withholds the option. The owner supplies a separate approved variant
when needed. Startup still verifies every catalog in the enrolled inventory.
An expired signed envelope requires the existing operator-led qualification
renewal and an exact inventory update before that inventory can start.

Run the focused HTTP, CLI and restart fixture with
`dotnet run --project tests/independent/provider-registration/Registration.csproj`.
On macOS use `TMPDIR=/private/tmp` for canonical scratch paths. The fixture uses
two signed configurations with synthetic endpoints and checks real stock
registry contents. It invokes the coordinator only against a removed
registration, which it refuses before acquisition. The two disposable
PostgreSQL lineages in
`tests/independent/provider-registration/test_native.py` are authored and
enumerated. Native database execution remains pending.
