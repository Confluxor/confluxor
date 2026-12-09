# Website storage, key custody and recovery

This section implements the storage step in the owner IAM bootstrap. Use temporary sessions throughout. The operator holds the infrastructure role. The single owner assumes the dedicated key custodian, audit and state recovery roles in separate sessions. Keep the owner-authorised state bucket, prefix, exact account, private variables, receipts and key ARNs in the private workspace. Verify proposed S3 names are newly allocated for this website or import the owner's exact existing website resources. Six dedicated buckets must have distinct names.

## First three customer-managed keys

The website key custodian is `confluxor-website-key-custodian-role`. Configure the bootstrap variables `state_access_roles` with exactly the infrastructure and recovery role ARNs, `audit_reader_roles` with only the audit role and `audit_key_admin_roles` with only the custodian. Use the identical audit role in production. A named website resource key policy directly authorises its custodian to retain policy administration and enable rotation. The Terraform role receives metadata reads. Only S3 can exercise backend or audit cryptography on behalf of the eligible roles under the specified encryption context.

1. Import the pre-created, restricted EventBridge alert role and its inline policy into the approved bootstrap root first, using the IAM procedure. The planned evidence policy needs the existing alert role ARN. Use `operate.py plan bootstrap` as documented. The first bootstrap uses local state and its private backup. With existing remote state, use the approved backend and state key from the vault.
2. Have the owner review the new-key action, Terraform policy and saved plan digest. Before the first creation, grant the custodian role to its temporary key-creation window, using `--key-creation` together with `--apply-until`, `--approved-plan` and `--approved-plan-sha256`. The window is limited to symmetric single-region AWS-origin encryption keys. The AWS API allocates a random key ID and cannot scope CreateKey to its future ARN. Capture one key at a time. The independent key custodian signs in with MFA using a separate, short-lived owner-approved session and terminal. Set `CUSTODIAN_PROFILE` to its short-lived profile, `PRIVATE` to an existing access-controlled directory, `WEBSITE_ROOT` to the absolute repository root, `AWS_ACCOUNT` to the checked account and `APPROVED_PLAN_SHA256` to the owner's independent digest. Set `PLAN` to the saved binary plan and `PURPOSE` to `state` or `evidence`. Run these commands in the initialised bootstrap Terraform directory. Use the Bash shell with AWS credential environment overrides cleared as in the consolidated procedure.

```bash
set -euo pipefail
umask 077
case "$PURPOSE" in
  state|evidence) KEY_REGION=eu-west-2 ;;
  alerts) KEY_REGION=us-east-1 ;;
  *) exit 1 ;;
esac
test "$(aws --profile "$CUSTODIAN_PROFILE" sts get-caller-identity --query Account --output text)" = "$AWS_ACCOUNT"
case "$(aws --profile "$CUSTODIAN_PROFILE" sts get-caller-identity --query Arn --output text)" in
  "arn:aws:sts::${AWS_ACCOUNT}:assumed-role/confluxor-website-key-custodian-role/"*) ;;
  *) exit 1 ;;
esac
description=$(python3 -B "$WEBSITE_ROOT/web/infra/iam/planned_key.py" "$PURPOSE" \
  --account "$AWS_ACCOUNT" --plan "$PLAN" --approved-plan-sha256 "$APPROVED_PLAN_SHA256" \
  --out "$PRIVATE/$PURPOSE-key-policy.json")
set -o noclobber
aws --profile "$CUSTODIAN_PROFILE" --region "$KEY_REGION" kms create-key \
  --key-spec SYMMETRIC_DEFAULT --key-usage ENCRYPT_DECRYPT --origin AWS_KMS --no-multi-region \
  --no-bypass-policy-lockout-safety-check --description "$description" \
  --policy "file://$PRIVATE/$PURPOSE-key-policy.json" \
  --query KeyMetadata.Arn --output text > "$PRIVATE/$PURPOSE-key.arn"
key_arn=$(cat "$PRIVATE/$PURPOSE-key.arn")
aws --profile "$CUSTODIAN_PROFILE" --region "$KEY_REGION" kms enable-key-rotation --key-id "$key_arn"
aws --profile "$CUSTODIAN_PROFILE" --region "$KEY_REGION" kms get-key-rotation-status \
  --key-id "$key_arn" --query KeyRotationEnabled --output text
```

