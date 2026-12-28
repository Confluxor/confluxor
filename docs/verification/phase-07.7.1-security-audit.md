# Phase 7.7.1 · Security compatibility audit

> Navigation note: historical source references below are linked to verified Git objects at the legacy paths. This does not update the original evidence or rerun its checks. Unless the exact audit revision is identified, these historical links provide navigation, not proof of the revision tested.

The strict smoke request selects `AgentExecution` and `ReadOnly`, authorises subscription inference and grants only the execution mode. The provider registration confirms the mode, sandbox option and retrospective tool reporting. Static policy requires nine preventive controls for omitted access. The first denial is `CapabilityIncompatible` with `CapabilityUnknown` for `BlocksFilesystemRead`, before provider acquisition. A fixed prompt and an empty working directory supply no isolation guarantees. [Smoke composition](../../tools/CodexSmokeTest/Program.cs) · [Static policy](https://github.com/Confluxor/confluxor/blob/0b9c9d9961dc53e9c7b3334de47c05937b2ca26c/src/Orchestrix.Core/ExecutionPolicy.cs)

## Preventive capability gaps

An unknown declaration is absent from the production descriptor. Each row independently blocks the strict request given otherwise compatible metadata.

| Required guarantee | Production declaration | Evidence and limit |
| --- | --- | --- |
| `BlocksFilesystemRead` | Unknown | The read-only sandbox permits reads. The working directory does not establish the reachable filesystem. |
| `BlocksFilesystemWrite` | Unknown | The adapter requests read-only execution. Evidence across available tool paths is missing. |
| `BlocksShellExecution` | Unsupported | Sandboxed shell remains available. The approval policy governs approvals and leaves shell available. |
| `BlocksNetworkAccess` | Unknown | The adapter requests disabled network access in workspace-write configuration. A read-only all-tool task egress block is unverified. Inference transport is separately authorised. |
| `BlocksMcpAccess` | Unknown | The adapter skips user configuration and disables selected features. Complete MCP blocking is unverified. |
| `BlocksWebSearch` | Unknown | The adapter requests disabled native search. Effective denial across indirect routes is unverified. |
| `BlocksBrowserAutomation` | Unknown | Feature switches target selected browser and computer-use features. Coverage across other routes is unverified. |
| `BlocksExternalDataDisclosure` | Unknown | The adapter provides no verified destination boundary for onward disclosure by the task. |
| `BlocksExternalSideEffects` | Unknown | Approval and integration settings narrow exposure. Cross-tool prevention of external actions is unverified. |

`BlocksAllToolExecution` is unsupported and `BlocksExternalToolAccess` is unverified. Neither satisfies the individual checks. The access-support map is empty. Codex accepts both sandbox options, while runtime workspace confinement and exact path enforcement lack evidence. Codex lacks the policy-bound overload required for workspace and exact path or MCP scopes, structured output, and explicit tiers. Switching to `PureInference` fails mode compatibility. [Production descriptor](https://github.com/Confluxor/confluxor/blob/e384b416d388b28caf2b818d95f7ce59a0190b15/src/Orchestrix.Providers.Codex/CodexProvider.cs) · [Adapter settings](https://github.com/Confluxor/confluxor/blob/0b9c9d9961dc53e9c7b3334de47c05937b2ca26c/src/Orchestrix.Providers.Codex/CodexExecutionAdapter.cs) · [Binding gate](https://github.com/Confluxor/confluxor/blob/007aa2fd31448d5609c9d5cb1b35ab3afb3d465e/src/Orchestrix.Core/ExecutionCoordinator.cs)

## Evidence and eligibility

Phase 6 recorded a successful direct read-only run with zero observed tool items. Phase 7.6 fixtures verify argument delivery, process lifecycle and acceptance. A completed event stream covers recognised events and can miss reads, indirect egress or unreported actions. Configuration switches and retrospective observations establish no preventive guarantees. Phase 7.7.1 was a read-only source audit. Tracked and staged whitespace checks exited 0, and it ran no build or tests. Its baseline was the 200 offline passes from Phase 7.6. [Phase 6 evidence](phase-06-discovery.md) · [Phase 7.6 evidence](phase-07.6.md)

The strict command is ineligible for live connectivity verification. A separately authorised bounded agent would need verified preventive controls and policy binding before acquisition, followed by catalogue and quota gates. Subscription reserves use non-atomic snapshots, hard no-credit prevention is unverified, and balance deltas can include concurrent account activity. [Phase 7.7.2 policy clarification](../implementation/07.7.2-policy-clarification.md)
