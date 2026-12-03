# P local exact-approval reconciliation

On 3 December 2026 the operator explicitly approved the four initial portable
additions under patch SHA-256
`dbdc25265e7651799e9684bcc023f65adfda2d8d11a52de2635c1ced2a5f49c8`.
The exact four postimages, modes and patch hash match. Reverse-application
validation exited 0. The files were already present; nothing was reapplied.

**Local disposition: exact approvals reconciled, exit 0.** The raw historical
worktree audit remains **exit 1**, with the same ten protected differences against
`1365ce36cd84a3e68fda39ebe8262ae89ebf3c22`. The reviewed evaluator remains
`6bed444174c88c36451f895557ce440666e6e05b`. No baseline or checker was changed.
This record does not claim raw integrity exit 0, remote merge enforcement or P
closure. Hosted acceptance still requires verified included Actions capacity.

| Protected path | Historical before blob | Accepted current blob | Git mode |
| --- | --- | --- | --- |
| `.github/workflows/offline-regression.yml` | `210e90fdaf93dde50bcabd012baa8c87c526615e` | `2b04f43182ecb56be3d786a46d56abf919ccc51f` | `100644` |
| `AGENTS.md` | `9c8f35551adf75162e5e979b9a493f35fdf02cff` | `1c98a2c65c277bf50434eeb850e6972cf9b30f2f` | `100644` |
| `governance/integrity.py` | `b9a5cba1fccc9054ae4386846cf83bc1d6952805` | `6bed444174c88c36451f895557ce440666e6e05b` | `100644` |
| `scripts/check-portable-p2.py` | `absent` | `25fb2afd7f44a99cb3bd02e92a559952fedc3a9c` | `100644` |
| `scripts/check-portable.py` | `absent` | `8e22c43c5e025a028cdae24f47f5832b07ce9a4d` | `100644` |
| `src/Orchestrix.Persistence.PostgreSql/PortableVerificationAccess.cs` | `absent` | `98977b9d28e439ff7f0457def60987b3bc54bac2` | `100644` |
| `tools/OrchestrixHost/OrchestrixHost.cs` | `absent` | `56de1e6d4b63cd84bf9aa7ff86cd7c44de8be88f` | `100644` |
| `tools/OrchestrixHost/projects/PortableEntryPoint.csproj` | `absent` | `6e92cbd884eaaffda816ad150acab8e743fc6a05` | `100644` |
| `tools/OrchestrixHost/verification/MilestonePChecks.cs` | `absent` | `a8eac78759dac418fd46ac98d129d5c626649e52` | `100644` |
| `tools/OrchestrixHost/verification/NativeInferenceFixture.cs` | `absent` | `b1f5fb84d17c315e8ea082d0dbbcdeb94e5a2823` | `100644` |

The workflow is the composition of the earlier approved matrix patch
`793e4710d7ef4f001187b3c6e88c365092f3d7f38886bea276502dbcd5007f3a`
and the approved P.2 invocation patch
`820a17f21dacb8e4ed21a68c664064b2887e13fc401039fac8e6e64d71bbdc4a`.
Sequential application to a disposable copy of the historical file produced the
current bytes. The checker patch remains
`41b43a8c5c51d90567fac515e1c8b2092c40062dcfac62ff1f4a777b6173f486`.
The two runners and SDK project match the approved runner-correction manifest
under patch `2760e71691206c63a3deaf7ce653d0f44640a795b70f58ad3111c2d112e0b0b1`.
Current AGENTS instructions were supplied in full by the operator at session entry;
no new instruction change was made during reconciliation.

Raw historical failures, the original review package and all earlier approvals
remain intact in local diagnostics. The new operator approval and comparison
result are retained separately under
`diagnostics/p-publication-resume-20261203T165451Z/`. Raw diagnostics are excluded
from publication. This document is a sanitised evidence summary; it does not
substitute for GitHub-authenticated review under the future Milestone H gate.

Before publication, compare the committed candidate tree against the same
historical base and require exactly this delta, then independently verify that
all selected working-tree files match staged blobs. Do not infer acceptance from
counts, HEAD selection or a branch-local approval assertion. Additional protected
changes invalidate this disposition until separately approved.
