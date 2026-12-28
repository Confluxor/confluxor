# Owner service-role steps

> **Historical repository binding:** The configured legacy repository identities below are retained because they describe the actual staged IAM contract, not a migrated public deployment. The canonical repository is now `Confluxor/confluxor`; a new trust policy and exact workflow pins require independent approval and verification before use. Do not substitute a new identity into the old procedure without that review.

Use these two stages from `web/infra` in the consolidated IAM bootstrap. The website infrastructure role can inspect the two named IAM roles. Its only IAM delegation is `iam:PassRole` on the alert role to `events.amazonaws.com`. Role creation, permissions and trust changes remain with the account owner. Terraform reads the imported roles and inline policies and rejects any plan that would change IAM. The owner installs the alert role before the first bootstrap plan and the deployment role after hosting. [AWS PassRole](https://docs.aws.amazon.com/IAM/latest/UserGuide/id_roles_use_passrole.html) · [Terraform inline policy import](https://registry.terraform.io/providers/hashicorp/aws/6.30.0/docs/resources/iam_role_policy#import)

### 1. Before the first bootstrap plan

From the main procedure, use the confirmed account in `AWS_ACCOUNT`, unique website `PREFIX`, private directory `PRIVATE` and dedicated `AWS_PROFILE=confluxor-website-infra`. Use `iam/service_roles.py` locally to render the exact trust and inline policy from the same templates used by Terraform. The rule and topic ARNs are calculable before provisioning.

```bash
python3 -B iam/service_roles.py alert --aws-account "$AWS_ACCOUNT" \
  --vars "$PRIVATE/bootstrap.tfvars.json" --out "$PRIVATE/alert-role.json"
```

Review the account, role and policy names, account-bound EventBridge rule, and single SNS topic in the JSON. With explicit approval, the owner can use the IAM console’s **Create role → Custom trust policy**, paste the exact `trust` object, use the displayed `role` name in the default path and retain the one-hour maximum session. Add the `permissions` object as the one inline policy using the displayed `policy_name`. Choose zero managed policies. If the name already exists, verify its independent ownership, trust, session setting, attached policies and inline policy before adopting it. Leave unrelated or conflicting roles under their present ownership.

Alternatively, an owner with a **separate, temporary administrator role** can perform the same reviewed installation in a separate private owner terminal that uses the owner's isolated administrator configuration. Leave the website-only configuration in the website terminal. Set `OWNER_PROFILE` to that administrator's explicit CLI profile, `OWNER_ROLE_ARN` to its exact IAM role ARN and `APPROVED_ROLE_SHA` to the owner-approved render digest. The helper validates the STS session, account and digest before creation. It leaves an existing role untouched and reports whether the expected documents match. If a new role was created but the policy call failed, inspect it and complete the exact reviewed inline policy through the owner console before retrying.

```bash
python3 -B iam/service_roles.py alert --aws-account "$AWS_ACCOUNT" \
  --vars "$PRIVATE/bootstrap.tfvars.json" --owner-profile "$OWNER_PROFILE" \
  --owner-role-arn "$OWNER_ROLE_ARN" --owner-approved-sha256 "$APPROVED_ROLE_SHA"
```

Return to the dedicated website profile and produce the normal saved bootstrap plan through `tools/operate.py`. The root contains declarative imports for `aws_iam_role.evidence_alert` (ID `$PREFIX-evidence-access`) and `aws_iam_role_policy.evidence_alert` (ID `$PREFIX-evidence-access:publish-evidence-alert`). Confirm both imports are read-only at IAM, with no pending updates to trust or policy. The reviewed bootstrap apply adopts these identities into the local or attached backend in the same state transaction as the infrastructure. The planning session needs no state-write grant for imports. An IAM mutation blocks the plan. If upgrading an existing state with a generated inline policy name, record its actual name and contents and reconcile it through independent owner review before proceeding.

### 2. After the verified hosting distribution exists

Identify the exact CloudFront distribution through the production output. Confirm the account owns it and that both Confluxor hostnames are its aliases. Use the existing GitHub OIDC provider at `token.actions.githubusercontent.com`, checking its `sts.amazonaws.com` audience. If it is absent, the account owner decides whether to add the OpenID Connect provider through **IAM → Identity providers → Add provider**, URL `https://token.actions.githubusercontent.com`, audience `sts.amazonaws.com`. Adding or changing an account provider is a separate account-level action. A website operator never modifies an existing provider. Confirm consumer compatibility before any GitHub subject-template change. [AWS OIDC providers](https://docs.aws.amazon.com/IAM/latest/UserGuide/id_roles_providers_create_oidc.html) · [GitHub OIDC subject claims](https://docs.github.com/en/actions/reference/security/oidc)

Use the private identity input from the website publication procedure. Check the exact owner and repository IDs, dispatch event, controller ref and reviewed commit, content/archive bucket names, and exact distribution. Render and review this separately from the alert role. Use the console procedure above, or the owner's temporary administrator after explicit approval. Publishing requires its own authorisation.

```bash
python3 -B iam/service_roles.py deploy --aws-account "$AWS_ACCOUNT" --distribution-id "$DISTRIBUTION_ID" \
  --vars "$PRIVATE/identity.tfvars.json" --out "$PRIVATE/deploy-role.json"
# Owner only, using the digest approved for this second role.
python3 -B iam/service_roles.py deploy --aws-account "$AWS_ACCOUNT" --distribution-id "$DISTRIBUTION_ID" \
  --vars "$PRIVATE/identity.tfvars.json" --owner-profile "$OWNER_PROFILE" \
  --owner-role-arn "$OWNER_ROLE_ARN" --owner-approved-sha256 "$APPROVED_DEPLOY_SHA"
```

Return to the verified production backend. Use `identity.tfvars.json` for the next reviewed production plan. When `deployment` is supplied, the root imports `module.deployment[0].aws_iam_role.content` (ID `$PREFIX-deployment-role`) and `module.deployment[0].aws_iam_role_policy.content` (ID `$PREFIX-deployment-role:publish-static-output`). Examine the exact identities and their no-IAM-change actions. Separate owner authorisation of the saved plan permits Terraform to record the imports and output in remote state. Existing correct bindings need no repeat import.

Inspect the role and run the existing deployment identity simulator through the operator sequence. An owner-approved controller pin change, privilege update or rollback requires fresh private rendering, comparison against the currently installed role and explicit owner execution. Retain the prior reviewed IAM documents. For a rollback, use the owner console to restore the exact previously authorised pinned trust and policy, then reconcile Terraform configuration and inspect a new no-IAM-mutation plan. The website operator cannot broaden the trust, attach a policy, assume either service role, or pass the deployment role.

## Future GitHub repository rename

Use `deployment.repository_name = "orchestrix"` while the private repository is named `mmeshref/orchestrix`. The only staged successor accepted by the IAM renderer and production Terraform schema is `confluxor`. Both renders bind the same exact owner/repository IDs, manual event, controller ref, controller SHA and audience to one repository name.

For a separately approved repository rename, record both immutable IDs, inspect all OIDC consumers, preserve the existing exact IAM trust for rollback and pause website publishing. After the owner executes the repository rename, verify both IDs and independently review the migrated workflow and its controller SHA. Update the website workflow and publisher repository binding as part of that rename. Render `repository_name = "confluxor"` with the approved pins and compare the exact new trust with the current one. The owner replaces the old subject with the new exact subject in the deployment role. Reconcile Terraform with a reviewed saved plan and verify the signed new subject and rejection of the old subject before enabling publication. If the migration fails, keep publication paused until the owner restores the matching repository and pinned trust or approves a corrected exact trust. The shared GitHub OIDC provider remains under account administration.
