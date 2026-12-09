variable "prefix" { type = string }
variable "domain" { type = string }
variable "waf_arn" { type = string }
variable "viewer_certificate_arn" { type = string }

module "content" {
  source = "../bucket"
  name   = "${var.prefix}-content"
  statements = jsonencode([{
    Sid       = "ReadFromThisDistribution"
    Effect    = "Allow"
    Principal = { Service = "cloudfront.amazonaws.com" }
    Action    = "s3:GetObject"
    Resource  = "arn:aws:s3:::${var.prefix}-content/*"
    Condition = { StringEquals = { "AWS:SourceArn" = aws_cloudfront_distribution.site.arn } }
  }])
}
module "archive" {
  source = "../bucket"
  name   = "${var.prefix}-archive"
  statements = jsonencode([{
    Sid       = "RequireConditionalCreate"
    Effect    = "Deny"
    Principal = "*"
    Action    = "s3:PutObject"
    Resource  = [for prefix in ["releases", "records"] : "arn:aws:s3:::${var.prefix}-archive/${prefix}/*"]
    Condition = { StringNotEquals = { "s3:if-none-match" = "*" } }
  }])
}
resource "aws_cloudfront_origin_access_control" "site" {
  name                              = "${var.prefix}-s3"
  origin_access_control_origin_type = "s3"
  signing_behavior                  = "always"
  signing_protocol                  = "sigv4"
}
resource "aws_cloudfront_function" "route" {
  name    = "${var.prefix}-routes"
  runtime = "cloudfront-js-2.0"
  publish = true
  code    = templatefile("${path.module}/viewer.js.tftpl", { domain = var.domain })
}
locals {
  # Keep the deployed CSP and browser permissions identical to the HTTP test server.
  headers = { for line in split("\n", trimspace(file("${path.module}/../../../hosting/headers.example"))) :
    split(": ", line)[0] => trimprefix(line, "${split(": ", line)[0]}: ")
  }
}
resource "aws_cloudfront_response_headers_policy" "security" {
  name = "${var.prefix}-security"
  security_headers_config {
    content_security_policy {
      content_security_policy = local.headers["Content-Security-Policy"]
      override                = true
    }
    content_type_options { override = true }
    frame_options {
      frame_option = local.headers["X-Frame-Options"]
      override     = true
    }
    referrer_policy {
      referrer_policy = local.headers["Referrer-Policy"]
      override        = true
    }
    strict_transport_security {
      access_control_max_age_sec = 31536000
      include_subdomains         = false
      preload                    = false
      override                   = true
    }
  }
  custom_headers_config {
    items {
      header   = "Permissions-Policy"
      value    = local.headers["Permissions-Policy"]
      override = true
    }
  }
}
resource "aws_cloudfront_cache_policy" "origin" {
  name        = "${var.prefix}-cache"
  min_ttl     = 0
  default_ttl = 0
  max_ttl     = 31536000
  parameters_in_cache_key_and_forwarded_to_origin {
    enable_accept_encoding_brotli = true
    enable_accept_encoding_gzip   = true
    cookies_config { cookie_behavior = "none" }
    headers_config { header_behavior = "none" }
    query_strings_config { query_string_behavior = "none" }
  }
}
resource "aws_cloudfront_distribution" "site" {
  web_acl_id      = var.waf_arn
  enabled         = true
  is_ipv6_enabled = true
  price_class     = "PriceClass_100"
  http_version    = "http2and3"
  aliases         = [var.domain, "www.${var.domain}"]
  origin {
    origin_id                = "private-static-output"
    domain_name              = module.content.regional_host
    origin_access_control_id = aws_cloudfront_origin_access_control.site.id
  }
  default_cache_behavior {
    target_origin_id           = "private-static-output"
    viewer_protocol_policy     = "redirect-to-https"
    allowed_methods            = ["GET", "HEAD"]
    cached_methods             = ["GET", "HEAD"]
    compress                   = true
    cache_policy_id            = aws_cloudfront_cache_policy.origin.id
    response_headers_policy_id = aws_cloudfront_response_headers_policy.security.id
    function_association {
      event_type   = "viewer-request"
      function_arn = aws_cloudfront_function.route.arn
    }
  }
  dynamic "custom_error_response" {
    for_each = toset([403, 404])
    content {
      error_code            = custom_error_response.value
      response_page_path    = "/404.html"
      response_code         = 404
      error_caching_min_ttl = 1
    }
  }
  restrictions {
    geo_restriction { restriction_type = "none" }
  }
  viewer_certificate {
    acm_certificate_arn      = var.viewer_certificate_arn
    ssl_support_method       = "sni-only"
    minimum_protocol_version = "TLSv1.2_2021"
  }
}
output "content_bucket" { value = module.content.id }
output "content_arn" { value = module.content.arn }
output "content_origin" { value = module.content.regional_host }
output "archive_bucket" { value = module.archive.id }
output "archive_arn" { value = module.archive.arn }
output "distribution_arn" { value = aws_cloudfront_distribution.site.arn }
output "distribution_host" { value = aws_cloudfront_distribution.site.domain_name }
output "distribution_id" { value = aws_cloudfront_distribution.site.id }
