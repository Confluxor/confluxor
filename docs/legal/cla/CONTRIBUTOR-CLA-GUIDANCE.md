# Contributor agreement and merge verification

Every human contributor whose work is proposed for acceptance must sign the applicable approved Individual Contributor License Agreement (ICLA). Where an employer, client, university or another organisation may have rights, obtain the Corporate Contributor License Agreement (CCLA) or equivalent written authorisation accepted by the Owner. No contributor signs for an AI tool.

Contributors may work, push to their own branches and open draft or ready-for-review PRs before signing. **No external contribution may be merged into main or dev until all relevant contributors' agreements, identities and rights are verified.** Existing open PRs are covered; no retroactive grant is assumed.

1. Read the [signing procedure](SIGNING-PROCEDURE.md), CLA and [Privacy Notice](PRIVACY-NOTICE.md). Send the signed agreement privately to legal@confluxor.io. Never upload signed copies to GitHub or Slack.
2. Verify the exact agreement version and SHA-256 hash. The Owner confirms the contributor's signed assent and control of the stated GitHub account, using the procedure.
3. The Owner verifies organisational authority where applicable, records evidence in the restricted register and notifies the signer of acceptance. Unknown or unsigned contributors, unclear rights, or invalid agreement versions block merging.
4. Include an `AI-Use:` declaration in every PR and disclose third-party material. Account for PR opener, human authors/committers/co-authors and other declared contributors. Tool and bot attribution is not human assent. Verify the applicable provider terms, data settings and provenance of historical AI-assisted work before acceptance.
5. Review the exact PR head and its complete contribution history, required rights, tests and disclosure against the private register. Recheck when the head changes. The Owner must not merge if a result is missing, failed or uncertain.
6. Use the manual owner-controlled gate until an independently verified automated CLA check is required on both main and dev. Do not let contributors merge their own PRs. Protect check implementation and register from PR-controlled code and privileged-token exposure. Do not bypass existing CI or branch protections.

Prior valid grants are preserved. New submissions do not grant an independent Apache-2.0 licence. A passed check establishes recorded evidence, not proof of hidden authorship or undisclosed AI use.
