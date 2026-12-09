# Fenced PostgreSQL runtime login cutover

The optional POSIX operator command coordinates a PostgreSQL 17 runtime role with the existing credential epoch. A local database administrator operates the command over a peer-authenticated Unix socket. Remote and Windows database administration require their separately qualified operator procedures. Production connections from the Worker retain verified TLS and SCRAM.

## Enrolment

Each version uses a distinct nonsecret 32-character lowercase hexadecimal identifier. Store the runtime credential under `<private mounted root>/<version>/production-runtime` or `test-runtime` using the existing private credential file format. The corresponding Windows credential backend uses the same directory layout and its existing ACL checks. The environment-password option cannot select a versioned login.

Set `ORCHESTRIX_MANAGEMENT_DB_LOGIN_REFERENCE` to the absolute path of a file with these exact four ASCII lines, including the final newline. This example uses synthetic public identifiers.

```text
orchestrix-postgres-login-v1
orchestrix_test
orchestrix_test
00000000000000000000000000000001
```

The `postgres-login` artifact in the epoch pins the SHA-256 of this reference. The Worker checks the reference against its database and runtime role before opening the versioned secret. The pin contains no password derivative. Existing deployments selecting a login epoch must enrol the exact reference and provision its versioned mount before activation. Other credential sources retain their existing configuration.

Prepare each version in a dedicated, independently provisioned PostgreSQL staging role named `orx_cred_<version>`. Both staging roles must have NOLOGIN, distinct SCRAM verifiers, no memberships and no elevated capabilities. Keep the prior staged material under its existing custody through the recovery period. Initial enrolment must establish that the runtime role holds the exact same stored SCRAM verifier as the prior staging role. Independently setting the same password twice generates different salts and cannot establish this precondition. Provisioning staging roles and changing real secrets require separate operator authority. The operator must exclusively control role and credential administration throughout the transition.

## Cutover and recovery

1. Publish the next credential epoch fence using the established epoch procedure. Obtain independent authority for the exact backend operation. Bind its approval to the SHA-256 of the current fenced state. The approval schema is defined in `deploy/recovery/postgres-login-cutover.py`. It pins the direction, cluster system identifier, database and runtime role names and OIDs, both staged version and role identities, local administrative user, expected socket peer, port, canonical socket directory and exact `psql` executable and digest. Only the stock runtime roles of the two database lineages are accepted.
2. Run the backend command with the independently supplied approval digest. It acquires the existing epoch lock and writes intent before invoking PostgreSQL.

   ```sh
   python3 -I -B deploy/recovery/postgres-login-cutover.py \
     --root "$CREDENTIAL_EPOCH_ROOT" --approval "$LOGIN_APPROVAL" \
     --approval-sha256 "$LOGIN_APPROVAL_SHA256"
   ```

3. The command disables LOGIN, retires the identified runtime's physical sessions, copies the pre-staged SCRAM verifier server-side, waits for pre-replacement authentication exchanges and admits the same runtime identity. The signal executes with runtime-role privileges. A foreign-database session or prepared transaction causes refusal. Each successful phase advances a durable local acknowledgement. A lost acknowledgement leaves the Worker fenced. Replaying the same approved operation reconciles the phase against backend state. An explicit rollback uses the prior staged material, creates its own journal and supersedes forward retries in that epoch.
4. While still fenced, independently verify that the former credential is denied, earlier physical sessions are absent, the replacement authenticates and the correctly scoped application checkout succeeds. Supply those observations to `credential-epoch.py activate` or `rollback`. A backend command receipt alone cannot activate the epoch.

The SQL requires catalog read and role administration authority, short nowait catalog locks, synchronous local commits and a server authentication timeout up to 120 seconds. An unexpected privilege, configuration, peer, scope or unconfirmed transition holds the operation. Keep both approved versions and the receipt directory through independent reconciliation. See [PostgreSQL role administration](https://www.postgresql.org/docs/17/sql-alterrole.html), [session signalling](https://www.postgresql.org/docs/17/functions-admin.html#FUNCTIONS-ADMIN-SIGNAL) and [libpq peer verification](https://www.postgresql.org/docs/17/libpq-connect.html).

## Verification scope

Offline tests exercise exact admission, version and role mismatch, concurrent attempts, lost acknowledgements, replay and independently authorised rollback against a synthetic database collaborator. Native acceptance remains required on both supported lineages and on applicable host profiles. It must check real peer attribution, SCRAM authentication before and after cutover, the exact former physical sessions, prepared transactions, concurrent connection attempts, commit-acknowledgement loss at each phase, and recovery against the actual Worker and its pool. No backend observation can be manufactured by the coordinator.

This mechanism covers database login credentials. A trust-root rollover needs separate server and client verification. The Worker checks pinned PostgreSQL roots and management TLS or OIDC artifacts at startup. Installed management-listener and ingress overlap or withdrawal, identity-provider-side withdrawal, provider-specific credential activation and revocation, and independent backend lifecycle evidence remain separate obligations.
