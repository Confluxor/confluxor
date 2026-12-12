CREATE TABLE orchestration.engineering_projects (
    workspace_id uuid NOT NULL,
    project_id uuid NOT NULL CHECK (project_id <> '00000000-0000-0000-0000-000000000000'),
    owner_id uuid NOT NULL,
    owner_revision bigint NOT NULL,
    operation_id uuid NOT NULL CHECK (operation_id <> '00000000-0000-0000-0000-000000000000'),
    display_name text COLLATE "C" NOT NULL CHECK (length(display_name) BETWEEN 1 AND 120 AND btrim(display_name) = display_name),
    visibility smallint NOT NULL CHECK (visibility IN (0, 1)),
    legacy_project_id text COLLATE "C" GENERATED ALWAYS AS (project_id::text) STORED NOT NULL,
    PRIMARY KEY (workspace_id, project_id),
    UNIQUE (workspace_id, owner_id, operation_id),
    UNIQUE (legacy_project_id),
    FOREIGN KEY (legacy_project_id) REFERENCES orchestration.projects (project_id) ON DELETE RESTRICT,
    FOREIGN KEY (workspace_id, owner_id, owner_revision)
        REFERENCES orchestration.workspace_membership_events (workspace_id, principal_id, revision) ON DELETE RESTRICT
);

-- A later administration transition may append explicit shared membership revisions.
-- Until then the runtime can only read them. Each grant is tied to an exact workspace membership revision.
CREATE TABLE orchestration.engineering_project_membership_events (
    workspace_id uuid NOT NULL,
    project_id uuid NOT NULL,
    principal_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    workspace_revision bigint NOT NULL,
    active boolean NOT NULL,
    PRIMARY KEY (workspace_id, project_id, principal_id, revision),
    FOREIGN KEY (workspace_id, project_id)
        REFERENCES orchestration.engineering_projects (workspace_id, project_id) ON DELETE RESTRICT,
    FOREIGN KEY (workspace_id, principal_id, workspace_revision)
        REFERENCES orchestration.workspace_membership_events (workspace_id, principal_id, revision) ON DELETE RESTRICT
);

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
    object_name regclass;
BEGIN
    FOREACH object_name IN ARRAY ARRAY['orchestration.engineering_projects'::regclass,
        'orchestration.engineering_project_membership_events'::regclass] LOOP
        EXECUTE format('REVOKE ALL ON TABLE %s FROM PUBLIC', object_name);
        IF EXISTS (
            SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid = object_name AND a.grantee <> c.relowner
        ) THEN RAISE EXCEPTION 'Unexpected engineering project privileges'; END IF;
        EXECUTE format('GRANT SELECT ON TABLE %s TO %I', object_name, runtime_role);
    END LOOP;
    EXECUTE format('GRANT INSERT ON TABLE orchestration.engineering_projects TO %I', runtime_role);
END;
$privileges$;
