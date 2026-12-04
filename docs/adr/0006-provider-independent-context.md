# ADR 0006 · Optional provider-independent context

**Status** Accepted design. The local library is drafted in [Milestone D](../implementation/milestone-d.md). Execution evidence and optional external adapters are pending.

Define retrieval independently of inference providers. Start with scoped local repository content and reviewed historical execution evidence. Preserve provenance and permit only appropriately reviewed, verified outcomes to become trusted shared knowledge. Treat retrieved material as untrusted input and keep uploads off by default.

AWS documentation retrieval through the AWS MCP Server and storage or retrieval through AWS Context are optional future integrations. Evaluate scope, permissions and costs before enabling them. Require explicit approval for external data transfer.

[AWS MCP Server](https://docs.aws.amazon.com/agent-toolkit/latest/userguide/mcp-server.html), [AWS Context](https://docs.aws.amazon.com/context/latest/userguide/what-is-service.html), and [AWS Context MCP server](https://docs.aws.amazon.com/context/latest/userguide/mcp-server.html).
