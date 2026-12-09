# V06 direct self-identity disclosure

The private Worker implements this slice of R-GOV-001, R-GOV-002 and
R-GOV-005. Full dispositions retain their existing independent gates.
[Runtime enforcement map](../audit/v06-enforcement-map.md)

| Direct request | Required bearer | Response |
| --- | --- | --- |
| `GET /api/v1/identity` | Linked user with `identity:read` | Caller principal UUID and numeric user kind |
| `GET /api/v1/service-identity` | Linked service with `service:identify` | Caller principal UUID and numeric service kind |

`ManagementHost.MapIdentity` passes the trusted connection's crypto evidence
and request bearer to the corresponding scope and kind check.
`SelfIdentityDisclosure` serializes the existing `principalId` and `kind` JSON
fields. It repeats authorization after awaited journal writes and before the
shared bounded HTTP handoff advances the response pipe. Authorization applies
issuer signature and audience policy, expiry, link and current withdrawal
policy and the configured process epoch. The handoff has a 750 millisecond
deadline and aborts the transport when the recipient check or write fails.

The stock Worker uses the existing `IGovernanceDecisionJournal` if a scheduler
store or explicit governance deployment ID is configured. The RouteScope v1
policy seal covers the identity policy version, method, registered route,
required scope and kind. Three records share one request ID and bind the
verified actor and recipient to the exact response SHA-256. The sequence is an
allowed intent, an unconfirmed receipt and the observed local response result.
The two pre-write records must be acknowledged. An uncertain response or
missing outcome acknowledgment retains pending evidence. A resolved result
records completion of the local Kestrel write. Remote client consumption
remains unknown. A denial records the verified actor where available. The
journal contains no bearer, external issuer subject or token material.

CORE's standalone identity profile uses neither an atomic scheduler store nor
an explicit governance deployment ID. Its response is the requesting
principal's self projection under the same current bearer, transport and scope
checks. This profile has no durable self-identity receipts. Its database,
workspace and engineering capabilities remain disabled by their applicable
composition rules. The instance queue's separate deployment grant does not
satisfy either identity route. [Standalone configuration](../implementation/milestone-core.md#direct-management-api)

## Focused verification

On macOS ARM64, the additive loopback program exercises the real HTTP route
registrations with a synthetic issuer, transport evidence and journal. It
checks the unchanged exact JSON, distinct grant and kind denials, journal
availability, expiry and withdrawal while a receipt is outstanding, and
withdrawal before Kestrel receives a body byte. A raw loopback socket observes
the response-start case. It also exercises failure to record a local outcome
and compatibility with the standalone profile. No real credential, spending
or inference is involved.

```sh
dotnet build tests/independent/self-identity-disclosure/SelfIdentityDisclosureChecks.csproj \
  --disable-build-servers -m:1 --artifacts-path /tmp/orchestrix-self-identity -p:NuGetAudit=false
dotnet /tmp/orchestrix-self-identity/bin/SelfIdentityDisclosureChecks/debug/Orchestrix.Workflows.Tests.dll
```

The focused build exited 0 with seven project outputs, two existing NU1510
build warnings, no compiler warnings and no errors. The focused program
exited 0 with 9 passed, 0 failed and 0 skipped. It models journal acknowledgment
and an acknowledged append through the existing interface. It does not run
a physical PostgreSQL server or act as independent evidence custody.

The unchanged original issuer-lifecycle suite preserves its protected source
and reflection call. Its synthetic-listener signed-token case passed. Its
stock HTTPS case exited before readiness on this managed Mac, where prior
diagnostics isolated the temporary Apple Keychain restriction. The combined
original suite exited 1 with two cases run and one failure. Physical PostgreSQL
acknowledgment loss, stock certificate-backed hosting in an eligible session,
delegated-profile acceptance and independent verification of the exact
integrated candidate remain open. No provider, platform dependency, storage
schema, configuration default or inference routing changed.
