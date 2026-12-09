# Managed POSIX listener cutover

The optional managed listener coordinates a root-changing TLS cutover for one
Worker on IPv4 loopback. It uses the existing operator credential epoch. The
Worker holds an exclusive listener lease from startup through Kestrel disposal.
After a fence, a replacement probe must take the same lease and bind the
approved endpoint. The probe serves only a bounded TLS exchange. This procedure
requires native qualification wherever it is deployed.

## Enrolment

During `credential-epoch.py initialize`, add the exact `managementListener`
object to the independently approved version 1 initialization document.

```json
{"port":8443,"minimumTls":"1.2","versions":"/private/path/to/listener-versions"}
```

The artifact map requires `management-tls`. Configure the Worker with
`ORCHESTRIX_MANAGEMENT_TLS_VERSIONS`, `ORCHESTRIX_MANAGEMENT_PORT` and
`ORCHESTRIX_MANAGEMENT_MIN_TLS` matching the approval, and use the direct
listener without a forwarding listener. Set the existing epoch file and pin
to the approved active marker. Enrolment applies to the new coordinator
lineage from initialization. Existing epoch lineages retain their original
procedure.

Stage one leaf and matching PEM key at
`<versions>/<leaf DER SHA-256>/listener.pem` and `listener.key`. The POSIX
operator and Worker use the same service identity and owner-controlled
coordinator directory. Keep the coordinator and staged leaf directories
private with mode 0700. Keep the keys, leaf files, approval and client trust
PEM files private with mode 0600. The prior private key remains independently
retained and authorized for the local control handshake and possible rollback.

## Transition

1. Stage both versions and an independent client trust PEM bundle for each
   leaf. Approve and publish the next credential fence. Wait for the former
   Worker and its accepted connections to drain.
2. Independently approve the observation plan. The plan binds the exact
   current fenced state SHA-256 and both client trust file hashes. For rollback,
   keep the trust digest assignments in original chronological order and set
   `direction` to `rollback`.

   ```json
   {"version":1,"operation":"management-tls-cutover","direction":"activate","epoch":"<fenced state SHA-256>","priorTrust":"<original trust PEM SHA-256>","nextTrust":"<replacement trust PEM SHA-256>"}
   ```

3. Supply the exact plan pin separately and run the probe with the staged
   trust files.

   ```sh
   python3 -I -B deploy/recovery/management-tls-cutover.py \
     --root "$epoch_root" --approval "$observation_approval" \
     --approval-sha256 "$approved_sha256" \
     --prior-trust "$prior_trust_pem" --next-trust "$next_trust_pem"
   ```

   The probe verifies the superseded trust bundle against the superseded
   leaf over a private socket pair. It then binds the approved loopback port
   and presents the selected exact leaf. It requires normal certificate
   chain and IP verification with the selected trust, followed by certificate
   rejection with the superseded trust. The tool prints the exact digest of
   its private confirmed journal. It requires a Python TLS implementation,
   POSIX descriptor access, and TLS support for the approved policy.
4. Independently review the observation. Use that digest in the
   `management-tls` entry of the existing backend proof and issue a separately
   exact-approved `activate` or `rollback`. Start a fresh Worker with the new
   active epoch pin. Verify the running Worker, deployed client and certificate
   policy on the actual target. The probe owns a temporary loopback TLS endpoint
   and carries neither a management credential nor any application routes.

## Interruption

Retry the exact probe approval against its retained journal and same staged
files. An interrupted observation leaves the epoch fenced. A completed probe
returns its existing observation digest. A rollback intent supersedes forward
publication in that fenced epoch, including after interrupted rollback.
When direction selection is already committed in an active checkpoint and
marker publication was interrupted, repeat the exact coordinator approval.
Use a new fence for any subsequent reversal.
The probe refuses an endpoint occupied by another process, including an
enrolled Worker that has yet to drain. Keep existing operator custody controls
in force throughout recovery.

This profile covers a root-changing direct listener with a single leaf that
verifies using a separately staged client trust bundle. Shared-root leaf
rotation, installed proxy and ingress trust changes, identity-provider and
provider administration, Windows operation, and qualification of the
installed result retain their separate procedures and evidence.
[Credential epochs](v06-approved-mechanisms.md#archive-sets-and-credential-transitions)
· [Focused verification](../verification/v06-management-tls-cutover.md)
