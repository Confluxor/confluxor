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

3. The command disables LOGIN, retires the identified runtime role’s sessions and records its withdrawal. When the runtime role still holds the prior verifier, the replacement check exits with the fence in place. The controller holds no credential material and issues no credential-setting DDL.
4. A separately authorised database operator must stage the approved replacement on the exact fenced role through a credential carrier qualified for the installation’s mandatory database audit policy. The staging grant and custody are independent of this cutover approval. Installations without that capability must keep the login fenced. No generally qualified automatic credential replacement carrier has been established.
5. Rerun the same pinned operation after staging. At the exact peer, cluster, database and role identities, the controller observes that LOGIN is disabled, no physical session remains, and the runtime verifier equals the approved replacement staging role’s verifier. It admits the runtime role only after the admission checks and authentication window. The native procedure must separately capture denied old login, successful new login and checkout. The epoch remains fenced until those independent proofs are approved.
6. Rollback requires its own exact approval and independently staged prior verifier, using the same observations in reverse. Preserve historical receipts. A receipt lacking the independently staged observation marker cannot qualify this procedure. Retain the fence and obtain independent reconciliation for any earlier interrupted protocol.

The shared epoch lock serializes cooperating operators using one state root. Catalog checks use PostgreSQL’s cluster and object identities on every phase. Require independent exclusive control of staged role values and of the trusted client installation throughout the transition. The coordinator preserves configured server logging, audit extensions and activity tracking. It emits only fixed status messages. See [PostgreSQL role administration](https://www.postgresql.org/docs/17/sql-alterrole.html), [session signalling](https://www.postgresql.org/docs/17/functions-admin.html#FUNCTIONS-ADMIN-SIGNAL) and [libpq peer verification](https://www.postgresql.org/docs/17/libpq-connect.html).

## Verification scope

Offline tests exercise exact admission, version and role mismatch, concurrent attempts, lost acknowledgements, replay and independently authorised rollback against a synthetic database collaborator. Native acceptance remains required on both supported lineages and on applicable host profiles. It must check real peer attribution, SCRAM authentication before and after cutover, the exact former physical sessions, prepared transactions, concurrent connection attempts, commit-acknowledgement loss at each phase, and recovery against the actual Worker and its pool. No backend observation can be manufactured by the coordinator.

This mechanism covers database login credentials. A trust-root rollover needs separate server and client verification. The Worker checks pinned PostgreSQL roots and management TLS or OIDC artifacts at startup. Installed management-listener and ingress overlap or withdrawal, identity-provider-side withdrawal, provider-specific credential activation and revocation, and independent backend lifecycle evidence remain separate obligations.

The additive native fixture in `tests/independent/recovery/postgres-login-cutover/native_lifecycle.py` uses both fixture-owned PostgreSQL 17 lineages and the production Npgsql connection source. It holds an identified runtime session during login withdrawal, interrupts each completed database phase before its local receipt, and repeats with the prior credential. A separate trust-only transition keeps the password fixed, replaces a synthetic server certificate chain and verifies that the old authenticated physical connection is retired. Its results require a native run. The fixture's privileged staging step is confined to its disposable cluster.

## Retiring enrolled PostgreSQL pools

Selecting `postgres-trust` or `postgres-login` enrolls every stock Worker database checkout in the existing POSIX credential epoch. The Worker verifies the active epoch gate at startup. Repositories, health observations and readiness acquire shared ownership before opening a connection. They hold it through autocommit work or transaction completion, driver cleanup and return of the physical connector to the pool. Ambient transaction enlistment is disabled for this profile. Raw, unowned checkout on an enrolled source is refused. Other pool configurations keep their established behavior.

Every participating Worker and authorized operator uses the same private coordinator directory and its stable `rotation.lock`. Drain new work before requesting a fence. A concurrent checkout makes the operator's exclusive fence attempt fail without changing the active epoch. The operator can retry after the operation returns. If driver closure fails with an uncertain physical outcome, the affected source is retired and the process retains the ownership gate. Stop that process under the established deployment controls and verify the actual former sessions at the database before continuing.

After the fence publishes, the existing Worker monitor retires the old source, clears its idle physical connections and stops the host. A source built for an earlier epoch cannot be reused, including when the original trust bytes are selected by a later generation. Verify the specific old backend process identities and start times on PostgreSQL, rejection of the former trust root and acceptance of the selected peer before activating the new epoch. Independently owned database clients require their own retirement evidence. Windows and deployments lacking the shared coordinator decline this enrolled checkout profile.

The local `test_checkout_lease.py` verifier holds a real Npgsql TLS negotiation, checks exclusive writer exclusion, interrupts checkout, verifies lock release and exercises permanent withdrawal for both schema lineages. The native `native_lifecycle.py` procedure also holds an active scheduler transaction and an idle connector in independent stock pools. It verifies their exact backend identities disappear while PostgreSQL retains its postmaster identity, reloads a changed leaf through SIGHUP, tests both VerifyFull roots and exercises a return to the first root. Its legacy and portable procedures require a real isolated PostgreSQL 17 instance.
