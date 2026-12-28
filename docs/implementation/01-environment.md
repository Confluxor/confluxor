# Phase 1 · Environment bootstrap

> Navigation note: historical source references below are linked to verified Git objects at the legacy paths. This does not update the original evidence or rerun its checks. Unless the exact audit revision is identified, these historical links provide navigation, not proof of the revision tested.

The initial host was Apple Silicon macOS, with the checkout under the default `~/Documents/EngineeringOrchestrator`. It served as a remote inference control plane with optional local inference. The baseline included Homebrew, Git, jq, the .NET 10 SDK, PostgreSQL 17 and the Codex CLI. The original setup also installed AWS CLI, now optional.

| Tool | Historically observed working version |
| --- | --- |
| .NET SDK | 10.0.404 |
| Codex CLI | 0.173.0 |
| PostgreSQL | 17.12 |
| Git | 2.56.1 |
| jq | 1.8.2 |
| AWS CLI | 2.43.1 |

These observations describe the initial host. They do not establish minimum versions. Running the downloaded script with Bash resolved missing executable permission. Fresh-shell checks caught Codex PATH problems. An unversioned SDK installation selected .NET 11; a versioned .NET 10 SDK installation resolved the issue. [global.json](../../global.json) selects the compatible .NET 10 SDK from the checkout, and .NET 11 may coexist.

The [original bootstrap](https://github.com/Confluxor/confluxor/blob/75835e85cde91b23fcdb295d42ea5ba00b677b2a/bootstrap-orchestrix.sh) is retained as Phase 1 evidence. Its workflow included scaffolding, shell setup and database creation. For an existing checkout, follow [Phase 5 installation](../installation.md).
