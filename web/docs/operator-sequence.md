# Owner deployment sequence

> **Repository identity note:** The original operator sequence uses the former repository binding. `Confluxor/confluxor` is now the canonical public source repository; verify the exact current OIDC trust, workflow pin and deployment identity with the owner before any operational action. This documentation update does not migrate trust or authorize a deployment.

This runbook is for a future authorised operator. The target is **https://confluxor.io**, with the existing GoDaddy registration, DNS-only Cloudflare records and a private S3 origin in London. Infrastructure authority, DNS delegation, website publication and V1 product release each have their own decision. The $75 account-wide monthly AWS budget sends alerts and can be exceeded.

| Stage                    | Approval or evidence                                                                                                                                       |
| ------------------------ | ---------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1–2. Discovery and plans | Confirm owner accounts, service inventory, private exports and actual binary plan digest.                                                                  |
| 3–4. Provisioning        | Owner approves the specific bootstrap or hosting plan and its spend.                                                                                       |
| 5. Existing delegation   | Verify the existing Cloudflare zone and authoritative delegation, then approve the separate ACM and hosting plans.                                         |
| 6. TLS and identity      | Verify both names at the new edge. Owner approves repository-wide OIDC changes and the exact IAM trust plan.                                               |
| 7–8. Public website      | Owner stages the approved artifact, verifies the frozen release and log delivery, then authorises the traffic switch. Verify every public byte and record. |
| 9. Recovery              | Use the verified predecessor for content. Obtain separate authority for infrastructure or DNS reversal.                                                    |

The [historical discovery record](prerequisite-discovery.md) describes the previous domain candidate. Use the [Confluxor DNS check](../infra/DNS.md) for current evidence and inputs. The owner selected Refined Hybrid. Production publication still requires the approved screenshot set, exact-revision qualification and a separate traffic decision.

Start with the [owner IAM bootstrap](../infra/iam/README.md) to establish the dedicated website role and isolated CLI profile. The owner confirmed the target account and reserved the root and verification profiles. Run the steps below in the verified website shell. Use the pinned Terraform 1.13.5 and, on the reference Mac, the approved local provider mirror.

## 1. Discover accounts and existing DNS

Use a private local Bash terminal and an approved, encrypted operator directory outside all checkouts. Disable command tracing. Keep credentials in the owner's AWS sign-in or secret manager. The examples use AWS CLI v2, Terraform 1.13.5, GitHub CLI, jq, curl, dig and Python 3.10+. Start in the reviewed infrastructure checkout.

```bash
set -euo pipefail
set +x
umask 077
REPO=$(git rev-parse --show-toplevel)
cd "$REPO/web/infra"
read -rp 'Existing encrypted operator vault (absolute directory): ' VAULT
[[ "$VAULT" = /* && -d "$VAULT" ]]
PRIVATE=$(mktemp -d "$VAULT/confluxor-website.XXXXXXXX")
export AWS_REGION=eu-west-2 AWS_PAGER=""
# Complete the dedicated identity procedure first and retain its private AWS_CONFIG_FILE.
export AWS_PROFILE=confluxor-website-infra AWS_SHARED_CREDENTIALS_FILE=/dev/null AWS_EC2_METADATA_DISABLED=true
read -rp 'Absolute path to the reviewed private IAM config JSON: ' IDENTITY_CONFIG
AWS_ACCOUNT=$(jq -er '.account' "$IDENTITY_CONFIG")
(cd iam && python3 -B -c 'import sys,website_profile;website_profile.require_session(sys.argv[1])' "$AWS_ACCOUNT")
if ! python3 -B tools/trail_coverage.py --aws-account "$AWS_ACCOUNT" --region eu-west-2 > "$PRIVATE/trail-coverage.txt" 2>&1; then
  echo 'Account-wide CloudTrail coverage requires review with the AWS audit owner.'
fi
gh auth status >/dev/null 2>&1
GH_REPO=mmeshref/orchestrix
gh repo view "$GH_REPO" --json nameWithOwner,isPrivate --jq '.isPrivate' | grep -qx true
gh workflow list --all -R "$GH_REPO" --json name,state > "$PRIVATE/workflows.before.json"
gh api "repos/$GH_REPO/actions/oidc/customization/sub" > "$PRIVATE/oidc.before.json"

```

