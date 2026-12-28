# Local token accounting for metered inference

[V1-009](https://github.com/Confluxor/confluxor/issues/38) adds local input accounting to the existing dedicated Bedrock metered sender. A route selects one accounting mechanism in its signed gateway and sender configuration. An eligible local route uses the sender credential and the committed dispatch authority. The original remote-count route still uses separate counter and sender credentials and requires equality for accepted input usage. Subscription-first routing and the ChatGPT subscription path retain their existing controls.

## Wire and funding contract

The local route uses the existing bounded Converse request with exactly one user message, one text block, and `inferenceConfig.maxTokens`. Confluxor assembles instructions and source context into that text. Separate system messages, history, tools, schemas, cache directives and media are outside this contract. The sender regenerates the canonical request bytes and checks their digest against the committed permit. A local route requires the `dedicated-metered-v1` gateway and its independent funding authority. Direct native transport refuses this mode.

The existing ledger reserves the signed route ceiling atomically against applicable member, workspace and platform limits. Where the exact text is already available at direct Build admission, Confluxor checks the local count and exposure before registering the work. Before every sender handoff, Confluxor checks the exact request-specific input maximum, upstream generation cap, all-in tariff and amount reserved. The sender rechecks the model, digest, bound, price, authority and deadline before consuming the one-use inference permit. USD exposure rounds upward to six decimal places. The hold stays at the approved ceiling for the original dispatch through authoritative settlement.

The sender reports the provider's actual usage. Input below or equal to the local bound is valid. A missing, malformed or over-bound report, conflicting debit, or uncertain effect stays pending for reconciliation. When the independently authenticated debit matches the exact operation and its usage and fits the approved exposure, the existing settlement path debits the actual amount and releases the unused hold. An unknown reply never grants a replacement dispatch.

For a completed private held-debit Build stage, the authenticated graph
reports the provider request, observed input and output tokens, price revision,
and final USD debit after the verified evidence matches the recorded
settlement and the original reservation rows show zero held. If the signed
debit cannot be reverified, the graph retains the scheduler settlement and
withholds these additional provider billing fields.

## Signed route qualification

The signed `native.localInputAccounting` object is additive. Set `requireInputTokenCount` to false or omit it for this selection. `model` and `modelRevision` must match the exact gateway and sender configuration. `endpoint` must be the exact provider endpoint, including the in-region model path. Include `evidenceSha256` as the uppercase SHA-256 of the independently approved provider evidence and `expiresAt` covering the signed status window and dispatch deadline. Signing that object is the qualification authority's attestation that the evidence establishes the mechanism for the deployed wire, tokenizer and billable dimensions. Use the existing separately signed pricing and credential qualification. Local sender configuration omits `counter` and requires the committed handoff.

| Mechanism | Additional fields and required evidence |
| --- | --- |
| `exact-utf8-byte-partition-with-bounded-framing-v1` | `framingTokens` is the independently established positive maximum for framing, special tokens and provider-added input. Evidence must establish that the decoded text reaches a tokenizer that partitions its unchanged UTF-8 bytes into nonempty tokens. Cover normalization, added content, implicit system prompts, cache treatment and billing. An observed match against examples cannot establish this contract. |
| `gpt-oss-20b-harmony-single-turn-v1` | Pin `openai.gpt-oss-20b-1:0` and model revision `6cee5e81ee83917806bbde320786a8fb61efebee`. Supply an absolute, normalized `vocabularyPath` available to both the Worker and sender, `vocabularySha256` `446A9538CB6C348E3516120D7C08B09F57C36495E2ACFFFE59A5BF8B0CFB1A2D` and `templateSha256` `141FD5216E0FC40D99362C7F929037453C4018D8EECE1321E3D5AB0E8B2789E1`. Stage the [OpenAI vocabulary](https://openaipublic.blob.core.windows.net/encodings/o200k_base.tiktoken) during installation and verify its digest. The tokenizer uses the model's native ranks and the pinned [Harmony single-turn template](https://github.com/openai/harmony/blob/ec7606df9e87e3d0a1fec9f50928c1e407f0c438/test-data/test_simple_convo.txt). It counts ASCII exactly and uses strict UTF-8 bytes as a conservative text bound for other Unicode, with the same native frame count. Literal Harmony control marker prefixes are refused. The deployment evidence must establish that Bedrock feeds the identical fixed system, role and completion frame to the tokenizer, preserves text bytes and adds no unaccounted input. The Worker and sender perform no runtime artifact downloads. |

## Personal Qwen request envelope

The signed `private-qwen-converse-wire-utf8-bound-v1` mechanism selects
the bare `qwen.qwen3-coder-next` model through the regional Converse
endpoint in `us-east-1`. Enable it through the personal dedicated
receiver and a reviewed imported Build with a separate qualified
reviewer. The sender uses the committed handoff and the signed local
accounting evidence. The route takes no CountTokens credential.

The Worker and receiver count bytes in the exact serialized tool-free
Converse request, including JSON escaping and the fixed request
structure. They add the independently qualified positive framing bound.
The permit binds the wire digest, measured upper bound and output limit.
The sender checks them again before contact and compares the returned
usage to the qualified bounds. This private mode accepts at most 65,536
input tokens, 8,192 output tokens and USD 0.50 per invocation, with the
existing 30-second deadline. The effective limits are the selected
qualification and the exact committed reservation, which may be lower.
The sender requires separate authoritative settlement for the debit.

The evidence must cover provider-side decoding, normalization, framing,
added inputs, the upstream generation cap and all billable usage
including any reasoning, fees or taxes. The body byte count is useful
only with that signed contract. Synthetic measurements test request
fit. Live entitlement, framing, pricing and session authority require
their respective independent evidence.

## Pending debit evidence

An independently signed, dedicated personal Qwen qualification may explicitly
select `native.privateSettlementPolicy: private-v1-reserve-until-reconciled`.
Omitting this field keeps strict settlement. The Worker persists the exact
wire and permit digests and ties the authenticated response, positive usage and
retained output to the original dispatch. The imported Build graph exposes
`PendingReconciliation` only after matching the stage's qualified dispatch
and confirming the full USD hold. For an eligible imported author, the
scheduler records a digest of the verified computation in a nonterminal
event with no resource observations. The record survives restart. Successful
computation releases occupied execution slots while keeping the original
USD and usage reservations held. The graph reports provider request and
token usage separately from settlement.

An enrolled personal profile can use the retained output for review and
export while the debit remains pending. The scheduler and the response
delivery gate check the stored proof against the current provider evidence
and full holds. Unavailable, malformed or conflicting evidence blocks
handoff. Independent debit reconciliation can still settle the same request.

If a stage remains in reconciliation without the pending-billing fields,
check the original stage and lease binding, intact scoped reserves,
retained output integrity and any finalization or inbox receipt. An
unreadable or conflicting receipt keeps the original exposure held.
Reconcile using the independently authenticated debit for the original
dispatch. Replaying the invocation cannot resolve evidence about that dispatch.

## Initial targets and readiness

- **Claude Haiku 5.5.** AWS documents the bare model ID for in-region Bedrock Runtime in London and states the higher tariff applies above 100,000 prompt tokens. The current route stays ineligible until independent evidence bounds byte transformation and all framing and other billable input for this exact Converse request. The published context window and sample requests do not establish that bound. The installed pilot still needs qualification. [AWS model card](https://docs.aws.amazon.com/bedrock/latest/userguide/model-card-anthropic-claude-haiku-5-5.html)
- **GPT-OSS 20B.** The local tokenizer can be exercised against upstream Harmony golden vectors. AWS documents Converse support but does not pin the managed service's system message or chat template to the reference bytes, or establish that all generation channels are accounted for by the selected cap and tariff. Keep the Bedrock route unqualified until that evidence is available. [AWS OpenAI request contract](https://docs.aws.amazon.com/bedrock/latest/userguide/model-parameters-openai.html)

### Haiku 5.5 qualification evidence

AWS documents the London model and Converse wire but does not publish the tokenizer transformation and a ceiling for inserted input. Anthropic identifies a newer tokenizer for this model and describes its token-count endpoint as an estimate that can include system-added tokens. Neither the context-window size nor sample token agreement proves the 4,096-input limit for the selected route. Obtain an authoritative guarantee for the exact London model revision covering decoded text normalization, special and hidden framing, and the relationship between effective input, reported usage and billed input. Bind that guarantee through the signed qualification. [Anthropic migration guide](https://platform.claude.com/docs/en/models/haiku-5-5/migration-guide) · [Anthropic token counting contract](https://platform.claude.com/docs/en/build-with-claude/token-counting) · [AWS model card](https://docs.aws.amazon.com/bedrock/latest/userguide/model-card-anthropic-claude-haiku-5-5.html)

AWS also documents that adaptive thinking is enabled by default. Qualification must show that the physical Bedrock generation ceiling covers all billed output and reasoning for the existing request. It must verify the London tariff and all applicable extra charges against the signed hold. The 1M context limit exceeds Confluxor's approved local input limit and cannot serve as its bound. No Haiku route or credential is enrolled by this change. [AWS model and pricing details](https://docs.aws.amazon.com/bedrock/latest/userguide/model-card-anthropic-claude-haiku-5-5.html)

A missing valid qualification or unavailable tokenizer leaves the route unavailable through the existing provider readiness checks. Verify the model revision, exact endpoint and qualification expiry first, then the staged vocabulary path and hashes for GPT-OSS. Verify the signed sender configuration digest, sender identity, tariff, budget and one-use ledger before any operator-authorized pilot. For an uncertain result, reconcile the original dispatch from the final provider debit record.
