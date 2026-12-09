# Website service permissions and generated resource IDs

Use this reference at the resource enrolment steps of the owner IAM bootstrap. Run the following examples from `web/infra` with the dedicated infrastructure profile after the corresponding saved plan has received approval. Cloudflare credentials, state recovery and GitHub deployment use their separately defined authorities.

## Enrol the distribution before configuring log delivery

1. Apply the approved certificate validation plan. Verify DNS validation, issuance, the apex and WWW names in us-east-1.
2. Plan the initial hosting graph with `operate.py plan-site`. Its fixed target is `module.site`, including its WAF and certificate dependencies. Review the saved plan and apply it only under the normal exact-digest procedure. This stage establishes the private origin, routing function, OAC, cache and header policies, and the distribution with its approved certificate. Public traffic stays on the previous destination.
3. Extract the generated IDs locally. Compare the AWS and state records to the approved aliases, origin bucket, OAC name, certificate names, cache policy and header policy names. Review each ARN's account before binding its ID. Use the resulting JSON object as `edge_ids` in the private bootstrap configuration. Re-render and have the owner update the owner IAM root. The subsequent approved full production plan can attach CloudFront v2 delivery to this exact distribution.
4. After the full hosting apply, repeat the extraction to enrol the delivery ID. Verify its source and destination against the exact website distribution and evidence bucket. Re-render the owner IAM root. This grants the independent audit reader the four metadata reads used by the correlated log probe and removes creation-only permissions for enrolled resources. Correlated log delivery remains mandatory before traffic activation.

```bash
python3 tools/operate.py plan-site production --aws-account "$AWS_ACCOUNT" --state-bucket "$STATE_BUCKET" \
  --vars "$PRIVATE/production.tfvars.json" --plan "$PRIVATE/site.plan"
terraform -chdir=environments/production show "$PRIVATE/site.plan"
```

The following inventory is read-only. Use a private shell with pipe failure propagation. Terraform's JSON stream can contain sensitive state. The displayed file contains the selected website resource IDs only.

```bash
set -o pipefail
umask 077
terraform -chdir=environments/production show -json |
  jq -e '
    def resources: .resources[]?, (.child_modules[]? | resources);
    [.values.root_module | resources | {key: .address, value: .values.id}] | from_entries as $ids |
    {
      distribution: $ids["module.site.aws_cloudfront_distribution.site"],
      origin_access_control: $ids["module.site.aws_cloudfront_origin_access_control.site"],
      cache_policy: $ids["module.site.aws_cloudfront_cache_policy.origin"],
      headers_policy: $ids["module.site.aws_cloudfront_response_headers_policy.security"],
      certificate: ($ids["aws_acm_certificate.viewer"] | split("/") | last),
      delivery: $ids["module.monitoring.aws_cloudwatch_log_delivery.edge"]
    } | with_entries(select(.value != null)) |
    select(has("distribution") and has("origin_access_control") and has("cache_policy") and has("headers_policy") and has("certificate"))
  ' > "$PRIVATE/edge-ids.json"
```

Imported and recovered resources follow the same identity check. A missing object in state calls for reconciliation with AWS and the archive. Reopening a create window or approving a new ID requires an owner-reviewed change. Content rollback uses the existing distribution. Infrastructure rollback uses a new saved plan restoring the previous reviewed configuration. Replacement and deletion require separate recovery review.

## Verify signed CloudTrail evidence

After an approved evidence access and AWS delivery of the corresponding hourly digest, use the independent audit profile. Supply the known website trail ARN, evidence bucket and UTC validation interval in the private terminal. Specifying the bucket and prefix avoids account-wide trail discovery. AWS CLI retrieves the bucket location, regional public signing keys, digest and log objects. An empty interval can exit zero, so verify that the summary reports positive counts of valid digest **and** log files and zero invalid files. Match the relevant access event to the verified interval.

```bash
aws --profile "$AUDIT_PROFILE" --region eu-west-2 cloudtrail validate-logs \
  --trail-arn "$LOG_ACCESS_TRAIL_ARN" --s3-bucket "$EVIDENCE_BUCKET" --s3-prefix trail \
  --start-time "$VALIDATION_START_UTC" --end-time "$VALIDATION_END_UTC"
```

