# Confluxor website handoff

> **Historical website handoff.** The original repository identities and target date below describe the recorded handoff, not current onboarding. The current canonical product repository is `Confluxor/confluxor`. Do not reuse historical workflow/OIDC repository bindings without independently reviewing the actual deployment and approved trust configuration. Website and product release authority remain separate. [Current product status](../../docs/current-status.md).

The public website uses Confluxor, `https://confluxor.io` and a permanent WWW redirect. The product uses the Orchestrix runtime identifiers and the private `mmeshref/orchestrix` repository through V06/V06.1. The launch target stays at `2026-12-20T23:59:59Z`. Website publication and product release each require exact owner approval.

The reviewed commit `36832c45504c360be88279ab6fe220ee928f2348` and the pre-integration website commit `b9185d806990185d7624d0340e1da07fbebf095a` have identical trees under `web/` and both website workflow paths. This publication branch extracts those paths on top of qualified website checkpoint `6687fd87755467e93aa91f1662fe0e7c5c52df90`. Website tests, the two dormant workflow templates and their private operations instructions are in scope. The integration checkpoint remains in its original checkout. Website pre-launch qualification uses only the website acceptance inventory.

## Private preview and native acceptance

From `web/`, use `npm ci --ignore-scripts`, then `npm run build && npm run preview`. Open [the loopback preview](http://127.0.0.1:4173/). Production remains gated.

Run `npm run review:native` from a clean source commit on the Darwin ARM64 reference host. Inspect every private-preview and prelaunch PNG on the [side-by-side review page](../tests/visual/refined-hybrid/index.html). Record explicit owner approval of the exact proposal digest with `python3 -B scripts/visual-record.py approve --sha256 "$OWNER_APPROVED_SHA256"`. Commit the approved images and receipts. Run the final native gate from that clean, exact candidate:

```bash
bash scripts/qualify-native.sh
```

On a reference Mac with the pinned local provider mirror, add `--provider-mirror /absolute/path/to/mirror`. The 135 mandatory browser cases include 22 visual comparisons. Proposal collection and owner-approved visual qualification are separate.

## Owner-controlled setup and deployment

1. Use the existing Cloudflare zone and token with the [read-only DNS preflight](../infra/DNS.md). The owner and all four .io parent servers confirmed the existing Cloudflare delegation. No new delegation is needed. API ownership, exact zone identifiers, token scope and the zone export require the existing token in the owner’s private session.
2. Execute the [owner IAM bootstrap](../infra/iam/README.md) using the single-owner configuration. An exact MFA-protected owner principal can assume the three dedicated audit, recovery and key custody roles. The dedicated operator authenticates separately as `confluxor-website-infra`. Keep state, generated policy inputs and credentials in private storage.
3. After the dedicated AWS session and private variables are present, generate the first actual plan. The staged runbook covers new and existing state, validation of the AWS account, inspection of the binary plan and separate authorisation of its digest. The production plan also requires verified Cloudflare inputs. At this checkpoint the dedicated profile and private Terraform inputs are unavailable to the website process. [Staged operator sequence](operator-sequence.md)
4. Under the applicable exact approvals, validate ACM, provision the private origin and CloudFront with site records disabled, and verify budget alerts, TLS, security headers and correlated logging.
5. Use the existing private GitHub repository name for the exact OIDC binding. The website templates are dormant pending owner-authorised registration on the default branch and pinning on the controller ref. This step is independent of product acceptance. [Service-role setup](../infra/iam/SERVICE-ROLES.md)
6. Qualify the exact website source and stage the exact approved artifact. Verify the artifact and edge before an independently approved apex and WWW activation. Verify public bytes and redirects after the switch. Use the retained DNS and content rollback receipts if verification fails. [Deployment controller](../deployment/README.md)

The static website has no runtime service or inference dependency. AWS and Cloudflare remain optional website adapters. The subscription-first personal reference configuration is preserved.
