# Inspecting enrolled gateway credential references

A deployment using the POSIX provider credential epoch can publish the public selections of its running, qualified gateway catalog through the existing installation API. Each reference binds a provider to the installation. Its receipt binds the selected private custody version, current credential epoch and signed route qualification. The public view uses an opaque recipient identifier. A credential rotation keeps the provider reference stable and changes the receipt, including when the operator reactivates earlier credential bytes.

## Viewing and checking a selection

Grant `installation.credentials.read` and `installation.providers.read` to the installation actor. The identity token also needs `platform:credentials:read` and `platform:providers:read`. Selection validation additionally requires `installation.credentials.validate` and `platform:credentials:validate`. Neither installation role nor workspace administrator status grants these permissions on its own.

| Operation | API | Engineer CLI |
| --- | --- | --- |
| Read the bounded current inventory | `GET /api/v1/platform/credential-references` | `platform credentials` |
| Read an enrolled reference | `GET /api/v1/platform/credential-references/{ref}` | `platform credential REF` |
| Validate an exact current selection | `POST /api/v1/platform/credential-references/{ref}/operations` | `platform validate-credential OPERATION REF VERSION RECEIPT` |
| Verify exact local custody | `POST /api/v1/platform/credential-references/{ref}/custody-verification` | `platform verify-credential-custody OPERATION REF VERSION RECEIPT` |

The inventory contains at most 16 references. A selection reports the provider, mechanism, permitted purposes, recipient identifier, public version UUID, owner, receipt and signed route qualification timestamps. Instrument-issuer bearer credentials have a different purpose from direct gateway bearer credentials. `state=enrolled` describes the selected public declaration. The independent credential qualification and credential expiry fields are null and upstream validity is unknown. A missing private envelope can prevent inference while its public selection remains visible.

Send `{"operation":"<UUID>","action":"validate-selection","expectedVersion":"<UUID>","expectedReceipt":"<64 lowercase hexadecimal characters>"}` to validate a reference. An exact match returns the same version and receipt with `state=selection-validated`. Repeating the read-only check records a new authority and disclosure decision. A stale version or receipt returns HTTP 409. Every successful disclosure holds the installation grant and the selected provider credential epoch through the response handoff. The query reads public configuration only. It never contacts the provider.

## Verifying exact local custody through management

The custody operation additionally requires the distinct `installation.credentials.verify-custody`
grant and `platform:credentials:verify-custody` token scope, alongside both existing read permissions.
Send the same expected reference, version and receipt with `action=validate-custody` to
`custody-verification`. The Worker verifies the selected private envelope's commitment, bound
gateway and token structure while holding the provider epoch. It returns the exact version and
receipt with `state=custody-verified` and `upstreamValidity=unknown`. An unavailable or invalid
envelope gets an empty 503. A stale selection gets an empty 409. Read and selection-validation
authorization does not confer this custody permission. In Admin, the separate **Verify local credential custody** button is
available for the exact current selection after both read grants and the custody grant are verified.
The browser sends only the opaque reference operation, public version and receipt.

## Checking private custody locally

The local credential operator can independently verify the private envelope against the exact selected version and its keyed commitment. Use the existing protected epoch, deployment manifest and credential directory.

```sh
dotnet Confluxor.Worker.dll provider-credential-version verify-active \
  "$CUSTODY_DIRECTORY" "$EPOCH_FILE" "$EPOCH_SHA256" "$PROVIDER_MANIFEST" "$PROVIDER_ID" "$VERSION_UUID"
```

This command tests file custody and cryptographic identity under the provider epoch lock. Successful verification prints `provider-custody-version-verified`. It never returns an envelope or commitment. The operator still stages replacement versions independently, requests the approved fence, obtains independent transition evidence and activates or rolls back using the established credential epoch procedure. Remote custody verification only observes the deployed private version. Rotation and upstream authentication retain their own authority. Provider-side sign-in, issuer revocation and upstream credential validity need their separately authorized operator procedures.

## Signing out of a ChatGPT registration

The host operator can remove the saved subscription grant from its private registration directory on Linux or macOS:

```sh
dotnet Confluxor.Worker.dll provider-logout "$REGISTRATION_DIRECTORY" "$PROVIDER_ID" "$MODEL"
```

Use the same directory, provider and model as at sign-in. Give the directory as an absolute path with no trailing
slash and no symbolic link anywhere in it (on macOS `/var` is a link, so use `/private/var`). The command takes the registration lock and removes the
session, its staged and temporary copies for that provider and model, and sets any pending refresh marker aside. A grant for
another model in the same directory is kept and reported. It keeps the host identity and, when readable, the issued
client identifier, so a later `provider-login` or `provider-reauthorize` does not register a second client. It
contacts no provider and prints no identity or token values. It refuses a model that does not match the files present, a readable grant bound to
another host, a linked or non-private path, a directory that never held a registration and a directory in use by
sign-in or refresh. A session file with loosened permissions is refused; set it back to mode 0600 first. A session
file with unreadable content is still removed. An unusable client checkpoint is cleared. A host file with invalid content is
cleared once no other grant remains in the directory, so sign-in can start again. If the host identity or the client
was cleared, an existing sender no longer matches the new sign-in and must be bound again before activation. If the command is interrupted, run it again.

