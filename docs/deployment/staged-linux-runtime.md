# Staged Linux ARM64 runtime selection

The separately authorized installer can verify the existing runtime archive
and activate or restore its content-addressed release while the selected
Confluxor systemd unit is already inactive and masked. It does not fetch
artifacts, start or enable a service, install packages system-wide, or run a
database migration. Keep the reviewed release tree separate from runtime
state, configuration and service secrets.

The reviewed unit must reference the release root's absolute current pointer
as WorkingDirectory and its self-contained Confluxor.Worker apphost in
ExecStart with the manage argument. Generate and independently review that
unit before commissioning it. The selector verifies the approved unit bytes
and current mask/process observation. The unit file is never written by the
selector. The approved target identity is the SHA-256 of the native host's
machine-id file. Treat this as target selection evidence, not provider or
operator authentication.

Supply one owner-approved operation JSON file and its independently retained
SHA-256. Bind the operation UUID, target hash, unit and unit digest, UTC expiry,
activate or rollback action, from and to release manifests, and the digest of
an independent drain readback. Each release identity contains sha256,
manifestSha256, sourceRevision and version from the existing runtime artifact.
Only an explicitly reviewed first install has a null fromRelease. The drain
readback binds operation, target, unit, currentReleaseSha256 and observedUtc
to the current service and requires zero active leases and uncertain effects,
the three admission/dispatch/publication controls disabled, and an independently
established schema compatibility decision. Obtain the scheduler and effect
evidence from the actual application state. The simple check queue count is
insufficient to establish a drained engineering scheduler. Do not use a
generic unbound receipt or prepare facts solely to satisfy the JSON shape.

Use the [staged selector](../../deploy/pilot/install-staged-runtime.py) with the reviewed physical release root,
local runtime archive, approval file, approved SHA-256, reviewed unit and
drain readback file. The selector rechecks the stopped/masked unit immediately
before changing and after reading back the pointer. Keep service ownership
exclusive during the operation. Each operation UUID is claimed once in the
release root before selection. The previous release is retained. An
independently approved rollback supplies that exact old archive, with the
failed release as the expected current release. On exit 2 reconcile the
actual pointer, operation receipt and unit state. An already claimed UUID
requires a new reviewed operation. Exercise authenticated HTTPS readiness and
recovery in an isolated Linux rehearsal. For live commissioning, repeat the
approved readiness procedure before permitting admission.

Actual service commissioning and installation on the selected external
target require [V12.1 authorization](../../milestones/milestone-v12.1-execution.md).