[AWS CLI validation implementation at 2.43.1](https://github.com/aws/aws-cli/blob/2.43.1/awscli/customizations/cloudtrail/validation.py) · [CloudTrail validation command](https://docs.aws.amazon.com/cli/latest/reference/cloudtrail/validate-logs.html)

## Terraform service calls

| Terraform resources                                                | Required operations and scope                                                                                                                                                                                                                                                                                                                                                                                                                                                              |
| ------------------------------------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| CloudFront distribution, function, OAC, cache and response headers | Initial creation uses five individual actions that lack resource-level IAM support. The provider sends its empty tag list using CreateDistributionWithTags. Its dependent TagResource permission accepts empty tag context only. Initial read-back of generated objects uses the matching account and resource type. Exact enrolment narrows read-back, enables updates on only those IDs and withdraws creation. The routing function is always name-scoped for read, publish and update. |
| ACM certificate and validation                                     | DNS validation requests can name only confluxor.io and www.confluxor.io in us-east-1. Read-back and tags use regional certificate ARNs. Binding the issued certificate ID removes the request grant. ACM handles renewal through the retained DNS records.                                                                                                                                                                                                                                 |
| WAFv2 web ACL                                                      | The exact global ACL name in us-east-1 bounds creation, update and read. The origin and rule group configuration needs no regional WAF association, sample access or managed rule subscriptions.                                                                                                                                                                                                                                                                                           |
| CloudWatch Logs v2 source, destination and delivery                | PutDeliverySource requires the exact captured distribution ARN. The destination is restricted to the evidence bucket ARN. CreateDelivery names the website source and destination and must initially allow the service-generated delivery ID. Updating delivery configuration and obtaining the audit grant require the actual ID. The evidence bucket policy independently allows the delivery service.                                                                                   |
| EventBridge, SNS and CloudWatch alarm                              | The regional rule target must be the encrypted evidence-access topic. The edge 5xx alarm points to the edge alerts topic. Subscription creation requires the privately approved email and email protocol. Only the two named topics, one rule and one alarm have management grants. A separately constrained PassRole allows EventBridge to use its dedicated publisher role.                                                                                                              |
| AWS Budgets                                                        | ViewBudget and ModifyBudget apply to the named account-wide monthly budget. ModifyBudget also covers subscriber/notification changes and could delete that single budget. AWS offers coarse authorization here. The operator rejects deletion plans, and the owner controls write windows. Existing billing settings and account-wide services belong to the account owner.                                                                                                                |
| CloudTrail                                                         | Create, update, start logging and event-selector management are limited to the website trail. DescribeTrails/ListTrails allow discovery, GetTrailStatus and GetEventSelectors allow read-only coverage checks across trail home regions in the approved account. Organisation trail permissions or inaccessible evidence may require the account audit owner's attestation.                                                                                                                |

The code follows the API calls used in AWS provider 6.30.0. Its apply actions reflect the current Terraform graph. New resource classes, destructive changes and an actual AccessDenied result should be reconciled to the named operation and resource before extending privileges. For first-use account service roles, the owner checks the exact AWS service prerequisite. The website operator has no general ability to create them. The DNS-only Cloudflare zone and registrar do not use AWS IAM credentials.

[Provider source at the locked tag](https://github.com/hashicorp/terraform-provider-aws/tree/v6.30.0/internal/service) · [AWS programmatic service authorization reference](https://docs.aws.amazon.com/service-authorization/latest/reference/service-reference.html) · [CloudFront IAM actions](https://docs.aws.amazon.com/service-authorization/latest/reference/list_cloudfront.html) · [CloudWatch Logs IAM actions](https://docs.aws.amazon.com/service-authorization/latest/reference/list_logs.html) · [CloudFront standard logging v2](https://docs.aws.amazon.com/AmazonCloudFront/latest/DeveloperGuide/standard-logging.html) · [Budgets permissions](https://docs.aws.amazon.com/service-authorization/latest/reference/list_budgets.html)
