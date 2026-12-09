provider "aws" {
  region              = var.region
  allowed_account_ids = [var.account_id]
}
provider "aws" {
  alias               = "edge"
  region              = "us-east-1"
  allowed_account_ids = [var.account_id]
}
data "cloudflare_zone" "approved" {
  zone_id = var.zone_id
  lifecycle {
    postcondition {
      condition     = self.name == var.domain && self.account.id == var.cloudflare_account_id && self.type == "full"
      error_message = "The zone name, account or authority type differs from owner configuration."
    }
  }
}
resource "aws_acm_certificate" "viewer" {
  provider                  = aws.edge
  domain_name               = var.domain
  subject_alternative_names = ["www.${var.domain}"]
  validation_method         = "DNS"
  lifecycle { create_before_destroy = true }
}
locals {
  validation = { for option in aws_acm_certificate.viewer.domain_validation_options : option.domain_name => option }
}
resource "cloudflare_dns_record" "validation" {
  for_each   = toset([var.domain, "www.${var.domain}"])
  zone_id    = var.zone_id
  name       = trimsuffix(local.validation[each.key].resource_record_name, ".")
  type       = "CNAME"
  content    = trimsuffix(local.validation[each.key].resource_record_value, ".")
  ttl        = var.ttl
  proxied    = false
  depends_on = [data.cloudflare_zone.approved]
  lifecycle { prevent_destroy = true }
}
resource "aws_acm_certificate_validation" "viewer" {
  provider                = aws.edge
  certificate_arn         = aws_acm_certificate.viewer.arn
  validation_record_fqdns = [for record in cloudflare_dns_record.validation : record.name]
}
module "site" {
  source                 = "../../modules/site"
  prefix                 = var.prefix
  domain                 = var.domain
  waf_arn                = aws_wafv2_web_acl.edge.arn
  viewer_certificate_arn = aws_acm_certificate_validation.viewer.certificate_arn
}
resource "cloudflare_dns_record" "site" {
  for_each   = var.manage_site_records ? toset([var.domain, "www.${var.domain}"]) : toset([])
  zone_id    = var.zone_id
  name       = each.key
  content    = module.site.distribution_host
  type       = "CNAME"
  ttl        = var.ttl
  proxied    = false
  depends_on = [data.cloudflare_zone.approved]
  lifecycle { prevent_destroy = true }
}
resource "cloudflare_zone_dnssec" "signing" {
  count      = var.enable_dnssec ? 1 : 0
  zone_id    = var.zone_id
  status     = "active"
  depends_on = [data.cloudflare_zone.approved]
  lifecycle { prevent_destroy = true }
}
module "monitoring" {
  source             = "../../modules/monitoring"
  providers          = { aws = aws.edge, aws.storage = aws }
  account_id         = var.account_id
  distribution_arn   = module.site.distribution_arn
  distribution_id    = module.site.distribution_id
  prefix             = var.prefix
  notification_email = var.notification_email
  budget_usd         = var.budget_usd
  audit_reader_roles = var.audit_reader_roles
}
module "deployment" {
  count            = var.deployment == null ? 0 : 1
  source           = "../../modules/identity"
  account_id       = var.account_id
  prefix           = var.prefix
  deployment       = var.deployment
  content_arn      = module.site.content_arn
  archive_arn      = module.site.archive_arn
  distribution_arn = module.site.distribution_arn
}
output "content_bucket" { value = module.site.content_bucket }
output "archive_bucket" { value = module.site.archive_bucket }
output "content_origin" { value = module.site.content_origin }
output "distribution_id" { value = module.site.distribution_id }
output "deployment_role_arn" { value = one(module.deployment[*].role_arn) }
output "dnssec_ds" { value = one(cloudflare_zone_dnssec.signing[*].ds) }

resource "aws_s3_bucket_logging" "site" {
  for_each = {
    content = module.site.content_bucket
    archive = module.site.archive_bucket
  }
  bucket        = each.value
  target_bucket = module.monitoring.logs_bucket
  target_prefix = "s3/${each.key}/"
}

output "edge_log_delivery_id" { value = module.monitoring.delivery_id }
output "edge_log_bucket" { value = "${var.prefix}-evidence" }

# These imports become active after the owner has installed the pinned service role.
import {
  for_each = var.deployment == null ? {} : { owner = 0 }
  to       = module.deployment[each.value].aws_iam_role.content
  id       = "${var.prefix}-deployment-role"
}
import {
  for_each = var.deployment == null ? {} : { owner = 0 }
  to       = module.deployment[each.value].aws_iam_role_policy.content
  id       = "${var.prefix}-deployment-role:publish-static-output"
}
