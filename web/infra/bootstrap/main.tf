variable "account_id" {
  description = "Expected AWS account; refuses credentials for another account."
  type        = string
  validation {
    condition     = can(regex("^[0-9]{12}$", var.account_id))
    error_message = "Supply the approved AWS account number."
  }
}
variable "region" {
  description = "State storage region."
  type        = string
  default     = "eu-west-2"
}
variable "bucket_name" {
  description = "Globally unique dedicated website state bucket; never share with content."
  type        = string
  validation {
    condition     = length(var.bucket_name) <= 57 && can(regex("^[a-z0-9][a-z0-9-]+[a-z0-9]$", var.bucket_name))
    error_message = "Choose a 3–57 character bucket name using lowercase letters, digits and hyphens, leaving room for the audit suffix."
  }
}
provider "aws" {
  region              = var.region
  allowed_account_ids = [var.account_id]
}
variable "state_access_roles" {
  description = "Exact same-account infrastructure and break-glass IAM role ARNs; include the bootstrap role."
  type        = set(string)
  validation {
    condition     = length(var.state_access_roles) >= 1 && alltrue([for arn in var.state_access_roles : can(regex("^arn:aws:iam::${var.account_id}:role/[a-zA-Z0-9+=,.@_/-]+$", arn))])
    error_message = "Supply same-account infrastructure roles without wildcards."
  }
}
locals {
  state_principals = concat(sort(tolist(var.state_access_roles)), ["arn:aws:iam::${var.account_id}:root"])
}
module "state" {
  source    = "../modules/bucket"
  name      = var.bucket_name
  state_kms = { arn = aws_kms_key.state.arn }
  statements = jsonencode([{
    Sid       = "RestrictStateAccess"
    Effect    = "Deny"
    Principal = "*"
    Action    = "s3:*"
    Resource  = ["arn:aws:s3:::${var.bucket_name}", "arn:aws:s3:::${var.bucket_name}/*"]
    Condition = { ArnNotEquals = { "aws:PrincipalArn" = local.state_principals } }
    }, {
    Sid       = "RequireExactStateKey"
    Effect    = "Deny"
    Principal = "*"
    Action    = "s3:PutObject"
    Resource  = "arn:aws:s3:::${var.bucket_name}/*"
    Condition = { StringNotEquals = { "s3:x-amz-server-side-encryption-aws-kms-key-id" = aws_kms_key.state.arn } }
    }, {
    Sid       = "RequireStateEncryption"
    Effect    = "Deny"
    Principal = "*"
    Action    = "s3:PutObject"
    Resource  = "arn:aws:s3:::${var.bucket_name}/*"
    Condition = { StringNotEquals = { "s3:x-amz-server-side-encryption" = "aws:kms" } }
  }])
}
output "bucket" {
  description = "Back up this bucket name, region and state keys independently."
  value       = module.state.id
}

resource "aws_kms_key" "state" {
  description             = "Website Terraform state and lockfiles"
  enable_key_rotation     = true
  deletion_window_in_days = 30
  lifecycle { prevent_destroy = true }
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid       = "AccountKeyAdministration"
      Effect    = "Allow"
      Principal = { AWS = "arn:aws:iam::${var.account_id}:root" }
      Action    = "kms:*"
      Resource  = "*"
      Condition = { StringEquals = { "aws:PrincipalType" = "Account" } }
      }, {
      Sid       = "StateBackendRoles"
      Effect    = "Allow"
      Principal = { AWS = sort(tolist(var.state_access_roles)) }
      Action    = ["kms:Encrypt", "kms:Decrypt", "kms:GenerateDataKey"]
      Resource  = "*"
      Condition = { StringEquals = {
        "kms:ViaService"                   = "s3.${var.region}.amazonaws.com"
        "kms:EncryptionContext:aws:s3:arn" = "arn:aws:s3:::${var.bucket_name}"
      } }
      }, {
      Sid       = "WebsiteKeyCustody"
      Effect    = "Allow"
      Principal = { AWS = "arn:aws:iam::${var.account_id}:role/confluxor-website-key-custodian-role" }
      Action    = ["kms:DescribeKey", "kms:GetKeyPolicy", "kms:GetKeyRotationStatus", "kms:ListResourceTags", "kms:PutKeyPolicy", "kms:UpdateKeyDescription", "kms:EnableKeyRotation"]
      Resource  = "*"
      }, {
      Sid       = "TerraformKeyMetadata"
      Effect    = "Allow"
      Principal = { AWS = "arn:aws:iam::${var.account_id}:role/confluxor-website-infrastructure-role" }
      Action    = ["kms:DescribeKey", "kms:GetKeyPolicy", "kms:GetKeyRotationStatus", "kms:ListResourceTags"]
      Resource  = "*"
    }]
  })
}

