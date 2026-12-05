# Milestone D · Local context intelligence

**Private unverified candidate.** The [draft receipt](../verification/milestone-d.md)
records deferred checks and approvals.

## Library entry point

Trusted application code composes `Orchestrix.Context.LocalFiles.LocalContext`.
Bind one instance to an exact project, repository, revision and task with
`ContextScope`. Supply the absolute path of the controlled snapshot and an
explicit file allowlist. Fetch through `ILocalContextRetriever.RetrieveAsync`
with search terms, a subset of file paths, maximum age and result, byte and
estimated-token ceilings. Pass an empty file list for history-only queries
or set `IncludeReviewedHistory` to false for repository-only queries. The
configuration probe, worker and inference paths do not compose this library.

The snapshot must contain regular files, reside under a physical directory
and remain stable and readable throughout retrieval. The trusted host must
enforce isolation from concurrent writers, mount substitutions, hard links
and special files before supplying a snapshot. D does not provide an
adversarial-filesystem sandbox. Use a materialised snapshot with ordinary
files and private ownership. A read-only bind alone does not establish
stability if other processes can write to the source. Reject composition if
the deployment cannot enforce these prerequisites.

Requests match grants by exact ordinal relative path. The path grammar uses
slash-delimited ASCII segments starting with a letter or digit, with dots,
underscores and hyphens allowed inside segments. Windows device names and
trailing dots are excluded. The adapter checks the root ancestry and every
requested path component for links and reparse points. Denied, missing,
unreadable, oversized or invalid-text files yield a count without probing
ungranted paths. File grants must exclude credentials and sensitive content
regardless of filename. The adapter accepts UTF-8 text with an optional BOM,
up to 64 KiB per source. There is no implicit repository walk.

## Reviewed execution knowledge

A trusted operator or host verifies the execution outcome against attributable
evidence and explicitly approves the exact dated summary within the bound
scope. `LocalReviewCatalog` accepts those trusted records in memory. It binds
the approval to the full candidate, including the execution ID, summary and
observation time. A host can use `IKnowledgeReviewAuthority` for another
local approval source. The reviewer must confirm the scope and revision,
verification evidence and approval before importing a record. A persistence
row or successful inference alone cannot supply that approval. D does not
automatically translate raw execution history into shared knowledge.

Call `PromoteAsync` explicitly. It validates scope, receipt chronology and
size, keeps one entry per execution and rejects conflicting replacements.
Exact concurrent replays are idempotent. The promoted catalog is process-local.
For a changed or withdrawn review, retire the instance and recompose from the
current approved records before reuse. Durable approvals, revocation workflow
and automated review integration remain pending.

## Retrieval behaviour

- Search uses up to 32 distinct whitespace-delimited terms, matched as
  ordinal case-insensitive substrings. Results must match at least one term.
- Freshness uses last-write UTC for the supplied snapshot and observation time
  for history. Future or over-age sources are omitted. Approval never refreshes
  the observation. The caller vouches for snapshot revision and timestamps.
- Rank by number of matched terms, then newer observation, then source kind
  and ordinal source ID. Query path order has no effect on rank.
- Provenance includes scope, relative path or execution ID, observation and
  retrieval times, review references where applicable and a SHA-256 content
  fingerprint of the full source. This fingerprint identifies bytes and
  provides no authenticity guarantee. Truncated excerpts retain that provenance.
- The exact UTF-8 excerpt byte limit and estimated-token limit both apply to
  the aggregate result. The portable estimate charges one token per UTF-8 byte.
  Return a Unicode-safe prefix if the next ranked item exceeds the remaining
  budget. Metadata, framing and any later provider tokenizer are outside this
  estimate. A consuming execution path must budget its complete request.
- The instance bounds file grants and promoted records at 128 each. A query
  may request up to 128 paths and 128 results.

Reference text travels as `ReferenceText` with provenance. It can contain
instruction-like content and has no instruction, tool or disclosure authority.
Future orchestration must preserve the structured data boundary and separately
authorise disclosure to a named recipient.

## Confidentiality and optional services

Treat private repository excerpts and reviewed summaries as project-confidential
for as long as the underlying evidence requires protection. Review can reduce
the data included in a summary but does not declassify it. Credential material
and raw diagnostics are outside scope. Hosts must establish a retention and
confidentiality lifetime for each project before any future persistent storage
or transport. The candidate has no context export, new durable format, or
post-quantum security claim.

Core defines `IExternalContextSource` as a provider-independent seam for optional
AWS Context and MCP adapters. Neither connector is implemented or registered.
A future integration needs explicit connector and recipient approval, scoped
outbound data and cost controls, and offline and separately authorised live
acceptance. Local retrieval never invokes the seam.

## V03 runtime integration

The stock worker now composes the same local retriever with an immutable Git object reader and explicit, revocable, reviewed knowledge grants. The library-only implementation and acceptance statements above describe Milestone D. [V03 configuration, sources and checks](../verification/v03-context-intelligence.md)
