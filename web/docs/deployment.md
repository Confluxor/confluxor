# Static hosting and publication

Build in `web/` with Node.js 24 or 26 and npm 11+. Use `npm ci --ignore-scripts` and `npm run build`. The output is `web/dist/`, which has one directory index per route, a custom `404.html`, a robots file and local assets. Serve the directory with a static host and HTTPS. The output does not depend on the product runtime, portal, database, service credentials, identity provider or Node.js.

## Publication settings

| Setting                        | Purpose                                                                                                                                          |
| ------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------ |
| `ORCHESTRIX_PUBLICATION`       | `private-preview` by default. `pre-release` uses the same indexing and availability restrictions. Only `public-release` enables public metadata. |
| `ORCHESTRIX_BASE_PATH`         | Exact slash-delimited site prefix, such as `/orchestrix/`. Default is `/`.                                                                       |
| `ORCHESTRIX_CANONICAL_URL`     | Owner-selected HTTPS canonical site base including any path prefix. Used only for public release.                                                |
| `ORCHESTRIX_VERSION`           | Approved stable V1 Git tag.                                                                                                                      |
| `ORCHESTRIX_DOCS_VERSION`      | Reviewed public documentation edition, matching the release tag.                                                                                 |
| `ORCHESTRIX_RELEASE_REVISION`  | Approved commit identifier for the exact product candidate.                                                                                      |
| `ORCHESTRIX_OWNER_APPROVAL`    | `approved:<V1 tag>:<full product commit>`, set by the operator after recording exact-candidate authority.                                        |
| `ORCHESTRIX_REPOSITORY_PUBLIC` | `confirmed` after the operator verifies that the existing source repository is public.                                                           |

The build checks completeness and consistency of the operator-supplied values. The release record and the operator’s actions establish authority. The preview modes omit canonical URLs, Open Graph metadata and sitemap, deny crawling in robots.txt, and emit page-level `noindex`. Use local or approved access-controlled preview hosting. Crawling directives provide no access restriction.

## Host setup

| Host              | Configuration                                                                                                                                                                                                                                                                                                                                           |
| ----------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Cloudflare Pages  | Set project root to `web`, build to `npm ci --ignore-scripts && npm run build`, and output to `dist`. Convert each line in `hosting/headers.example` to an indented entry under a `/*` rule in the deployment copy’s `_headers`. Preserve the static 404.                                                                                               |
| GitHub Pages      | Publish the approved static output as a Pages artifact, including `.nojekyll`. Set the build prefix for project pages, and use `404.html`. A project-path robots file does not govern the origin root. GitHub Pages does not offer arbitrary response headers. If the release requires the complete policy, use a static edge or host that supports it. |
| S3 and CloudFront | Use a private bucket origin and an authorised CDN origin-access configuration. Resolve directory URLs to `index.html` and map missing documents to the website’s `404.html` with HTTP 404. Set the CSP and related headers via a response headers policy.                                                                                               |
| Other static host | Enable directory indexes and a real 404 response. Use the [header template](../hosting/headers.example) on HTML and asset responses.                                                                                                                                                                                                                    |

When serving previews through an authorised access-controlled host, set `X-Robots-Tag: noindex, nofollow, nosnippet, noarchive`. For public mode indexing, serve the origin-level robots policy, remove any preview-only `X-Robots-Tag`, and check the sitemap and metadata over the selected HTTPS origin. If the site is under a path prefix, manage the origin robots policy independently.

Cache content-hashed files under `_astro/` for one year with `immutable`. Give HTML, robots, sitemap, `site.js` and non-hashed images/icons short TTLs or revalidation. Use negotiated gzip or Brotli on static text types. Correct MIME types are required with `nosniff`. The browser owns the local theme preference. This site has no sign-in, backend forms, cookies or analytics.

## Publication and rollback

1. Reconcile the site with V06 through V11 evidence and record the owner’s decision for the exact product candidate. Review the artwork, public licence/notice coverage, approved package instructions and genuine portal imagery.
2. Review `src/content/release-artifacts.json`. For each approved release artifact record its exact tag, channel, filename, SHA-256 and verified installation commands. The static URL is derived from the verified repository and tag. Leave unapproved channels empty.
3. Verify repository visibility, release-tag identity, artifact digests and the approved canonical domain. Set public settings in the authorised build environment.
4. Run the complete native preview verification, then `npm run build` and `npm run output:check` with the approved public settings. Inspect the final release, documentation and indexing output. Save the exact static artifact and checksum. Confirm the host applies the required headers and error behaviour.
5. Publish the exact approved artifact only with the matching release decision. Retain the previous approved artifact and host configuration. To roll back, restore those bytes and settings, invalidate mutable cached paths and recheck release labels, metadata, redirects, headers and unavailable channels. Where earlier public output cannot be used, remove access at the host or edge.
