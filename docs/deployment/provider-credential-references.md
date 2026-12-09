# Inspecting enrolled gateway credential references

A deployment using the POSIX provider credential epoch can publish the public selections of its running, qualified gateway catalog through the existing installation API. Each reference binds a provider to the installation. Its receipt binds the selected private custody version, current credential epoch and signed route qualification. The public view uses an opaque recipient identifier. A credential rotation keeps the provider reference stable and changes the receipt, including when the operator reactivates earlier credential bytes.

## Viewing and checking a selection

Grant `installation.credentials.read` and `installation.providers.read` to the installation actor. The identity token also needs `platform:credentials:read` and `platform:providers:read`. Selection validation additionally requires `installation.credentials.validate` and `platform:credentials:validate`. Neither installation role nor workspace administrator status grants these permissions on its own.

| Operation | API | Engineer CLI |
| --- | --- | --- |
| Read the bounded current inventory | `GET /api/v1/platform/credential-references` | `platform credentials` |
| Read an enrolled reference | `GET /api/v1/platform/credential-references/{ref}` | `platform credential REF` |
| Validate an exact current selection | `POST /api/v1/platform/credential-references/{ref}/operations` | `platform validate-credential OPERATION REF VERSION RECEIPT` |

The inventory contains at most 16 references. A selection reports the provider, mechanism, permitted purposes, recipient identifier, public version UUID, owner, receipt and signed route qualification timestamps. Instrument-issuer bearer credentials have a different purpose from direct gateway bearer credentials. `state=enrolled` describes the selected public declaration. The independent credential qualification and credential expiry fields are null and upstream validity is unknown. A missing private envelope can prevent inference while its public selection remains visible.

Send `{"operation":"<UUID>","action":"validate-selection","expectedVersion":"<UUID>","expectedReceipt":"<64 lowercase hexadecimal characters>"}` to validate a reference. An exact match returns the same version and receipt with `state=selection-validated`. Repeating the read-only check records a new authority and disclosure decision. A stale version or receipt returns HTTP 409. Every successful disclosure holds the installation grant and the selected provider credential epoch through the response handoff. The query reads public configuration only. It never contacts the provider.

## Checking private custody locally

The local credential operator can independently verify the private envelope against the exact selected version and its keyed commitment. Use the existing protected epoch, deployment manifest and credential directory.

```sh
dotnet Orchestrix.Worker.dll provider-credential-version verify-active \
  "$CUSTODY_DIRECTORY" "$EPOCH_FILE" "$EPOCH_SHA256" "$PROVIDER_MANIFEST" "$PROVIDER_ID" "$VERSION_UUID"
```

This command tests file custody and cryptographic identity under the provider epoch lock. Successful verification prints `provider-custody-version-verified`. It never returns an envelope or commitment. The operator still stages replacement versions independently, requests the approved fence, obtains independent transition evidence and activates or rolls back using the established credential epoch procedure. Remote reference checks confer no rotation or authentication authority. Provider-side sign-in, issuer revocation and upstream credential validity need their separately authorized operator procedures.
