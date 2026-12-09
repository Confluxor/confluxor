# Provider model discovery

An installation operator can enroll an existing adapter's model catalogue using the startup setting `ORCHESTRIX_MANAGEMENT_MODEL_DISCOVERY`. Set it to a comma-separated list of registered provider identifiers. An unset value leaves discovery disabled. Startup rejects unknown or unsupported adapters. A disabled-provider stop control also denies discovery for that provider. Changes to this deployment setting take effect on Worker restart.

The installation grant `installation.providers.discover` and OAuth scope `platform:providers:discover` authorize an explicit metadata request. Both the grant `installation.providers.read` and scope `platform:providers:read` are separately required to disclose the response. The corresponding installation provider list exposes `discoveryEnabled`. Enrolling a catalogue leaves the adapter's execution eligibility, containment and funding rules under their existing controls.

Use `platform models PROVIDER` in the engineer CLI or send an authenticated, bodyless `POST /api/v1/platform/providers/{provider}/models`. The response identifies the registered provider, up to 64 public model identifiers and their model values, and whether the upstream catalogue has additional entries. It omits hidden models, descriptions, credentials, provider account information and provider cursors. The operation has a twelve-second cancellation budget and permits one active discovery per adapter. Automatic polling is refused. Ambiguous outcomes retain their original journal intent.

The Codex adapter opens its existing app-server protocol under the deployed service identity and requests one visible catalogue page. The local rehearsal adapter enumerates its single installed deterministic model. Other adapters need an explicitly supported metadata operation and deployment enrollment. The focused Worker fixture uses the real Codex adapter with the repository's synthetic app-server test executable, signed-in fixture principals, Kestrel and a synthetic journal. Native portal qualification requires the actual Worker, its durable database and approved identity configuration.

In Admin mode the provider list offers a discovery action after both grants and the adapter's enrollment have been verified. The portal clears the previous results when a request is rejected or superseded. Its registered native directory journey compares the stock offline model through both the CLI and the portal and checks that the execution-attempt count stays unchanged.

## Versioned discovery receipts

Use `platform models-receipt PROVIDER` or a bodyless
`POST /api/v1/platform/providers/{provider}/models/receipt` with the same independent
discovery and disclosure grants. Schema version 1 includes the public page, source, observation
time, optional source revision and expiry, exact legacy projection SHA-256 and deployment-bound receipt.
A `registered-adapter` receipt timestamps the Worker's observation. Its upstream expiry and revision
are null. Repeating an `approved-catalogue` observation for unchanged approved bytes gives the same
receipt. The legacy command and response remain available.

An operator can separately enroll an approved metadata snapshot for installed signed gateway routes.
Set `ORCHESTRIX_MANAGEMENT_MODEL_CATALOGUE_FILE` to the absolute trusted declaration path and
`ORCHESTRIX_MANAGEMENT_MODEL_CATALOGUE_SHA256` to its lowercase SHA-256. Also list the provider in
`ORCHESTRIX_MANAGEMENT_MODEL_DISCOVERY`. The schema requires `version: 1`, the deployment UUID,
a nonempty `revision` UUID, UTC `observedAtUtc` and `expiresAtUtc` no more than 31 days apart, and
`catalogues` entries containing `provider` and `models` arrays of `{ "id": "...", "model": "..." }`.
There may be up to 16 catalogues and 64 identifiers per provider. Each catalogue must name an actual
installed qualified gateway. The declaration discloses only approved public identifiers. It supplies
no upstream API access and has a separate lifetime from model qualification.

The Worker rechecks the approved snapshot during the response handoff. A missing or changed approved
file withdraws it from the running process once observed. Start the Worker with the new verified
file pin to accept a replacement. The deployed gateway inference contract supplies no upstream
discovery request. [Independent model qualification](provider-model-qualification.md)

When the Worker advertises versioned receipts, the Admin discover action requests that receipt
directly. The browser verifies the exact public page digest before showing the identifiers and
receipt. The button sends one discovery request and retains no prior results after a refusal.
The legacy Admin request remains compatible with installations that expose only the original
enrolled discovery capability.