3. Require rotation status `True`. Record the ARN and back up the private outputs. A timeout after CreateKey requires reconciling the account's CloudTrail evidence and existing keys before retrying. The CLI cannot supply a CreateKey idempotency token. Pin the actual key ARNs in the IAM bootstrap input `key_arns` under `state`, `evidence` or `alerts`; regenerate and review the role policies. Remove the temporary creation permissions when the window ends. The KMS safety check stays enabled. The chosen key policy grants the independent custodian permission to change that policy, including on the first day.
4. Import the exact key IDs as the infrastructure role into the reviewed Terraform resource addresses. With remote state, imports, first workspace initialisation, and state migrations need temporary state-write authority. Set `ROOT_DIR` to the initialised root and `TFVARS` to its validated private input file. For each key, check its exact account and region before importing.

```bash
case "$PURPOSE" in
  state) address=aws_kms_key.state ;;
  evidence) address=aws_kms_key.evidence ;;
  alerts) address=module.monitoring.aws_kms_key.alerts ;;
  *) exit 1 ;;
esac
key_arn=$(cat "$PRIVATE/$PURPOSE-key.arn")
[[ "$key_arn" == "arn:aws:kms:${KEY_REGION}:${AWS_ACCOUNT}:key/"* ]]
AWS_PROFILE=confluxor-website-infra terraform -chdir="$ROOT_DIR" import \
  -var-file="$TFVARS" "$address" "${key_arn##*/}"
```

5. The previous plan is stale after import. Re-plan the whole bootstrap root. Require zero KMS create, delete or replace actions, check policy and rotation and obtain fresh authority for the remaining resources. Migrate the verified bootstrap state after backing up its lineage, serial and key identities. At production, after the separately approved ACM step, repeat the same sequence from the initialised production root for `PURPOSE=alerts` using the production plan, us-east-1 and `module.monitoring.aws_kms_key.alerts`. Adopt existing website keys by verifying their ownership, rotation, exact key policy and independent recovery before importing. For a previously provisioned key with a different custodian, stop before changing its policy. The existing authorised key administrator must add and verify the new independent trustee while preserving the existing recovery path, then review and adopt the final key policy under separate authority. Never create replacements simply to discover their identifiers.

## Backend operations

- The website role refreshes six explicitly named S3 resources, including legacy metadata returned by AWS provider 6.30.0. S3 HeadBucket requires ListBucket. During a plan it can read each of three exact state keys and acquire/release their native S3 lockfiles. The approved apply window adds state writes and configuration changes to the dedicated buckets. S3 policy administration during that window is a sensitive privilege. A holder of PutBucketPolicy can change a named bucket’s future grants. Require review of exact planned policies and versioning, retain the audit record, and close the delegated window after use. The holder cannot edit an unrelated bucket or the separate evidence key policy. The readiness verifier reads the staged content, frozen release envelope, deployment journal and records, validating all origin bytes. Bucket creation requires the London location constraint. A write to content or the immutable artifact journal belongs to the GitHub deployment role.
- State recovery can list specific state and lockfile versions, read one exact former version and restore it onto its current key with the configured CMK. Freeze writers, retain the current version, verify account, key, lineage and serial against receipts, then verify the restored bytes and inspect drift. Recovery never needs DeleteObjectVersion or bucket/KMS policy administration. Scope version-list requests using `--prefix website/bootstrap.tfstate`, `website/zone.tfstate` or `website/production.tfstate`. Record the exact source version. The existing state and lock object encryption conditions remain in force. [Recovery procedure](../README.md#recovery-and-control-boundaries)
- Audit readers can inspect native log objects and read encrypted edge/CloudTrail evidence. The independent key policy permits Decrypt only via S3 in London and the named evidence bucket context. Live correlated log delivery, restricted access and state restoration need verification after approved provisioning. [CloudTrail encryption context](https://docs.aws.amazon.com/awscloudtrail/latest/userguide/how-kms-works-with-cloudtrail.html)

[Terraform S3 backend permissions](https://developer.hashicorp.com/terraform/language/backend/s3) · [S3 provider refresh implementation at v6.30.0](https://github.com/hashicorp/terraform-provider-aws/blob/v6.30.0/internal/service/s3/bucket.go) · [CreateKey safety check](https://docs.aws.amazon.com/kms/latest/APIReference/API_CreateKey.html) · [AWS KMS authorization reference](https://docs.aws.amazon.com/service-authorization/latest/reference/list_awskeymanagementservice.html)
