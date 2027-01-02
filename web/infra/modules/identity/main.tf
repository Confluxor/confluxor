variable "account_id" { type = string }
variable "prefix" { type = string }
variable "deployment" {
  type = object({
    owner_actor_id      = string
    repository_owner_id = string
    repository_id       = string
    repository_name     = string
    controller_branch   = string
    controller_sha      = string
  })
}
variable "content_arn" { type = string }
variable "archive_arn" { type = string }
variable "distribution_arn" { type = string }
locals {
  repo             = "Confluxor/${var.deployment.repository_name}"
  workflow_ref     = "${local.repo}/.github/workflows/website-publish.yml@refs/heads/${var.deployment.controller_branch}"
  job_workflow_ref = "${local.repo}/.github/workflows/website-delivery.yml@${var.deployment.controller_sha}"
  subject          = "repo:Confluxor@${var.deployment.repository_owner_id}/${var.deployment.repository_name}@${var.deployment.repository_id}:actor_id:${var.deployment.owner_actor_id}:event_name:workflow_dispatch:workflow_ref:${local.workflow_ref}:workflow_sha:${join("", [for _ in range(40) : "?"])}"
}
resource "aws_iam_role" "content" {
  name                 = "${var.prefix}-deployment-role"
  max_session_duration = 3600
  assume_role_policy = templatefile("${path.module}/../../iam/templates/deploy-trust.json.tftpl", {
    account          = var.account_id
    subject          = local.subject
    job_workflow_ref = local.job_workflow_ref
  })
}
resource "aws_iam_role_policy" "content" {
  role = aws_iam_role.content.id
  name = "publish-static-output"
  policy = templatefile("${path.module}/../../iam/templates/deploy-permissions.json.tftpl", {
    content      = var.content_arn
    archive      = var.archive_arn
    distribution = var.distribution_arn
  })
}
output "role_arn" { value = aws_iam_role.content.arn }
