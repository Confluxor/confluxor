# ADR 0050 — Provider control boundary for bounded live inference

**Status:** Accepted for preventive boundary design. Provider and deployed
boundary qualification remain open and this decision grants no live authority.

The operator's one-request reference envelope is one upstream inference,
4,096 input tokens, up to 1,024 locally accepted output tokens and a
30-second dispatch window. The ChatGPT subscription envelope requires
zero paid-credit use and zero monetary exposure. Bedrock additionally
requires a preventive upstream cap of 1,024 generated output tokens
and at most USD 0.025 total exposure. The product treats a lost acknowledgement as a held
exposure for the original dispatch. It does not acquire a replacement
mandate to find out what happened.

## Decision

The exact-intent grant and reservations bind authorization to the frozen
source, opaque dispatch and attempt, qualified recipient, model, canonical
request identity and operator limits. Dispatch can use either an
independently qualified provider-enforced instrument, or an independent
exclusive execution boundary that performs the provider request. This
preserves the existing qualified gateway and native mandate distinctions.
An ordinary reusable upstream credential passed back to the Worker is
insufficient evidence of exclusive single use. The native instrument
adapter remains eligible only where the upstream instrument proves the
claimed restrictions.

| Control | Preventive enforcement and evidence |
|---|---|
| Principal, entitlement, intent, deadline and exact request binding | Confluxor admits and reserves atomically under current authorization. The exclusive sender rechecks the current immutable permit, revocation and total request deadline before its first possible transmission, including any separately authorized input-count disclosure. The provider owns its actual entitlement and credential enforcement. |
| Single inference, no retry, no fallback | The exclusive sender holds the sole route credential and permitted egress. Every potential send first durably consumes its one-use permit. After an ambiguous response, no send retry, lease reclaim, failover or newly minted permit may create a second upstream request. Reconciliation uses the original effect identity. Prove concurrent duplicate denial, crash before and after transmit, configuration withdrawal and absence of alternate credential or egress paths. |
| Input ceiling | Count the exact effective provider input for the exact model and framing, using the provider's exact counter or a conservatively proven bound. The sender binds that result to the authorized canonical effective request before effect and rejects unknown limits or drift. A byte count or prompt hash alone is insufficient. |
| Output ceilings | Confluxor rejects results above the local output token or byte limit, preserves attributable usage, and withholds over-limit output from verification and delivery. Metered and prepaid routes must also prove a preventive generation bound. Confluxor may enforce that bound itself when it controls actual generation. For the ChatGPT subscription preview only, the upstream generation ceiling is deferred until after public V1. |
| Monetary or subscription ceiling | Use an independently qualified provider spend instrument, or prove the sender's worst-case total exposure from exact qualified limits and authoritative effective pricing for every billable dimension. The financial hold is made before provider contact. A 30-second client window bounds authorized dispatch and does not promise upstream compute stops at timeout. Included subscription entitlement and prevention of additional credits are provider terms and controls. Disable metered fallback and any paid extras. |
| Outcome and settlement | Independently bind upstream effect, scope, usage, and authoritative attributable debit or included usage to the original permit. Persist signed outcome and exact accounting once. Reconcile unknown or delayed effects read-only against that operation. Hold unresolved exposure. A computed estimate or self-asserted signed charge is not authoritative evidence. |

Neither an AWS Budget alert nor a role session policy is a per-request
spending cap. A role policy can still constrain the actions, models,
principal and endpoint. The exclusive sender may use such credentials
internally only if the deployed identity/egress boundary independently
prevents bypass and repeated use for this operation, and the maximum
effective tariff fits the reserved ceiling. The Worker never receives
that sender's credential. Existing Core remains provider-, credential-
and deployment-independent.

## Reference implementation

