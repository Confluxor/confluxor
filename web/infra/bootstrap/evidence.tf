variable "prefix" {
  type        = string
  description = "Same globally unique website prefix used by the production root."
  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{3,35}[a-z0-9]$", var.prefix))
    error_message = "Use the exact production bucket prefix."
  }
}
variable "audit_key_admin_roles" {
  type        = set(string)
  description = "Exact same-account roles that manage the evidence key. Use the independent website key custodian."
  validation {
    condition     = length(var.audit_key_admin_roles) >= 1 && alltrue([for arn in var.audit_key_admin_roles : can(regex("^arn:aws:iam::${var.account_id}:role/[a-zA-Z0-9+=,.@_/-]+$", arn))])
    error_message = "Specify one or more same-account evidence key administration role ARNs."
  }
}
variable "audit_reader_roles" {
  type        = set(string)
  description = "Independent read-only audit roles. Include the principal used to verify actual log delivery."
  validation {
    condition     = length(var.audit_reader_roles) >= 1 && alltrue([for arn in var.audit_reader_roles : can(regex("^arn:aws:iam::${var.account_id}:role/[a-zA-Z0-9+=,.@_/-]+$", arn)) && arn != "arn:aws:iam::${var.account_id}:role/${var.prefix}-deployment-role"]) && length(setintersection(var.audit_reader_roles, var.audit_key_admin_roles)) == 0
    error_message = "Audit readers must be exact same-account roles disjoint from key administrators."
  }
}
locals {
  evidence_bucket   = "${var.prefix}-evidence"
  evidence_arn      = "arn:aws:s3:::${local.evidence_bucket}"
  trail_name        = "${var.prefix}-log-access"
  trail_arn         = "arn:aws:cloudtrail:${var.region}:${var.account_id}:trail/${local.trail_name}"
  edge_prefix       = "AWSLogs/${var.account_id}/CloudFront/"
  edge_source       = "arn:aws:logs:us-east-1:${var.account_id}:delivery-source:${var.prefix}-access"
  reader_roles      = sort(tolist(var.audit_reader_roles))
  audit_prefixes    = [local.edge_prefix, "trail/AWSLogs/${var.account_id}/"]
  key_admin_actions = ["kms:DescribeKey", "kms:GetKeyPolicy", "kms:GetKeyRotationStatus", "kms:ListResourceTags", "kms:PutKeyPolicy", "kms:UpdateKeyDescription", "kms:EnableKeyRotation"]
}
resource "aws_kms_key" "evidence" {
  description             = "CloudFront viewer logs and signed object access records"
  enable_key_rotation     = true
  deletion_window_in_days = 30
  lifecycle { prevent_destroy = true }
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      { Sid = "Custodians", Effect = "Allow", Principal = { AWS = sort(tolist(var.audit_key_admin_roles)) }, Action = local.key_admin_actions, Resource = "*" },
      { Sid = "TerraformKeyMetadata", Effect = "Allow", Principal = { AWS = "arn:aws:iam::${var.account_id}:role/confluxor-website-infrastructure-role" }, Action = ["kms:DescribeKey", "kms:GetKeyPolicy", "kms:GetKeyRotationStatus", "kms:ListResourceTags"], Resource = "*" },
      # Restrict the recovery grant to the actual account principal. Do not delegate key use to account IAM.
      { Sid = "RootRecovery", Effect = "Allow", Principal = { AWS = "arn:aws:iam::${var.account_id}:root" }, Action = local.key_admin_actions, Resource = "*", Condition = { StringEquals = { "aws:PrincipalType" = "Account" } } },
      { Sid = "ReadEvidenceThroughS3", Effect = "Allow", Principal = { AWS = local.reader_roles }, Action = "kms:Decrypt", Resource = "*",
      Condition = { StringEquals = { "kms:ViaService" = "s3.${var.region}.amazonaws.com" }, StringLike = { "kms:EncryptionContext:aws:s3:arn" = "${local.evidence_arn}/*" } } },
      { Sid    = "PublishAlertThroughSNS", Effect = "Allow", Principal = { AWS = aws_iam_role.evidence_alert.arn },
        Action = ["kms:Decrypt", "kms:GenerateDataKey"], Resource = "*",
      Condition = { StringEquals = { "kms:ViaService" = "sns.${var.region}.amazonaws.com", "kms:EncryptionContext:aws:sns:topicArn" = local.alert_topic_arn } } },
      { Sid    = "EdgeDelivery", Effect = "Allow", Principal = { Service = "delivery.logs.amazonaws.com" },
        Action = ["kms:Encrypt", "kms:Decrypt", "kms:ReEncrypt*", "kms:GenerateDataKey*", "kms:DescribeKey"], Resource = "*",
      Condition = { StringEquals = { "aws:SourceAccount" = var.account_id, "aws:SourceArn" = local.edge_source } } },
      { Sid = "TrailDelivery", Effect = "Allow", Principal = { Service = "cloudtrail.amazonaws.com" }, Action = "kms:GenerateDataKey*", Resource = "*",
      Condition = { StringEquals = { "aws:SourceArn" = local.trail_arn, "kms:EncryptionContext:aws:cloudtrail:arn" = local.trail_arn } } },
      { Sid = "TrailDescribeKey", Effect = "Allow", Principal = { Service = "cloudtrail.amazonaws.com" }, Action = "kms:DescribeKey", Resource = "*",
      Condition = { StringEquals = { "aws:SourceArn" = local.trail_arn } } }
    ]
  })
}
module "evidence" {
  source    = "../modules/bucket"
  name      = local.evidence_bucket
  state_kms = { arn = aws_kms_key.evidence.arn, bucket_key_enabled = false }
  statements = jsonencode([
    { Sid = "TrailAcl", Effect = "Allow", Principal = { Service = "cloudtrail.amazonaws.com" }, Action = "s3:GetBucketAcl", Resource = local.evidence_arn,
    Condition = { StringEquals = { "aws:SourceArn" = local.trail_arn } } },
    { Sid = "TrailWrite", Effect = "Allow", Principal = { Service = "cloudtrail.amazonaws.com" }, Action = "s3:PutObject", Resource = "${local.evidence_arn}/trail/AWSLogs/${var.account_id}/*",
    Condition = { StringEquals = { "aws:SourceArn" = local.trail_arn, "s3:x-amz-acl" = "bucket-owner-full-control" } } },
    { Sid = "EdgeWrite", Effect = "Allow", Principal = { Service = "delivery.logs.amazonaws.com" }, Action = "s3:PutObject", Resource = "${local.evidence_arn}/${local.edge_prefix}*",
    Condition = { StringEquals = { "aws:SourceArn" = local.edge_source, "aws:SourceAccount" = var.account_id, "s3:x-amz-acl" = "bucket-owner-full-control" } } },
    { Sid = "TrailOnlyWriter", Effect = "Deny", Principal = "*", Action = "s3:PutObject", Resource = "${local.evidence_arn}/trail/*",
    Condition = { StringNotEquals = { "aws:PrincipalServiceName" = "cloudtrail.amazonaws.com" } } },
    { Sid = "ProtectEvidenceVersions", Effect = "Deny", Principal = "*", Action = ["s3:DeleteObject", "s3:DeleteObjectVersion"], Resource = "${local.evidence_arn}/*" },
    { Sid = "DeliveryOnly", Effect = "Deny", Principal = "*", Action = "s3:PutObject", Resource = "${local.evidence_arn}/*",
    Condition = { StringNotEquals = { "aws:PrincipalServiceName" = ["cloudtrail.amazonaws.com", "delivery.logs.amazonaws.com"] } } },
    { Sid = "ReadersList", Effect = "Allow", Principal = { AWS = local.reader_roles }, Action = "s3:ListBucket", Resource = local.evidence_arn,
    Condition = { StringLike = { "s3:prefix" = [for path in local.audit_prefixes : "${path}*"] } } },
    { Sid = "ReadersGet", Effect = "Allow", Principal = { AWS = local.reader_roles }, Action = ["s3:GetObject", "s3:GetObjectVersion"], Resource = [for path in local.audit_prefixes : "${local.evidence_arn}/${path}*"] },
    { Sid = "OnlyReadersGet", Effect = "Deny", Principal = "*", Action = ["s3:GetObject", "s3:GetObjectVersion"], Resource = "${local.evidence_arn}/*",
    Condition = { ArnNotEquals = { "aws:PrincipalArn" = local.reader_roles } } }
  ])
}
resource "aws_s3_bucket_lifecycle_configuration" "evidence" {
  bucket     = module.evidence.id
  depends_on = [module.evidence]
  dynamic "rule" {
    for_each = { (local.edge_prefix) = 30, "trail/" = 90 }
    content {
      id     = rule.value == 30 ? "edge-logs" : "trail-evidence"
      status = "Enabled"
      filter { prefix = rule.key }
      expiration { days = rule.value }
      noncurrent_version_expiration { noncurrent_days = 1 }
    }
  }
  rule {
    id     = "remove-expired-markers"
    status = "Enabled"
    filter {}
    expiration { expired_object_delete_marker = true }
  }
}
resource "aws_cloudtrail" "log_access" {
  name                          = local.trail_name
  s3_bucket_name                = module.evidence.id
  s3_key_prefix                 = "trail"
  kms_key_id                    = aws_kms_key.evidence.arn
  enable_logging                = true
  enable_log_file_validation    = true
  include_global_service_events = false
  is_multi_region_trail         = false
  depends_on                    = [module.evidence]
  lifecycle { prevent_destroy = true }
  # Only the website's three log stores in this region are in scope.
  advanced_event_selector {
    name = "AllS3LogLandingAndEdgeObjectAccess"
    field_selector {
      field  = "eventCategory"
      equals = ["Data"]
    }
    field_selector {
      field  = "resources.type"
      equals = ["AWS::S3::Object"]
    }
    field_selector {
      field       = "resources.ARN"
      starts_with = ["arn:aws:s3:::${var.bucket_name}-audit/", "arn:aws:s3:::${var.prefix}-logs/", "${local.evidence_arn}/${local.edge_prefix}"]
    }
  }
  advanced_event_selector {
    name = "TrailEvidenceAccessExceptDelivery"
    field_selector {
      field  = "eventCategory"
      equals = ["Data"]
    }
    field_selector {
      field  = "resources.type"
      equals = ["AWS::S3::Object"]
    }
    field_selector {
      field       = "resources.ARN"
      starts_with = ["${local.evidence_arn}/trail/"]
    }
    # Only CloudTrail can put objects here. Reads, deletes and other operations remain auditable.
    field_selector {
      field      = "eventName"
      not_equals = ["PutObject"]
    }
  }
}
output "evidence_bucket" { value = module.evidence.id }
output "evidence_kms_key_arn" { value = aws_kms_key.evidence.arn }
output "log_access_trail_arn" { value = aws_cloudtrail.log_access.arn }
