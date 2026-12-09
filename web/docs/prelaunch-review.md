# Website owner review and lead handoff

The [Confluxor handoff](confluxor-handoff.md) supersedes the domain, branding and branch decisions for current work. The results below retain their original candidates and scope.

**Candidate for private review. Native qualification and first public publication are pending.** Follow the current Confluxor handoff for independent website qualification and staged publication.

## Current operator package

The owner selected [Refined Hybrid](../brand/README.md) from the shortlist at `750e8205d20c12b0d3a7e404296c1315914f0e53`. The final website descends from that candidate. The original 11 qualified images and historical receipts are separate from the [final visual baseline review](../tests/visual/refined-hybrid/README.md). Use the [staged deployment procedure](operator-sequence.md) for account discovery, access, infrastructure approval, cutover and recovery.

The dedicated [owner IAM bootstrap](../infra/iam/README.md) succeeds the Refined Hybrid checkpoint. The public presentation and existing visual review are preserved.

### Dedicated IAM verification

The owner IAM package uses a separate private Terraform state and the existing locked AWS provider. Offline qualification covers 63 operator and IAM cases, three edge cases, eleven website Terraform mock plans and two generated owner IAM mock plans. The website acceptance gate adds 25 unit, seven publication/HTTP, 24 deployment and three visual-receipt cases. All 138 deterministic cases passed. Both public builds have identical objects to the Refined Hybrid checkpoint. The 135 native browser cases, 22 final screenshots, execution of the owner IAM bootstrap, effective-access verification and a real website Terraform plan remain outstanding. The existing website preview serves the same bytes.

During integration the new owner-managed IAM diagnostic obscured the established deletion diagnostic. The final guard preserves both messages and all rejection cases. The [private source inventory and handoff](private-delivery.md) distinguish candidate preparation from publication.

### Refined Hybrid checkpoint evidence

The managed run passed 104 deterministic cases. These comprised 25 website unit, seven publication/HTTP, 24 deployment and rollback, three visual receipt, 31 operator/DNS/audit, three edge-function and eleven Terraform mock cases. The Astro checker reported zero warnings and errors. Both dormant workflow templates passed Actionlint. All eleven qualified image hashes matched. The Trivy report retained seven low and two medium occurrences.

The first elapsed-target test run exposed a missing shared logo in its isolated Astro fixture. Adding the production SVG to the fixture restored both the unconfirmed and expired builds. Its release-authority assertions are unchanged. The final seven publication and HTTP cases passed.

All 135 Playwright cases are registered, including 22 full-page comparisons. The managed environment has an established native browser launch restriction. The final image inventory is empty until native capture. The exact reference Mac procedure and [side-by-side image review](../tests/visual/refined-hybrid/index.html) are private. The [name-screening result](brand-screening.md) and [prerequisite discovery](prerequisite-discovery.md) accompany the handoff.

The final package in the supplied workspace is `web/.delivery/refined-hybrid/`. It binds the child of the staged checkpoint to the Git tree, changed-path list, public object manifest, ZIP digest and offline verification receipts. This review artifact has no public deployment approval.

## Historical comparison and infrastructure checkpoint

