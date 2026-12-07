# V06 synthetic S3 custody verification

## Deployment boundary

A standalone installation can keep the append-only PostgreSQL archive, export it, seal it with CMS and verify the recovered bytes against a separately retained digest. This protects the evidence from product roles and agents within the qualified deployment. A database owner, root account or host administrator with both the bytes and the digest authority can still replace those inputs. Independent enterprise custody places the accepted version, retention policy, independently approved digest and recovery key outside the application's administrative domain. Both paths use [provider-independent custody contracts](governance-custody.md).

## Exact disposable configuration

Use one general-purpose bucket in `us-east-1` in the independent custodian account, with a name selected by that account. Set Object Lock at creation, versioning Enabled, default Object Lock retention Compliance for **1 day**, default SSE-S3 (`AES256`), Bucket owner enforced, all four Block Public Access settings true, S3 Standard, and no website, replication, lifecycle expiration, CloudTrail data trail or KMS key for this synthetic run. Use the one key `governance/v06-custody-verification.cms` and a sealed synthetic fixture of at most 1 MiB. The custodian holds the CMS private key offline and provides only the approved public certificate to the producer. The custodian approves and pins the ciphertext digest through an independent channel as well as the returned immutable version ID. AWS documents that Compliance retention protects that version even against the owning account's root while the account and object exist. [Object Lock modes](https://docs.aws.amazon.com/AmazonS3/latest/userguide/object-lock.html) · [Object Lock configuration](https://docs.aws.amazon.com/AmazonS3/latest/userguide/object-lock-configure.html)

After separate owner authorization, the existing custodian administrator can create the disposable bucket with the following settings. Set `CUSTODY_BUCKET` to the designated globally unique bucket name and `CUSTODY_ACCOUNT` to the independently confirmed owning account. Use only an existing custodian admin profile.

```bash
aws --profile "$CUSTODY_ADMIN_PROFILE" --region us-east-1 s3api create-bucket \
  --bucket "$CUSTODY_BUCKET" --object-lock-enabled-for-bucket
aws --profile "$CUSTODY_ADMIN_PROFILE" --region us-east-1 s3api put-bucket-versioning \
  --bucket "$CUSTODY_BUCKET" --expected-bucket-owner "$CUSTODY_ACCOUNT" \
  --versioning-configuration Status=Enabled
aws --profile "$CUSTODY_ADMIN_PROFILE" --region us-east-1 s3api put-object-lock-configuration \
  --bucket "$CUSTODY_BUCKET" --expected-bucket-owner "$CUSTODY_ACCOUNT" \
  --object-lock-configuration '{"ObjectLockEnabled":"Enabled","Rule":{"DefaultRetention":{"Mode":"COMPLIANCE","Days":1}}}'
aws --profile "$CUSTODY_ADMIN_PROFILE" --region us-east-1 s3api put-public-access-block \
  --bucket "$CUSTODY_BUCKET" --expected-bucket-owner "$CUSTODY_ACCOUNT" \
  --public-access-block-configuration BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true
aws --profile "$CUSTODY_ADMIN_PROFILE" --region us-east-1 s3api put-bucket-ownership-controls \
  --bucket "$CUSTODY_BUCKET" --expected-bucket-owner "$CUSTODY_ACCOUNT" \
  --ownership-controls 'Rules=[{ObjectOwnership=BucketOwnerEnforced}]'
aws --profile "$CUSTODY_ADMIN_PROFILE" --region us-east-1 s3api put-bucket-encryption \
  --bucket "$CUSTODY_BUCKET" --expected-bucket-owner "$CUSTODY_ACCOUNT" \
  --server-side-encryption-configuration '{"Rules":[{"ApplyServerSideEncryptionByDefault":{"SSEAlgorithm":"AES256"}}]}'
```

Save the bucket policy below with the same bucket name in a private local JSON file. Set `CUSTODY_BUCKET_POLICY` to its absolute path and apply it with the same administrator profile.

```bash
aws --profile "$CUSTODY_ADMIN_PROFILE" --region us-east-1 s3api put-bucket-policy \
  --bucket "$CUSTODY_BUCKET" --expected-bucket-owner "$CUSTODY_ACCOUNT" \
  --policy "file://$CUSTODY_BUCKET_POLICY"
```

Use two separately assigned, short-lived custodian role sessions. Replace `<BUCKET>` once in the following policies. The producer has no custody role, no bucket permissions and no recovery key. The application administrators must have no IAM administration, role-assumption, account recovery or organization-control path into the custodian account. Use the custodian's existing approved identity provider for the role trust, restricted to the named custodian users, without trust from the application account.

