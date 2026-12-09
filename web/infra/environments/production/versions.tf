terraform {
  required_version = "= 1.13.5"
  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "= 6.30.0"
    }
    cloudflare = {
      source  = "cloudflare/cloudflare"
      version = "= 5.12.0"
    }
  }
  backend "s3" {
    use_lockfile = true
    encrypt      = true
  }
}
