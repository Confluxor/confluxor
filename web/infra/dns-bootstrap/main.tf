variable "account_id" {
  description = "Approved Cloudflare account for the existing registration."
  type        = string
  validation {
    condition     = can(regex("^[a-f0-9]{32}$", var.account_id))
    error_message = "Expected a Cloudflare account ID."
  }
}
variable "domain" {
  description = "Zone name at the existing registrar."
  type        = string
  default     = "confluxor.io"
}
variable "zone_id" {
  description = "Existing, verified Cloudflare zone ID."
  type        = string
  validation {
    condition     = can(regex("^[a-f0-9]{32}$", var.zone_id))
    error_message = "Expected an existing Cloudflare zone ID."
  }
}
data "cloudflare_zone" "site" {
  zone_id = var.zone_id
  lifecycle {
    postcondition {
      condition     = self.name == var.domain && self.account.id == var.account_id && self.type == "full"
      error_message = "The existing zone differs from the approved full Cloudflare zone."
    }
  }
}
output "zone_id" {
  description = "Supply this ID to the production root after zone verification."
  value       = data.cloudflare_zone.site.id
}
output "assigned_nameservers" {
  description = "Cross-check against the authoritative registry delegation."
  value       = data.cloudflare_zone.site.name_servers
}