The preserved website checkout is `/private/tmp/orchestrix-prelaunch-candidate.ZDBSBDAu/repository`, at `7575d36a8704b67501b8eb69a7f6bb06ba044c0b`. Open [the branding comparison](http://127.0.0.1:4192/) or [Register](http://127.0.0.1:4192/#register). Restart this loopback-only review from any directory with:

```sh
python3 -m http.server 4192 --bind 127.0.0.1 --directory /private/tmp/orchestrix-prelaunch-candidate.ZDBSBDAu/repository/web/branding
```

[Deployment prerequisites and nine-step procedure](operator-sequence.md) · [All nine original scanner findings](../infra/FINDINGS.md) · [Itemized operating estimate](../infra/COST.md) · [Final native qualification](../README.md#local-verification)

The infrastructure review is a child of the delivered website commit. Its local checkout is `/private/tmp/orchestrix-budget-review.GPEGmmds/repository`. The change adds a $75 monthly budget, state and alarm encryption keys, S3 access logging and a stricter final acceptance gate. All 33 public objects match the delivered website manifest. The three marks and eleven historical reference images retain their delivered bytes. Offline verification covers 59 passing cases (21 unit, seven publication/HTTP, 14 deployment and 17 infrastructure). All 135 native browser cases remain outstanding. The full acceptance gate is open.

## Review the candidate

1. Inspect the [production brand assets](../brand/README.md), then review production screenshots using the [final visual baseline guide](../tests/visual/refined-hybrid/README.md).
2. Open the [local public-prelaunch build](deployment.md#local-pre-launch-review). Review the homepage, exact date in London, mobile layout, dark theme, project guides and disabled distribution. A past target produces a pending-approval state. The product repository remains private.
3. Review the [infrastructure and secure bootstrap](../infra/README.md), [DNS migration and rollback](../infra/DNS.md), [itemized cost model](../infra/COST.md) and [content publish and rollback](../deployment/README.md).

## Evidence at the delivered 7575d36 checkpoint

| Boundary              | Evidence or outstanding work                                                                                                                                                                                                                                                                                                                             |
| --------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Qualified parent      | `feature/orchestrix-website` at `6687fd87755467e93aa91f1662fe0e7c5c52df90`. Owner-native 119/119, historic receipt and eleven original screenshots preserved.                                                                                                                                                                                            |
| Candidate source      | `feature/website-prelaunch`. The separate private delivery receipt binds the final commit, tree, changed-path inventory and static checksum. The bundle requires the qualified parent.                                                                                                                                                                   |
| Website               | One Astro project, 15 HTML pages including the error page. Locked dependencies. Twenty-one unit and seven publication/static HTTP cases. Real builds cover private preview, legacy pre-release, public pre-launch, gated product release, unconfirmed and elapsed target configurations.                                                                 |
| Browser qualification | Playwright enumerates 135 cases: Chromium 71, Firefox 32 and WebKit 32. That includes 22 visual comparisons across both builds. The sandbox preflight failed before any browser rendered. Chromium's Mach service was denied, Firefox and WebKit aborted. Native proposal capture, owner visual review and candidate browser results remain outstanding. |
| Delivery controller   | Fourteen synthetic cases cover provenance, asset identity, independent output checks, caching, owner approval, initial withdrawal, successful rollback, interrupted deploy recovery and HTTPS smoke expectations. Both workflow templates passed Actionlint.                                                                                             |
| Infrastructure        | Three Terraform roots validate. Seven mock Terraform cases, six Python operator/DNS cases and three edge-function cases. Additional plan assertions cover monitoring and budgets. Trivy returned nine findings across five rules. The current register re-evaluates each occurrence.                                                                     |
| Live acceptance       | Pending separately authorised Terraform apply, DNS changes, GitHub OIDC use, certificate validation, HTTPS checks against the exact bytes, direct-origin denial, IAM simulation, budget notification and rollback exercise.                                                                                                                              |
| Product acceptance    | Independent V06/V06.1 qualification, V11 assurance, exact product approval, visibility and public distribution are outside website authority.                                                                                                                                                                                                            |

On the reference Mac, run `npm run review:native` from `web/` to capture separate proposals. After explicit image approval and incorporation of the reviewed images, run `bash scripts/qualify-native.sh` from `web/` against the final revision. Inspect every engine receipt under `.reports/prelaunch/`. A blocked mandatory workload leaves qualification open.

## Owner decisions and readiness

| Decision                      | Disposition                                                                                                                                                                                                                                                                                                |
| ----------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Domain and canonical hostname | Confirmed. GoDaddy registration for orchestrix.world, Cloudflare DNS, apex HTTPS canonical, permanent WWW redirect with path and query.                                                                                                                                                                    |
| V1.0 target                   | Confirmed in [launch configuration](../src/config/launch.json). The display uses Europe/London. Rescheduling requires a configuration edit and reviewed website build.                                                                                                                                     |
| AWS budget                    | Confirmed USD 75 monthly account-wide alert, actual 50/80/100% and forecast 100%. Set the notification email privately.                                                                                                                                                                                    |
| Brand and content             | Refined Hybrid is approved and applied. Review the resulting content, social graphic and native visual proposals.                                                                                                                                                                                          |
| Accounts and identity         | Supply approved AWS account, region, state/administration roles, bucket prefix, deployment identity and notification destination. Select Cloudflare account/zone and zone-scoped token. Confirm GoDaddy API eligibility or choose manual delegation. Exchange credentials through operator secret storage. |
| DNS and infrastructure        | Review record inventory, DNSSEC/DS plan, service continuity, exact rollback and saved Terraform plans. Authorise spending, each apply and registrar changes separately.                                                                                                                                    |
| Initial publication           | Review the exact revision and artifact digest. After native qualification, enable reviewed website-only workflow definitions and OIDC trust, then explicitly approve publication. Keep the product CI settings intact.                                                                                     |

## Integration and recovery

The original private delivery directory `web/.delivery/prelaunch/` contains `HANDOFF.json`, `changed-paths.txt`, `source-manifest.txt`, `candidate.bundle`, `site.zip`, the object manifest and checksums. The source bundle and manifests are private handoff material. Only the checked static object set goes to the content origin. Verify the bundle using a checkout containing its parent:

```sh
git bundle verify /path/to/candidate.bundle
git fetch /path/to/candidate.bundle refs/heads/feature/website-prelaunch
git diff --stat 6687fd87755467e93aa91f1662fe0e7c5c52df90 FETCH_HEAD
git rev-parse FETCH_HEAD
```

Match the resulting commit to the handoff receipt. Review `web/`, two dormant website workflow templates, the root notice inventory and the linked roadmap, architecture, changelog and context notes. Reconcile documentation in the lead's checkout at integration. No backend code, product workflow definitions, applied migration checksums or runtime settings form part of this change.

The follow-up receipt, changed paths, unfiltered offline scanner results and incremental Git bundle are under `web/.delivery/infrastructure-review/` in the supplied workspace. After fetching the first bundle, verify the follow-up bundle in the same checkout and fetch its `refs/heads/feature/website-infrastructure-review` ref. Compare its commit and tree with the follow-up receipt.

The [website architecture decision](website-architecture-decision.md) records the trust and hosting boundaries. Website hosting introduces optional AWS and Cloudflare dependencies outside Core. The product's original personal deployment defaults and provider independence are preserved. The site runs with no product database, provider credential, model or inference service.
