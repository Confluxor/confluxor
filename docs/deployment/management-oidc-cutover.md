# Managed POSIX OIDC cutover

The optional managed OIDC profile requires an observation from the stock
management token verifier before the credential epoch can activate or roll
back an identity profile. It covers offline issuer trust, the witnessed
signing material and a withdrawn principal. A retained revocation floor
protects approved withdrawals across restart and rollback.

## Enrolment and custody

Initialize a credential epoch with the `oidc` artifact and these additional
fields in its independently approved initialization document.

```json
{
  "managementOidc": {
    "versions": "/private/path/to/identity-versions",
    "revocationFile": "/private/path/to/revocations.json",
    "revocationVersions": "/private/path/to/revocation-versions"
  },
  "oidcRevocations": "<initial revocation snapshot SHA-256>"
}
```

Set `ORCHESTRIX_MANAGEMENT_IDENTITY_VERSIONS` to the approved `versions`
directory. Stage each retained profile as `<versions>/<profile SHA-256>/identity.json`.
Each profile refers to the exact configured `revocationFile` path. Retain each
floor as `<revocationVersions>/<snapshot SHA-256>.json`, using the existing
version 1 revocation document. Use canonical paths, private directories and
mode-0600 evidence, including witness and operator approval files. Set the
existing epoch file and exact active marker pin. The managed floor supplies
the snapshot for this profile, so the separate
`ORCHESTRIX_MANAGEMENT_RECOVERY_REVOCATIONS_SHA256` option is unavailable here.
Existing epoch lineages use their original independent procedure.

The stock Worker checks that the live revocation file still includes the
approved floor. The running identity also denies access if it observes a
live revocation disappear. A later credential epoch makes its own admitted
floor durable. Continue using the separate owner revocation activation and
database fence for owner-only operations. This OIDC procedure confers no
owner or issuer administration authority.

## Observation and publication

1. Stage the former and replacement profiles, publish an approved fence,
   and stage the next revocation snapshot. The live revocation bytes must
   match its retained version. The selected floor must include all approved
   withdrawals that the transition has already committed.
2. Obtain short-lived witnesses through independently authorized issuer
   procedures. The private witness document binds a former token, a selected
   token and a token for a principal the selected floor withdraws. Each token
   needs the stock self-identity scope for its declared `User` or `Service`
   kind. Use distinct signed claim sets for the former and selected tokens.
   Use a Classical-compatible identity profile. The local proof verifies
   ordinary token signatures and authorization and does not supply live
   hybrid transport evidence.

   ```json
   {
     "version": 1,
     "former": {"principal": "<UUID>", "kind": "User", "bearer": "<compact access token>"},
     "selected": {"principal": "<UUID>", "kind": "User", "bearer": "<compact access token>"},
     "withdrawn": {"principal": "<UUID>", "kind": "User", "bearer": "<compact access token>"}
   }
   ```

3. Independently approve the exact observation plan and supply its digest
   separately. Set `direction` to `rollback` when the selected profile
   is the authorized previous artifact.

   ```json
   {
     "version": 1,
     "operation": "management-oidc-cutover",
     "direction": "activate",
     "epoch": "<fenced epoch SHA-256>",
     "revocations": "<selected floor SHA-256>",
     "witnesses": "<private witness document SHA-256>"
   }
   ```

   ```sh
   dotnet Orchestrix.Worker.dll management-oidc-cutover \
     "$epoch_root" "$observation_approval" "$approved_sha256" "$private_witness_file"
   ```

   The command checks positive admission under each exact profile, refuses
   the withdrawn trust in the selected profile, refuses reused witness
   signing material and mixed signed evidence, and verifies that the
   selected live withdrawal denies the otherwise-authorized principal.
   The journal records digests only. Keep bearer material in approved
   private custody and never place it in command arguments or reports.
4. Review the results independently and use the output SHA-256 as the
   `observation` in the existing `oidc` backend proof. Apply the separately
   approved epoch activation or rollback. Start a fresh Worker on the
   published active marker and verify the actual installed endpoint,
   issuer, principal grants, credentials and withdrawal path.

## Interruption and rollback

An incomplete observation cannot activate. Retry the same direction with
the same floor or an independently approved floor retaining all pending
withdrawals. If a witness expires before confirmation, obtain fresh tokens
and exact approval for the replacement witness file. A completed observation
replays its original receipt. Once an active checkpoint has committed,
replay that exact publication before beginning a different transition.
During a still-fenced rollback, keep withdrawals from any confirmed forward
observation. New users and reauthorized prior trust use the separately
approved rollback epoch.

Live issuer signing-key or account changes, public token issuance, session
revocation and the installed HTTPS ingress require their own authority and
verification. [Focused verification](../verification/v06-management-oidc-cutover.md)

## Withdraw a principal without changing the profile

An enrolled managed OIDC installation can advance its durable floor for one
linked non-owner principal. Retain the exact existing OIDC profile and the
complete backend artifact map. Stage a floor that adds the chosen principal
and preserves all existing principal, issuer and signing-key withdrawals.
Add this versioned object to the exact approved `fence` document.

```json
{
  "oidcWithdrawal": {
    "version": 1,
    "principal": "<linked non-owner UUID>",
    "revocations": "<new revocation floor SHA-256>"
  }
}
```

After publishing the fence, publish the exact staged floor as the live
revocation file. Prepare two distinct short-lived signed access tokens for
the linked target and one for an unrelated linked control. Each token must
carry its stock self-identity scope. Store the tokens in private custody.
The witness document has `version: 1` and the three witness objects
`priorTarget`, `selectedTarget` and `control`, with the same
`principal`, `kind` and `bearer` fields as the regular cutover.

Use the same `management-oidc-cutover` command and approve this exact plan.

```json
{
  "version": 1,
  "operation": "management-oidc-withdraw-principal",
  "epoch": "<exact fenced marker SHA-256>",
  "principal": "<linked non-owner UUID>",
  "revocations": "<new revocation floor SHA-256>",
  "witnesses": "<private witness document SHA-256>"
}
```

The command verifies both target tokens against the prior floor and observes
their denial against the selected floor. The same control token must retain
exact authorization under both. Use the confirmed receipt digest in a
separately approved `oidc` backend proof with `priorTargetAuthorized`,
`withdrawnIdentityDenied` and `controlIdentityVerified` set to true. This
proof contains the OIDC entry only. The final approval still pins the
complete unchanged artifact map.

An incomplete observation can use fresh independently approved witnesses for
the same fenced principal and selected floor. Exact replay completes a
retained terminal checkpoint. The separately approved `rollback` of this
transition republishes the preimage artifact map with the new floor. This
path preserves the approved withdrawal under both activation and restoration.
If a stored live file is restored to an earlier version, a fresh Worker
refuses to start until the selected floor is restored. Owner withdrawal
continues through the separately authorized owner revocation procedure.
[Focused withdrawal verification](../verification/v06-managed-principal-withdrawal.md)
