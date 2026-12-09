# Owner procedure · dedicated website IAM

Start here once for the owner-confirmed AWS account and again when a website policy changes. The owner executes privileged AWS operations. The renderer runs offline. IAM creation, creation of KMS keys, infrastructure application, DNS changes and website publication each have separate authority.

| Principal                                                 | Authority                                                                                                                                                                                                                                                                         |
| --------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `confluxor-website-operator`                              | Console sign-in with MFA, own password change, AWS CLI sign-in and assumption of the single infrastructure role. The template creates neither a password nor access keys.                                                                                                         |
| `confluxor-website-infrastructure-role`                   | Terraform refresh, three exact state files and their native locks, approved website service reads, staged artifact inspection. The owner can add time-limited website writes and state persistence. Role trust names only the new user and requires an MFA-authenticated session. |
| `confluxor-website-audit-role`                            | Independently read native access logs, encrypted edge/trail evidence and enrolled distribution/delivery metadata.                                                                                                                                                                 |
| `confluxor-website-recovery-role`                         | Independently read and restore exact versioned state objects and reconcile their locks.                                                                                                                                                                                           |
| `confluxor-website-key-custodian-role`                    | Independently administer the three enrolled keys. First creation requires a separately enabled, time-limited grant.                                                                                                                                                               |
| `<prefix>-evidence-access` and `<prefix>-deployment-role` | EventBridge uses the first role for the specific alert. GitHub uses the second for website objects, archive/journal operations and distribution invalidation. Exact OIDC trust binds repository, owner, workflow and revision.                                                    |

The template uses named grants for the six buckets, budget, trail, alerts, DNS-validated certificate, edge controls and delivery. The [service permission matrix](HOSTING.md) documents APIs requiring wildcard resources or initial metadata discovery, then enrolment of exact generated IDs. The [storage matrix](STORAGE.md) covers key policy, backend writes and recovery. The [service role procedure](SERVICE-ROLES.md) gives exact IAM documents and imports. Finite IAM permissions still allow a trusted administrator to change website controls during a write window. Explicit identity denies continue to block content/archive writes and audit-object reads by the infrastructure role during that window. Its bucket-policy administration can affect other principals, so review policy changes and require account-level public-access protections before live use. IAM cannot enforce a Terraform plan digest. The operator wrapper verifies that digest and checks the actual plan for prohibited changes.

