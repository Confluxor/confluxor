terraform {
  required_providers {
    aws = {
      source                = "hashicorp/aws"
      configuration_aliases = [aws.storage]
    }
  }
}
variable "account_id" { type = string }
variable "prefix" { type = string }
variable "distribution_id" { type = string }
variable "distribution_arn" { type = string }
variable "notification_email" {
  type      = string
  sensitive = true
}
variable "audit_reader_roles" { type = set(string) }
variable "budget_usd" { type = number }

locals {
  alarm_arn   = "arn:aws:cloudwatch:us-east-1:${var.account_id}:alarm:${var.prefix}-edge-5xx"
  log_sources = toset(["content", "archive"])
  # SNS topic resource policies accept only this service-defined action set.
  topic_policy_actions = [
    "sns:AddPermission",
    "sns:DeleteTopic",
    "sns:GetDataProtectionPolicy",
    "sns:GetTopicAttributes",
    "sns:ListSubscriptionsByTopic",
    "sns:ListTagsForResource",
    "sns:Publish",
    "sns:PutDataProtectionPolicy",
    "sns:RemovePermission",
    "sns:SetTopicAttributes",
    "sns:Subscribe",
  ]
}
module "logs" {
  providers = { aws = aws.storage }
  source    = "../bucket"
  name      = "${var.prefix}-logs"
  statements = jsonencode(concat([{
    Sid       = "OnlyAuditReaders"
    Effect    = "Deny"
    Principal = "*"
    Action    = ["s3:GetObject", "s3:GetObjectVersion"]
    Resource  = "arn:aws:s3:::${var.prefix}-logs/*"
    Condition = { ArnNotEquals = { "aws:PrincipalArn" = sort(tolist(var.audit_reader_roles)) } }
    }, {
    Sid       = "AuditReaders"
    Effect    = "Allow"
    Principal = { AWS = sort(tolist(var.audit_reader_roles)) }
    Action    = ["s3:GetObject", "s3:GetObjectVersion"]
    Resource  = [for source in local.log_sources : "arn:aws:s3:::${var.prefix}-logs/s3/${source}/*"]
    }, {
    Sid       = "AuditReadersList"
    Effect    = "Allow"
    Principal = { AWS = sort(tolist(var.audit_reader_roles)) }
    Action    = "s3:ListBucket"
    Resource  = "arn:aws:s3:::${var.prefix}-logs"
    Condition = { StringLike = { "s3:prefix" = [for source in local.log_sources : "s3/${source}/*"] } }
    }], [for source in local.log_sources : {
    Effect    = "Allow"
    Principal = { Service = "logging.s3.amazonaws.com" }
    Action    = "s3:PutObject"
    Resource  = "arn:aws:s3:::${var.prefix}-logs/s3/${source}/*"
    Condition = {
      ArnEquals    = { "aws:SourceArn" = "arn:aws:s3:::${var.prefix}-${source}" }
      StringEquals = { "aws:SourceAccount" = var.account_id }
    }
  }]))
}
resource "aws_s3_bucket_lifecycle_configuration" "logs" {
  provider = aws.storage
  bucket   = module.logs.id
  rule {
    id     = "short-operational-retention"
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
resource "aws_cloudwatch_log_delivery_source" "edge" {
  name         = "${var.prefix}-access"
  log_type     = "ACCESS_LOGS"
  resource_arn = var.distribution_arn
}
resource "aws_cloudwatch_log_delivery_destination" "s3" {
  name          = "${var.prefix}-logs"
  output_format = "w3c"
  delivery_destination_configuration { destination_resource_arn = "arn:aws:s3:::${var.prefix}-evidence" }
}
resource "aws_cloudwatch_log_delivery" "edge" {
  delivery_source_name     = aws_cloudwatch_log_delivery_source.edge.name
  delivery_destination_arn = aws_cloudwatch_log_delivery_destination.s3.arn
  record_fields            = ["date", "time", "cs-method", "sc-status", "sc-bytes", "x-edge-result-type", "time-taken", "x-edge-request-id"]
}
resource "aws_kms_key" "alerts" {
  description             = "Website operational alarm messages"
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
      Sid       = "CloudWatchAlarm"
      Effect    = "Allow"
      Principal = { Service = "cloudwatch.amazonaws.com" }
      Action    = ["kms:Decrypt", "kms:GenerateDataKey*"]
      Resource  = "*"
      Condition = {
        ArnEquals    = { "aws:SourceArn" = local.alarm_arn }
        StringEquals = { "aws:SourceAccount" = var.account_id }
      }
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

resource "aws_sns_topic" "ops" {
  name              = "${var.prefix}-alerts"
  kms_master_key_id = aws_kms_key.alerts.arn
}
resource "aws_sns_topic_subscription" "owner" {
  topic_arn = aws_sns_topic.ops.arn
  protocol  = "email"
  endpoint  = var.notification_email
}
resource "aws_cloudwatch_metric_alarm" "errors" {
  alarm_name          = "${var.prefix}-edge-5xx"
  alarm_description   = "Viewer requests returning HTTP 5xx above 2% in two consecutive five-minute windows."
  namespace           = "AWS/CloudFront"
  metric_name         = "5xxErrorRate"
  statistic           = "Average"
  dimensions          = { DistributionId = var.distribution_id, Region = "Global" }
  period              = 300
  evaluation_periods  = 2
  threshold           = 2
  comparison_operator = "GreaterThanThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.ops.arn]
  ok_actions          = [aws_sns_topic.ops.arn]
}
resource "aws_budgets_budget" "monthly" {
  name         = "${var.prefix}-account-monthly"
  account_id   = var.account_id
  budget_type  = "COST"
  limit_amount = tostring(var.budget_usd)
  limit_unit   = "USD"
  time_unit    = "MONTHLY"
  dynamic "notification" {
    for_each = { actual50 = 50, actual80 = 80, actual100 = 100, forecast100 = 100 }
    content {
      comparison_operator        = "GREATER_THAN"
      threshold                  = notification.value
      threshold_type             = "PERCENTAGE"
      notification_type          = startswith(notification.key, "forecast") ? "FORECASTED" : "ACTUAL"
      subscriber_email_addresses = [var.notification_email]
    }
  }
}

resource "aws_sns_topic_policy" "ops" {
  arn = aws_sns_topic.ops.arn
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid       = "TopicAccount"
        Effect    = "Allow"
        Principal = { AWS = "arn:aws:iam::${var.account_id}:root" }
        Action    = local.topic_policy_actions
        Resource  = aws_sns_topic.ops.arn
      },
      {
        Sid       = "CloudWatchAlarmPublish"
        Effect    = "Allow"
        Principal = { Service = "cloudwatch.amazonaws.com" }
        Action    = "sns:Publish"
        Resource  = aws_sns_topic.ops.arn
        Condition = {
          ArnEquals    = { "aws:SourceArn" = local.alarm_arn }
          StringEquals = { "aws:SourceAccount" = var.account_id }
        }
      },
      {
        Sid       = "RequireTLS"
        Effect    = "Deny"
        Principal = "*"
        Action    = local.topic_policy_actions
        Resource  = aws_sns_topic.ops.arn
        Condition = { Bool = { "aws:SecureTransport" = "false" } }
      }
    ]
  })
}

output "logs_bucket" {
  value      = module.logs.id
  depends_on = [module.logs]
}

output "delivery_id" { value = aws_cloudwatch_log_delivery.edge.id }
