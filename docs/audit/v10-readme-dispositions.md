# V10 tracked README dispositions

**Baseline:** accepted V09 commit `3c3a4f367ce426e0d1c22ced21dfa5b4b3dee8f1`,
tree `7e79d2635660e585d4fc7320b49e9f2ada548b4e`.

This inventory reconciles every tracked file whose basename begins with
`README`, case-insensitively, from `git ls-files` at that baseline. It found 24
files. Every entry below has a disposition. “Private” describes the intended
audience and does not itself establish that the file is safe to publish. The
repository remains private; the table is not a release allowlist.

The [full-path repository inventory](v10-repository-inventory.csv) records all
2,380 tracked paths at the baseline and the two non-ignored documentation
artifacts added in this candidate. It assigns every path a file class, public
surface class, disposition, rationale and accountable review role. Baseline Git
blob IDs and current worktree SHA-256 values distinguish source bytes; the
manifest omits its own worktree digest to avoid a recursive hash. Its
path-derived classifications are an inventory aid, not content review or
public-release approval. Files outside this documentation packet remain
retained pending the named V10 coordinator's semantic and disclosure review.

## Dispositions

| Tracked README | Classification and disposition |
| --- | --- |
| `README.md` | Product front door. **Updated** to remove superseded P/B/C status and claims that the V1 workflow is still wholly planned. State accepted V09 scope, open V09.1–V09.3 gates, private pre-release status, and the validated offline configuration command. |
| `deploy/crypto/README.md` | Private deployment and native HTTPS implementation guide. Retain as an operator/developer procedure. Its host-specific binary, TLS and artifact evidence is not a general support claim; V10 supply-chain and target qualification remain open. |
| `deploy/engineering/README.md` | Engineering catalog and source-bound execution guide. Retain for configured operators and contributors. Its versioned catalogs, synthetic rehearsal and provider gates must not be read as general hosted-product acceptance. |
| `deploy/management/README.md` | Private Compose and service operation guide. Retain as deployment material; default-disabled effects and additional ingress/database prerequisites are explicit. Do not surface as consumer onboarding. |
| `deploy/observability/README.md` | Private operational configuration and recovery procedure. Retain; configured exports and host measurements are deployment-specific and require their stated identity and destination controls. |
| `deploy/pilot/README.md` | Private, offline EC2 pilot review package. Retain as a gated plan; the document states it does not provision, invoke, spend or publish. It is not a supported public deployment guide. |
| `deploy/reporting/README.md` | Optional outcome-reporting operator guide. Retain as implementation/configuration documentation. Its synthetic examples and local acceptance do not establish live deployment or external export acceptance. |
| `docs/README.md` | Technical documentation index. **Updated** to replace superseded early-milestone status claims, direct readers to current acceptance gates, and distinguish target descriptions from tested evidence. |
| `docs/frontend/v06.1/README.md` | Historical V06.1 portal candidate documentation. Retain under its versioned directory; feature and acceptance labels apply to that candidate and its evidence only. |
| `docs/verification/readme-onboarding.md` | Historical Milestone A bootstrap/check evidence. Retain unchanged as a revision-bound verification record, not current onboarding instructions. |
| `scripts/postgresql/README.md` | Legacy macOS PostgreSQL owner procedure. Retain as explicitly legacy operations documentation, not a universal installation requirement. |
| `tests/independent/governance/effect-inventory/README.md` | Internal verification-tool instructions. Retain for contributors running the protected enforcement inventory; not end-user documentation. |
| `tools/ConfluxorCli/README.md` | Standalone management API CLI guide. Retain as technical documentation; user-facing install and service availability remain subject to the applicable V1 acceptance and distribution gates. |
| `tools/apple-foundation-models/README.md` | Optional macOS on-device inference adapter guide. Retain as experimental/qualification-specific. It is not a Core dependency or generally qualified provider. |
| `web/README.md` | Informational website development guide. Retain for contributors. The independent website build and its publication process do not establish product release. |
| `web/brand/README.md` | Current website visual identity reference. Retain as design-source documentation; artwork identity does not imply product distribution or release. |
| `web/branding/README.md` | Private historical identity comparison. Retain as review material, excluded from product onboarding and public distribution pending the V10 public-surface decision. |
| `web/branding/shortlist/README.md` | Private historical shortlist and preview instructions. **Flag for V10-D review:** it contains a hard-coded `/private/tmp` preview artifact path. Preserve the historical file pending an authorized cleanup/disclosure decision; do not treat the path as a current procedure. |
| `web/deployment/README.md` | Private website deployment, publication and recovery procedure. Retain for the separately controlled website operation; exclude from product onboarding and public distribution pending V10-D disclosure review. |
| `web/infra/README.md` | Private website cloud infrastructure and owner operations guide. Retain outside public product documentation; it describes account, state, hosting and live change controls. Public-surface disposition is a V10-D blocker. |
| `web/infra/iam/README.md` | Owner-only website IAM procedure. Retain as private operational material. It describes privileged identity setup and must not be included in public product documentation. Public-surface disposition is a V10-D blocker. |
| `web/tests/visual/refined-hybrid-v1-portal/README.md` | Private website visual review and exact owner-approval procedure. Retain with its historical approval assets; not product documentation. |
| `web/tests/visual/refined-hybrid-v1/README.md` | Private website visual review and owner-approval procedure. Retain with its revision-bound assets; not product documentation. |
| `web/tests/visual/refined-hybrid/README.md` | Private historical website visual review procedure. Retain with its historical baselines; not product documentation. |

## Claims reconciled in the product README

| README statement | Source of truth and limit |
| --- | --- |
| Accepted local scope | Owner closure disposition at the exact commit/tree above. The text limits the claim to V09 local acceptance and keeps V09.1–V09.3 open. |
| V09.1–V09.3 remain separate | [V09.1](../../milestones/milestone-v09.1-execution.md), [V09.2](../../milestones/milestone-v09.2-execution.md), [V09.3](../../milestones/milestone-v09.3-execution.md), and the [acceptance register](../verification/v03-live-acceptance-register.md). The open V09.1 candidate is not represented as integrated or accepted. |
| Offline configuration command | `scripts/check-portable.py` accepts `check [configuration]`, requires stable .NET 10.0.300+, builds a disposable probe, and does not invoke the provider. NuGet restore/audit may contact configured feeds. |
| Provider qualification | [Provider contracts](../architecture/providers.md) distinguishes source adapters and wire components from accepted live routes and deployment funding. |
| Public release status | [Milestone sequence](../../milestones/00-index.md) assigns freeze, independent security assurance and public release to separate later gates. The repository and product are not presented as public downloads. |

## Audit boundary and outstanding items

The inventory preserves historical records and private operations material. It
does not remove files, rewrite history, publish the website or approve a public
surface. The operational READMEs under `web/infra/`, `web/deployment/`,
`web/branding/` and `deploy/` need the complete V10 public/private disclosure
review before any public transition. The obsolete `/private/tmp` path is
identified above for a separate, exact cleanup decision. No README here makes
a public release claim.

At the accepted baseline there are 24 tracked README files; the reconciliation
disposition covers all 24 (zero unreviewed). This count can be reproduced with:

```sh
git ls-files -z | python3 -c 'import pathlib,sys; print(sum(pathlib.PurePosixPath(p).name.lower().startswith("readme") for p in sys.stdin.buffer.read().decode().split("\0") if p))'
```