| Owner input                        | Where to obtain it and what to check                                                                                                                             |
| ---------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Infrastructure and custody roles   | Prepare the dedicated Confluxor IAM package using the owner custody principal, state bucket and AWS profile in the [owner bootstrap](../infra/iam/README.md).    |
| Cloudflare zone and existing token | Follow the [read-only DNS and token procedure](../infra/DNS.md) in this private terminal. Keep the verified JSON and full zone export under `$PRIVATE`.          |
| Budget and operations contact      | Confirm the monitored mailbox for budget messages and the SNS subscriptions. Actual thresholds are $37.50, $60 and $75. The forecast threshold is $75.           |
| GitHub and release authority       | The private repo owner initiates manual runs. Record the immutable owner/repository IDs, reviewed controller ref/SHA and the separate approved website revision. |

The DNS check must succeed before the certificate or production plan. Review CAA, mail, aliases, wildcards, DNSSEC and flattening from the verified zone. Keep a private full export and inventory provider-specific features. Keep existing DNS records in place through staging.

## 2. Prepare private inputs and plan

Populate the implemented input schemas. Keep traffic records, deployment identity and DNSSEC adoption off during the first hosting plan. The example files carry no secrets.

```bash
STATE_BUCKET=$(jq -er '.state_bucket' "$IDENTITY_CONFIG")
PREFIX=$(jq -er '.prefix' "$IDENTITY_CONFIG")
ADMIN_ARN="arn:aws:iam::$AWS_ACCOUNT:role/confluxor-website-infrastructure-role"
RECOVERY_ARN="arn:aws:iam::$AWS_ACCOUNT:role/confluxor-website-recovery-role"
AUDIT_ARN="arn:aws:iam::$AWS_ACCOUNT:role/confluxor-website-audit-role"
CUSTODIAN_ARN="arn:aws:iam::$AWS_ACCOUNT:role/confluxor-website-key-custodian-role"
read -rp 'Separate short-lived audit profile: ' LOG_PROFILE
read -rp 'Absolute path to the owner’s audit-role AWS config: ' LOG_CONFIG
ALERT_EMAIL=$(jq -er '.notification_email' "$IDENTITY_CONFIG")
jq -n --arg a "$AWS_ACCOUNT" --arg b "$STATE_BUCKET" --arg r "$ADMIN_ARN" --arg s "$RECOVERY_ARN" --arg p "$PREFIX" --arg audit "$AUDIT_ARN" --arg custodian "$CUSTODIAN_ARN" --arg e "$ALERT_EMAIL" \
  '{notification_email:$e,account_id:$a,bucket_name:$b,region:"eu-west-2",state_access_roles:[$r,$s],prefix:$p,audit_key_admin_roles:[$custodian],audit_reader_roles:[$audit]}'  > "$PRIVATE/bootstrap.tfvars.json"
python3 -B tools/validate_inputs.py bootstrap --aws-account "$AWS_ACCOUNT" --vars "$PRIVATE/bootstrap.tfvars.json"
CF_ACCOUNT=$(jq -er '.cloudflare_account_id' "$PRIVATE/cloudflare-zone.json")
CF_ZONE=$(jq -er '.zone_id' "$PRIVATE/cloudflare-zone.json")
jq -n --arg a "$AWS_ACCOUNT" --arg c "$CF_ACCOUNT" --arg z "$CF_ZONE" --arg p "$PREFIX" --arg e "$ALERT_EMAIL" --arg audit "$AUDIT_ARN" \
  '{account_id:$a,cloudflare_account_id:$c,zone_id:$z,prefix:$p,notification_email:$e,domain:"confluxor.io",region:"eu-west-2",ttl:300,budget_usd:75,manage_site_records:false,enable_dnssec:false,deployment:null,audit_reader_roles:[$audit],waf_requests_per_five_minutes:2000}' \
  > "$PRIVATE/production.tfvars.json"
python3 -B tools/validate_inputs.py production --aws-account "$AWS_ACCOUNT" --vars "$PRIVATE/production.tfvars.json"
```

The offline checks validate the private variable files without contacting cloud services. The production plan rechecks live token, exact zone and DNS authority before Terraform runs. If the owner’s vault already contains these inputs, reuse the files after checking them. The bootstrap root needs only the AWS selection, state and evidence roles, prefix, bucket and notification mailbox. It can be prepared separately while Cloudflare discovery is pending.

Determine existing ownership before producing the first plan. Privately inventory the single account's GitHub OIDC provider and the expected website role. A service response of `NoSuchEntity` documents absence. Reconcile any discovered role or provider against exact state ownership and the reviewed trust policy before enabling identity provisioning. An access-denied response leaves existence unresolved.

