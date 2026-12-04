CREATE TABLE orchestration.workspace_membership_events (
    workspace_id uuid NOT NULL CHECK (workspace_id <> '00000000-0000-0000-0000-000000000000'),
    principal_id uuid NOT NULL CHECK (principal_id <> '00000000-0000-0000-0000-000000000000'),
    revision bigint NOT NULL CHECK (revision > 0),
    member_role smallint NOT NULL CHECK (member_role BETWEEN 0 AND 1),
    member_status smallint NOT NULL CHECK (member_status BETWEEN 0 AND 2),
    actor_id uuid,
    recorded_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, principal_id, revision),
    CHECK (actor_id IS NOT NULL OR (revision = 1 AND member_role = 1 AND member_status = 1))
);

CREATE UNIQUE INDEX workspace_membership_bootstrap
    ON orchestration.workspace_membership_events (workspace_id) WHERE actor_id IS NULL;

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.workspace_membership_events FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.workspace_membership_events'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected membership table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.workspace_membership_events TO %I', runtime_role);
END;
$privileges$;
