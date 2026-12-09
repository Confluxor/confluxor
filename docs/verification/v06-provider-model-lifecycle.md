# V06.1 provider model lifecycle verification

The Worker and engineer CLI expose an independently granted read of exact POSIX provider
credential custody and a versioned discovery receipt. Qualified gateway routes can additionally
require an independently approved model qualification. The configured operator controls separate
catalogue and qualification files and SHA-256 pins. The implementation adds no storage migration,
provider dependency, default provider choice, live sign-in or spending.

## Focused offline verification

```sh
dotnet build -m:1 --disable-build-servers -p:NuGetAudit=false \
  tests/independent/provider-model-lifecycle/ProviderModelLifecycle.csproj
TMPDIR=/private/tmp dotnet tests/independent/provider-model-lifecycle/bin/Debug/net10.0/Orchestrix.Workflows.Tests.dll
```

The targeted build completed with exit 0 across eight projects and no errors. The fixture ran
28 checks through real loopback Kestrel, the actual engineer CLI command serialization, signed
gateway qualification, disposable POSIX envelope custody and the production gateway adapter with
a synthetic message handler. It covers separate consent, exact public version and receipt, absent
custody, redaction, the unchanged public selection response, deployment/source binding,
late catalogue withdrawal, independently expiring model qualification, renewal with the unchanged
signed gateway, metadata with no dispatch authority, and refusal inside the existing launch after
the synthetic transport is constructed. Native gateway SDK and TLS effects are outside this
fixture. The new checks used no account, personal credentials or paid inference.

The unchanged focused suites passed 19 model discovery checks, 26 credential reference checks
and 16 POSIX provider-epoch checks. All four runs exited 0, with no test failures or skips. The
fixture uses the Codex synthetic app-server only in the unchanged discovery suite. It leaves the
existing provider and model defaults unchanged. The build reported the existing Hosting package
and POSIX platform annotation warnings.

## Qualification boundaries

Versioned gateway discovery reads operator-approved metadata. The gateway inference contract
does not expose an upstream model discovery operation. Custody verification sees an exact
local credential envelope under the selected epoch and reports upstream validity as unknown.
Account login, API key issuance, IAM or OAuth administration, actual gateway/API acceptance,
installed service matrix and native end-to-end management and PostgreSQL qualification remain
separate. The active Worker profile can independently renew a model review with the same signed
route. Deploying an arbitrary unbound model still requires a separately authorized provider
route, recipient, funding, isolation and supporting evidence.

## Admin and engineer CLI parity

Admin exposes the independently granted local custody check and requests the versioned
discovery response directly when advertised by the Worker. The rendered component checks the
public page SHA-256. The exact installed model qualification is an explicit read under
provider inventory entitlement. The portal sends these requests only after operator action.
Registry, registration, qualification and catalogue controls retain their existing authority.

The dedicated Worker and engineer CLI loopback fixture passed nine checks. A current
independent qualification disclosed the exact model and redacted status. A changed
qualification during journaling suppressed the response. A fresh request returned the
unavailable status. The original provider model lifecycle fixture passed 28 checks.
Both ran with exit 0. Worker build passed across eight projects without errors.

The portal checks passed 81 targeted component cases across credential references, legacy
discovery and the new provider evidence flow. The full portal coverage command ran 827 tests
across 44 suites with zero failures or skips. The three affected evidence components reached
100% line and branch coverage. Type checking, lint and the production build passed.
The component tests use a synthetic sign-in scope and cover exact authority, receipt digests,
stale or unavailable qualification, and absence of a client request before a deliberate action.
Native browser and installed provider qualification remain separate.
