# Engineering manuals

Pre-release reference edition, 27 December 2026. Runtime source baseline: `70b28885ca826b2e71130e7398d1fddde59f152f`. Engineering manual current-source comparison baseline: `988eb6bf30c500a0aec27a0c827656c232405117`; original detailed reference: `a9815508ad08735e97e9e0b3edda28052519065a`. The public licence 1.1 and CLA 1.1 package is part of the proposed documentation integration. The repository is public, but the product is not released. Do not infer live qualification, regulatory/legal approval or permission to perform external effects from these documents.

| Document | Editable source | Coverage |
| --- | --- | --- |
| [Engineering manual](Confluxor-V1-Engineering-Manual.pdf) | [Markdown](engineering-manual.md) | 275 pages across sixteen technical chapters: current updates plus all 200 original pages, including architecture and lifecycle diagrams, installation, security, worked API/CLI/configuration references and requirements |
| [Engineering onboarding handbook](Confluxor-V1-Engineering-Onboarding-Handbook.pdf) | [Markdown](onboarding-handbook.md) | Shared foundation, six role playbooks, work packages, measurable completion criteria and handoff |

The engineering manual is a full technical reference, not a condensed replacement. Each chapter begins with current updates and then presents the entire matching original detailed reference, including searchable original text, tables and vector diagrams. The original cover and contents are retained as provenance. Current updates override superseded historical claims; each reference page identifies its original page number, source changes and relevant corrections. Historical examples are not independently requalified by inclusion in this edition.

- [Page/source reconciliation register](engineering-manual-page-reconciliation.csv): all 200 original pages, new page locations, exact source paths, changed or removed paths and correction context.
- [Correction notes](engineering-manual-corrections.json): editable page-range amendments displayed on the retained reference pages.
- [Full-reference integration script](integrate_full_manual.py): preserves the original reference and remaps navigation links; asserts that original body text is preserved exactly after whitespace normalization.

The generated endpoint, CLI and configuration directories are source-navigation aids, not formal exhaustive interface contracts. Historical requirement IDs and evidence must be read at the recorded original revision. A changed source path warrants review; an unchanged path is not proof of live acceptance.

## Regeneration

From the repository root, use Python 3 with ReportLab, PyMuPDF and DejaVu Sans/Mono fonts available, and a Git checkout containing the pinned original PDF and source revisions (not a shallow checkout). The [documentation generator](generate-manuals.py) uses local source only, does not run product code, and does not contact external systems. Supply the directory containing the specified font files with `--font-dir` on other platforms. Update the source date and pinned baselines in both generators, the chapter updates and the correction register for the next edition after source and issue verification. The original PDF is read from the pinned historical Git object, not from the generated destination.

```bash
python3 manual/generate-manuals.py --font-dir /usr/share/fonts/truetype/dejavu
```

Review both generated PDFs, page layout, bookmarks, source links and current factual claims before committing them. Do not treat regeneration itself as engineering verification.

Authoritative reading: [current source and release status](../docs/current-status.md), [technical documentation](../docs/README.md), [contribution guide](../CONTRIBUTING.md), [architecture](../docs/architecture/overview.md) and [current Build lifecycle](../docs/architecture/build-lifecycle-current.md).