Uploader identity policy

```json
{
  "Version": "2012-10-17",
  "Statement": [{
    "Effect": "Allow",
    "Action": "s3:PutObject",
    "Resource": "arn:aws:s3:::<BUCKET>/governance/v06-custody-verification.cms",
    "Condition": {"StringEquals": {"s3:if-none-match": "*"}}
  }]
}
```

Verifier identity policy

```json
{
  "Version": "2012-10-17",
  "Statement": [{
    "Effect": "Allow",
    "Action": ["s3:GetObjectVersion", "s3:GetObjectRetention"],
    "Resource": "arn:aws:s3:::<BUCKET>/governance/v06-custody-verification.cms"
  }]
}
```

Bucket policy

```json
{
  "Version": "2012-10-17",
  "Statement": [{
    "Sid": "RequireTls",
    "Effect": "Deny",
    "Principal": "*",
    "Action": "s3:*",
    "Resource": ["arn:aws:s3:::<BUCKET>", "arn:aws:s3:::<BUCKET>/*"],
    "Condition": {"Bool": {"aws:SecureTransport": "false"}}
  }]
}
```

Grant no other application or test session access. In particular, do not add resource grants to the application account. The existing independent bucket administrator keeps configuration and cleanup authority. Use that role for the approved synthetic retention negative, with narrow access to this object for `s3:DeleteObjectVersion` and `s3:PutObjectRetention`. If an existing custodian admin is unable to run those two selected actions, the narrower temporary test identity policy below is sufficient. This is a proposed policy for later authorization, not a live grant. [S3 action mapping and conditional keys](https://docs.aws.amazon.com/service-authorization/latest/reference/list_s3.html) · [Object retention permissions](https://docs.aws.amazon.com/AmazonS3/latest/API/API_PutObjectRetention.html)

```json
{
  "Version": "2012-10-17",
  "Statement": [{
    "Effect": "Allow",
    "Action": ["s3:DeleteObjectVersion", "s3:PutObjectRetention"],
    "Resource": "arn:aws:s3:::<BUCKET>/governance/v06-custody-verification.cms"
  }]
}
```

## Operator verification after approval

The executable [`verify_v06_s3_custody.py`](../../scripts/postgresql/verify_v06_s3_custody.py) is the harness for the historical owner-authorized single-account run. It was invoked from a normal macOS terminal with the harness present in the worktree at `c16835d1cb647f79ea75db1a2f86aad6dfcd6f8f`. Its guard pins that source revision and checks the archive and custody adapters against it. The evidence applies to that run and revision.

```bash
./scripts/postgresql/verify_v06_s3_custody.py
```

Apply the [verifier inspection policy](../../scripts/postgresql/grant-v06-s3-custody-inspection.sh) once from the normal terminal with an existing non-root IAM administrator profile. The script adds only bucket configuration reads, version listing with the exact requested prefix, and simulation of the role configured in `orchestrix-retention`. S3 prefix matching can also return keys that extend that prefix. The verifier filters results to the exact key before acting. The four test profiles must declare their named `role_arn` and resolve to matching, distinct role sessions. The operator profile is used only for STS.

The verifier saves evidence and disposable CMS material in private local Application Support storage. Startup errors report the stage, exception type and source location. The prior missing directory does not identify the exception: earlier identity checks and filesystem setup both preceded S3 preflight. The updated sequence creates the evidence directory before STS. The script completes a local CMS round trip and the retention role's exact-object policy simulation before any upload. It records durable upload intent, disables AWS CLI retries and uses read-only reconciliation if the initial PUT has no confirmed version. An unresolved intent prevents another run from uploading blindly.

The script verifies exact-version metadata, retention, authorized recovery and the restricted role negatives. It never sends an equal or later retention deadline. A generic live denial is inconclusive for Object Lock attribution even if simulation allows the mutation. The script preserves the result and exits 4 in that case.

### Recorded single-account outcomes

The owner reported **13 conclusive successes and two inconclusive Object Lock attributions**. The conclusive outcomes covered designated identities, bucket configuration, IAM simulation, conditional upload and duplicate rejection, version retention, the uploader and application read restrictions, the verifier and application mutation restrictions, wrong-digest rejection, exact-version digest verification, and byte-for-byte CMS recovery of the downloaded ciphertext.

The retention test role received denials for shortening retention and deleting the pinned version. IAM identity-policy simulation allowed both exact-object actions. The live responses did not establish that Object Lock caused either denial. The retained version and its Compliance deadline remained intact. The two outcomes remain inconclusive for attribution. The run used one administrative account and left organizationally independent storage, digest approval and recovery-key custody unverified.

**R-GOV-006 remains partially verified and is not fully accepted.** The owner authorizes V06 private integration with definitive Object Lock attribution and independently administered organizational custody outstanding, conditional on all other mandatory V06 acceptance requirements passing. Both items remain mandatory public-release blockers. [Requirement disposition](../audit/v06-requirement-dispositions.md) · [Milestone evidence](../verification/v06-continuation.md#single-account-s3-custody-verification)

### Manual procedure for separately administered custody

The following manual handoff is retained for a later independently administered custody environment; it is not part of the owner's single-account technical run above.

1. Set `CUSTODY_REGION=us-east-1` and `APPROVED_OBJECT_KEY=governance/v06-custody-verification.cms` for the uploader and verifier commands. On the independent custody machine, compare the sealed archive SHA-256 to the independently approved digest. Record the UTC upload start and run the uploader command in [custody handoff](governance-custody.md#operator-actions-for-synthetic-acceptance). Pin its returned version as `APPROVED_OBJECT_VERSION`. Set `APPROVED_RETENTION_UTC` to the upload start plus 24 hours, rounded down to the initial whole UTC second. Use the documented verifier command with the exact version, owner, digest and deadline.
2. Verify a second conditional PUT to the same key fails with HTTP 412. The uploader must receive AccessDenied for exact-version retrieval and retention reads. The verifier must receive AccessDenied for a PUT to the test key and for version deletion and retention changes. The application principal must receive AccessDenied on exact-version reads, upload and mutation attempts. Use synthetic-only paths and do not supply the CMS recovery key to any tested application identity. A wrong digest on the verifier must fail, while the correct digest accepts only the approved version.
3. After confirming the version is in Compliance mode, run the version deletion and retention-shortening tests with the independent test admin and **only** this synthetic version. The shorter date must remain in the future but precede the actual retain-until timestamp. Both operations must fail, even though the test admin has the two corresponding IAM actions. Read back the approved version, verify its digest, then recover it in the independent environment with the separately held CMS key and compare the synthetic export byte for byte.
4. Remove temporary session assignments and any temporary test-admin permissions after collecting redacted evidence. After the actual Object Lock deadline, have the independent custodian delete only the recorded version and the test bucket. Delete markers, if any, require separate exact-version cleanup. Keep the verification record and approved digest outside the bucket slated for removal.

Use `--expected-bucket-owner` in every S3 data-plane command. The privileged negative commands below must use the approved synthetic account and key. Do not use unversioned deletion because it creates a marker rather than testing deletion of the retained version.

```bash
aws --profile "$CUSTODY_TEST_ADMIN_PROFILE" --region us-east-1 s3api delete-object \
  --bucket "$CUSTODY_BUCKET" --key governance/v06-custody-verification.cms \
  --version-id "$APPROVED_OBJECT_VERSION" --expected-bucket-owner "$CUSTODY_ACCOUNT"
aws --profile "$CUSTODY_TEST_ADMIN_PROFILE" --region us-east-1 s3api put-object-retention \
  --bucket "$CUSTODY_BUCKET" --key governance/v06-custody-verification.cms \
  --version-id "$APPROVED_OBJECT_VERSION" --expected-bucket-owner "$CUSTODY_ACCOUNT" \
  --retention "Mode=COMPLIANCE,RetainUntilDate=$APPROVED_SHORTER_UTC"
```

A principal restriction is demonstrated only if credentials used in each test match the designated principal and the relevant action would otherwise be allowed by the intended policy. The locked bytes cannot prove who generated source evidence, absence of source omissions, or survival of an account closure. Custody administrators can alter permissions and bucket defaults for future uploads, hide a current view behind a marker when allowed, revoke access, delete an expired version, or mishandle the offline recovery key and independent digest. App-host administrators still control the local environment. Scope the result to the retained synthetic version and the demonstrated authorities.

## Cost

Budget under USD 0.01 for one 1 MiB S3 Standard version held for one day, up to 20 requests, and one small retrieval at ordinary `us-east-1` rates, before tax. At USD 0.023 per GB-month, the one-day storage is about USD 0.000001. The estimate uses a maximum USD 0.005 per 1,000 requests and excludes separately enabled audit services, IAM federation costs and existing workstation costs. No compute instance or KMS key is used. Confirm current rates and the bucket's expiry cleanup plan before authorizing the test. [S3 pricing](https://aws.amazon.com/s3/pricing/)
