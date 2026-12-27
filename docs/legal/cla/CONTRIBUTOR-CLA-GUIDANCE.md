# Contributor agreement and merge verification

Every human contributor whose work is proposed for acceptance must sign the approved Individual Contributor License Agreement (ICLA). Where an employer, client, university or another organisation may have rights, obtain a Corporate Contributor License Agreement (CCLA) or equivalent written authorisation accepted by the Owner. No contributor signs for an AI tool.

1. Read the CLA and Privacy Notice, and send the signed agreement privately to legal@confluxor.io. Never upload signed copies to GitHub or Slack.
2. Confirm the accepted agreement version and exact approved SHA-256 hash via your own authenticated GitHub account in a private verification channel nominated by the Owner. Do not include personal or signature details in a public comment.
3. The Owner verifies identity, assent and organisational authority, records the result in the restricted register, and notifies the signer of acceptance. Unclear authority, unknown authors and unsigned contributors block acceptance.
4. Include an `AI-Use:` declaration in every PR, and disclose third-party material. The PR opener, authors, committers, co-authors and any declared contributors must be accounted for; authorised automation must be recorded separately.
5. A reviewer other than the author verifies the exact PR head commit against the approved check and register. The manual process uses an independently controlled check script and hash, not code from the PR. Recheck if the head changes. A failed or uncertain check blocks merging. Changes to the gate, register, workflows and protected governance require the Owner's separate exact approval.
6. Only the Owner merges into main. No contributor merges their own PR into dev. Once public, require an enforced independent CLA check on both branches and protect its implementation and register from contributor modification. Never execute PR-controlled code with privileged tokens or private register access.

Existing agreements and prior valid Apache grants are preserved. New contributions to the official project are governed by the applicable accepted CLA or other express written terms, not automatically Apache-2.0. Do not accept a contribution until its rights and applicable CLA have been verified.

The manual check remains required while the private GitHub Free repository cannot enforce its branch protection. The automatic check must be independently built and tested before it is represented as enforced. The gate verifies evidence; it cannot independently prove hidden authorship or undisclosed AI use.
