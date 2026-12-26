# Independent model qualification

For an installed signed gateway, an installation can require a separately approved model review
before dispatch. Set `CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE` to the absolute path of the
trusted declaration and `CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_SHA256` to its lowercase
SHA-256. Keep the approval pin and the reviewed evidence under the installation's independent
qualification custody. Approval and renewal use that operator-owned declaration, independently of
the catalogue metadata and engineering generation selection.

The schema uses `version: 1`, the installation `deployment` UUID and a `qualifications` array
of up to 64 entries. Each entry contains:

- The exact signed route identifiers in `provider`, `model` and `modelRevision`.
- The lowercase `gatewayQualificationSha256` of the decoded signed gateway envelope's `payload` bytes.
- The lowercase `reviewSha256` of the independently reviewed model evidence approved by the operator.
- UTC `qualifiedAtUtc` and `expiresAtUtc` no more than 31 days apart.

The operator authenticates and verifies the referenced model review evidence before approving the
declaration pin. The Worker checks the file and the exact model revision and signed payload digest.
The signed gateway qualification and all existing task, recipient, credential and funding grants
remain mandatory. Future and expired model reviews both refuse new operations. The Worker checks
the proof during route selection, acquisition and the bounded provider launch callback.
Independent issuer charge reconciliation remains available for an already issued instrument.

```mermaid
flowchart LR
    Review["Independent model review"] --> Pin["Approved qualification declaration"]
    Catalogue["Approved model catalogue"] --> Metadata["Scoped versioned discovery receipt"]
    Existing["Signed gateway and current task grants"] --> Launch["Bounded provider launch"]
    Pin --> Launch
    Custody["Current provider credential epoch"] --> Launch
```

A missing or changed pinned file withdraws the running qualification once observed. To renew one,
approve the new declaration and restart with its exact pin. A renewal can keep the current
signed gateway and engineering generation. Registrations without a current matching review
remain visible for diagnosis and are ineligible for new dispatch in this profile. Deployments
without the optional profile continue to require their existing signed qualified gateway contract.

A model identifier from discovery may be listed without an approved gateway route. To execute a
different model, the installation still needs the selected signed gateway route, exact grants,
recipient, funding and containment evidence for that model. Dynamic enrolment with unknown
provider endpoints, subscription logins, API-key issuance and upstream revocation remain outside
this qualification contract. [Gateway authority decision](../../adr/0036-engineering-recipients-and-funding.md)

## Reading the installed qualification

In Admin, use **Check model qualification** beside the installed gateway. The engineer CLI
uses `platform model-qualification PROVIDER`. Both call
`GET /api/v1/platform/providers/model-qualification?provider=PROVIDER` with
`installation.providers.read` and `platform:providers:read`. The versioned result reports the
exact configured model and revision, required qualification, status when checked and signed route
status expiry. The required qualification is an independent review, the signed route or the installed
personal subscription catalogue. The catalogue case can have no model revision. An unavailable
independent review is reported as such on a fresh read. A changed qualification during a response
suppresses that response. This read reveals no proof file, private route URL or credential, and has
no effect on invocation or spending.
