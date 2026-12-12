# Website publication

The website has its own release decision. A local public pre-launch build is a review artifact. The publishing controller requires separate owner authority for the exact website revision and artifact digest.

| Build state                          | Discovery                                                                                                            | Product access                                                    |
| ------------------------------------ | -------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------- |
| `private-preview` (default)          | No sitemap, canonical URL or social metadata. Robots deny crawling. Serve locally or behind access control.          | Private checkout guidance for authorised engineers.               |
| `public-prelaunch`                   | Indexable guides, canonical URLs, social cards, structured data and sitemap at the apex. The error page is excluded. | Informational content only. Public resources display Coming Soon. |
| `public-release`                     | Public metadata for the approved release.                                                                            | Only the specified release and validated same-version artifacts.  |
| `pre-release` (legacy private build) | Same crawl restrictions as private preview.                                                                          | Private review only.                                              |

## Local pre-launch review

From `web/`, with the locked dependencies installed, build a separate candidate and serve it on loopback:

```sh
ORCHESTRIX_PUBLICATION=public-prelaunch npm run build -- --outDir .reports/prelaunch/public-dist
ORCHESTRIX_PUBLICATION=public-prelaunch ORCHESTRIX_SERVE_DIR=.reports/prelaunch/public-dist npm run preview
```

Open the URL printed by the preview server. Review the homepage in both themes, follow the guides, and inspect the releases, installation, contribution and portal pages. The [production identity guide](../brand/README.md) gives the approved logo and theme tokens. Review the [actual native reference images](../tests/visual/refined-hybrid/README.md) before signing off the visual baseline.

## Publication inputs

`ORCHESTRIX_PUBLICATION` selects the output. Private builds support a slash-delimited `ORCHESTRIX_BASE_PATH`. Public pre-launch uses the apex root and rejects a conflicting canonical URL or path prefix. Production CDN settings redirect WWW to HTTPS at the apex.

The owner sets the UTC `target` and reference `timeZone` in [launch.json](../src/config/launch.json). Set `target` to JSON `null` when unconfirmed. Rebuilding updates the clock and human-readable target. Without scripting the page displays the exact target in London. With scripting it measures elapsed wall time, refreshes on resumption and stops at zero with a final-approval notice.

[Resource availability](../src/config/availability.mjs) and the release registry determine product access at build time. The clock cannot grant any authority. The production deployment controller accepts public pre-launch envelopes only. A future public product release requires a separately reviewed process for V12 and the owner's exact publication decision.

For a separately authorised product-release build, provide all of the following:

| Input                                                    | Verified value                                                                                                       |
| -------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------- |
| `ORCHESTRIX_VERSION`, `ORCHESTRIX_DOCS_VERSION`          | Same approved stable V1 tag                                                                                          |
| `ORCHESTRIX_RELEASE_REVISION`, `ORCHESTRIX_V11_REVISION` | Same full commit, after independent V12 assurance. The environment variable retains its original compatibility name. |
| `ORCHESTRIX_OWNER_APPROVAL`                              | `approved:<V1 tag>:<full product commit>`                                                                            |
| `ORCHESTRIX_REPOSITORY_PUBLIC`                           | `confirmed` after separate owner-approved visibility change                                                          |
| `ORCHESTRIX_CANONICAL_URL`                               | Approved HTTPS origin and exact base path. Use the apex root for this installation.                                  |

The build checks consistency of these operator attestations. Independent assurance records, actual repository visibility and owner authority must be checked at the release boundary. Approved channel files need an exact matching version, SHA-256 and verified installation details in [the artifact registry](../src/content/release-artifacts.json).

## Hosting and recovery

```mermaid
flowchart LR
    Visitor --> DNS[Cloudflare authoritative DNS]
    Registrar[GoDaddy delegation] -.-> DNS
    Visitor --> Edge[CloudFront HTTPS and canonical redirects]
    Owner --> Switch[Approve exact traffic plan]
    Stage[Frozen stage and independent readiness] --> Switch
    Switch --> DNS
    Deploy --> Stage
    Edge --> Evidence[Encrypted v2 access logs]
    Evidence --> Stage
    Edge -->|OAC| Content[Private S3 content]
    Owner[Owner approval] --> Deploy[Exact digest deployment with GitHub OIDC]
    Deploy --> Content
    Deploy --> Archive[Private release archive and journal]
    Admin[Infrastructure administrator] --> State[Separate private Terraform state]
```

The response-header policy sources the same CSP and permissions policy as local HTTP verification. The edge handles directory indexes, an actual 404, compression, HSTS and HTTPS. All public pre-launch image and script URLs include a checksum. Astro versions its CSS. This lets a browser holding older HTML continue loading its matching assets through a deployment or rollback.

[Infrastructure bootstrap, DNS and recovery](../infra/README.md) · [Routine deployment, verification and rollback](../deployment/README.md) · [Owner readiness and lead handoff](prelaunch-review.md)