Limits:

- After sign-out the next sign-in is not checked against the previous account. Use a new registration identifier for
  a different account.
- A pending refresh record holds no token. Sign-out renames it to `<session>.refresh-signed-out-<id>` and says so.
  Keep it until you have reconciled what the provider may have issued.
- A host file that cannot be read because of its permissions or type is kept and reported. Only a host file with
  invalid content is removed, and the output says so.
- Every refusal prints the same message. Check the provider and model, that no sign-in or refresh is running, the file
  modes (0600, directory 0700), extended ACLs and the path.
- Access at the provider is not revoked.
- Removal deletes files. It is not secure erasure, and backups or snapshots can still hold the refresh token.
- A dedicated sender that was already activated holds its own copy of the access token and can keep making
  requests with it until it expires. On a personal macOS installation, stop the installation and see the usage of
  `ConfluxorHost local --profile NAME withdraw-subscription-authority`, which withdraws the database authority. It
  does not delete the sender's token copy. A route that reads the registration
  directory directly stops at its next request.
- If the provider rejects the retained client at the next sign-in (not tested), use a different registration
  identifier for a separate account.
- If `host.json` was lost and a sign-in was attempted before signing out, the new host identity no longer matches the
  saved grant and both commands refuse. After confirming the directory is yours, move the new `host.json` aside and
  run `provider-logout` again.
- There is no portal control for this yet.

Verified with synthetic grants only, on Linux and on macOS (Apple Silicon). No real provider sign-out was exercised.

## ChatGPT OAuth certificate revocation

The native macOS chain evaluator may return unknown revocation status for a
CRL-only issuer even when ordinary TLS succeeds. On Linux, the offline revocation
mode of this transport leaves it unknown for every issuer without a cached list.
The default transport stays fail-closed and makes no outbound list request.

An installation can let the Worker answer revocation itself. This adds outbound
HTTP traffic to the certificate issuer, so it is off until the operator selects
it for the OAuth credential commands. Add `--revocation-download` as the last
argument of `provider-login`, `provider-reauthorize`, `provider-refresh` or
`provider-check-registered-model`:

```sh
dotnet Confluxor.Worker.dll provider-login "$REGISTRATION_DIRECTORY" "$PROVIDER_ID" "$MODEL" --revocation-download
```

The option applies to that command only. Setting
`CONFLUXOR_CHATGPT_OAUTH_CRL_DOWNLOAD=enabled` in the shell selects the same
download. Neither one reaches the installed services. The installed
management Worker's catalogue renewal cannot be enabled this way. Without the
option or the setting, a refused refresh leaves its pending marker and the owner must
reauthorize.

Any other value is rejected, and so is combining it with the pinned profile
below. When it is enabled, and every other platform check passed and only
revocation is unknown, the Worker
downloads the list that each certificate below the root names, over plain HTTP on port 80, and checks the
issuer's signature, the dates, the scope and the serial number. All other
platform refusals stand.

- **Refresh:** lists are read again for each connection and never stored. There
  is nothing to pin, renew or export.
- **Offline or expired:** without a current list for every certificate the
  connection is refused before its request, and the saved credential stays.
  Sign-in opens two connections, for the token exchange and the signing keys. If
  the lists become unavailable between them, the code is already used. In both
  cases sign in again. A refused refresh sends nothing but leaves its pending
  marker, and the owner must reauthorize.
- **Limits:** five seconds for all lists of a connection and 8 MiB for each. No
  proxy or redirect is used. The Worker must be able to reach the issuer's list
  address.

An authorized deployment can instead select the versioned native revocation
profile for OAuth credential commands by pinning all four inputs:

- `CONFLUXOR_CHATGPT_OAUTH_TRUST_ANCHOR_DER` and
  `CONFLUXOR_CHATGPT_OAUTH_TRUST_ANCHOR_SHA256`
- `CONFLUXOR_CHATGPT_OAUTH_CRL_BUNDLE_PEM` and
  `CONFLUXOR_CHATGPT_OAUTH_CRL_BUNDLE_SHA256`

Use one independently approved DER root and a current issuer-signed PEM CRL
bundle covering the chain. Use canonical paths in operator-controlled custody.
Refresh and independently pin the bundle before its earliest expiry and after
the issuer changes chain. This profile does not download trust inputs, change
global trust, or continue after a missing export or failed check. Pin the
reviewed hybrid library using the existing native library controls. A bridge
without `ox_curl_transfer_revocation_v1` cannot serve this profile.

The selected profile still checks the actual peer hostname and chain, TLS 1.3,
X25519MLKEM768, and a fresh connection. OpenSSL verifies the CRLs in that
connection's trust context. Unavailable, invalid, stale or revoked results
fence transmission. Only the exact OpenAI OAuth endpoints are eligible.
The profile does not change inference, work-source or database transports.
