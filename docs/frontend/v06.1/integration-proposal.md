# V06.1 backend and integration proposal

The supplied changes are review inputs for the owner-created integration candidate. The active V06 checkout and its application sources stay outside this branch. Reconcile the contracts with the accepted V06 backend before applying the patch.

## Static hosting

[Worker static application patch](proposals/worker-static-assets.patch) targets the recorded baseline and adds an opt-in content delivery seam. It serves Admin and User routes and maps delivered deep links for migration. When enabled, it replaces legacy browser views. Disabled/API-only mode keeps the management API available. A separate tree compiled six SDK projects with the proposal applied. Native TLS and PostgreSQL qualified hosting are outstanding.

- Set `ORCHESTRIX_MANAGEMENT_CONSOLE_ASSETS` to a deployment-owned absolute asset directory containing `index.html` and content-hashed `assets/*.js` and `*.css`. Existing portal profile rules apply. The patch preloads ordinary paths within an 8 MiB aggregate budget and applies a strict file-name and route allowlist. Package privately, hash exact bytes and load from an operator-controlled read-only mount.
- Optionally set `ORCHESTRIX_MANAGEMENT_CONSOLE_REGISTRATION` to an absolute public-registration file when workspace management is enabled. Use the existing public registration fields and the exact `/console/callback` URI. Existing workspace scopes remain valid. An included `identity:read` grant also enables pre-workspace principal verification. Without it, the first verified membership read binds the session principal.
- The configured browser origin defaults to the exact Worker loopback HTTPS listener. Behind the already approved private ingress, `ORCHESTRIX_MANAGEMENT_CONSOLE_PUBLIC_ORIGIN` supplies the canonical HTTPS application origin. The Worker still validates the original trusted upstream Host and TLS and the browser compares the registration callback with its own origin. Preserve upstream TLS validation, stripped forwarded identity headers and the existing optional portal setting. Verify exact direct and remote CSP and OAuth CORS on the final integrated candidate.
- The static content proposal serves only hashed runtime files and allowed HTML routes, with distinct immutable asset and no-store document policies. API and CLI clients continue using their existing paths. Node is a build and developer-test dependency.
- Keep optional observability deployment compatible with ADR 0039. Validate exporter configuration and destination authority independently. Authenticated Prometheus scraping and approved OTLP delivery remain service-controlled. Native charts operate with exports disabled.

## Authoritative API gaps

The [authoritative backend specification](backend-contracts.md) reconciles canonical human and service identity, personal onboarding, workspace directory, configuration ownership, endpoint shapes, current authority and the required durable acceptance predicates. The browser uses baseline operations only. Activate new editors and installation views after their contracts, lifecycle and evidence are integrated.

## Integration sequence

1. Obtain the final accepted V06 main SHA, exact frontend tip and patch hashes. Compute `git log --reverse --format=%H dcf70bbb828b9ea9cdd0004fffb6576071ab81de..<frontend-tip>`. Inspect `git diff --name-only` for only the frontend source, tooling and documentation.
2. Create the separate owner integration candidate on the final accepted main SHA. Apply the reviewed frontend-only commits in order. Recheck Provider/Core/Worker ownership boundaries, firmware and database isolation.
3. Compare every row in [baseline-routes.json](baseline-routes.json) and [acceptance.json](acceptance.json) against current API sources. Update typed codecs and verification for changed auth, replay, cancellation, outcome, custody and exception contracts. Resolve backend-blocked actions or receive explicit canonical dispositions.
4. Rebase the proposed Worker asset patch and shared documentation patch onto that exact candidate, with new patch and post-image hashes. Verify same-origin asset/registration paths, direct/remote readiness and existing API-only and CLI entry points.
5. Preserve all existing regression predicates. Validate any new protected registrations independently with exact byte-for-byte review. Keep legacy browser suites mandatory and add the new separate acceptance lanes. Do not edit protected tests as part of static hosting.
6. Run source, browser, accessibility, security, reviewed visual regressions and real-backend business operations against the actual exact candidate. Independently check stores and effect counts with test authorities. Re-run affected backend regressions, deployment/CLI and observability performance with original budgets.
7. Compare release asset and artifact hashes to the accepted assets. Have an independent reviewer evaluate scope, credentials, publication, export, and fault behaviour. Record owner exact-revision approval before any private merge. Public release and live deployments require their separate gates.
