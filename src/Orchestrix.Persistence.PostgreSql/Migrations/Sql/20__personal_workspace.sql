CREATE TABLE orchestration.personal_workspace (
    singleton boolean PRIMARY KEY CHECK (singleton),
    workspace_id uuid NOT NULL UNIQUE,
    owner_id uuid NOT NULL,
    owner_membership_revision bigint NOT NULL CHECK (owner_membership_revision = 1),
    operation_id uuid NOT NULL UNIQUE CHECK (operation_id <> '00000000-0000-0000-0000-000000000000'),
    receipt_id uuid NOT NULL UNIQUE CHECK (receipt_id <> '00000000-0000-0000-0000-000000000000'),
    display_name text NOT NULL CHECK (length(display_name) BETWEEN 1 AND 128 AND btrim(display_name)=display_name),
    FOREIGN KEY (workspace_id,owner_id,owner_membership_revision)
        REFERENCES orchestration.workspace_membership_events (workspace_id,principal_id,revision) ON DELETE RESTRICT
);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.personal_workspace FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid='orchestration.personal_workspace'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected personal workspace table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.personal_workspace TO %I', runtime_role);
END;
$privileges$;
