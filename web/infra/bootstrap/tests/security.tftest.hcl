mock_provider "aws" {}

# Native imports read real IAM. Supply only the synthetic identity for the mock provider.
override_resource {
  target          = aws_iam_role_policy.evidence_alert
  override_during = plan
  values          = { id = "example-pub-evidence-access:publish-evidence-alert" }
}

variables {
  notification_email = "ops@example.invalid"
}
override_resource {
  target          = aws_iam_role.evidence_alert
  override_during = plan
  values          = { arn = "arn:aws:iam::111111111111:role/example-pub-evidence-access" }
}
override_resource {
  target          = aws_sns_topic.evidence_alert
  override_during = plan
  values          = { arn = "arn:aws:sns:eu-west-2:111111111111:example-pub-evidence-access" }
}
override_resource {
  target          = aws_cloudwatch_event_rule.sensitive_access
  override_during = plan
  values          = { arn = "arn:aws:events:eu-west-2:111111111111:rule/example-pub-evidence-access" }
}
run "state_bucket" {
  command = plan
  module { source = "../modules/bucket" }
  variables { name = "synthetic-state-example" }
  assert {
    condition     = aws_s3_bucket_public_access_block.this.block_public_acls && aws_s3_bucket_public_access_block.this.ignore_public_acls && aws_s3_bucket_public_access_block.this.block_public_policy && aws_s3_bucket_public_access_block.this.restrict_public_buckets && !aws_s3_bucket.this.force_destroy
    error_message = "All bucket public access blocks must be enabled."
  }
  assert {
    condition     = aws_s3_bucket_versioning.this.versioning_configuration[0].status == "Enabled" && one(one(aws_s3_bucket_server_side_encryption_configuration.this.rule).apply_server_side_encryption_by_default).sse_algorithm == "AES256" && one(aws_s3_bucket_ownership_controls.this.rule).object_ownership == "BucketOwnerEnforced"
    error_message = "Recovery requires versioned, encrypted, owner-controlled private objects."
  }
}
run "state_backend_controls" {
  override_resource {
    target          = aws_kms_key.evidence
    override_during = plan
    values          = { arn = "arn:aws:kms:eu-west-2:111111111111:key/00000000-0000-0000-0000-000000000003" }
  }
  override_resource {
    target          = module.evidence.aws_s3_bucket.this
    override_during = plan
    values          = { id = "example-pub-evidence", arn = "arn:aws:s3:::example-pub-evidence" }
  }
  override_resource {
    target          = aws_kms_key.state
    override_during = plan
    values          = { arn = "arn:aws:kms:eu-west-2:111111111111:key/00000000-0000-0000-0000-000000000001" }
  }
  override_resource {
    target          = module.state.aws_s3_bucket.this
    override_during = plan
    values          = { id = "synthetic-state-example", arn = "arn:aws:s3:::synthetic-state-example" }
  }
  override_resource {
    target          = module.state_logs.aws_s3_bucket.this
    override_during = plan
    values          = { id = "synthetic-state-example-audit", arn = "arn:aws:s3:::synthetic-state-example-audit" }
  }
  command = plan
  variables {
    account_id            = "111111111111"
    bucket_name           = "synthetic-state-example"
    prefix                = "example-pub"
    audit_key_admin_roles = ["arn:aws:iam::111111111111:role/key-admin"]
    audit_reader_roles    = ["arn:aws:iam::111111111111:role/audit-reader"]
    state_access_roles    = ["arn:aws:iam::111111111111:role/website-state"]
  }
  assert {
    condition     = aws_kms_key.state.enable_key_rotation && aws_kms_key.state.deletion_window_in_days == 30 && jsondecode(aws_kms_key.state.policy).Statement[1].Condition.StringEquals["kms:ViaService"] == "s3.eu-west-2.amazonaws.com" && jsondecode(aws_kms_key.state.policy).Statement[1].Condition.StringEquals["kms:EncryptionContext:aws:s3:arn"] == "arn:aws:s3:::synthetic-state-example"
    error_message = "State key must rotate with protected recovery and resource-restricted S3 access."
  }
  assert {
    condition     = aws_s3_bucket_logging.state.target_prefix == "state/" && anytrue([for rule in aws_s3_bucket_lifecycle_configuration.audit.rule : try(one(rule.expiration).days == 30 && one(rule.noncurrent_version_expiration).noncurrent_days == 1, false)])
    error_message = "State access logs require independent 30-day retention."
  }
}

run "reader_cannot_be_key_administrator" {
  command = plan
  variables {
    account_id            = "111111111111"
    bucket_name           = "synthetic-state-example"
    prefix                = "example-pub"
    state_access_roles    = ["arn:aws:iam::111111111111:role/website-state"]
    audit_key_admin_roles = ["arn:aws:iam::111111111111:role/shared"]
    audit_reader_roles    = ["arn:aws:iam::111111111111:role/shared"]
  }
  expect_failures = [var.audit_reader_roles]
}