module "state_logs" {
  source = "../modules/bucket"
  name   = "${var.bucket_name}-audit"
  statements = jsonencode([{
    Sid       = "StateAccessLogs"
    Effect    = "Allow"
    Principal = { Service = "logging.s3.amazonaws.com" }
    Action    = "s3:PutObject"
    Resource  = "arn:aws:s3:::${var.bucket_name}-audit/state/*"
    Condition = {
      ArnEquals    = { "aws:SourceArn" = "arn:aws:s3:::${var.bucket_name}" }
      StringEquals = { "aws:SourceAccount" = var.account_id }
    }
    }, {
    Sid       = "ReadForAudit"
    Effect    = "Allow"
    Principal = { AWS = local.reader_roles }
    Action    = ["s3:GetObject", "s3:GetObjectVersion"]
    Resource  = "arn:aws:s3:::${var.bucket_name}-audit/state/*"
    }, {
    Sid       = "ListForAudit"
    Effect    = "Allow"
    Principal = { AWS = local.reader_roles }
    Action    = "s3:ListBucket"
    Resource  = "arn:aws:s3:::${var.bucket_name}-audit"
    Condition = { StringLike = { "s3:prefix" = "state/*" } }
    }, {
    Sid       = "OnlyAuditReaders"
    Effect    = "Deny"
    Principal = "*"
    Action    = ["s3:GetObject", "s3:GetObjectVersion"]
    Resource  = "arn:aws:s3:::${var.bucket_name}-audit/*"
    Condition = { ArnNotEquals = { "aws:PrincipalArn" = local.reader_roles } }
    }, {
    Sid       = "RestrictAuditAccess"
    Effect    = "Deny"
    Principal = "*"
    Action    = "s3:*"
    Resource  = ["arn:aws:s3:::${var.bucket_name}-audit", "arn:aws:s3:::${var.bucket_name}-audit/*"]
    Condition = {
      ArnNotEquals = { "aws:PrincipalArn" = concat(local.state_principals, local.reader_roles) }
      Bool         = { "aws:PrincipalIsAWSService" = "false" }
    }
  }])
}

resource "aws_s3_bucket_logging" "state" {
  bucket        = module.state.id
  target_bucket = module.state_logs.id
  target_prefix = "state/"
  depends_on    = [module.state_logs]
}

resource "aws_s3_bucket_lifecycle_configuration" "audit" {
  bucket     = module.state_logs.id
  depends_on = [module.state_logs]
  rule {
    id     = "expire-audit-records"
    status = "Enabled"
    filter {}
    expiration { days = 30 }
    noncurrent_version_expiration { noncurrent_days = 1 }
  }
  rule {
    id     = "remove-expired-markers"
    status = "Enabled"
    filter {}
    expiration { expired_object_delete_marker = true }
  }
}

output "state_kms_key_arn" {
  description = "Use this exact ARN with every state backend. Retain it in the recovery vault."
  value       = aws_kms_key.state.arn
}
