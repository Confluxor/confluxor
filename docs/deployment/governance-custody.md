# Independent governance evidence custody

The application commits operational evidence to PostgreSQL. Its runtime role cannot read or modify the owner-only archive. A controlled export of a consistent snapshot is sealed with the existing CMS profile using the custodian's approved public certificate. The application is an evidence producer. It has no authority to retain, reinterpret, approve, unlock, delete or recover an accepted archive.

The custodian approves the exact ciphertext digest through a channel outside the application host's administration. It designates an immutable version and a minimum retention timestamp. The versioned custody read contract verifies non-shortenable retention and reads that version's ciphertext. It compares the retrieved bytes with the independently approved digest before recording success. The recovery operator uses the private CMS key separately. In storage with non-shortenable retention, the verified period applies to the exact version, including if a different version or delete marker becomes the current view.

## Minimum additional environment

The [synthetic S3 verification configuration](v06-s3-custody-verification.md) specifies the exact optional bucket, IAM permissions, acceptance steps and cleanup.

No additional compute instance is required. Use a custodian-controlled existing workstation or controlled operator session, an independently administered immutable versioned object store, and the CMS recovery key held under separate authority. The two Linux EC2 hosts provide product-side synthetic evidence. Neither should hold custody administration or recovery credentials while the product administrator can administer both.

A suitable optional backend is a private versioned S3 bucket in a custody-controlled AWS account. Use Object Lock **Compliance** mode with a default retention period chosen by the owner. The custodian pins the returned version ID. Separate AWS accounts alone are insufficient if application administrators can assume the custody roles, change bucket or key policy, or administer the containing custody organization account. [S3 retention modes](https://docs.aws.amazon.com/AmazonS3/latest/userguide/object-lock.html) · [Object Lock version and encryption considerations](https://docs.aws.amazon.com/AmazonS3/latest/userguide/object-lock-managing.html)

The minimum Amazon configuration can use SSE-S3 plus **client-side CMS encryption** with the independently controlled recovery key. It does not require a KMS customer-managed key. If the custodian chooses SSE-KMS as another layer, custody administration controls the key policy, disablement and deletion authority. Retain the key for every retained ciphertext version. Single PUT needs `kms:GenerateDataKey`; reading needs `kms:Decrypt` in addition to the applicable S3 version read permissions. Key deletion can make a locked object unreadable. [SSE-KMS permissions](https://docs.aws.amazon.com/AmazonS3/latest/userguide/UsingKMSEncryption.html)

## Operator actions for synthetic acceptance

1. Designate the independent custodian and confirm who controls the storage account, root recovery, IAM and the encryption key. Approve a disposable prefix and the exact synthetic retention deadline. Compliance-mode retention cannot be shortened. Supply the product operator the public CMS recipient certificate and independently approved hash only.
2. Provision or designate the locked bucket and choose a custodian upload session with `s3:PutObject` on `governance/*`. It uses bucket-default retention, conditional single PUT and SHA-256 checksum. Keep bucket, lock, IAM, ACL and delete permissions with custody administration. Select an independent verifier profile with only `s3:GetObjectVersion` and `s3:GetObjectRetention` on that prefix. The product hosts need no S3 credentials in this design. [PutObject and checksum](https://docs.aws.amazon.com/cli/latest/reference/s3api/put-object.html) · [Versioned retrieval](https://docs.aws.amazon.com/cli/latest/reference/s3api/get-object.html) · [Object Lock retention read](https://docs.aws.amazon.com/cli/latest/reference/s3api/get-object-retention.html)
3. From the custodian session accept a synthetic export, verify the approved ciphertext digest over a separate channel and upload it to a fresh key. Supply the owner-pinned region, bucket, bucket account, exact version ID, approved digest and retention deadline to the verification command below. Do not place credentials or a recovery key on either application host.
4. Run the verifier with a known incorrect digest and require rejection. Verify that the application identity cannot read the retained version, shorten its retention, replace it, delete its version, or obtain the CMS recovery key. A real negative object-mutation test requires explicitly designated synthetic objects and approval for its possible effects if authorization is misconfigured. Verify authorized recovery with the existing `backup_archive.py recover` against the separately retained digest, then preserve the redacted evidence.

The custody uploader can record the exact version with this one authorized synthetic PUT, after comparing the local ciphertext digest with the independently approved digest. Bucket-default Compliance retention remains authoritative.

```bash
aws --profile "$CUSTODY_UPLOAD_PROFILE" --region "$CUSTODY_REGION" s3api put-object \
  --bucket "$CUSTODY_BUCKET" --expected-bucket-owner "$CUSTODY_ACCOUNT" \
  --key "$APPROVED_OBJECT_KEY" --body "$SEALED_ARCHIVE" \
  --if-none-match '*' --checksum-algorithm SHA256 --query VersionId --output text
```

Pin the returned version ID as `APPROVED_OBJECT_VERSION` under custody authority. Then use the separate verifier profile.

```bash
python3 -I -B scripts/postgresql/governance_custody.py \
  --bucket "$CUSTODY_BUCKET" --owner "$CUSTODY_ACCOUNT" \
  --region "$CUSTODY_REGION" --profile "$CUSTODY_VERIFY_PROFILE" \
  --key "$APPROVED_OBJECT_KEY" --version "$APPROVED_OBJECT_VERSION" \
  --approved-sha256 "$APPROVED_CIPHERTEXT_SHA256" \
  --retain-through "$APPROVED_RETENTION_UTC" --private-directory "$PRIVATE_CUSTODY_DIR"
```

The verifier is read-only. It proves the locked version and exact ciphertext under the supplied custody identity. The operator must establish the identity's independence and record the policy boundaries. A contract test with a local adapter cannot establish those facts.
