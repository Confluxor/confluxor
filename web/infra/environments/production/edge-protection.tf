variable "waf_requests_per_five_minutes" {
  description = "Per-viewer-IP approximation across the distribution. Review shared egress and legitimate bursts before changing."
  type        = number
  default     = 2000
  validation {
    condition     = floor(var.waf_requests_per_five_minutes) == var.waf_requests_per_five_minutes && var.waf_requests_per_five_minutes >= 10 && var.waf_requests_per_five_minutes <= 2000000000
    error_message = "Use an integer from 10 to 2,000,000,000."
  }
}
resource "aws_wafv2_web_acl" "edge" {
  provider    = aws.edge
  name        = "${var.prefix}-edge"
  description = "Request rate protection for the static website"
  scope       = "CLOUDFRONT"
  default_action {
    allow {}
  }
  rule {
    name     = "RatePerViewerIP"
    priority = 0
    action {
      block {
        custom_response { response_code = 429 }
      }
    }
    statement {
      rate_based_statement {
        aggregate_key_type    = "IP"
        limit                 = var.waf_requests_per_five_minutes
        evaluation_window_sec = 300
      }
    }
    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "${var.prefix}-ip-rate"
      sampled_requests_enabled   = false
    }
  }
  visibility_config {
    cloudwatch_metrics_enabled = true
    metric_name                = "${var.prefix}-waf"
    sampled_requests_enabled   = false
  }
}
