variable "notification_email" {
  type        = string
  sensitive   = true
  description = "Private operations contact for website evidence alerts. Confirm the SNS subscription."
  validation {
    condition     = can(regex("^[^ @]+@[^ @]+[.][^ @]+$", var.notification_email))
    error_message = "Supply the approved operations email address."
  }
}

locals {
  alert_name      = "${var.prefix}-evidence-access"
  alert_topic_arn = "arn:aws:sns:${var.region}:${var.account_id}:${local.alert_name}"
}

resource "aws_cloudwatch_event_rule" "sensitive_access" {
  name        = local.alert_name
  description = "Selected S3 failures, delete attempts and signed evidence reads."
  event_pattern = jsonencode({
    account       = [var.account_id]
    source        = ["aws.s3"]
    "detail-type" = ["AWS API Call via CloudTrail"]
    detail = {
      eventCategory     = ["Data"]
      eventSource       = ["s3.amazonaws.com"]
      requestParameters = { bucketName = ["${var.bucket_name}-audit", "${var.prefix}-logs", local.evidence_bucket] }
      "$or" = [
        { errorCode = [{ exists = true }] },
        { eventName = ["DeleteObject", "DeleteObjects", "DeleteObjectVersion"] },
        { eventName = ["GetObject"], requestParameters = { key = [{ prefix = "trail/" }] } }
      ]
    }
  })
}

resource "aws_iam_role" "evidence_alert" {
  name = local.alert_name
  assume_role_policy = templatefile("${path.module}/../iam/templates/alert-trust.json.tftpl", {
    rule_arn = "arn:aws:events:${var.region}:${var.account_id}:rule/${local.alert_name}"
    account  = var.account_id
  })
}

resource "aws_sns_topic" "evidence_alert" {
  name              = local.alert_name
  kms_master_key_id = aws_kms_key.evidence.arn
}
resource "aws_sns_topic_subscription" "evidence_alert" {
  topic_arn = aws_sns_topic.evidence_alert.arn
  protocol  = "email"
  endpoint  = var.notification_email
}
resource "aws_iam_role_policy" "evidence_alert" {
  role = aws_iam_role.evidence_alert.id
  name = "publish-evidence-alert"
  policy = templatefile("${path.module}/../iam/templates/alert-permissions.json.tftpl", {
    topic_arn = local.alert_topic_arn
  })
}
resource "aws_cloudwatch_event_target" "evidence_alert" {
  rule       = aws_cloudwatch_event_rule.sensitive_access.name
  arn        = aws_sns_topic.evidence_alert.arn
  role_arn   = aws_iam_role.evidence_alert.arn
  depends_on = [aws_iam_role_policy.evidence_alert]
  input_transformer {
    input_paths    = { id = "$.detail.eventID", time = "$.time", operation = "$.detail.eventName" }
    input_template = "\"Orchestrix website evidence alert. Operation <operation> at <time>. CloudTrail event <id>. Inspect signed evidence using the audit role.\""
  }
}

# Bind the pre-existing owner-managed identity during the approved bootstrap plan.
import {
  to = aws_iam_role.evidence_alert
  id = local.alert_name
}
import {
  to = aws_iam_role_policy.evidence_alert
  id = "${local.alert_name}:publish-evidence-alert"
}
