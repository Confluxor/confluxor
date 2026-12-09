# Website qualification, publication and recovery

This controller serves the informational website at **https://confluxor.io**. It accepts only a public pre-launch envelope. The V1 launch timestamp has no input to the controller. The private product repository, product CI and V11 product-release controls have separate owners and gates.

## Review without deployment

Run the website's consolidated native acceptance procedure. Its original receipt and visual baselines belong to the qualified checkpoint. Review proposed visual changes on the matching host and approve the candidate baselines before using the deployment workflow. In a clean exact checkout, following acceptance, reproduce the review envelope from the repository root:

```sh
test -z "$(git status --porcelain)"
cd web
export ORCHESTRIX_PUBLICATION=public-prelaunch
npm run build
npm run output:check
python3 -B deployment/artifact.py dist "$(git rev-parse HEAD)" .delivery/prelaunch
(cd .delivery/prelaunch && shasum -a 256 -c SHA256SUMS)
python3 -B -m unittest discover -s deployment -p 'test_*.py'
```

Use a clean build environment without other publication settings. The ZIP has deterministic ordering and timestamps. Its internal manifest binds the full source commit, publication mode, canonical origin, object hashes, lengths, MIME types and cache controls. The accompanying checksum identifies the exact ZIP. `dist/.nojekyll` is an empty GitHub Pages marker and is omitted from S3 delivery. Local reports, source, brand review materials, manifests, Terraform and credentials never enter the public bucket. The public build and the controller independently check availability. The controller rejects private repository references, install commands, links inside unavailable actions, unreviewed file classes and incorrect fingerprinted asset paths. All text and SVGs, including diagrams and alternate representations, still require owner review before exact artifact approval.

## One-time owner bootstrap

