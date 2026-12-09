# Workspace display names

The workspace overview shows settings for the selected workspace. When the operator enrolls the workspace for managed naming, a current workspace administrator with both read and administration access can confirm a new display name. The displayed workspace UUID remains the resource identity. External and bootstrap-owned settings remain read-only.

A submitted change includes the current policy digest, workspace revision, a fresh operation UUID and the normalized name. An uncertain retry preserves the operation and its original inputs. A receipt must match both the workspace and operation. The portal then rereads settings. Returning to the workspace directory fetches its current names through the membership-scoped directory contract.

Use the same settings and directory API through the headless client. The integrated team-expansion fixture checks browser changes against the CLI and the committed database event. Native execution is a separate acceptance gate.
