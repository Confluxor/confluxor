# Engineering manuals

Public pre-release reference edition, 27 December 2026. Runtime source baseline: `70b28885ca826b2e71130e7398d1fddde59f152f`. Documentation comparison baseline: `2aa7ed11b98f6399d03a5e2f20f88f150d65f91e`. The revised licence 1.1 and CLA 1.1 package remains part of the proposed integration. Public source is not official product release or live acceptance.

| Document | Source and scope |
| --- | --- |
| [Engineering manual](Confluxor-V1-Engineering-Manual.pdf) | Unified detailed technical reference, sixteen chapters, current diagrams, worked HTTP examples, CLI/configuration, migrations, release and requirement indexes |
| [Engineering onboarding handbook](Confluxor-V1-Engineering-Onboarding-Handbook.pdf) | [Editable Markdown](onboarding-handbook.md), shared foundation and six role playbooks |

[Engineering source navigation](engineering-manual.md) links current implementation and canonical Markdown. The manual presents the reconciled technical reference directly; there are no historical-page banners, parallel old/new chapters or correction appendices. Milestone evidence remains appropriately revision-scoped.

## Regeneration and maintenance

The detailed engineering layout is derived from the pinned Git PDF object. [Inline wording replacements](reference-edits.json) and [additional technical topics](reference-topics.json) are editable source inputs. [The generator](revise_reference.py) renders the integrated pages, navigation and source links. [Page reconciliation CSV](engineering-manual-page-reconciliation.csv) is a maintainer-side source-comparison record, not a reader-facing correction section. It identifies affected pages and changed source paths; this is not a semantic certification of every source contract.

From a complete repository checkout containing the pinned source and PDF revisions, use Python 3 with ReportLab, PyMuPDF, DejaVu Sans/Mono, Inter regular/bold and DM Mono regular fonts:

```bash
python3 manual/generate-manuals.py --font-dir /usr/share/fonts/truetype/dejavu --reference-font-dir /usr/share/fonts/truetype/artifacts
```

The reference font directory must contain `inter/Inter_400Regular.ttf`, `inter/Inter_700Bold.ttf` and `dm-mono/DMMono_400Regular.ttf`. Supply equivalent paths using the stated option. The generator reads local Git objects and source; it does not execute product code or external effects. Update pinned baselines, inline wording, additional subjects, and source navigation when contracts change. Reopen, render and review the generated reference, including links, text preservation and layout; source comparison alone is not acceptance.

Primary source: [current status](../docs/current-status.md), [technical documentation](../docs/README.md), [contribution guide](../CONTRIBUTING.md), [architecture](../docs/architecture/overview.md), [Build lifecycle](../docs/architecture/build-lifecycle-current.md).
