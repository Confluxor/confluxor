# V03 engineering execution context

The stock worker binds the current backlog item, owner decision, policy digest and pinned Git inputs to a versioned execution envelope. Each dispatch records the final prompt digest, model, recipient, stage, repository commit, budget and source identities with the existing durable dispatch checkpoint. The authenticated run graph reads that receipt. Receipts omit excerpts, ticket text and raw prompts. Historical checkpoints can have no context receipt.

| Source | Runtime path and authority | Selection and provenance |
| --- | --- | --- |
| Required source files | Stock catalog `readPaths`, checked on the exact configured bare Git commit | Every granted regular blob must validate. The request carries the complete content and path/blob identity. A required input that cannot fit prevents dispatch. |
| Architecture, ADR, spec, repository documentation | Optional `context.documentPaths` and exact recipient allowlist | The installed Git object reader validates each granted blob against the base commit. Eligible documents include `README.md` and named `.md` or `.txt` files under `docs/`. |
| Work-source ticket | Fresh canonical workspace, task, revision, principal and source connection | Title and description are data. Stage, title, description and accepted owner decision form the lexical query. |
| Decision | The workflow's existing `StepInputGate` | Record the source and version of the accepted owner answer. Missing or conflicting mandatory evidence blocks resolution. |
| Earlier approved draft | Optional existing `includePriorDraftEvidence` | Only the current authorized reviewer's scoped, recent digest references enter the historical receipt list. |
| Promoted engineering knowledge | Explicit operator-reviewed summary entry plus matching durable draft approval and successful candidate settlement | Verify workspace, repository, commit, source and destination task access, reader, recipient, expiry, approval seal, reviewed target and verification receipt. The observation time comes from the source settlement. |
| AWS Context and AWS documentation MCP | Core `IExternalContextSource` contract only | The V01 rows classify both connectors as optional decisions. Concrete network retrieval and live acceptance remain outstanding. |

## Configuration and budgets

An operator may add the following object to the stock engineering catalog. `recipients` holds the deployment's qualified recipient identity or the named offline rehearsal recipient. The runtime still requires its normal authorized route and exact task grant.

```json
{
  "context": {
    "documentPaths": ["docs/adr/0009-context-orchestration.md"],
    "recipients": ["offline-rehearsal"],
    "maximumInputBytes": 16384
  }
}
```

For reviewed knowledge, configure an additional absolute `approvedKnowledgeFile` path in the same object. The private deployment operator controls this regular file and its parent directories. It must live outside both the source object store and the output directory. Provision an initial `{"version":1,"entries":[]}`. Each entry binds `workspace`, `repository`, `baseRevision`, `sourceTask`, `targetTask`, `targetRevision`, `reader`, `recipient`, `approvalDigest`, `summary` and `expiresAt`. Approving an exact draft and reviewing a summary for reuse are separate operations. Atomically replace this file to withdraw or supersede a summary. The resolver reads it afresh, and the coordinator rechecks disclosures of promoted material before provider acquisition and invocation. A changed package cannot silently replace an already admitted stage input. Already disclosed bytes cannot be recalled.

The existing Milestone D local context retriever now accepts the worker's immutable Git blob reader. It ranks distinct lexical terms, then observation time and source identity, within a task-bound scope. Required sources remain complete. Optional evidence is deduplicated by content and added one whole source at a time. When candidate edits, findings and mandatory verification evidence expand a stage request, the engine removes the lowest-ranked optional references until it fits. An oversized mandatory package blocks execution. Contradictory structured owner inputs and conflicting promotions for a single outcome deny assembly. Semantic disagreement between arbitrary prose sources still requires an engineer or reviewer.

Qualified input-token and byte bounds apply to the serialized prompt. The portable estimate charges one token per UTF-8 byte and reserves 256 additional tokens for protocol framing on qualified routes. Output has a separate route reservation. Reasoning tokens reported within output count against that reservation. The estimate and framing allowance are conservative policy choices. Per-model tokenizer measurements, model-specific reasoning controls and measured total-window qualification remain external dependencies where a deployment requires them. The deployment's byte ceiling can tighten the qualified input bound.

Runtime code matches recognizable credential patterns before disclosure. Operators must still classify and restrict grants for repository files, tickets and summaries containing sensitive information. Role assignments, funds, execution tools and publication authority come from their existing trusted boundaries. No context source receives them.

## Verification

| Check | Observed result |
| --- | --- |
| `dotnet run --project tests/Orchestrix.Context.Tests -p:NuGetAudit=true -p:NuGetAuditMode=all -p:BuildInParallel=false` | Exit 0. Six executable cases passed, zero failed, zero skipped. Scope, links, ranking, freshness, byte/token bounds, reviewed promotion and cancellation. |
| `dotnet run --project tests/Orchestrix.Workflows.Tests --no-restore -p:BuildInParallel=false` | Exit 0. The Workflows executable passed. Stock catalog exercises real Git object resolution, fingerprinted provenance, recipient and path denial, required evidence, ranking, duplicate content, conflicting decisions, revoked and expired knowledge. The combined binary includes provider and coordination scenarios. |
| `python3 -I -B scripts/verify-v02.py` | Registered installed worker journey submits Build, approves the checked candidate, explicitly promotes a summary, and inspects a subsequent Analyze graph. A second task checks both author and review dispatch prompt digests and Git blob identities. The sandbox's disposable PostgreSQL bootstrap rejected shared memory creation (child `initdb` exit 1). Native execution of these new installed assertions remains outstanding. |

The initial new stock assertion failed on the unextended resolver. During incremental development the fixture compile found the private policy fingerprint method, the Git fixture omitted its document tree, and scheduler validation rejected an isolated unit fixture's settlement without its source job. The fixture now includes the immutable blobs, source job and corresponding settlement. Existing workflow assertions remain in place. The milestone's final verification ledger identifies the exact integrated source fingerprint and broader suite outcomes.

## External boundaries

AWS Context provides account-scoped retrieval through IAM-authorized operations. It requires an active agent context and ingested connections. Its MCP endpoint also offers mutation and trace-upload tools. A deployment-specific connector would need exact recipient, query, funding and operation authorization, plus approved source permissions. There is no stock external transfer in this implementation. [AWS Context retrieval](https://docs.aws.amazon.com/context/latest/userguide/retrieving-context.html) · [AWS Context MCP](https://docs.aws.amazon.com/context/latest/userguide/mcp-server.html)

MCP resource retrieval uses a negotiated resource capability and an exact resource URI. A configured remote MCP server requires independent trust and recipient qualification before disclosure. Generic tool discovery gives no authorization to invoke tools. [MCP resources specification](https://modelcontextprotocol.io/specification/2025-11-25/server/resources)

R-RUN-008 and R-RUN-041 through R-RUN-046 have scoped local runtime implementation evidence. R-RUN-049 has a full-prompt budget check on the selected recipient. R-RUN-047, R-RUN-048 and R-DOC-004 retain their optional external disposition. No embedding service, model download or new package is required. Representative engineering-quality comparisons under live inference remain a separate acceptance gate.

Serial author dispatch receipts also bind a comparison fingerprint for the immutable task evidence, selected references, source paths, writable scope and deterministic verification policy. The qualified route's model revision and deployment assessment have a separate fingerprint. These fields support reviewed-outcome routing without retaining an additional copy of a prompt. If final stage budgeting removes more references, the prior comparison fingerprint is cleared. Historical receipts missing either fingerprint remain ineligible. [Reviewed outcome verification](v03-routing-and-scheduling.md)
