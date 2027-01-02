variable "account_id" {
  type        = string
  description = "Approved AWS account for provisioning."
  validation {
    condition     = can(regex("^[0-9]{12}$", var.account_id))
    error_message = "Expected a twelve-digit AWS account."
  }
}
variable "cloudflare_account_id" {
  type        = string
  description = "Approved Cloudflare account owning zone_id."
  validation {
    condition     = can(regex("^[a-f0-9]{32}$", var.cloudflare_account_id))
    error_message = "Expected a Cloudflare account ID."
  }
}
variable "zone_id" {
  type        = string
  description = "Approved Cloudflare zone ID for the existing registration."
  validation {
    condition     = can(regex("^[a-f0-9]{32}$", var.zone_id))
    error_message = "Expected a Cloudflare zone ID."
  }
}
variable "region" {
  type        = string
  description = "Regional storage location."
  default     = "eu-west-2"
}
variable "domain" {
  type        = string
  description = "Canonical apex in lower-case ASCII."
  default     = "confluxor.io"
  validation {
    condition     = can(regex("^([a-z0-9][a-z0-9-]*\\.)+[a-z]{2,}$", var.domain))
    error_message = "Supply the canonical lower-case apex hostname."
  }
}
variable "prefix" {
  type        = string
  description = "Globally unique bucket-name prefix, unique within AWS commercial partition."
  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{3,35}[a-z0-9]$", var.prefix))
    error_message = "Use a lower-case alphanumeric and hyphen prefix of 5 to 37 characters."
  }
}
variable "ttl" {
  type        = number
  description = "DNS-only TTL in seconds."
  default     = 300
  validation {
    condition     = var.ttl >= 60 && var.ttl <= 86400 && floor(var.ttl) == var.ttl
    error_message = "Use an integer TTL between 60 and 86400 seconds."
  }
}
variable "manage_site_records" {
  type        = bool
  description = "Explicitly take ownership of apex and www after existing record reconciliation."
  default     = false
}
variable "enable_dnssec" {
  type        = bool
  description = "Explicitly enable Cloudflare signing after the approved DNSSEC handover."
  default     = false
}
variable "budget_usd" {
  type        = number
  description = "Monthly account-wide actual and forecast alert threshold in USD."
  default     = 75
  validation {
    condition     = var.budget_usd > 0
    error_message = "The alert threshold must be positive."
  }
}
variable "notification_email" {
  type        = string
  description = "Owner-supplied email for the budget and the CloudFront alarm."
  sensitive   = true
  validation {
    condition     = can(regex("^[^ @]+@[^ @]+\\.[^ @]+$", var.notification_email))
    error_message = "Supply the approved notification destination."
  }
}
variable "deployment" {
  type = object({
    owner_actor_id      = string
    repository_owner_id = string
    repository_id       = string
    repository_name     = string
    controller_branch   = string
    controller_sha      = string
  })
  description = "Enable the narrowly scoped publishing role only after review of the exact workflow commit and GitHub OIDC subject customization."
  default     = null
  validation {
    condition = var.deployment == null ? true : (
      var.deployment.owner_actor_id == "635129" &&
      var.deployment.repository_owner_id == "373548068" &&
      var.deployment.repository_id == "1481393647" &&
      var.deployment.repository_name == "confluxor" &&
      var.deployment.controller_branch == "main" &&
      can(regex("^[0-9a-f]{40}$", var.deployment.controller_sha))
    )
    error_message = "Supply the approved Confluxor organisation, repository and publisher IDs, main and the full reusable workflow commit."
  }
}

variable "create_github_oidc_provider" {
  description = "Compatibility flag. The account owner prepares the shared GitHub OIDC provider."
  type        = bool
  default     = false
  validation {
    condition     = !var.create_github_oidc_provider
    error_message = "The account owner manages the shared GitHub OIDC provider outside the website stack."
  }
}

variable "audit_reader_roles" {
  type        = set(string)
  description = "The read-only evidence roles also approved in bootstrap. The deployment identity is excluded."
  validation {
    condition     = length(var.audit_reader_roles) >= 1 && alltrue([for arn in var.audit_reader_roles : can(regex("^arn:aws:iam::${var.account_id}:role/[a-zA-Z0-9+=,.@_/-]+$", arn)) && arn != "arn:aws:iam::${var.account_id}:role/${var.prefix}-deployment-role"])
    error_message = "Supply the approved audit readers without granting the website deployment identity access."
  }
}