1. Review the [infrastructure procedure](../infra/README.md). Establish independently recoverable state, inventory DNS, reconcile existing records and obtain distinct spending, Terraform and registrar approvals. Create the approved infrastructure. Verify the dedicated content bucket is empty before first publication and the archive bucket has versioning, privacy and conditional-create enforcement.
2. Review the two registered website definitions under `.github/workflows/` and the controller at the exact commit. For a new environment, registration is a repository-owner action. GitHub discovers manual-dispatch workflows on the default branch only. Arrange an individually approved integration of these narrow definitions there and a reviewed controller ref containing both definitions and `web/deployment`, preserving the existing product CI state. Confirm current GitHub Action pins against their upstream repositories and permit only the required actions. Keep default GITHUB_TOKEN permissions read-only. [GitHub manual dispatch](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#workflow_dispatch)
3. Configure standard GitHub OIDC in AWS for audience `sts.amazonaws.com`. Review all existing repository OIDC consumers before changing its subject format. Use the immutable owner/repository IDs and ordered claims from the Terraform identity module: `repo`, `actor_id`, `event_name`, `workflow_ref`, `workflow_sha`. Check the resulting subject against Terraform privately without logging or sharing the token. The role requires exact equality with the owner's actor ID, manual dispatch, full workflow path/ref and reviewed controller commit. A different workflow, actor or commit cannot assume it. A controller update requires fresh infrastructure-admin trust review. Preserve existing product identity contracts when planning any repository-wide OIDC change. [GitHub OIDC subject configuration](https://docs.github.com/en/actions/reference/security/oidc)
4. With the authorised infrastructure administrator's temporary session, run `python3 -B web/deployment/check_role.py --role "$DEPLOY_ROLE" --bucket "$CONTENT_BUCKET" --archive "$ARCHIVE_BUCKET" --distribution "$DISTRIBUTION_ID"`. This simulates representative allowed and denied identity-policy decisions. Also inspect the exact trust policy, attached/inline policies and bucket policies. Live OIDC, origin denial, TLS and actual deployed content each have their own acceptance check.
5. Configure repository variables `WEBSITE_CONTENT_BUCKET`, `WEBSITE_ARCHIVE_BUCKET`, `WEBSITE_DISTRIBUTION_ID`, `WEBSITE_DEPLOY_ROLE_ARN` and `WEBSITE_AWS_REGION` from the approved Terraform outputs. Validate that the region matches the content bucket. Leave `WEBSITE_PUBLICATION_ENABLED` unset until explicit owner authorisation.

The repository was checked read-only on 9 December 2026. GitHub identified a personal private repository. The account endpoint omitted its plan, the protected-branch API returned HTTP 403 with an upgrade requirement, and both existing environments reported zero protection rules. GitHub documents private repository required reviewers as plan-dependent. This preparation relies on IAM-pinned owner/workflow identity, owner dispatch, checked qualification provenance and an exact digest. It requires no paid protection rule. Recheck plan entitlements and the live OIDC trust during bootstrap. An environment name or an editable repository variable alone grants no AWS access. [GitHub deployments and environments](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments)

## Stage the first deployment before DNS traffic activation

The operator first inventories and prepares both authoritative zones, retains the existing service records through delegation, validates the us-east-1 ACM certificate and provisions the distribution with website traffic records disabled. Check that the dedicated content bucket is empty. The workflow requires approval to write site content. The stage can be reached by a client that deliberately connects to the CloudFront edge using the production Host header and TLS name. Stage only an artifact the owner has cleared for that exposure.

1. Qualify the exact final commit and review its `site.zip` digest. Dispatch the dormant publication workflow only after its separate activation approval. Use operation `stage`, the successful qualification run, full commit, ZIP digest and `approve stage confluxor.io <revision> <digest>`. It verifies the same provenance as later publications. It checks the distribution origin, hostnames and empty dedicated bucket before writing any objects, then installs all objects, completes invalidation and checks the production hostnames over an explicit connection to the selected distribution. DNS still serves its original records. A successful stage freezes that exact archive in the private journal. Ordinary publication, replacement, rollback and withdrawal cannot alter it during cutover.
2. Immediately before applying the separately approved traffic-only plan, run the independent, read-only readiness gate using temporary operator credentials. It checks the AWS account, expected bucket ownership, stable stage journal, approved archive, full origin inventory and each object's bytes. It checks distribution deployment, aliases and routing, signed OAC and the private bucket's policy and four public-access blocks. It exercises both hostnames using their actual TLS names with TCP pinned to the distribution, verifies every approved HTTPS object and security header, checks the custom 404, validates redirects and confirms anonymous S3 access is denied. It checks the archive's pre-launch markup, unavailable visitor actions and private-content rules independently. A failure or changed journal blocks activation. The wrapper repeats the live gate at the apply boundary. [AWS distribution response](https://docs.aws.amazon.com/cli/latest/reference/cloudfront/get-distribution.html) · [OAC response](https://docs.aws.amazon.com/cli/latest/reference/cloudfront/get-origin-access-control.html)
3. Activate only the separately planned apex and WWW traffic records after the gate passes. Preserve the prior RRsets, TTLs, old service and delegation. Verify the records through the authoritative provider. Immediately repeat the readiness gate in `post-cutover` mode. Its requests use normal public DNS and certificate validation for both hostnames. Retain timestamped private receipts and check propagation at additional approved resolvers. Temporary resolver disagreement is possible during the prior TTL. Keep the stage frozen until verified.
4. After public verification succeeds and the owner approves, dispatch `activate` using the staged revision, digest and `approve activate confluxor.io <revision> <digest>`. It checks the public endpoints again and records verified activation before allowing future routine deployments. The journal links the immutable activation record, allowing repeated read-only public verification for this first release. A failed post-cutover or activate check leaves the approved content in place. Restore the prior traffic RRsets through the separately authorised DNS rollback if required and recheck the old service. Keep the journal and artifact intact for investigation or another approved attempt.

From the repository root, the following commands produce private evidence before and after the separately approved DNS change. The fresh gate is part of the traffic apply procedure. An earlier JSON receipt cannot authorise a later cutover. Its temporary read-only session requires CloudFront GetDistribution/GetOriginAccessControl, access to the dedicated content bucket's block and policy/status, ListBucket and GetObject for that bucket, and HeadBucket/ListBucket and read access to the archive's journal, exact release key and activation record. Use the approved account, region, bucket names and distribution outputs. Keep the content deployment identity separate from this operator identity.

```bash
gate_args=(--revision "$REVISION" --digest "$DIGEST" --bucket "$CONTENT_BUCKET"
           --archive "$ARCHIVE_BUCKET" --distribution "$DISTRIBUTION_ID"
           --region "$AWS_REGION" --account "$AWS_ACCOUNT")
python3 -B web/deployment/readiness.py pre-cutover "${gate_args[@]}" > "$PRIVATE/pre-cutover.json"
# Proceed through the separate, approved traffic plan and apply.
python3 -B web/deployment/readiness.py post-cutover "${gate_args[@]}" > "$PRIVATE/post-cutover.json"
```

## Routine content deployment

Use the same distribution, private buckets and content role as the initial deployment. The two website workflows are registered under their existing names. The qualification workflow verifies the native receipt and exact ZIP on an Ubuntu runner using read-only repository access. The publication workflow checks provenance again and runs only the reviewed delivery code with temporary OIDC credentials.

On the owner-native Mac, review the new visual proposal and run `bash web/scripts/qualify-native.sh` on the exact clean, approved revision. Point a private branch at that revision. Keep this controller branch at the reviewed commit during publication. The qualification workflow requires it to match the candidate. With the dedicated operator session and GitHub owner login, prepare the reviewed update:

```bash
umask 077
review_dir=$(mktemp -d "${TMPDIR:-/tmp}/confluxor-update.XXXXXXXX")
python3 -B web/deployment/maintain.py review --ref feature/confluxor-website-closure --review "$review_dir/update.json"
```

Inspect the exact ZIP digest, previous live artifact and trust diff in `update.json`. If the existing role still pins the previous controller, the owner separately approves the exact trust file and updates only the existing role from an authorised administration session. Confirm the review digest before using the sibling trust file. The generated trust keeps the immutable repository ID, owner, manual-dispatch event and full workflow path. Only the approved branch and commit may assume the role. Update the private Terraform inputs for the new ref and SHA before a future hosting plan.

```bash
aws iam update-assume-role-policy --role-name confluxor-website-deployment-role \
  --policy-document "file://$review_dir/update.trust.json"
# Return to the dedicated infrastructure operator session.
python3 -B web/deployment/maintain.py publish --ref feature/confluxor-website-closure \
  --review "$review_dir/update.json" --approve "$OWNER_APPROVED_REVIEW_SHA256"
```

The controller uploads only the approved ZIP and native receipt as private Git blobs, checks the exact workflow runs, and verifies the public site after the worker commits the deployment. The private run journal records the dispatch intent and actual GitHub run IDs. Resume with the same review and hash. An ambiguous request is reconciled against repository events before retrying. If the workflow failed or another transaction is pending, inspect the versioned archive journal and use the existing exact recovery or rollback operation before authorising another update. The GitHub publication toggle is disabled when the controller exits after the publishing stage. A hard process interruption may leave it enabled. Inspect the recorded run and resume the same command to verify the live artifact and close the toggle.

The worker retains previous content-addressed assets until reviewed cleanup and performs HTTPS verification before committing the new journal. Keep versioned archives and receipt history. The website artifact has no DNS, product release or infrastructure authority.

## Rollback and incident recovery

- **Content**. With owner authority, read `control/current.json` from the private archive and inspect the manifest of its `previous` digest. Dispatch `rollback` with that digest, its exact source revision and matching approval text. The controller verifies the immutable archive and checks that it is the recorded previous verified version, restores it, invalidates CloudFront, runs the same HTTPS checks and records the resulting digest. Keep archive versions and old hashed assets for at least the lifetime of cached documents. The default retains them until reviewed administrative cleanup.
- **Failed smoke or partial upload**. The workflow automatically restores and rechecks the prior deployment. For a failed or interrupted initial stage, the controller removes only candidate objects, invalidates and verifies withdrawal at the pinned distribution while existing DNS keeps serving its previous destination. Any failure exits nonzero even after successful automatic restoration. The failed envelope stays private in the archive. The workflow never runs a bucket-wide destructive sync.
- **Interrupted or uncertain transaction**. Inspect the versioned journal and `records/`. A pending transaction blocks new publications. Confirm the previous runner stopped, inspect the current pointer, and dispatch `recover` with the exact pending revision/digest and fresh approval. It restores the last known good state. A lost response after final commit requires reading the journal and verifying actual bytes first. Repeating an already-current publication checks the site without changing history.
- **Infrastructure**. Reconcile drift, prepare a reviewed plan from the previous known-good infrastructure revision against the same protected state, then obtain specific apply approval. Recover damaged state via the bootstrap procedure. Reverting static files cannot reverse a certificate, OAC, policy, IAM or distribution change.
- **DNS**. Follow the DNS migration rollback plan and the registrar DS and TTL timing in the infrastructure runbook. Preserve record snapshots and retain both providers' equivalent zones until propagation completes. Content rollback has no DNS permissions.

## Verification scope

`test_delivery.py` checks deterministic archives, type/path and private-resource rejection, tampered bytes, immutable asset keys, conditional writes, exact rollback identity, automatic restoration, first-deploy withdrawal and interrupted recovery using a synthetic store. HTTP checks exercise positive and negative synthetic responses. Run actionlint against both website YAML files. Routine CI uses pinned action revisions. Provisioned-resource IAM, DNS, CloudFront, TLS, AWS OIDC and live rollback qualification remain owner-authorised post-provisioning steps. The staged tests cover first-publication denial, journal freeze and recovery, qualification provenance, pre/post transport, actual HTTP Host and TLS SNI selection, origin integrity, OAC/policy failures and concurrent journal changes. Retain the first successful end-to-end drill privately before claiming live rollback acceptance.
