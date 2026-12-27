# Engineering manuals

Pre-release reference edition, 27 December 2026. Runtime source baseline: `70b28885ca826b2e71130e7398d1fddde59f152f`. Documentation and revised licensing baseline: `9359ea6f36ce19d252bd31872a382aced110d345`. The public licence 1.1 and CLA 1.1 package is part of the proposed documentation integration. The repository is public, but the product is not released. Do not infer live qualification, regulatory/legal approval or permission to perform external effects from these documents.

| Document | Editable source | Coverage |
| --- | --- | --- |
| [Engineering manual](Confluxor-V1-Engineering-Manual.pdf) | [Markdown](engineering-manual.md) | Sixteen technical chapters, architecture and lifecycle diagrams, installation, security, API/CLI/configuration references and requirements |
| [Engineering onboarding handbook](Confluxor-V1-Engineering-Onboarding-Handbook.pdf) | [Markdown](onboarding-handbook.md) | Shared foundation, six role playbooks, work packages, measurable completion criteria and handoff |

The older editions remain in Git history. These regenerated editions consolidate their technical themes and use live source links rather than retaining stale examples, internal-use markings or personal information. The generated endpoint, CLI and configuration directories are source-navigation aids, not formal exhaustive interface contracts. Historical requirement IDs and evidence must be read at the recorded original revision.

## Regeneration

From the repository root, use Python 3 with ReportLab and DejaVu Sans/Mono fonts available. The [documentation generator](generate-manuals.py) uses local source only, does not run product code, and does not contact external systems. Supply the directory containing the specified font files with `--font-dir` on other platforms. The source date and baseline constants in the generator must be updated with the next edition after source and issue verification.

```bash
python3 manual/generate-manuals.py --font-dir /usr/share/fonts/truetype/dejavu
```

Review both generated PDFs, page layout, bookmarks, source links and current factual claims before committing them. Do not treat regeneration itself as engineering verification.

Authoritative reading: [current source and release status](../docs/current-status.md), [technical documentation](../docs/README.md), [contribution guide](../CONTRIBUTING.md), [architecture](../docs/architecture/overview.md) and [current Build lifecycle](../docs/architecture/build-lifecycle-current.md).