The qualified route can carry a verified model-revision framing contract and
Bedrock tariff in its independently signed assessment. The subscription bound
is the exact user text's UTF-8 length plus a certified maximum for all framing.
This calculation applies only when each input token covers at least one
unchanged byte and the qualifying sender proves that no unaccounted context
is added. The bound and SHA-256 of the official stateless text request are
carried with the exact dispatch. The preview's public contract does not supply
this framing proof for the reference deployment. A generic commercial token
counter and the account's model listing do not fill that gap.

The Bedrock calculation covers the maximum qualified text input, provider
output cap and separately verified accessory ceiling, rounded upward to USD
ledger precision. It runs before issuer contact and rechecks the actual
CountTokens result before Converse. The counter and sender receive separately
bound credentials. A tariff attestation is neither settlement nor proof of
the actual AWS identity, which must be established in deployment qualification.

On a qualified native POSIX filesystem each irreversible handoff claims an
owner-private permit directory by exact dispatch and stage. The sender records
only a body digest and syncs it and the parent before starting transport. A
partial claim, unknown reply or cancelled dispatch never releases its permit.
Use one authoritative permit location with exclusive custody and egress. A
backup restored to an earlier point cannot make a dispatch eligible. Block
sender activation until retained original permits and outstanding holds have
been reconciled. This mechanism does not itself provision the separate sender
or verify that any remote gateway follows the same contract.

## Provider disposition

- **ChatGPT subscription preview.** Owner-approved scope change for public
  V1. The direct and Codex app-server previews omit `max_output_tokens`.
  The 1,024-token limit applies to accepted output. OpenAI may generate
  and count more tokens against included plan usage. Preserve reported
  usage and reject an oversized result before any candidate, review or
  delivery effect. Stream cancellation does not establish remote stop or
  erase plan usage. Upstream generation ceiling enforcement is tracked
  in [issue #19](https://github.com/mmeshref/confluxor/issues/19).
  The preview must still use an eligible, independently evidenced
  subscription-only entitlement with paid-credit use and automatic
  purchases disabled for the qualified operation. Observe the provider's
  saved per-app lower-than-100% cap or explicit paid-credit prohibition,
  current included allowance and exact account/registration before
  dispatch. The trusted sender still fences one exact request, bounded
  effective input, deadline, revocation, cancellation and recovery.
  A bare OAuth registration is insufficient to enable engineering.
- **Bedrock.** For the proposed Standard in-region Nova Lite Converse route,
  use the exact provider-equivalent input with CountTokens and a Converse
  generation cap once qualified. Prefer the existing signed metered gateway
  route with an exclusive credential holder and atomic single-use authority.
  Independently demonstrate the total exposure bound of USD 0.025 including
  billable accessories, verified tariff and attribution, and deny any extra
  feature, retry or route change. The native route can qualify if a genuinely
  provider-enforced single-use instrument proves equivalent controls.
  Standard STS alone does not implement that instrument. Scope and separately
  authorize CountTokens disclosure, exact billing evidence and actual live
  invocation before any such provider calls.
- **Local inference.** A locally governed runtime under exclusive authority
  can directly cap generation and avoid external recipient charges.
  Qualify its actual model/runtime quota, containment, resource and
  accounting evidence separately. It is not substitute live evidence for
  either reference provider.

The installed controls, signed synthetic receipts and offline PostgreSQL
coverage retain their own scope. The successor can proceed to independently
qualified external configuration only after the V09 acceptance dependency.
No route is enabled by this decision. No provider login, inference, external
token count, spend or cloud change is authorized.

[OpenAI plan and app credit controls](https://help.openai.com/en/articles/20001542-using-your-chatgpt-plan-in-other-apps-and-sites)
· [OpenAI subscription preview limits](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations)
· [Bedrock CountTokens](https://docs.aws.amazon.com/bedrock/latest/APIReference/API_runtime_CountTokens.html)
· [Bedrock Converse inference limits](https://docs.aws.amazon.com/bedrock/latest/APIReference/API_runtime_InferenceConfiguration.html)
· [AWS AssumeRole](https://docs.aws.amazon.com/STS/latest/APIReference/API_AssumeRole.html)
