mock_provider "aws" {}
mock_provider "aws" { alias = "edge" }
mock_provider "cloudflare" {
  mock_data "cloudflare_zone" {
    defaults = {
      id      = "11111111111111111111111111111111"
      name    = "example.test"
      type    = "full"
      account = { id = "22222222222222222222222222222222" }
    }
  }
}
variables {
  domain                = "example.test"
  account_id            = "111111111111"
  cloudflare_account_id = "22222222222222222222222222222222"
  zone_id               = "11111111111111111111111111111111"
  audit_reader_roles    = ["arn:aws:iam::111111111111:role/audit-reader"]
  notification_email    = "test@example.invalid"
  prefix                = "example-pub"
}
run "initial_plan" {
  override_resource {
    target          = aws_wafv2_web_acl.edge
    override_during = plan
    values          = { arn = "arn:aws:wafv2:us-east-1:111111111111:global/webacl/example/00000000-0000-0000-0000-000000000010" }
  }
  override_resource {
    target          = module.monitoring.aws_kms_key.alerts
    override_during = plan
    values          = { arn = "arn:aws:kms:us-east-1:111111111111:key/00000000-0000-0000-0000-000000000002" }
  }
  override_resource {
    target          = module.monitoring.aws_sns_topic.ops
    override_during = plan
    values          = { arn = "arn:aws:sns:us-east-1:111111111111:example-pub-alerts" }
  }
  override_resource {
    target          = module.site.module.archive.aws_s3_bucket.this
    override_during = plan
    values          = { id = "example-pub-archive", arn = "arn:aws:s3:::example-pub-archive" }
  }
  override_resource {
    target          = module.site.module.content.aws_s3_bucket.this
    override_during = plan
    values          = { id = "example-pub-content", arn = "arn:aws:s3:::example-pub-content" }
  }
  override_resource {
    target          = module.monitoring.module.logs.aws_s3_bucket.this
    override_during = plan
    values          = { id = "example-pub-logs", arn = "arn:aws:s3:::example-pub-logs" }
  }
  command = plan
  assert {
    condition     = length(cloudflare_dns_record.site) == 0 && length(module.deployment) == 0 && length(cloudflare_zone_dnssec.signing) == 0
    error_message = "Deploy trust and DNS handover must be opt-in."
  }
  assert {
    condition     = length(cloudflare_dns_record.validation) == 2 && alltrue([for r in cloudflare_dns_record.validation : !r.proxied && r.type == "CNAME"])
    error_message = "The renewable certificate requires two DNS-only validation records."
  }
}
run "public_dns" {
  command = plan
  variables {
    manage_site_records = true
    enable_dnssec       = true
  }
  assert {
    condition     = toset(keys(cloudflare_dns_record.site)) == toset(["example.test", "www.example.test"]) && alltrue([for r in cloudflare_dns_record.site : !r.proxied && r.ttl == 300 && r.type == "CNAME"]) && one(cloudflare_zone_dnssec.signing).status == "active"
    error_message = "Route exactly the approved site names and permit zone signing."
  }
}
run "zone_mismatch" {
  command = plan
  variables { cloudflare_account_id = "33333333333333333333333333333333" }
  expect_failures = [data.cloudflare_zone.approved]
}
run "distribution" {
  module { source = "../../modules/site" }
  command = plan
  variables {
    viewer_certificate_arn = "arn:aws:acm:us-east-1:111111111111:certificate/00000000-0000-0000-0000-000000000001"
    waf_arn                = "arn:aws:wafv2:us-east-1:111111111111:global/webacl/example/00000000-0000-0000-0000-000000000010"
  }
  assert {
    condition     = aws_cloudfront_distribution.site.default_cache_behavior[0].viewer_protocol_policy == "redirect-to-https" && one(aws_cloudfront_distribution.site.viewer_certificate).minimum_protocol_version == "TLSv1.2_2021" && aws_cloudfront_origin_access_control.site.signing_behavior == "always" && aws_cloudfront_origin_access_control.site.origin_access_control_origin_type == "s3"
    error_message = "TLS and signed private origin are mandatory."
  }
  assert {
    condition     = alltrue([for err in aws_cloudfront_distribution.site.custom_error_response : err.response_code == 404 && err.response_page_path == "/404.html"]) && length(aws_cloudfront_distribution.site.custom_error_response) == 2
    error_message = "Missing objects must return the error page as 404."
  }
  assert {
    condition     = !strcontains(local.headers["Content-Security-Policy"], "unsafe-") && local.headers["X-Frame-Options"] == "DENY" && local.headers["X-Content-Type-Options"] == "nosniff" && length(aws_cloudfront_response_headers_policy.security.custom_headers_config) == 1 && aws_cloudfront_cache_policy.origin.min_ttl == 0
    error_message = "Origin caching policy and protected headers must remain effective."
  }
}
run "role" {
  module { source = "../../modules/identity" }
  command = plan
  variables {
    content_arn      = "arn:aws:s3:::example-content"
    archive_arn      = "arn:aws:s3:::example-archive"
    distribution_arn = "arn:aws:cloudfront::111111111111:distribution/EXAMPLE"
    deployment = {
      owner_actor_id      = "635129"
      repository_owner_id = "373548068"
      repository_name     = "confluxor"
      repository_id       = "1481393647"
      controller_branch   = "main"
      controller_sha      = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    }
  }
  assert {
    condition     = jsondecode(aws_iam_role.content.assume_role_policy).Statement[0].Condition.StringLike["token.actions.githubusercontent.com:sub"] == "repo:Confluxor@373548068/confluxor@1481393647:actor_id:635129:event_name:workflow_dispatch:workflow_ref:Confluxor/confluxor/.github/workflows/website-publish.yml@refs/heads/main:workflow_sha:????????????????????????????????????????" && jsondecode(aws_iam_role.content.assume_role_policy).Statement[0].Condition.StringEquals["token.actions.githubusercontent.com:job_workflow_ref"] == "Confluxor/confluxor/.github/workflows/website-delivery.yml@aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    error_message = "Only the approved organisation, repository, actor, manual event and exact workflow can assume the role."
  }
  assert {
    condition     = toset(flatten([for s in jsondecode(aws_iam_role_policy.content.policy).Statement : s.Action])) == toset(["s3:GetObject", "s3:PutObject", "s3:DeleteObject", "s3:ListBucket", "cloudfront:CreateInvalidation", "cloudfront:GetInvalidation", "cloudfront:GetDistribution"]) && toset(flatten([for s in jsondecode(aws_iam_role_policy.content.policy).Statement : s.Resource])) == toset(["arn:aws:s3:::example-content", "arn:aws:s3:::example-content/*", "arn:aws:s3:::example-archive", "arn:aws:s3:::example-archive/releases/*", "arn:aws:s3:::example-archive/records/*", "arn:aws:s3:::example-archive/control/current.json", "arn:aws:cloudfront::111111111111:distribution/EXAMPLE"])
    error_message = "Routine deployment actions and targets must stay inside the exact approved inventory."
  }
}

run "reject_unsuitable_rate_window" {
  command = plan
  variables { waf_requests_per_five_minutes = 9 }
  expect_failures = [var.waf_requests_per_five_minutes]
}

run "deployment_role_cannot_read_logs" {
  command = plan
  variables { audit_reader_roles = ["arn:aws:iam::111111111111:role/example-pub-deployment-role"] }
  expect_failures = [var.audit_reader_roles]
}