The preliminary scanner register includes the two generated-root findings for direct user permissions and EventBridge role delegation. Review both against the actual account before authorising IAM creation. [Security dispositions](../FINDINGS.md#dedicated-owner-iam-root)

## 1. Prepare the private package offline

The recommended website configuration is `"custody_model": "single-owner"`. Supply the same exact existing owner-controlled, non-root IAM user or role ARN for `audit`, `recovery` and `custodian`. An IAM user must authenticate with MFA. A role must be reached through the owner's MFA-protected session. The owner principal needs permission to assume the three website roles. The bootstrap creates distinct AWS roles for the three tasks under one human's control. Use separate role sessions and approvals for routine infrastructure, log inspection, state recovery and key administration.

Use a separate owner terminal for IAM plans and approvals and a website terminal for the dedicated MFA operator. The root profile belongs to the owner account-administration terminal. Never use the infrastructure operator, a website service role or an existing product verification identity as the custody principal. If an organisation later assigns several maintainers, `separate-principals` uses three distinct ARNs. These are website settings.

In a private encrypted operator directory outside Git, copy the example and replace the synthetic fields with the owner-confirmed account, the dedicated `confluxor-website` prefix, an available private state bucket and the same owner ARN in all three trustee fields. Add `notification_email` privately before an approved subscription. Start with empty `key_arns` and `edge_ids` for new infrastructure. For existing infrastructure verify and enrol its actual IDs first. Use every later render from the same reviewed input plus its explicitly verified enrolments.

```bash
set -euo pipefail
set +x
umask 077
REPO=$(git rev-parse --show-toplevel)
read -rp 'Existing private encrypted directory (absolute): ' VAULT
[[ "$VAULT" = /* && -d "$VAULT" ]]
PRIVATE=$(mktemp -d "$VAULT/website-iam.XXXXXXXX")
cp "$REPO/web/infra/iam/config.example.json" "$PRIVATE/identity.json"
"${EDITOR:-vi}" "$PRIVATE/identity.json"
AWS_ACCOUNT=$(jq -er '.account' "$PRIVATE/identity.json")
OUT="$PRIVATE/initial"
python3 -B "$REPO/web/infra/iam/bootstrap.py" --config "$PRIVATE/identity.json" --out "$OUT"
```

Review `review.json` in the private directory, including each resource, trust relationship, action, region, condition and principal. The renderer supplies `owner-iam.tf.json`, the committed AWS 6.30.0 provider lock and a separate `aws-config` for the website login. Use Terraform 1.13.5. Verify account ownership and existing IAM object names. Resolve a name collision through its recorded owner and existing state before creating or adopting anything.

## 2. Owner plans and applies the IAM root

Keep the **same persistent local IAM state directory** for initial setup, enrolment, opening or closing write windows, and subsequent updates. Select an owner-controlled encrypted volume with a versioned, access-restricted backup independent of the site's S3, KMS, DNS, hosting and operator user. Record its recovery location privately. A new empty directory for an existing IAM deployment loses the ownership record. Restore the verified state and source from backup first. Only one owner session may operate on this root at a time.

In the owner shell only, set `REPO`, `VAULT`, `PRIVATE`, `OUT` and `AWS_ACCOUNT` to their values from step 1. Keep the website credential configuration in its separate terminal. Use an explicit short-lived administrator profile from the intended account. The owner administrator needs IAM lifecycle access for the exact new user, roles, policies and attachments. Preserve all verification identities and their policies.

```bash
set -euo pipefail
set +x
umask 077
IAM_ROOT="$VAULT/confluxor-website-owner-iam"
mkdir -p -m 700 "$IAM_ROOT"
chmod 700 "$IAM_ROOT"
# Use this function again for each newly reviewed render; it copies only the two configuration files.
stage_owner_root() {
  install -m 600 "$OUT/owner-iam.tf.json" "$IAM_ROOT/owner-iam.tf.json"
  install -m 600 "$OUT/.terraform.lock.hcl" "$IAM_ROOT/.terraform.lock.hcl"
  cmp "$OUT/owner-iam.tf.json" "$IAM_ROOT/owner-iam.tf.json"
  cmp "$OUT/.terraform.lock.hcl" "$IAM_ROOT/.terraform.lock.hcl"
}
stage_owner_root
read -rp 'Explicit owner administration CLI profile: ' OWNER_PROFILE
OWNER_FLAGS=()
if [[ "$OWNER_PROFILE" != default ]]; then
  read -rp 'Exact IAM ARN of the approved owner administrator role: ' OWNER_ADMIN_ROLE_ARN
  OWNER_FLAGS=(--admin-role-arn "$OWNER_ADMIN_ROLE_ARN")
fi
```

When the owner personally uses the reserved default root profile for this account administration step, explicitly set `OWNER_PROFILE=default` and `OWNER_FLAGS=(--owner-root-console-profile)` in the owner's shell. This opt-in applies only to the isolated owner IAM wrapper. Agents never invoke the root profile. The website operator uses its separate role and credentials.

After approving the generated root privately, record the SHA-256 of `owner-iam.tf.json`. A fresh render or edit requires a new source review and digest. Plan and inspect the actual saved binary. Use a fresh plan path outside the Terraform root on every run. Compare the intended manifest with the actual refreshed plan and any state import decisions. The wrapper checks the account/session and confines the resource types, addresses and changes it will process to the website IAM root.

```bash
shasum -a 256 "$OUT/owner-iam.tf.json"
read -rp 'Owner-reviewed IAM source SHA-256: ' OWNER_APPROVED_SOURCE_SHA
OWNER_PLAN_DIR=$(mktemp -d "$PRIVATE/iam-plan.XXXXXXXX")
IAM_PLAN="$OWNER_PLAN_DIR/owner.tfplan"
python3 -B "$REPO/web/infra/iam/owner_plan.py" plan --root "$IAM_ROOT" \
  --account "$AWS_ACCOUNT" --profile "$OWNER_PROFILE" --plan "$IAM_PLAN" \
  --source-sha256 "$OWNER_APPROVED_SOURCE_SHA" "${OWNER_FLAGS[@]}"
terraform -chdir="$IAM_ROOT" show -no-color "$IAM_PLAN" > "$OWNER_PLAN_DIR/review.txt"
shasum -a 256 "$IAM_PLAN"
```

Review the exact account, role names, trust, permission changes, target resources, time limits and plan digest. Investigate every unexpected change. Preserve the previous state and render in the independent encrypted backup before an update. Only the owner authorises the exact IAM plan digest. Read the digest from that approval.

```bash
read -rp 'Owner-approved IAM plan SHA-256: ' APPROVED_IAM_SHA
python3 -B "$REPO/web/infra/iam/owner_plan.py" apply --root "$IAM_ROOT" \
  --account "$AWS_ACCOUNT" --profile "$OWNER_PROFILE" --plan "$IAM_PLAN" \
  --source-sha256 "$OWNER_APPROVED_SOURCE_SHA" --approved-sha256 "$APPROVED_IAM_SHA" "${OWNER_FLAGS[@]}"
```

After a successful apply, version the generated root, lock, current `terraform.tfstate`, previous state when available, manifest and approval digest in the owner-controlled encrypted backup. Keep those files private. On failure, inspect the current state and actual IAM objects, take another backup and generate a fresh plan. For each generated identity policy, the owner can run IAM Access Analyzer policy validation and review the results with applicable SCPs, resource policies, boundaries and cross-role simulations.

In the IAM console, enable console access for the new user, deliver the initial password through a secure owner channel, and enrol MFA. Give the operator the website sign-in URL. The user’s own-password permission supports changing the one-time password. Confirm the user has zero access keys and no group membership. Separately verify the owner’s trust, MFA and separate role sessions for audit, recovery and key administration before relying on them.

## 3. Start the dedicated CLI session

In the website terminal, set `OUT` and `PRIVATE` to the actual private paths. Sign in using the **new IAM user and its MFA**, using a separate browser profile if needed. If AWS offers to replace the configured sign-in identity, cancel and select the dedicated user. The process credential bridge supplies rotating credentials to the pinned Terraform core and provider SDKs. Keep the credential export inside that bridge.

```bash
unset AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY AWS_SESSION_TOKEN AWS_SECURITY_TOKEN AWS_DEFAULT_PROFILE
unset AWS_ROLE_ARN AWS_WEB_IDENTITY_TOKEN_FILE AWS_CONTAINER_CREDENTIALS_FULL_URI AWS_CONTAINER_CREDENTIALS_RELATIVE_URI
export AWS_CONFIG_FILE="$OUT/aws-config" AWS_SHARED_CREDENTIALS_FILE=/dev/null
export AWS_PROFILE=confluxor-website-infra AWS_EC2_METADATA_DISABLED=true AWS_REGION=eu-west-2 AWS_PAGER=""
aws login --profile confluxor-website-login
AWS_ACCOUNT=$(jq -er '.account' "$PRIVATE/identity.json")
(cd "$REPO/web/infra/iam" && python3 -B -c 'import sys,website_profile; website_profile.require_session(sys.argv[1]); print("Verified dedicated website role")' "$AWS_ACCOUNT")
```

The operator entry point checks the dedicated profile chain before contacting STS, then checks the exact assumed-role ARN before Terraform or its state backend runs. A wrong account, principal, inherited credential override or missing MFA context stops the operation. Reauthenticate using the IAM user's MFA session if STS denies role assumption. Enrolment in the account and role assumption on this Mac require actual operator verification. [AWS CLI sign-in and SDK bridge](https://docs.aws.amazon.com/cli/latest/userguide/cli-configure-sign-in.html) · [AWS sign-in managed policy](https://docs.aws.amazon.com/aws-managed-policy/latest/reference/SignInLocalDevelopmentAccess.html)

### Use the owner’s three dedicated role sessions

In the owner’s private AWS configuration, use an explicitly named MFA-authenticated source profile for the exact custody principal selected in step 1. Keep that profile and these three role profiles in the owner’s configuration, outside the infrastructure operator’s generated file. Set `AWS_ACCOUNT` from the private IAM input. Set `OWNER_CUSTODY_PROFILE` to the existing source profile name.

```bash
[[ -n "$OWNER_CUSTODY_PROFILE" && "$OWNER_CUSTODY_PROFILE" != default ]]
for purpose in audit recovery key-custodian; do
  profile="confluxor-website-$purpose"
  aws configure set "profile.$profile.source_profile" "$OWNER_CUSTODY_PROFILE"
  aws configure set "profile.$profile.role_arn" "arn:aws:iam::$AWS_ACCOUNT:role/confluxor-website-$purpose-role"
  aws configure set "profile.$profile.region" eu-west-2
  aws configure set "profile.$profile.duration_seconds" 3600
done
```

If the source principal has an IAM identity policy or permission set restricting role assumption, verify access to only the three exact named role ARNs and arrange owner-approved authorisation there if needed. Use the `confluxor-website-audit` profile for evidence, `confluxor-website-recovery` for an approved restore and `confluxor-website-key-custodian` for approved key operations. Confirm the assumed-role ARN before each operation. Separate role sessions provide technical separation with one maintainer.

## 4. Plan, import and apply in stages

1. Set the four role ARNs in the [operator runbook](../../docs/operator-sequence.md). Use the same state bucket, prefix and mailbox as the IAM package. Run private input validation. Confirm state ownership or establish that this is first bootstrap. Plan mode can read exact state and operate its lock. Keep local bootstrap state under the documented private backup procedure.
2. The owner creates the exact EventBridge alert identity and the operator adopts it. Follow [service role creation and imports](SERVICE-ROLES.md). Follow [key creation, enrolment and state recovery](STORAGE.md) for the first two London CMKs and, in the monitoring phase, the Virginia alarm CMK. Changes to owner-controlled IAM trust, inline service policies and KMS policies receive independent owner or custodian approval.
3. Review the saved plan, imports, anticipated spend and expected changes. The operator creates the plan using the baseline policy. For an approved apply window, use the command below from the private review shell. Set `PLAN` to the saved plan, `APPROVED_SHA` from the owner's separate exact approval, and `UNTIL` to a UTC timestamp at most four hours ahead. For approved initial CMK creation add `--key-creation`; this also requires a separate custodian-role session. The renderer checks the digest without printing plan contents.

```bash
OUT=$(mktemp -d "$PRIVATE/window.XXXXXXXX")/rendered
python3 -B "$REPO/web/infra/iam/bootstrap.py" --config "$PRIVATE/identity.json" --out "$OUT" \
  --approved-plan "$PLAN" --approved-plan-sha256 "$APPROVED_SHA" --apply-until "$UNTIL"
```

4. In the owner shell, set `OUT` to that newly rendered directory. Run `stage_owner_root`, then repeat step 2 with a fresh IAM plan and its own exact approval. Its apply statements expire at the specified UTC instant even if the operator forgets to request closure. Existing sessions may experience normal AWS policy propagation delays. The operator executes `tools/operate.py apply` against the same binary plan and approved digest. Single-role access during the window is broader than one Terraform operation; guard the temporary session accordingly.
5. Repeat exact approval for each stage: secure state, zone, validated ACM, private site and WAF, edge ID enrolment, monitoring and correlated log delivery. Use the [hosting enrolment commands](HOSTING.md). Create and import the GitHub deployment role only after the distribution ID, owner/repository IDs and reviewed workflow SHA are known. GitHub has a separate role with no IAM, DNS, state or key administration.
6. Close the window by rendering a fresh directory without apply arguments and repeating step 2 against the same persistent IAM root. Verify the apply and creation policies are detached. Clear the website login using `aws logout --profile confluxor-website-login`. Enrol changes to generated IDs from verified state before subsequent updates. Review a new plan for drift or interrupted operations.

## 5. Verify independence and recovery

Before first operational use, the owner simulates and then verifies representative permitted and denied requests under the exact roles. Inspect resource policies and CloudTrail evidence. Verify the website operator cannot assume the other roles, edit trusts or policies, administer identities, act on verification resources, publish content, or manage unrelated buckets. Confirm infrastructure can acquire/release an exact lock and write the approved state only in its window. The audit trustee verifies correlated CloudFront v2 and signed trail records. Verify the recovery trustee can read a chosen historical state version and perform an approved restore to the current key while preserving older versions. These live checks await owner authority.

For an IAM incident, close the window, revoke affected sessions from the owner console, and preserve CloudTrail evidence. Recover the exact IAM root and verified state from the independent encrypted backup. Inspect a refreshed IAM plan and obtain the owner's approval of its digest before reconciliation. Restore only the verified website state version under the dedicated recovery role. Plan again before any infrastructure reconciliation. Content rollback uses the exact previously verified artifact via the dedicated GitHub role; delegation and website traffic rollback have separate approvals. [Deployment and rollback procedure](../../docs/operator-sequence.md)
