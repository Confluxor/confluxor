# Website qualification, publication and recovery

This controller serves the informational website at **https://confluxor.io**. It accepts only a public pre-launch envelope. The V1 launch timestamp has no input to the controller. The public source repository and product release have separate controls.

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
2. Review the public website workflows on `main`. The approved administrator manually dispatches the qualification or publication entry point there. The publication entry point calls `website-delivery.yml` by exact commit. That reusable workflow checks out the reviewed deployment code by exact commit and verifies the qualification workflow blob, owner, run, source revision and artifact before obtaining credentials. Keep product workflows and the repository-wide OIDC subject template at their recorded settings.
3. The website role binds the immutable repository, organisation and operator IDs, `workflow_dispatch`, the publication path on `main`, a full calling-workflow SHA, and the exact reusable workflow path and commit. AWS binds the reusable workflow through `job_workflow_ref`. Ordinary commits on `main` require no trust update. Replacing either immutable pin requires review of the controller and its trust. [AWS OIDC condition keys](https://docs.aws.amazon.com/IAM/latest/UserGuide/reference_policies_iam-condition-keys.html#condition-keys-wif)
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

## Native review

The read-only `Website native visual review` job runs on Apple Silicon for the designated administrator’s same-repository website PRs into `dev`, or by manual dispatch on `main`. Its temporary checkout keeps the prior artwork separate. It cannot sign product binaries or assume the deployment role. The workflow checks both site modes, preserves the historical baselines and returns 22 proposed images with `proposal.json`. A successful proposal is pending review.

Download the proposal for the exact source. Confirm the proposal digest in the run summary and inspect the images against the existing gallery. Keep the previous gallery in Git history. Use a fresh review checkout, stage only the new PNGs and proposal in `web/tests/visual/refined-hybrid-v1-portal/`, and retain the old approval outside that checkout. After explicit owner approval of the new digest, run the native verification suite and `python3 -B scripts/visual-record.py approve --sha256 "$OWNER_APPROVED_SHA256"` from `web/`. Commit the reviewed references and approval together. Changes to website or workflow source require another proposal.

## Routine content deployment

Use the same distribution, private buckets and content role as the initial deployment. The qualification and publication workflows retain their existing names. The qualification workflow verifies the native receipt and exact ZIP on an Ubuntu runner using read-only repository access. The publication workflow checks provenance again and runs only the reviewed delivery code with temporary OIDC credentials.

On the owner-native Mac, review the visual proposal and run `bash web/scripts/qualify-native.sh` on the clean approved `main` revision for the website update. With the dedicated operator session and GitHub owner login, prepare the exact review. The controller checks that public `main` points to the qualified revision and the live role already trusts the pinned reusable workflow.

```bash
umask 077
review_dir=$(mktemp -d "${TMPDIR:-/tmp}/confluxor-update.XXXXXXXX")
python3 -B web/deployment/maintain.py review --review "$review_dir/update.json"
python3 -B web/deployment/maintain.py publish --review "$review_dir/update.json" \
  --approve "$OWNER_APPROVED_REVIEW_SHA256"
```

The owner can dispatch `website-publish.yml` on `main` with operation `verify`, the deployed revision and ZIP digest, and `approve verify confluxor.io <revision> <digest>`. The reusable workflow verifies role assumption with STS while the publication toggle is closed. The restricted infrastructure operator can independently run `readiness.py live` against the current journal artifact.

The controller uploads only the approved ZIP and native receipt as public Git blobs. The receipt contains only identities, hashes and test results. Keep logs, raw reports and operational reviews outside Git. The controller then checks the exact workflow runs, and verifies the public site after the worker commits the deployment. The private run journal records the dispatch intent and actual GitHub run IDs. Resume with the same review and hash. An ambiguous request is reconciled against repository events before retrying. If the workflow failed or another transaction is pending, inspect the versioned archive journal and use the existing exact recovery or rollback operation before authorising another update. The GitHub publication toggle is disabled when the controller exits after the publishing stage. A hard process interruption may leave it enabled. Inspect the recorded run and resume the same command to verify the live artifact and close the toggle.

The worker retains previous content-addressed assets until reviewed cleanup and performs HTTPS verification before committing the new journal. Keep versioned archives and receipt history. The website artifact has no DNS, product release or infrastructure authority.

### Historical routing and roadmap update

The following record applies to the former repository only. The organisation workflow requires full native qualification. Do not use the historical commands or trust changes for current updates.

This update uses the unchanged website infrastructure and the [previously qualified website](../docs/deployment-receipt-0626f50.md). The focused gate verifies the exact content and test inputs, permits only the documented build-tool advisories for this update, and requires fresh native Chromium results. The publication review compares the candidate with the archived prior ZIP. Only home, features, roadmap and the roadmap summary on the docs page may change, with four new diagram assets.

On the native Apple Silicon Mac, use the clean final revision with its complete Git history, Node and npm from the website prerequisites, and the locked Playwright Chromium installed. Run from the repository root:

```sh
python3 -B web/deployment/focused.py
```

Use `focused.py prepare` to run deterministic checks and prepare the exact ZIP without launching a browser. On the same checkout and prepared bytes, `focused.py browser` runs or retries the six real Chromium cases without repeating successful preparation. The browser serves the prepared public build on loopback and checks home, features and roadmap in desktop/light and mobile/dark. All images must decode, pages must fit the viewport, roadmap full-resolution links must serve the expected images, and all six axe scans must report zero violations. Preparation alone cannot seal a candidate. If the revision or build bytes change, prepare again. Private evidence stays in `web/.reports/prelaunch`.

With the website publication toggle closed, run the review command in [Routine content deployment](#routine-content-deployment). Compare the private review digest, exact revision, ZIP, recorded prior release and both trust documents before approval. The review captures the actual current trust and prepares a temporary trust that admits only the reviewed calling revision and immutable reusable workflow. Wait for exact review approval and separate authority to update the website deployment role before applying. With the authorised AWS operator session, compare the live role trust to the captured preimage and use the same reviewed directory:

```sh
(
  set -eu
  role=confluxor-website-deployment-role
  test "$(shasum -a 256 "$review_dir/update.json" | cut -d ' ' -f 1)" = "$OWNER_APPROVED_REVIEW_SHA256"
  jq -eS '.trust_before' "$review_dir/update.json" > "$review_dir/before-trust.sorted.json"
  jq -eS '.trust_after' "$review_dir/update.json" > "$review_dir/temporary-trust.sorted.json"
  aws iam get-role --role-name "$role" --query Role.AssumeRolePolicyDocument --output json > "$review_dir/live-trust.json"
  jq -S . "$review_dir/live-trust.json" > "$review_dir/live-trust.sorted.json"
  cmp "$review_dir/live-trust.sorted.json" "$review_dir/before-trust.sorted.json"
  aws iam update-assume-role-policy --role-name "$role" --policy-document "file://$review_dir/temporary-trust.sorted.json"
)
```

Run the reviewed publish command. It rechecks the temporary trust before dispatch and closes the publication toggle on exit. After live verification, compare the role again and restore the captured trust with the same operator session:

```sh
(
  set -eu
  role=confluxor-website-deployment-role
  test "$(shasum -a 256 "$review_dir/update.json" | cut -d ' ' -f 1)" = "$OWNER_APPROVED_REVIEW_SHA256"
  jq -eS '.trust_before' "$review_dir/update.json" > "$review_dir/before-trust.sorted.json"
  jq -eS '.trust_after' "$review_dir/update.json" > "$review_dir/temporary-trust.sorted.json"
  aws iam get-role --role-name "$role" --query Role.AssumeRolePolicyDocument --output json > "$review_dir/live-trust.json"
  jq -S . "$review_dir/live-trust.json" > "$review_dir/live-trust.sorted.json"
  cmp "$review_dir/live-trust.sorted.json" "$review_dir/temporary-trust.sorted.json"
  aws iam update-assume-role-policy --role-name "$role" --policy-document "file://$review_dir/before-trust.sorted.json"
  aws iam get-role --role-name "$role" --query Role.AssumeRolePolicyDocument --output json > "$review_dir/live-trust.json"
  jq -S . "$review_dir/live-trust.json" > "$review_dir/live-trust.sorted.json"
  cmp "$review_dir/live-trust.sorted.json" "$review_dir/before-trust.sorted.json"
)
```

If dispatch or smoke is interrupted, follow the existing journal recovery procedure and reconcile GitHub run status and the publication toggle before restoring trust. Keep the review, ZIP and receipts private.

## Rollback and incident recovery

- **Content**. With owner authority, read `control/current.json` from the private archive and inspect the manifest of its `previous` digest. Dispatch `rollback` with that digest, its exact source revision and matching approval text. The controller verifies the immutable archive and checks that it is the recorded previous verified version, restores it, invalidates CloudFront, runs the same HTTPS checks and records the resulting digest. Keep archive versions and old hashed assets for at least the lifetime of cached documents. The default retains them until reviewed administrative cleanup.
- **Failed smoke or partial upload**. The workflow automatically restores and rechecks the prior deployment. For a failed or interrupted initial stage, the controller removes only candidate objects, invalidates and verifies withdrawal at the pinned distribution while existing DNS keeps serving its previous destination. Any failure exits nonzero even after successful automatic restoration. The failed envelope stays private in the archive. The workflow never runs a bucket-wide destructive sync.
- **Interrupted or uncertain transaction**. Inspect the versioned journal and `records/`. A pending transaction blocks new publications. Confirm the previous runner stopped, inspect the current pointer, and dispatch `recover` with the exact pending revision/digest and fresh approval. It restores the last known good state. A lost response after final commit requires reading the journal and verifying actual bytes first. Repeating an already-current publication checks the site without changing history.
- **Infrastructure**. Reconcile drift, prepare a reviewed plan from the previous known-good infrastructure revision against the same protected state, then obtain specific apply approval. Recover damaged state via the bootstrap procedure. Reverting static files cannot reverse a certificate, OAC, policy, IAM or distribution change.
- **DNS**. Follow the DNS migration rollback plan and the registrar DS and TTL timing in the infrastructure runbook. Preserve record snapshots and retain both providers' equivalent zones until propagation completes. Content rollback has no DNS permissions.

## Verification scope

`test_delivery.py` checks deterministic archives, type/path and private-resource rejection, tampered bytes, immutable asset keys, conditional writes, exact rollback identity, automatic restoration, first-deploy withdrawal and interrupted recovery using a synthetic store. HTTP checks exercise positive and negative synthetic responses. Run actionlint against all website YAML files. Routine CI uses pinned action revisions. Provisioned-resource IAM, DNS, CloudFront, TLS, AWS OIDC and live rollback qualification remain owner-authorised post-provisioning steps. The staged tests cover first-publication denial, journal freeze and recovery, qualification provenance, pre/post transport, actual HTTP Host and TLS SNI selection, origin integrity, OAC/policy failures and concurrent journal changes. Retain the first successful end-to-end drill privately before claiming live rollback acceptance.