```bash
capture_iam() {
  local capture="$1"
  shift
  if "$@" > "$capture" 2> "$capture.stderr"; then return 0; fi
  if grep -Fq '(NoSuchEntity)' "$capture.stderr"; then
    printf '%s\n' '{"exists":false}' > "$capture"
    return 0
  fi
  echo 'Unexpected IAM response. Review the private diagnostics.' >&2
  return 1
}
capture_iam "$PRIVATE/github-oidc.json" aws iam get-open-id-connect-provider \
  --open-id-connect-provider-arn "arn:aws:iam::$AWS_ACCOUNT:oidc-provider/token.actions.githubusercontent.com"
capture_iam "$PRIVATE/existing-site-role.json" aws iam get-role --role-name "$PREFIX-deployment-role"
```

The account owner completes the [dedicated alert role installation](../infra/iam/SERVICE-ROLES.md#1-before-the-first-bootstrap-plan) before the first bootstrap plan. Terraform includes both exact IAM state imports in that saved plan. Inspect the IAM actions before granting the apply window.

For a known remote backend, obtain the state bucket and state KMS key ARN from the independent recovery vault. Check ownership and the existing bootstrap state object before attaching. Archive and review any preexisting local state before attempting attachment.

```bash
read -rp 'Existing state KMS key ARN from recovery vault: ' TFSTATE_KMS_KEY_ARN
export TFSTATE_KMS_KEY_ARN
aws s3api head-object --region eu-west-2 --expected-bucket-owner "$AWS_ACCOUNT" \
  --bucket "$STATE_BUCKET" --key website/bootstrap.tfstate > "$PRIVATE/bootstrap-object.json"
python3 tools/operate.py attach-bootstrap bootstrap --aws-account "$AWS_ACCOUNT" --state-bucket "$STATE_BUCKET"
python3 tools/operate.py plan bootstrap --aws-account "$AWS_ACCOUNT" --state-bucket "$STATE_BUCKET" \
  --vars "$PRIVATE/bootstrap.tfvars.json" --plan "$PRIVATE/bootstrap.plan"
```

Only for an independently confirmed first bootstrap, use the local-state plan below. An unknown bucket owner or missing recovery record requires investigation. A new state bucket would lose the link to the existing deployment.

```bash
python3 tools/operate.py plan bootstrap --aws-account "$AWS_ACCOUNT" \
  --vars "$PRIVATE/bootstrap.tfvars.json" --plan "$PRIVATE/bootstrap.plan"
```

Review either outcome privately with `terraform -chdir=bootstrap show "$PRIVATE/bootstrap.plan"`. Existing Cloudflare zones may remain externally managed. The [root guide](../infra/README.md) covers individual record imports and backend recovery.

## 3. Obtain owner infrastructure approval

Record the root name, AWS account/region, DNS scope where relevant, exact source commit, binary plan digest, cost scenario, security dispositions and recovery identities. Review every create/update/delete and external service effect privately. The operator supplies the digest from that approval at apply time. Repeat this boundary for each later plan, including changes to IAM trust, DNS records and DNSSEC. Replan after drift or a failed partial operation.

## 4. Apply bootstrap and prepare persistent hosting

The following commands apply to the confirmed first bootstrap. Only after the corresponding owner decisions, apply the approved plan and migrate its new state. For an attached backend, pass `--state-bucket "$STATE_BUCKET"` at apply and retain the existing remote state. Keep the state backup and KMS key ARN in the independent encrypted recovery vault.

```bash
read -rp 'Owner-approved bootstrap plan SHA-256: ' APPROVED_SHA
python3 tools/operate.py apply bootstrap --aws-account "$AWS_ACCOUNT" \
  --plan "$PRIVATE/bootstrap.plan" --owner-approved-sha256 "$APPROVED_SHA"
cp bootstrap/terraform.tfstate "$PRIVATE/bootstrap.before-migration.tfstate"
export TFSTATE_KMS_KEY_ARN
TFSTATE_KMS_KEY_ARN=$(terraform -chdir=bootstrap output -raw state_kms_key_arn)
python3 tools/operate.py migrate-bootstrap bootstrap --aws-account "$AWS_ACCOUNT" --state-bucket "$STATE_BUCKET"
terraform -chdir=bootstrap state pull | jq '{lineage,serial}' > "$PRIVATE/remote-state-identity.json"
jq '{lineage,serial}' "$PRIVATE/bootstrap.before-migration.tfstate"
```

Compare the recorded lineage/serial and inspect the migrated objects under the designated state key. Give the infrastructure/recovery roles scoped state and lock object permissions plus KMS Encrypt, Decrypt and GenerateDataKey on the state key. Set `TFSTATE_KMS_KEY_ARN` for every remote operation. The operator helper passes it as S3 backend `kms_key_id`. Keep the content role separate. Choose a fresh private absolute plan filename for each approved change. [Terraform S3 backend](https://developer.hashicorp.com/terraform/language/backend/s3)

```bash
prod_plan() {
  python3 tools/operate.py plan production --aws-account "$AWS_ACCOUNT" --state-bucket "$STATE_BUCKET" \
    --vars "$PRIVATE/production.tfvars.json" --plan "$1"
  terraform -chdir=environments/production show "$1"
}
prod_apply() {
  python3 tools/operate.py apply production --aws-account "$AWS_ACCOUNT" --state-bucket "$STATE_BUCKET" \
    --plan "$1" --owner-approved-sha256 "$2"
}
```

## 5. Verify existing delegation and retain live records

The production root reads the existing zone by exact ID. Leave its DNSSEC settings, unrelated records and public traffic intact. Review existing validation CNAMEs and zone-wide flattening before the ACM plan. Approved ACM validation changes require DNS Edit.

### Validate ACM, then provision hosting with traffic disabled

Review the existing apex, WWW, wildcard aliases, DNS flattening and the actual upstream path with the current service owner. CloudFront routes by Host. If an old path already reaches CloudFront (including a wildcard standard distribution, tenant, third-party CDN or custom IP), the alias itself can move traffic before a DNS switch. Hold this path for a service-specific alias migration. The normal apply helper also checks currently resolved addresses against the published IPv4 and IPv6 CloudFront ranges before a distribution create. DNS views, custom IPs and intermediate proxies require the service inventory. Keep old services available and freeze conflicting changes through cutover. [CloudFront alias routing](https://docs.aws.amazon.com/AmazonCloudFront/latest/DeveloperGuide/CNAMEs.html)

The initial certificate plan targets the validation dependency and its CNAMEs. Under an explicit owner decision apply that saved plan, verify issuance in us-east-1, then plan the private site graph, enrol its generated resource IDs and plan the complete hosting root with `manage_site_records=false`. A combined certificate-create and initial distribution-create plan is refused.

```bash
python3 tools/operate.py plan-certificate production --aws-account "$AWS_ACCOUNT" --state-bucket "$STATE_BUCKET" \
  --vars "$PRIVATE/production.tfvars.json" --plan "$PRIVATE/certificate.plan"
terraform -chdir=environments/production show "$PRIVATE/certificate.plan"
read -rp 'Owner-approved validation plan SHA-256: ' CERT_SHA
prod_apply "$PRIVATE/certificate.plan" "$CERT_SHA"
```

```bash
python3 tools/operate.py plan-site production --aws-account "$AWS_ACCOUNT" --state-bucket "$STATE_BUCKET" \
  --vars "$PRIVATE/production.tfvars.json" --plan "$PRIVATE/site.plan"
# Review this site-only graph and open its approved infrastructure write window.
read -rp 'Owner-approved site plan SHA-256: ' SITE_SHA
prod_apply "$PRIVATE/site.plan" "$SITE_SHA"
# Follow iam/HOSTING.md to verify/enrol the distribution and related IDs; stage the monitoring CMK under iam/STORAGE.md.
prod_plan "$PRIVATE/hosting.plan"
# Review and obtain the new plan's exact approval first.
read -rp 'Owner-approved hosting plan SHA-256: ' APPROVED_SHA
prod_apply "$PRIVATE/hosting.plan" "$APPROVED_SHA"
```

## 6. Verify certificate, observability and deployment identity

After the distribution is deployed, check the ACM certificate ARN/issued names and test both HTTPS hostnames against the **new** edge before moving apex traffic. `--connect-to` retains the URL hostname for TLS and request routing. A verified TLS connection can return an HTTP error until content exists. [AWS CLI distribution fields](https://docs.aws.amazon.com/cli/latest/reference/cloudfront/get-distribution.html) · [curl connection override](https://curl.se/docs/manpage.html#--connect-to)

```bash
prod_out() { terraform -chdir=environments/production output -raw "$1"; }
DISTRIBUTION_ID=$(prod_out distribution_id)
CONTENT_BUCKET=$(prod_out content_bucket)
ARCHIVE_BUCKET=$(prod_out archive_bucket)
ORIGIN=$(prod_out content_origin)
aws cloudfront wait distribution-deployed --id "$DISTRIBUTION_ID"
aws cloudfront get-distribution --id "$DISTRIBUTION_ID" > "$PRIVATE/distribution.json"
EDGE=$(jq -er '.Distribution.DomainName' "$PRIVATE/distribution.json")
CERT_ARN=$(jq -er '.Distribution.DistributionConfig.ViewerCertificate.ACMCertificateArn' "$PRIVATE/distribution.json")
aws acm describe-certificate --region us-east-1 --certificate-arn "$CERT_ARN" |
  jq -e '.Certificate | .Status=="ISSUED" and (.SubjectAlternativeNames | index("confluxor.io")!=null and index("www.confluxor.io")!=null)' >/dev/null
for host in confluxor.io www.confluxor.io; do
  curl --silent --show-error --head --connect-to "$host:443:$EDGE:443" \
    "https://$host/features/?v=1&v=2" > "$PRIVATE/$host.headers"
done
```

Inspect the WWW permanent Location, both aliases and the expected TLS configuration. Confirm both regional evidence and edge alarm SNS subscriptions in the owner mailbox. Verify each subscriber in Billing → Budgets. Check for four thresholds, the expected dollar limit, and an active SNS subscription ARN. The logs may take time to arrive. After authorised test traffic, verify recent CloudFront access logs, S3 content/archive logs and separate state-bucket audit logs, and check their 30-day retention. Exercise the encrypted SNS alarm delivery under explicit authority.

```bash
aws budgets describe-budget --region us-east-1 --account-id "$AWS_ACCOUNT" \
  --budget-name "$PREFIX-account-monthly" --query 'Budget.[BudgetLimit,TimeUnit]'
aws budgets describe-notifications-for-budget --region us-east-1 --account-id "$AWS_ACCOUNT" \
  --budget-name "$PREFIX-account-monthly" --query 'Notifications[].[NotificationType,Threshold,ThresholdType]'
aws sns list-subscriptions-by-topic --region eu-west-2 \
  --topic-arn "arn:aws:sns:eu-west-2:$AWS_ACCOUNT:$PREFIX-evidence-access" --query 'Subscriptions[].SubscriptionArn' > "$PRIVATE/evidence-subscriptions.json"
aws sns list-subscriptions-by-topic --region us-east-1 \
  --topic-arn "arn:aws:sns:us-east-1:$AWS_ACCOUNT:$PREFIX-alerts" --query 'Subscriptions[].SubscriptionArn'
```

**GitHub activation is a separate future administrative action.** Both website workflow files must first be reviewed and made dispatchable on the default branch through a separately authorised website workflow registration. Product workflows retain their prior states. Read `oidc.before.json` and coordinate every existing repo OIDC consumer before changing the repository-wide subject. The IAM trust requires an immutable subject, exact personal owner ID, manual event, main publication workflow path, and immutable reusable delivery workflow ref. Submit the following OIDC change only under explicit repository-administration approval. [GitHub repository OIDC settings](https://docs.github.com/en/rest/actions/oidc#set-the-customization-template-for-an-oidc-subject-claim-for-a-repository)

```bash
CONTROLLER_BRANCH=main
read -rp 'Independently reviewed reusable delivery workflow commit: ' CONTROLLER_SHA
OWNER_ID=$(gh api "repos/$GH_REPO" --jq '.owner.id')
REPO_ID=$(gh api "repos/$GH_REPO" --jq '.id')
[[ "$(gh api user --jq '.id')" = "$OWNER_ID" ]]
git show "$CONTROLLER_SHA:.github/workflows/website-delivery.yml" >/dev/null
git show main:.github/workflows/website-publish.yml | grep -F "uses: $GH_REPO/.github/workflows/website-delivery.yml@$CONTROLLER_SHA"
gh api -X PUT "repos/$GH_REPO/actions/oidc/customization/sub" --input - <<'JSON'
{"use_default":false,"use_immutable_subject":true,"include_claim_keys":["repo","actor_id","event_name","workflow_ref","workflow_sha"]}
JSON
jq --arg a "$OWNER_ID" --arg r "$REPO_ID" --arg b "$CONTROLLER_BRANCH" --arg s "$CONTROLLER_SHA" \
  '.deployment={owner_actor_id:$a,repository_id:$r,repository_name:"orchestrix",controller_branch:$b,controller_sha:$s}' \
  "$PRIVATE/production.tfvars.json" > "$PRIVATE/identity.tfvars.json"
```

Prepare the [owner-managed OIDC deployment role and review its two declarative imports](../infra/iam/SERVICE-ROLES.md#2-after-the-verified-hosting-distribution-exists). Inspect trust, attached permissions and the role simulator results before enabling publication.

```bash
cp "$PRIVATE/identity.tfvars.json" "$PRIVATE/production.tfvars.json"
prod_plan "$PRIVATE/identity.plan"
read -rp 'Owner-approved identity plan SHA-256: ' IDENTITY_SHA
prod_apply "$PRIVATE/identity.plan" "$IDENTITY_SHA"
DEPLOY_ROLE=$(prod_out deployment_role_arn)
python3 -B ../deployment/check_role.py --role "$DEPLOY_ROLE" --bucket "$CONTENT_BUCKET" \
  --archive "$ARCHIVE_BUCKET" --distribution "$DISTRIBUTION_ID"
gh variable set WEBSITE_DEPLOY_ROLE_ARN -R "$GH_REPO" -b "$DEPLOY_ROLE"
gh variable set WEBSITE_CONTENT_BUCKET -R "$GH_REPO" -b "$CONTENT_BUCKET"
gh variable set WEBSITE_ARCHIVE_BUCKET -R "$GH_REPO" -b "$ARCHIVE_BUCKET"
gh variable set WEBSITE_DISTRIBUTION_ID -R "$GH_REPO" -b "$DISTRIBUTION_ID"
gh variable set WEBSITE_AWS_REGION -R "$GH_REPO" -b eu-west-2
```

For the deferred repository rename, see the [OIDC migration procedure](../infra/iam/SERVICE-ROLES.md#future-github-repository-rename).

## 7. Qualify the exact artifact, approve cutover and publish

For the owner-approved Confluxor brand, capture proposed images from `web/` using `npm run review:native`. Review the candidate images and commit the reviewed references separately from the historical images. Run `(cd "$REPO/web" && bash scripts/qualify-native.sh)` on the native Darwin ARM64 reference host from that clean commit. The combined gate requires all mandatory infrastructure and website checks, including all browser cases, with zero failures, skips or blocked cases. Verify `2026-12-20T23:59:59Z` in `web/src/config/launch.json`, the London display and Coming Soon after expiry. With separate private Actions compute authority, qualify the final content commit and inspect its immutable artifact before authorising publication.

```bash
read -rp 'Final reviewed website commit: ' REVISION
# Run from the exact clean repository root after native qualification.
python3 -B - "$PRIVATE/qualification-inputs.json" <<'PYTHON'
import sys
from pathlib import Path
sys.path.insert(0, "web/deployment")
from maintain import json_bytes, load_candidate, save_blob, sha
revision, artifact, archive, receipt = load_candidate(Path("web/.reports/prelaunch"))
Path(sys.argv[1]).write_bytes(json_bytes(dict(
    revision=revision, artifact_sha=artifact, receipt_sha=sha(receipt),
    artifact_blob=save_blob(archive.read_bytes()), receipt_blob=save_blob(receipt))))
PYTHON
test "$(jq -er .revision "$PRIVATE/qualification-inputs.json")" = "$REVISION"
gh workflow run website-qualify.yml -R "$GH_REPO" --ref main --json < "$PRIVATE/qualification-inputs.json"
read -rp 'Exact qualification run ID: ' QUALIFY_RUN
gh run watch "$QUALIFY_RUN" -R "$GH_REPO" --exit-status
gh run download "$QUALIFY_RUN" -R "$GH_REPO" -n "website-$REVISION" -D "$PRIVATE/release-$REVISION"
(cd "$PRIVATE/release-$REVISION" && shasum -a 256 -c SHA256SUMS)
DIGEST=$(jq -er .artifact_sha "$PRIVATE/qualification-inputs.json")
```

Review and approve staging of this exact envelope. A client deliberately targeting the new edge with the production TLS name could read it after upload. Routine DNS continues to serve the old website. The raw distribution hostname returns 403. The owner dispatches `stage`, watches the exact run, and retains the frozen revision and ZIP digest. The content role has no DNS authority.

```bash
gh variable set WEBSITE_PUBLICATION_ENABLED -R "$GH_REPO" -b true
gh workflow run website-publish.yml -R "$GH_REPO" --ref "$CONTROLLER_BRANCH" \
  -f operation=stage -f revision="$REVISION" -f digest="$DIGEST" \
  -f qualification_run="$QUALIFY_RUN" -f approval="approve stage confluxor.io $REVISION $DIGEST"
read -rp 'Exact stage run ID: ' STAGE_RUN
gh run watch "$STAGE_RUN" -R "$GH_REPO" --exit-status
```

### Observe delivery and plan the traffic change

Resolve the production outputs with the infrastructure profile. Give the separate audit session the scoped read permissions in the [log verifier](../infra/FINDINGS.md#verify-actual-cloudfront-v2-delivery). Use a clean profile-based shell as in step 1. The probe bypasses public DNS for the TCP connection and retains the actual TLS name. Allow first delivery to arrive. A receipt older than 24 hours requires a fresh probe and fresh traffic plan.

```bash
EDGE_LOG_DELIVERY_ID=$(prod_out edge_log_delivery_id)
EDGE_LOG_BUCKET=$(prod_out edge_log_bucket)
EVIDENCE_KMS_KEY_ARN=$(terraform -chdir=bootstrap output -raw evidence_kms_key_arn)
AWS_CONFIG_FILE="$LOG_CONFIG" AWS_PROFILE="$LOG_PROFILE" python3 -B tools/verify_edge_logs.py --delivery-id "$EDGE_LOG_DELIVERY_ID" \
  --distribution-id "$DISTRIBUTION_ID" --bucket "$EDGE_LOG_BUCKET" --account "$AWS_ACCOUNT" \
  --region eu-west-2 --kms-key-arn "$EVIDENCE_KMS_KEY_ARN" --receipt "$PRIVATE/edge-log.json"
python3 -B tools/cutover.py plan --zone "$CF_ZONE" --cf-account "$CF_ACCOUNT" --edge "$EDGE" \
  --region eu-west-2 --account "$AWS_ACCOUNT" --distribution "$DISTRIBUTION_ID" --bucket "$CONTENT_BUCKET" \
  --archive "$ARCHIVE_BUCKET" --revision "$REVISION" --digest "$DIGEST" --delivery-id "$EDGE_LOG_DELIVERY_ID" \
  --log-bucket "$EDGE_LOG_BUCKET" --kms-key-arn "$EVIDENCE_KMS_KEY_ARN" --log-receipt "$PRIVATE/edge-log.json" \
  --plan "$PRIVATE/traffic.json"
```

Review the plan's revision, digest, edge, account/zone, prior A/AAAA/CNAME records and full rollback values, including absent hosts and TTLs. Verify the old service remains ready for rollback. Verify CNAME compatibility with coexisting apex and WWW records, wildcard routing and provider features. The normal procedure refuses proxied/managed addresses, delegated WWW and HTTPS/SVCB routing. Preserve unrelated records. Freeze other DNS writers because the API has no compare-and-swap against concurrent administrator edits.

## 8. Activate and verify public delivery

The following is a separate owner decision for the exact traffic plan. The controller re-reads correlated versioned evidence with the audit profile and verifies the exact frozen artifact, every origin object, OAC, TLS, headers, HTTP status and unavailable channels. It checks current DNS against the saved snapshot immediately before submitting one Cloudflare transaction for just the two address names. Multiple A/AAAA predecessors can be restored. Cloudflare commits the batch centrally, while authoritative and recursive answers can propagate at different times. The independent post-check verifies effective Cloudflare records and performs real HTTPS checks using ordinary DNS immediately after submission. [Cloudflare batch semantics](https://developers.cloudflare.com/dns/manage-dns-records/how-to/batch-record-changes/)

```bash
read -rp 'Owner-approved website traffic plan SHA-256: ' TRAFFIC_SHA
python3 -B tools/cutover.py activate --plan "$PRIVATE/traffic.json" --owner-approved-sha256 "$TRAFFIC_SHA" \
  --log-receipt "$PRIVATE/edge-log.json" --log-profile "$LOG_PROFILE" --log-config "$LOG_CONFIG" --receipt "$PRIVATE/public-check.json"
```

If the command exits nonzero after submission, inspect Cloudflare, authoritative servers and the old TTL before acting. Keep the stage frozen. For delayed recursive propagation, `tools/cutover.py verify --plan "$PRIVATE/traffic.json" --owner-approved-sha256 "$TRAFFIC_SHA" --receipt "$PRIVATE/public-recheck.json"` retries read-only verification. Check both names from additional approved resolver locations. For service failure use the separately approved DNS restoration in step 9. After public verification, the owner finalises the existing stage and adopts the records in Terraform:

```bash
gh workflow run website-publish.yml -R "$GH_REPO" --ref "$CONTROLLER_BRANCH" \
  -f operation=activate -f revision="$REVISION" -f digest="$DIGEST" \
  -f approval="approve activate confluxor.io $REVISION $DIGEST"
read -rp 'Exact activation run ID: ' ACTIVE_RUN
gh run watch "$ACTIVE_RUN" -R "$GH_REPO" --exit-status
jq '.manage_site_records=true' "$PRIVATE/production.tfvars.json" > "$PRIVATE/adopt.tfvars.json"
for HOST in confluxor.io www.confluxor.io; do
  RECORD_ID=$(cf_read "https://api.cloudflare.com/client/v4/zones/$CF_ZONE/dns_records?type=CNAME&name=$HOST" |
    jq -er --arg h "$HOST" --arg dst "$EDGE" '[.result[]|select(.name==$h and .content==$dst and .proxied==false)]|select(length==1)|.[0].id')
  terraform -chdir=environments/production import -var-file="$PRIVATE/adopt.tfvars.json" \
    "cloudflare_dns_record.site[\"$HOST\"]" "$CF_ZONE/$RECORD_ID"
done
cp "$PRIVATE/adopt.tfvars.json" "$PRIVATE/production.tfvars.json"
prod_plan "$PRIVATE/adopt-check.plan"
```

Require a no-change plan for both adopted traffic records. A direct production apply that would create or alter them is rejected by the operator helper. Keep the saved plan and records for rollback. Routine content deployments use `publish` only after successful activation.

## 9. Roll back the affected layer

For a traffic incident, retain the staged/new edge and old origin throughout DNS cache expiry. With a separate owner decision, restore only the previously recorded routing records and verify old DNS/HTTP service. The controller compares live routes with both known states and refuses unexpected drift. After rollback, reconcile the two Terraform state bindings under explicit authority before any new infrastructure apply. In particular, keep `manage_site_records=false` and remove stale bindings through reviewed state operations when control has returned to the previous service. Registrar NS/DS rollback is a separate operation. [Delegation rollback](../infra/DNS.md#dns-rollback)

```bash
python3 -B tools/cutover.py restore --plan "$PRIVATE/traffic.json" --owner-approved-sha256 "$TRAFFIC_SHA" \
  --authorise-restore confluxor.io --receipt "$PRIVATE/restored-traffic.json"
```

For a failed content check the controller automatically restores the previous verified envelope and invalidates the CDN. On first deployment with no predecessor it withdraws staged files and verifies unavailability. For an explicit rollback, obtain the previous digest and its source revision from the private versioned journal and archived manifest. With exact owner approval:

```bash
aws s3api get-object --region eu-west-2 --expected-bucket-owner "$AWS_ACCOUNT" \
  --bucket "$ARCHIVE_BUCKET" --key control/current.json "$PRIVATE/journal.json" >/dev/null
PREVIOUS_DIGEST=$(jq -er '.previous | select(type=="string" and test("^[0-9a-f]{64}$"))' "$PRIVATE/journal.json")
aws s3api get-object --region eu-west-2 --expected-bucket-owner "$AWS_ACCOUNT" --bucket "$ARCHIVE_BUCKET" \
  --key "releases/$PREVIOUS_DIGEST.zip" "$PRIVATE/previous.zip" >/dev/null
[[ "$(shasum -a 256 "$PRIVATE/previous.zip" | cut -d' ' -f1)" = "$PREVIOUS_DIGEST" ]]
PREVIOUS_REVISION=$(unzip -p "$PRIVATE/previous.zip" manifest.json | jq -er '.revision')
gh workflow run website-publish.yml -R "$GH_REPO" --ref "$CONTROLLER_BRANCH" \
  -f operation=rollback -f revision="$PREVIOUS_REVISION" -f digest="$PREVIOUS_DIGEST" \
  -f approval="approve rollback confluxor.io $PREVIOUS_REVISION $PREVIOUS_DIGEST"
```

For an interrupted transaction confirm the prior runner has stopped and follow the controller's exact pending `recover` procedure. For a first-site outage, restore the previous apex/WWW RRsets under specific DNS authority. Reverting the registrar nameservers is a separate operation with DS/TTL checks. Infrastructure rollback requires a fresh private plan against current protected state and owner approval for its digest. Restore damaged state using the verified lineage, version, state KMS key and independent backup. Preserve the old host and DNS until end-to-end recovery and mail checks pass. [DNS rollback](../infra/DNS.md#dns-rollback) · [Infrastructure recovery](../infra/README.md#recovery-and-control-boundaries) · [Content recovery](../deployment/README.md#rollback-and-incident-recovery)
