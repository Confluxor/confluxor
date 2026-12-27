# AI-assisted contributions and limited authorisation

Version 1.0

Humans or legally authorised organisations sign CLAs; AI tools do not. Contributors remain responsible for reviewing, testing, disclosing and lawfully submitting all AI-assisted work.

Each pull request must include an `AI-Use:` declaration, either `AI-Use: none` or the names of all tools used to author or modify its contents. Where multiple people contributed, the declaration must cover their contributions. Declare relevant third-party material and its origin and license separately.

## Limited written authorisation

Only the Owner may issue a separate written authorisation for otherwise excluded processing of Covered Material under Section 7 of the Confluxor Public License. Such authorisation must identify the contributor or authorised operator, approved tool and account, permitted purpose, material scope, dates, and any retention or processing conditions. It is limited to rights the Owner controls and must be recorded privately. It may be revoked prospectively.

An authorised contributor may use the specified tool solely to assist with the approved Confluxor engineering work, subject to all of these conditions:

- The applicable provider terms permit the intended use and submission; no contractual or third-party restriction is overridden.
- Disable training and model-improvement use of submitted material and outputs; use approved data handling and retention settings. Verify those settings and terms rather than relying on a general assurance. Do not provide feedback that includes Covered Material.
- Do not send secrets, access credentials, customer data, private contributor documents, undisclosed security findings, or material outside the rights holder's authorised scope.
- Use only the minimum necessary material for the approved inference task; no training, fine-tuning, evaluation, benchmarking, distillation or other reuse by an excluded provider is authorised.
- Disclose tool use in the PR. Review outputs for correctness, rights, provenance and security before submitting them.
- Stop and seek written confirmation if provider terms, data handling, or the scope of the authorisation are uncertain; use another approved tool meanwhile.

This document defines the conditions for an authorisation; it is not a blanket grant to Anthropic, contributors, intermediaries or AI providers. No independent rights to Covered Material are conferred on a provider beyond processing specifically authorised by the rights holder and lawful under its terms. Historical tool use must be assessed against the actual terms, settings and evidence at the time. Do not certify historical ownership or training opt-outs without evidence.

Confluxor remains provider-agnostic. Connecting to or using an Anthropic model for unrelated customer workloads is not prohibited by the Confluxor Public License merely because the provider is Anthropic, provided no Covered Material is supplied for prohibited processing and all applicable terms are respected.

Direct requests for specific written authorisation to legal@confluxor.io.
