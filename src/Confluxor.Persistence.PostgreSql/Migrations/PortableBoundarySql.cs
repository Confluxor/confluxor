namespace Confluxor.Persistence.PostgreSql.Migrations;

internal static class PortableBoundarySql
{
    private const string SenderAuthoritySignature = "orchestration.read_subscription_sender_dispatch(uuid,uuid,text,text,uuid,uuid,bigint,uuid,uuid,text,text,text,text,timestamptz)";

    private const string MeteredSenderAuthoritySignature = "orchestration.read_metered_sender_dispatch(uuid,uuid,text,text,uuid,uuid,bigint,uuid,uuid,text,text,text,text,text,numeric,text,timestamptz)";

    internal const string MeteredSenderAuthorityBody = "f12ae065dfa7aff5e35b4e60ff347f8676e65b87502e3ad2753aa364d59bd8f0";

    internal const string SenderAuthorityStandaloneBody = "db1459fecffb453e7cb7398c401f7244dc04901b196eb18fce6ac149f416319d";
    internal const string SenderAuthorityEngineeringBody = "494ea7eaa362990d870b5f6a4e98e0926efd3868420adb9ae6654ad68bd9d6de";

    internal const string SenderAuthorityRecoveryContinuityBody = "978f97d0b05c56b041766ae9112744bde0e222a87018a26a76973546a41e661d";
    internal const string SenderAuthorityExecutionBudgetBody = "adcb3540f50ee8cd36768fe3839f9a76626aa2787dea1d9af9b3cd54e2826bee";

    internal const string SenderAuthorityStoredInputBody = "61ab22336f8d5e776b6f81266bf740727ff4d7cbac573aed6515882bc3da53d2";

    internal const string SenderAuthorityBuildLifecycleBody = "82a0de4212c8ebb4d5364cb6584d1fc2302395c7eadafd89d7cfbf3edb7bee08";

    // Migration 1056 names each refused predicate in the server log; the decision logic is that of 1053.
    internal const string SenderAuthorityRefusalReasonBody = "76865e145ae0a9205b1521e829ae410614cd3048e87394e7c96bc8c5cf2aa664";

    // Migration 1057 bounds the sealed execution window by PersonalBuildTechnicalBounds.TransportSeconds; otherwise 1056.
    internal const string SenderAuthorityExecutionWindowBody = "57e4d000b8fbc1a7271da0feb1b89a836148f34aa642c0777b7c0b33b1174a29";

    // Migration 1059 derives the ordinal of later revision rounds from the stage role; otherwise 1057.
    internal const string SenderAuthorityRevisionRoundsBody = "3085ba442d3e38467f87babee842c8a28aad85cf798c0c85d87b7f7e28aa4c35";

    internal const string SenderAuthorityCheckpointFlagBody = "05e73c6f51ce3824780b4bd8d232a38b92ce2bab08dbf3fa30cb7e93f1efc6ba";

    internal const string SenderAuthorityRecoveryBody = "f0470399c69297d95fed10d465fbfefb2422a6090e409253d5ca2d7e82da1a4d";

    internal const string SenderAuthorityScalarBody = "e20c1fd28ee908bd6e58f5b372acc3de71215bcc17910bb68c306d32a293e6e7";

    internal const string Session = """
        WITH expected(name, login, connection_limit) AS (
            VALUES ($2::text, false, -1), ($3::text, true, 3), ($4::text, true, $7::int)
        ), roles AS (
            SELECT r.*, e.login, e.connection_limit
            FROM pg_roles r JOIN expected e ON r.rolname::text = e.name
        ), sender_logins AS (
            SELECT a.grantee AS oid
            FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
            CROSS JOIN LATERAL aclexplode(p.proacl) a JOIN pg_roles r ON r.oid=a.grantee
            WHERE n.nspname='orchestration' AND (
                p.proname='read_subscription_sender_dispatch' AND
                oidvectortypes(p.proargtypes)='uuid, uuid, text, text, uuid, uuid, bigint, uuid, uuid, text, text, text, text, timestamp with time zone'
                OR p.proname='read_metered_sender_dispatch' AND
                oidvectortypes(p.proargtypes)='uuid, uuid, text, text, uuid, uuid, bigint, uuid, uuid, text, text, text, text, text, numeric, text, timestamp with time zone')
              AND a.grantee<>p.proowner
              AND a.grantor=p.proowner AND a.privilege_type='EXECUTE' AND NOT a.is_grantable
              AND r.rolcanlogin AND r.rolconnlimit BETWEEN 1 AND 2 AND r.rolvaliduntil IS NULL
              AND NOT (r.rolsuper OR r.rolinherit OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls)
              AND NOT EXISTS (SELECT FROM pg_auth_members m WHERE r.oid IN (m.roleid,m.member))
        ), target AS (
            SELECT d.*, owner.oid AS owner_oid, migrator.oid AS migrator_oid, runtime.oid AS runtime_oid
            FROM pg_database d
            JOIN roles owner ON owner.rolname::text = $2 AND d.datdba = owner.oid
            JOIN roles migrator ON migrator.rolname::text = $3
            JOIN roles runtime ON runtime.rolname::text = $4
            WHERE d.datname = current_database() AND d.datname::text = $1
        )
        SELECT session_user::text = $6 AND current_user = session_user
           AND d.datallowconn AND NOT d.datistemplate
           AND NOT EXISTS (
               SELECT FROM roles
               WHERE rolcanlogin <> login OR rolconnlimit <> connection_limit OR rolsuper
                  OR rolcreatedb OR rolcreaterole OR rolinherit OR rolreplication OR rolbypassrls
                  OR rolvaliduntil IS NOT NULL
           )
           AND 1 = (
               SELECT count(*) FROM pg_auth_members
               WHERE roleid = d.owner_oid AND member = d.migrator_oid
                 AND set_option AND NOT inherit_option AND NOT admin_option
           )
           AND 1 = (
               SELECT count(*) FROM pg_auth_members
               WHERE roleid IN (SELECT oid FROM roles) OR member IN (SELECT oid FROM roles)
           )
           AND NOT EXISTS (
               SELECT FROM pg_db_role_setting
               WHERE setdatabase = d.oid OR setrole IN (SELECT oid FROM roles UNION ALL SELECT oid FROM sender_logins)
           )
           AND has_database_privilege(d.migrator_oid, d.oid, 'CONNECT')
           AND has_database_privilege(d.runtime_oid, d.oid, 'CONNECT')
           AND NOT EXISTS (
               SELECT FROM aclexplode(COALESCE(d.datacl, acldefault('d', d.datdba))) a
               WHERE a.grantee <> d.owner_oid
                 AND ((a.grantee NOT IN (d.migrator_oid, d.runtime_oid) AND a.grantee NOT IN (SELECT oid FROM sender_logins))
                      OR a.grantor <> d.owner_oid
                      OR a.privilege_type <> 'CONNECT' OR a.is_grantable)
           )
           AND NOT EXISTS (SELECT FROM sender_logins s JOIN roles r USING (oid))
           AND NOT EXISTS (
               SELECT FROM pg_database other CROSS JOIN sender_logins s
               WHERE other.datname::text = $5 AND has_database_privilege(s.oid, other.oid, 'CONNECT')
           )
           AND NOT EXISTS (
               SELECT FROM pg_database other
               WHERE other.datname::text = $5
                 AND (has_database_privilege(d.migrator_oid, other.oid, 'CONNECT')
                   OR has_database_privilege(d.runtime_oid, other.oid, 'CONNECT')
                   OR other.datdba IN (d.owner_oid, d.migrator_oid, d.runtime_oid))
           )
        FROM target d
        """;

    // Migration history selects one exact constraint stage. The Worker requires the current pair.
    internal const string SecurityDecisionStage = """
        SELECT (SELECT count(*) FROM pg_constraint c
                WHERE c.conrelid IN (to_regclass('observability.operational_events'), to_regclass('observability.governance_archive'))
                  AND c.conname='operational_security_decision' AND c.contype='c' AND c.convalidated
                  AND pg_get_constraintdef(c.oid,true)='CHECK (kind <> ''security-decision''::text OR state IS NOT NULL AND (state = ANY (ARRAY[1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13])) AND source_id IS NULL AND source_version IS NULL AND (reason IS NULL OR reason >= 0 AND reason <= ' || CASE WHEN $2 THEN '17' ELSE '16' END || '))') = CASE WHEN $1 THEN 2 ELSE 0 END
        """;

    internal const string BuildLifecycleStage = """
        WITH expected_tables(name, columns, primary_key) AS (VALUES
            ('engineering_runs', ARRAY['run_id','state','stage','stage_ordinal','blocked_reason','resume_to',
                'policy_digest','version','updated_at'], 'PRIMARY KEY (run_id)'),
            ('engineering_stage_outputs', ARRAY['run_id','stage','ordinal','attempt','job_id','input_digest',
                'output_digest','artifact_ref'], 'PRIMARY KEY (run_id, stage, ordinal)'),
            ('execution_policies', ARRAY['digest','version','body','created_at'], 'PRIMARY KEY (digest)'),
            ('engineering_revocations', ARRAY['revocation_id','scope_kind','scope_id','reason','revoked_at','revoked_by'],
                'PRIMARY KEY (revocation_id)')),
        expected_columns(relation, name, type) AS (VALUES
            ('orchestration.scheduler_state', 'maintenance_mode', 'boolean'),
            ('orchestration.scheduler_state', 'maintenance_epoch', 'bigint'),
            ('orchestration.scheduled_jobs', 'attempt', 'integer'),
            ('orchestration.scheduled_jobs', 'step_key', 'text'),
            ('orchestration.scheduled_jobs', 'outcome_class', 'smallint'),
            ('orchestration.scheduled_jobs', 'dispatched_at', 'timestamptz'),
            ('orchestration.scheduled_jobs', 'grant_id', 'uuid'),
            ('orchestration.scheduled_jobs', 'credential_generation', 'uuid'),
            ('orchestration.scheduled_jobs', 'reason_code', 'smallint'),
            ('orchestration.work_sources', 'content_revision', 'text'),
            ('orchestration.engineering_run_intents', 'task_content_revision', 'text'),
            ('accounting.resource_reservations', 'reservation_class', 'smallint'),
            ('accounting.resource_reservations', 'settlement_basis', 'smallint'),
            ('accounting.resource_reservations', 'released_at', 'timestamptz')),
        expected_indexes(relation, name, unique_index, keys, predicate) AS (VALUES
            ('orchestration.scheduled_jobs', 'orchestration.scheduled_jobs_build_live_step', true, ARRAY['step_key'],
                '((step_key IS NOT NULL) AND (state = ANY (ARRAY[0, 1, 2, 3])))'),
            ('orchestration.scheduled_jobs', 'orchestration.scheduled_jobs_build_attempt', true, ARRAY['step_key', 'attempt'],
                '(step_key IS NOT NULL)'),
            ('accounting.resource_reservations', 'accounting.resource_reservations_build_live_occupancy', false,
                ARRAY['account_id', 'job_id', 'lease_epoch'], '((reservation_class = 1) AND (held_amount > (0)::numeric))'),
            ('orchestration.engineering_revocations', 'orchestration.engineering_revocations_scope', false,
                ARRAY['scope_kind', 'scope_id', 'revoked_at'], NULL))
        SELECT NOT EXISTS (SELECT FROM expected_tables WHERE (to_regclass('orchestration.' || name) IS NOT NULL) <> $1)
           AND (NOT $1 OR NOT EXISTS (SELECT FROM expected_tables e
               WHERE (SELECT array_agg(a.attname::text ORDER BY a.attnum) FROM pg_attribute a
                     WHERE a.attrelid=to_regclass('orchestration.' || e.name) AND a.attnum > 0 AND NOT a.attisdropped)
                     IS DISTINCT FROM e.columns
                  OR NOT EXISTS (SELECT FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.' || e.name)
                      AND c.contype='p' AND pg_get_constraintdef(c.oid,true)=e.primary_key)))
           AND NOT EXISTS (SELECT FROM expected_columns e WHERE EXISTS (SELECT FROM pg_attribute a
               WHERE a.attrelid=to_regclass(e.relation) AND a.attname=e.name AND NOT a.attisdropped
                   AND a.atttypid=to_regtype(e.type)) <> $1)
           AND NOT EXISTS (SELECT FROM expected_indexes e WHERE EXISTS (SELECT FROM pg_index i
               WHERE i.indexrelid=to_regclass(e.name) AND i.indrelid=to_regclass(e.relation)
                   AND i.indisunique=e.unique_index AND i.indisvalid AND i.indisready AND i.indislive
                   AND i.indexprs IS NULL AND i.indnatts=cardinality(e.keys)
                   AND ARRAY(SELECT pg_get_indexdef(i.indexrelid, k, false) FROM generate_series(1, i.indnkeyatts) k)=e.keys
                   AND pg_get_expr(i.indpred, i.indrelid) IS NOT DISTINCT FROM e.predicate) <> $1)
           AND ($1 = EXISTS (SELECT FROM pg_proc p
               WHERE p.oid=to_regprocedure('orchestration.notify_engineering_revocation()')
                   AND p.pronargs=0 AND NOT p.prosecdef AND p.prorettype='trigger'::regtype
                   AND p.proowner=(SELECT nspowner FROM pg_namespace WHERE nspname='orchestration')
                   AND p.proconfig=ARRAY['search_path=pg_catalog, pg_temp']
                   AND btrim(p.prosrc, E'\n')=concat_ws(E'\n', 'BEGIN',
                       '    PERFORM pg_notify(''confluxor_revocation'', '''');', '    RETURN NEW;', 'END;')
                   AND NOT EXISTS (SELECT FROM aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) a
                       WHERE a.grantee <> p.proowner)))
           AND (NOT $1 OR EXISTS (SELECT FROM pg_constraint c
               WHERE c.conrelid=to_regclass('orchestration.scheduled_jobs') AND c.conname='scheduled_jobs_reason_check'
                   AND c.convalidated AND pg_get_constraintdef(c.oid,true)='CHECK (reason >= 0 AND reason <= 17)'))
        """;

    // $3: metadata bootstrapped. $4: namespace migration. $5: persistence. $6: scheduling.
    internal static string Schema { get; } = $$"""
        WITH identities AS (
            SELECT o.oid AS owner_oid, r.oid AS runtime_oid
            FROM pg_roles o CROSS JOIN pg_roles r
            WHERE o.rolname::text = $1 AND r.rolname::text = $2
        ), app AS (
            SELECT * FROM pg_namespace WHERE nspname IN ('orchestration', 'accounting', 'observability')
        ), projects AS (
            SELECT to_regclass('orchestration.engineering_projects') AS project_table,
                   to_regclass('orchestration.engineering_project_membership_events') AS member_table,
                   to_regclass('orchestration.engineering_code_profiles') AS profile_table,
                   to_regclass('orchestration.engineering_run_intents') AS intent_table,
                   to_regclass('orchestration.engineering_source_baselines') AS baseline_table,
                   to_regclass('orchestration.remote_build_verification') AS verification_table,
                   to_regclass('orchestration.engineering_runs') AS build_run_table
        ), expected_tables(namespace, name) AS (
            VALUES ('orchestration', 'projects'), ('orchestration', 'tasks'),
                   ('orchestration', 'executions'), ('orchestration', 'execution_attempts'),
                   ('accounting', 'execution_consumption'), ('observability', 'execution_stages'),
                   ('observability', 'execution_completions'), ('observability', 'quota_observations')
            UNION ALL SELECT namespace, name FROM (VALUES
                ('accounting', 'capacity_accounts'), ('orchestration', 'scheduled_jobs'),
                ('accounting', 'resource_reservations'), ('accounting', 'settlement_events'),
                ('orchestration', 'scheduler_state')
            ) scheduling(namespace, name) WHERE $6
            UNION ALL SELECT 'orchestration', 'clarification_events' WHERE $7
            UNION ALL SELECT 'orchestration', 'workspace_membership_events' WHERE $8
            UNION ALL SELECT 'orchestration', 'work_sources' WHERE $9
            UNION ALL SELECT 'accounting', 'member_credit_events' WHERE $10
            UNION ALL SELECT 'orchestration', 'draft_publication_intents' WHERE $11
            UNION ALL SELECT 'orchestration', 'draft_publication_events' WHERE $12
            UNION ALL SELECT 'orchestration', 'installation_stop_policy' WHERE to_regclass('orchestration.installation_stop_policy') IS NOT NULL
            UNION ALL SELECT 'orchestration', 'engineering_generation' WHERE to_regclass('orchestration.engineering_generation') IS NOT NULL
            UNION ALL SELECT 'orchestration', 'telemetry_profiles' WHERE to_regclass('orchestration.telemetry_profiles') IS NOT NULL
            UNION ALL SELECT 'accounting','global_funding_ceilings' WHERE to_regclass('accounting.global_funding_ceilings') IS NOT NULL
            UNION ALL SELECT 'accounting','funding_allocation_events' WHERE to_regclass('accounting.funding_allocation_events') IS NOT NULL
            UNION ALL SELECT 'accounting','funding_allocation_positions' WHERE to_regclass('accounting.funding_allocation_positions') IS NOT NULL
            UNION ALL SELECT 'accounting','funding_wake_progress' WHERE to_regclass('accounting.funding_wake_progress') IS NOT NULL
            UNION ALL SELECT 'orchestration','subscription_input_ceiling_events' WHERE to_regclass('orchestration.subscription_input_ceiling_events') IS NOT NULL
            UNION ALL SELECT 'orchestration','workspace_provider_policy_events' WHERE to_regclass('orchestration.workspace_provider_policy_events') IS NOT NULL
            UNION ALL SELECT 'orchestration','workspace_name_events' WHERE to_regclass('orchestration.workspace_name_events') IS NOT NULL
            UNION ALL SELECT 'orchestration','team_workspace_creation' WHERE to_regclass('orchestration.team_workspace_creation') IS NOT NULL
            UNION ALL SELECT 'orchestration','workspace_provider_read_delegations' WHERE to_regclass('orchestration.workspace_provider_read_delegations') IS NOT NULL
            UNION ALL SELECT 'orchestration','workspace_routing_policy_limits' WHERE to_regclass('orchestration.workspace_routing_policy_limits') IS NOT NULL
            UNION ALL SELECT 'orchestration','workspace_governance_delegations' WHERE to_regclass('orchestration.workspace_governance_delegations') IS NOT NULL
            UNION ALL SELECT 'orchestration','engineering_projects' FROM projects WHERE project_table IS NOT NULL
            UNION ALL SELECT 'orchestration','engineering_project_membership_events' FROM projects WHERE member_table IS NOT NULL
            UNION ALL SELECT 'orchestration','engineering_code_profiles' FROM projects WHERE profile_table IS NOT NULL
            UNION ALL SELECT 'orchestration','engineering_task_heads' WHERE to_regclass('orchestration.engineering_task_heads') IS NOT NULL
            UNION ALL SELECT 'orchestration','engineering_run_supersessions' WHERE to_regclass('orchestration.engineering_run_supersessions') IS NOT NULL
            UNION ALL SELECT 'orchestration','legacy_build_author_adoptions' WHERE to_regclass('orchestration.legacy_build_author_adoptions') IS NOT NULL
            UNION ALL SELECT 'orchestration','engineering_verification_failures' WHERE to_regclass('orchestration.engineering_verification_failures') IS NOT NULL
            UNION ALL SELECT 'orchestration','engineering_candidate_checks' WHERE to_regclass('orchestration.engineering_candidate_checks') IS NOT NULL
            UNION ALL SELECT 'orchestration','engineering_run_intents' FROM projects WHERE intent_table IS NOT NULL
            UNION ALL SELECT 'orchestration','engineering_source_baselines' FROM projects WHERE baseline_table IS NOT NULL
            UNION ALL SELECT 'orchestration','remote_build_verification' FROM projects WHERE verification_table IS NOT NULL
            UNION ALL SELECT 'orchestration', name FROM projects CROSS JOIN (VALUES
                ('engineering_runs'), ('engineering_stage_outputs'), ('execution_policies'), ('engineering_revocations')
            ) lifecycle(name) WHERE build_run_table IS NOT NULL
            UNION ALL SELECT 'orchestration', 'bootstrap_owner_fence' WHERE to_regclass('orchestration.bootstrap_owner_fence') IS NOT NULL
            UNION ALL SELECT 'orchestration', 'personal_workspace' WHERE to_regclass('orchestration.personal_workspace') IS NOT NULL
            UNION ALL SELECT 'orchestration', 'draft_publication_continuations'
                WHERE COALESCE($22::boolean, to_regclass('orchestration.draft_publication_continuations') IS NOT NULL)
            UNION ALL SELECT 'observability', 'reporting_events' WHERE $13
            UNION ALL SELECT 'observability', 'guardrail_exception_events'
                WHERE COALESCE($19::boolean, to_regclass('observability.guardrail_exception_events') IS NOT NULL)
            UNION ALL SELECT 'observability', name FROM (VALUES
                ('operational_events'), ('operational_consumers'), ('operational_streams')) operational(name) WHERE $14
            UNION ALL SELECT 'observability', name FROM (VALUES
                ('incident_policies'), ('incidents'), ('incident_transitions'), ('review_observations')) incidents(name) WHERE $15
        ), tables AS (
            SELECT c.* FROM pg_class c JOIN app n ON n.oid = c.relnamespace
            WHERE c.relkind <> 'i' AND c.oid IS DISTINCT FROM to_regclass('observability.governance_archive')
              AND c.oid IS DISTINCT FROM to_regclass('orchestration.subscription_sender_authority')
              AND c.oid IS DISTINCT FROM to_regclass('orchestration.metered_sender_authority')
        ), permitted_columns(table_name, name, privilege) AS (
            SELECT 'executions', name, privilege FROM (VALUES
                ('execution_id', 'INSERT'), ('task_key', 'INSERT'), ('provider_id', 'INSERT'),
                ('mode', 'INSERT'), ('created_at', 'INSERT'), ('state', 'UPDATE'),
                ('version', 'UPDATE'), ('finished_at', 'UPDATE')
            ) execution_columns(name, privilege)
            UNION ALL SELECT table_name, name, 'UPDATE' FROM (VALUES
                ('capacity_accounts', 'consumed'), ('capacity_accounts', 'reserved'),
                ('scheduled_jobs', 'eligible_at'), ('scheduled_jobs', 'state'), ('scheduled_jobs', 'claims'),
                ('scheduled_jobs', 'version'), ('scheduled_jobs', 'lease_owner'), ('scheduled_jobs', 'lease_token'),
                ('scheduled_jobs', 'lease_epoch'), ('scheduled_jobs', 'lease_expires_at'), ('scheduled_jobs', 'dispatch_id'),
                ('scheduled_jobs', 'terminal_confirmed'), ('scheduled_jobs', 'reason'),
                ('resource_reservations', 'held_amount'), ('resource_reservations', 'actual_amount'),
                ('scheduler_state', 'version'), ('scheduler_state', 'last_transition_at')
            ) scheduling_columns(table_name, name) WHERE $6
            UNION ALL SELECT table_name, name, 'UPDATE' FROM projects CROSS JOIN (VALUES
                ('scheduled_jobs', 'outcome_class'), ('scheduled_jobs', 'dispatched_at'), ('scheduled_jobs', 'grant_id'),
                ('scheduled_jobs', 'credential_generation'), ('scheduled_jobs', 'reason_code'),
                ('resource_reservations', 'reservation_class'), ('resource_reservations', 'settlement_basis'),
                ('resource_reservations', 'released_at'), ('scheduler_state', 'maintenance_mode'),
                ('scheduler_state', 'maintenance_epoch'), ('work_sources', 'content_revision'),
                ('engineering_runs', 'state'), ('engineering_runs', 'stage'), ('engineering_runs', 'stage_ordinal'),
                ('engineering_runs', 'blocked_reason'), ('engineering_runs', 'resume_to'), ('engineering_runs', 'policy_digest'),
                ('engineering_runs', 'version'), ('engineering_runs', 'updated_at')
            ) lifecycle(table_name, name) WHERE build_run_table IS NOT NULL
            UNION ALL SELECT 'work_sources', 'payload', 'UPDATE' WHERE $9
            UNION ALL SELECT 'engineering_task_heads', name, 'UPDATE' FROM (VALUES ('run_id'), ('version')) head(name)
                WHERE to_regclass('orchestration.engineering_task_heads') IS NOT NULL
            UNION ALL SELECT 'scheduled_jobs', 'governed', 'SELECT' WHERE $7
            UNION ALL SELECT 'scheduled_jobs', 'governed', 'INSERT' WHERE $7
            UNION ALL SELECT table_name, name, 'UPDATE' FROM (VALUES
                ('operational_streams', 'last_sequence'), ('operational_consumers', 'cursor_value'),
                ('operational_consumers', 'offered_through'), ('operational_consumers', 'expired')) operational(table_name, name) WHERE $14
            UNION ALL SELECT table_name, name, 'UPDATE' FROM (VALUES
                ('incidents','revision'), ('incidents','policy_version'), ('incidents','evaluated_at'),
                ('incidents','opened_at'), ('incidents','state'), ('incidents','severity'),
                ('incidents','observed_value'), ('incidents','samples'), ('incidents','drift_state'),
                ('incident_transitions','delivery_attempts'), ('incident_transitions','next_delivery_at'),
                ('incident_transitions','delivered_at'), ('incident_transitions','delivery_status')
            ) incidents(table_name,name) WHERE $15
            UNION ALL SELECT 'remote_build_verification', name, privilege FROM (VALUES
                ('run_id','INSERT'), ('dispatch_id','INSERT'), ('next_attempt_at','UPDATE'),
                ('verified','UPDATE'), ('candidate_reference','UPDATE')
            ) verification(name,privilege) WHERE to_regclass('orchestration.remote_build_verification') IS NOT NULL
        ), application_functions AS (
            SELECT p.*, n.nspname FROM pg_proc p JOIN app n ON n.oid = p.pronamespace
            WHERE p.oid IS DISTINCT FROM (SELECT to_regprocedure('observability.archive_governance_event()'))
              AND p.oid IS DISTINCT FROM (SELECT to_regprocedure('{{SenderAuthoritySignature}}'))
              AND p.oid IS DISTINCT FROM (SELECT to_regprocedure('{{MeteredSenderAuthoritySignature}}'))
              AND p.oid IS DISTINCT FROM (SELECT to_regprocedure('orchestration.notify_engineering_revocation()'))
        ), sender_function AS (
            SELECT p.* FROM pg_proc p WHERE p.oid IN (to_regprocedure('{{SenderAuthoritySignature}}'),
                to_regprocedure('{{MeteredSenderAuthoritySignature}}'))
        ), sender_grants AS (
            SELECT a.* FROM sender_function p CROSS JOIN LATERAL aclexplode(p.proacl) a
            WHERE a.grantee<>p.proowner
        ), metadata AS (
            SELECT n.oid AS namespace_oid, h.oid AS table_oid
            FROM pg_namespace n JOIN pg_class h ON h.relnamespace = n.oid
            WHERE n.nspname = 'metadata' AND n.nspowner = (SELECT owner_oid FROM identities)
              AND h.relname = 'schema_migrations' AND h.relowner = n.nspowner AND h.relkind = 'r'
              AND obj_description(n.oid, 'pg_namespace') = '{{MigrationHistorySql.PortableMarker}}'
              AND obj_description(h.oid, 'pg_class') = '{{MigrationHistorySql.PortableTableMarker}}'
              AND NOT EXISTS (
                  SELECT FROM aclexplode(COALESCE(n.nspacl, acldefault('n', n.nspowner))) a
                  WHERE a.grantee <> n.nspowner
              )
              AND NOT EXISTS (
                  SELECT FROM aclexplode(COALESCE(h.relacl, acldefault('r', h.relowner))) a
                  WHERE a.grantee <> h.relowner
              )
              AND NOT EXISTS (SELECT FROM pg_attribute WHERE attrelid = h.oid AND attacl IS NOT NULL)
              AND NOT EXISTS (SELECT FROM pg_class WHERE relnamespace = n.oid AND oid <> h.oid
                  AND oid NOT IN (SELECT indexrelid FROM pg_index WHERE indrelid = h.oid AND indisprimary))
              AND NOT EXISTS (SELECT FROM pg_proc WHERE pronamespace = n.oid)
        )
        SELECT EXISTS (
                   SELECT FROM pg_namespace n WHERE n.nspname = 'public'
                     AND n.nspowner = 'pg_database_owner'::regrole
                     AND NOT EXISTS (
                         SELECT FROM aclexplode(COALESCE(n.nspacl, acldefault('n', n.nspowner))) a
                         WHERE a.grantee <> n.nspowner
                     )
                     AND NOT EXISTS (SELECT FROM pg_depend WHERE refclassid = 'pg_namespace'::regclass AND refobjid = n.oid)
               )
           AND NOT EXISTS (
               SELECT FROM pg_namespace
               WHERE nspname NOT IN ('public', 'pg_catalog', 'pg_toast', 'information_schema', 'metadata')
                 AND oid NOT IN (SELECT oid FROM app)
                 AND nspname !~ '^pg_(toast_)?temp_[0-9]+$'
           )
           AND NOT EXISTS (SELECT FROM pg_extension WHERE extname <> 'plpgsql')
           AND NOT EXISTS (SELECT FROM pg_event_trigger)
           AND NOT EXISTS (SELECT FROM pg_foreign_server)
           AND NOT EXISTS (SELECT FROM pg_publication)
           AND NOT EXISTS (
               SELECT subdbid FROM pg_subscription
               WHERE subdbid = (SELECT oid FROM pg_database WHERE datname = current_database())
           )
           AND NOT EXISTS (SELECT FROM pg_largeobject_metadata)
           AND (SELECT count(*) FROM pg_namespace WHERE nspname = 'metadata') = CASE WHEN $3 THEN 1 ELSE 0 END
           AND EXISTS (SELECT FROM metadata) = $3
           AND (SELECT count(*) FROM app) = CASE WHEN $4 THEN 3 ELSE 0 END
           AND NOT EXISTS (
               SELECT FROM app n
               WHERE n.nspowner <> i.owner_oid OR NOT has_schema_privilege(i.runtime_oid, n.oid, 'USAGE')
                  OR EXISTS (
                     SELECT FROM aclexplode(COALESCE(n.nspacl, acldefault('n', n.nspowner))) a
                     WHERE a.grantee <> i.owner_oid
                       AND ((a.grantee <> i.runtime_oid AND
                             (n.nspname <> 'orchestration' OR a.grantee NOT IN (SELECT grantee FROM sender_grants)))
                            OR a.grantor <> i.owner_oid OR a.privilege_type <> 'USAGE' OR a.is_grantable)
                  )
           )
           AND NOT EXISTS (
               SELECT FROM pg_default_acl d
               WHERE NOT $4 OR d.defaclrole <> i.owner_oid OR d.defaclnamespace <> 0
                  OR d.defaclobjtype NOT IN ('f', 'T')
                  OR EXISTS (SELECT FROM aclexplode(d.defaclacl) a WHERE a.grantee <> i.owner_oid)
           )
           AND (SELECT count(*) FROM pg_default_acl) = CASE WHEN $4 THEN 2 ELSE 0 END
           AND (NOT retention.enabled OR v05.stage_indexes)
           AND NOT EXISTS (
               SELECT FROM pg_policy p JOIN tables t ON t.oid=p.polrelid
               WHERE NOT retention.enabled OR t.oid<>to_regclass('observability.operational_events')
                  OR NOT p.polpermissive OR p.polroles<>ARRAY[i.runtime_oid]
                  OR NOT CASE p.polname
                      WHEN 'operational_read' THEN p.polcmd='r' AND pg_get_expr(p.polqual,p.polrelid) IS NOT DISTINCT FROM 'true' AND p.polwithcheck IS NULL
                      WHEN 'operational_append' THEN p.polcmd='a' AND p.polqual IS NULL AND pg_get_expr(p.polwithcheck,p.polrelid) IS NOT DISTINCT FROM 'true'
                      WHEN 'operational_expire' THEN p.polcmd='d' AND pg_get_expr(p.polqual,p.polrelid) IS NOT DISTINCT FROM '(kind <> ''security-decision''::text)' AND p.polwithcheck IS NULL
                      ELSE false END)
           AND (SELECT count(*) FROM pg_policy WHERE polrelid=to_regclass('observability.operational_events')) =
               CASE WHEN retention.enabled THEN 3 ELSE 0 END
           AND (NOT v05.stage_indexes OR v05.security_decisions)
           AND (NOT v05.security_decisions OR $15)
           AND (NOT $15 OR $14) AND (NOT $14 OR $13) AND (NOT $13 OR $12)
           AND (NOT $12 OR $11) AND (NOT $11 OR $10) AND (NOT $10 OR $9)
           AND (NOT $9 OR $8) AND (NOT $8 OR $7) AND (NOT $7 OR $6)
           AND (NOT $6 OR $5) AND (NOT $5 OR $4) AND (NOT $4 OR $3)
           AND (NOT $14 OR EXISTS (
               SELECT FROM pg_constraint c WHERE c.conrelid=to_regclass('observability.operational_events')
                 AND c.conname='operational_events_kind_check' AND c.contype='c' AND c.convalidated
                 AND pg_get_constraintdef(c.oid,true) = (
                     'CHECK (kind = ANY (ARRAY[''job''::text, ''clarification''::text, ''dispatch-input''::text, ''reservation''::text, ''settlement''::text, ''membership''::text, ''member-credit''::text, ''verification''::text, ''control-profile''::text, ''source-authority''::text, ''draft-approval''::text, ''draft-publication''::text, ''capacity''::text'
                     || CASE WHEN v05.security_decisions THEN ', ''security-decision''::text' ELSE '' END || ']))')))
           AND CASE WHEN v05.security_decisions THEN EXISTS (
               SELECT FROM pg_constraint c WHERE c.conrelid=to_regclass('observability.operational_events')
                 AND c.conname='operational_security_decision' AND c.contype='c' AND c.convalidated
                 AND pg_get_constraintdef(c.oid,true) IN ('CHECK (kind <> ''security-decision''::text OR state IS NOT NULL AND state >= 1 AND state <= 12 AND source_id IS NULL AND source_version IS NULL AND (reason IS NULL OR reason >= 0 AND reason <= 16))', 'CHECK (kind <> ''security-decision''::text OR state IS NOT NULL AND (state = ANY (ARRAY[1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13])) AND source_id IS NULL AND source_version IS NULL AND (reason IS NULL OR reason >= 0 AND reason <= ' || CASE WHEN projects.build_run_table IS NOT NULL THEN '17' ELSE '16' END || '))'))
               ELSE NOT EXISTS (SELECT FROM pg_constraint WHERE conrelid=to_regclass('observability.operational_events')
                 AND conname='operational_security_decision') END
           AND NOT EXISTS (
               SELECT FROM (VALUES
                   ('orchestration.work_sources_task_identity', 'CREATE INDEX work_sources_task_identity ON orchestration.work_sources USING gin (((payload -> ''Tasks''::text)) jsonb_path_ops)'),
                   ('accounting.member_credit_workspace_principal', 'CREATE INDEX member_credit_workspace_principal ON accounting.member_credit_events USING btree (((payload ->> ''Workspace''::text)), ((payload ->> ''Member''::text)), (((payload -> ''Command''::text) ->> ''Change''::text)))'),
                   ('accounting.resource_reservations_by_account', 'CREATE INDEX resource_reservations_by_account ON accounting.resource_reservations USING btree (account_id, job_id)'),
                   ('orchestration.scheduled_jobs_expiring_lease', 'CREATE INDEX scheduled_jobs_expiring_lease ON orchestration.scheduled_jobs USING btree (lease_expires_at) WHERE (state = ANY (ARRAY[2, 3]))')
               ) expected(name, definition)
               LEFT JOIN pg_class ix ON ix.oid=to_regclass(expected.name)
               LEFT JOIN pg_index idx ON idx.indexrelid=ix.oid
               WHERE CASE WHEN v05.security_decisions THEN idx.indexrelid IS NULL
                    OR ix.relowner <> i.owner_oid OR NOT idx.indisvalid OR NOT idx.indislive OR NOT idx.indisready
                    OR pg_get_indexdef(idx.indexrelid) <> expected.definition
                    ELSE ix.oid IS NOT NULL END)
           AND CASE WHEN v05.stage_indexes THEN EXISTS (
               SELECT FROM pg_index idx
               JOIN pg_class ix ON ix.oid=idx.indexrelid
               JOIN pg_am am ON am.oid=ix.relam
               JOIN pg_attribute a ON a.attrelid=idx.indrelid AND a.attnum=idx.indkey[0]
               JOIN pg_opclass op ON op.oid=idx.indclass[0]
               WHERE idx.indexrelid=to_regclass('orchestration.scheduled_jobs_work_reference')
                 AND idx.indrelid=to_regclass('orchestration.scheduled_jobs') AND a.attname='work_reference'
                 AND am.amname='btree' AND ix.relowner=i.owner_oid AND op.opcname='text_ops'
                 AND op.opcnamespace='pg_catalog'::regnamespace AND idx.indcollation[0]='pg_catalog."C"'::regcollation
                 AND idx.indisvalid AND idx.indisready AND idx.indislive AND NOT idx.indisunique
                 AND idx.indnkeyatts=1 AND idx.indnatts=1 AND idx.indoption[0]=0
                 AND idx.indexprs IS NULL AND idx.indpred IS NULL)
               AND EXISTS (
                   SELECT FROM pg_index idx JOIN pg_class ix ON ix.oid=idx.indexrelid
                   JOIN pg_am am ON am.oid=ix.relam JOIN pg_opclass op ON op.oid=idx.indclass[0]
                   WHERE idx.indexrelid=to_regclass('orchestration.clarification_fallback_from')
                     AND idx.indrelid=to_regclass('orchestration.clarification_events')
                     AND am.amname='btree' AND ix.relowner=i.owner_oid AND op.opcname='text_ops'
                     AND op.opcnamespace='pg_catalog'::regnamespace AND idx.indisvalid AND idx.indisready
                     AND idx.indislive AND NOT idx.indisunique AND idx.indoption[0]=0
                     AND idx.indnkeyatts=1 AND idx.indnatts=1 AND idx.indkey[0]=0
                     AND pg_get_expr(idx.indexprs,idx.indrelid)='(payload #>> ''{Inputs,FallbackFrom}''::text[])'
                     AND pg_get_expr(idx.indpred,idx.indrelid)='((payload #>> ''{Inputs,FallbackFrom}''::text[]) IS NOT NULL)')
               ELSE to_regclass('orchestration.scheduled_jobs_work_reference') IS NULL
                    AND to_regclass('orchestration.clarification_fallback_from') IS NULL END
           AND (NOT journal.enabled OR retention.enabled)
           AND CASE WHEN COALESCE($21::boolean, attribution.installed) THEN custody.enabled AND attribution.installed
               ELSE NOT EXISTS (SELECT FROM pg_attribute a WHERE a.attname='governance' AND NOT a.attisdropped
                   AND a.attrelid IN (to_regclass('observability.governance_archive'),
                                     to_regclass('observability.operational_events'))) END
           AND CASE WHEN custody.enabled THEN journal.enabled AND EXISTS (
               SELECT FROM pg_class a
               JOIN pg_proc f ON f.oid=to_regprocedure('observability.archive_governance_event()')
               JOIN pg_trigger t ON t.tgfoid=f.oid
               JOIN pg_index ix ON ix.indrelid=a.oid AND ix.indisprimary
               WHERE a.oid=to_regclass('observability.governance_archive') AND a.relowner=i.owner_oid
                 AND a.relkind='r' AND a.relpersistence='p' AND NOT a.relrowsecurity
                 AND EXISTS (
                     SELECT FROM pg_constraint live JOIN pg_constraint archived ON archived.conrelid=a.oid
                     WHERE live.conrelid=to_regclass('observability.operational_events')
                       AND live.conname='operational_security_decision' AND archived.conname=live.conname
                       AND archived.contype='c' AND archived.convalidated
                       AND pg_get_constraintdef(archived.oid,true)=pg_get_constraintdef(live.oid,true))
                 AND NOT a.relispartition AND NOT a.relhasrules
                 AND ix.indisvalid AND ix.indisready AND ix.indkey::text='1 2'
                 AND NOT EXISTS (SELECT FROM aclexplode(COALESCE(a.relacl,acldefault('r',a.relowner))) p
                     WHERE p.grantee<>i.owner_oid)
                 AND NOT EXISTS (SELECT FROM pg_attribute c WHERE c.attrelid=a.oid AND c.attacl IS NOT NULL)
                 AND NOT EXISTS (SELECT FROM pg_trigger other WHERE other.tgrelid=a.oid)
                 AND (SELECT array_agg(ROW(c.attname,c.atttypid,c.atttypmod,c.attnotnull)::text ORDER BY c.attnum)
                     FROM pg_attribute c WHERE c.attrelid=a.oid AND c.attnum>0 AND NOT c.attisdropped)
                     = (SELECT array_agg(ROW(c.attname,c.atttypid,c.atttypmod,c.attnotnull)::text ORDER BY c.attnum)
                     FROM pg_attribute c WHERE c.attrelid=to_regclass('observability.operational_events')
                         AND c.attnum>0 AND NOT c.attisdropped)
                 AND f.proowner=i.owner_oid AND f.prosecdef AND f.prorettype='trigger'::regtype
                 AND f.prolang=(SELECT oid FROM pg_language WHERE lanname='plpgsql')
                 AND f.proconfig=ARRAY['search_path=pg_catalog, pg_temp']
                 AND encode(sha256(convert_to(f.prosrc,'UTF8')),'hex')='9b91619872047a59496ebd3160887e6fb5ea20aede18669ffbbbbb1f57960a79'
                 AND NOT EXISTS (SELECT FROM aclexplode(COALESCE(f.proacl,acldefault('f',f.proowner))) p
                     WHERE p.grantee<>i.owner_oid)
                 AND t.tgrelid=to_regclass('observability.operational_events') AND t.tgname='retain_governance_event'
                 AND NOT t.tgisinternal AND t.tgenabled='A' AND t.tgtype=5
                 AND t.tgnargs=0 AND t.tgqual IS NULL
           ) ELSE to_regclass('observability.governance_archive') IS NULL
                 AND to_regprocedure('observability.archive_governance_event()') IS NULL END
           AND NOT EXISTS (
               SELECT FROM (VALUES
                   ('observability.personal_governance_actor_seek', 'CREATE INDEX personal_governance_actor_seek ON observability.operational_events USING btree (workspace_id, task_id, run_id, ((governance ->> ''actor''::text)), (((governance ->> ''request''::text))::uuid)) WHERE ((governance IS NOT NULL) AND (task_id IS NOT NULL) AND (run_id IS NOT NULL))'),
                   ('observability.personal_governance_request_head', 'CREATE INDEX personal_governance_request_head ON observability.operational_events USING btree (workspace_id, task_id, run_id, (((governance ->> ''request''::text))::uuid), sequence DESC) WHERE ((governance IS NOT NULL) AND (task_id IS NOT NULL) AND (run_id IS NOT NULL))')
               ) expected(name,definition)
               LEFT JOIN pg_index px ON px.indexrelid=to_regclass(expected.name)
               LEFT JOIN pg_class ix ON ix.oid=px.indexrelid
               WHERE to_regclass(expected.name) IS NOT NULL AND (px.indexrelid IS NULL OR
                   px.indrelid IS DISTINCT FROM to_regclass('observability.operational_events') OR
                   ix.relowner<>i.owner_oid OR NOT(px.indisvalid AND px.indisready AND px.indislive) OR
                   pg_get_indexdef(px.indexrelid)<>expected.definition)
           )
           AND (to_regclass('orchestration.membership_directory_by_principal') IS NULL OR EXISTS (
               SELECT FROM pg_index dx JOIN pg_class ix ON ix.oid=dx.indexrelid
               WHERE dx.indexrelid=to_regclass('orchestration.membership_directory_by_principal')
                 AND dx.indrelid=to_regclass('orchestration.workspace_membership_events')
                 AND ix.relowner=i.owner_oid AND dx.indisvalid AND dx.indisready AND dx.indislive
                 AND pg_get_indexdef(dx.indexrelid)='CREATE INDEX membership_directory_by_principal ON orchestration.workspace_membership_events USING btree (principal_id, workspace_id, revision DESC)'
           ))
           AND (to_regclass('orchestration.subscription_input_ceiling_events') IS NULL OR (
               (SELECT count(*)=8 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                   ARRAY['deployment_id:uuid','revision:bigint','operation_id:uuid','actor_id:uuid','provider_ref:text',
                         'maximum_words:integer','maximum_serialized_bytes:integer','recorded_at:timestamp with time zone']
                FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.subscription_input_ceiling_events') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=6 AND bool_and(c.convalidated AND NOT c.condeferrable) AND
                    count(*) FILTER (WHERE pg_get_constraintdef(c.oid,true) = ANY(ARRAY[
                        'PRIMARY KEY (deployment_id, revision)','UNIQUE (deployment_id, operation_id)','CHECK (revision > 0)',
                        format('CHECK (maximum_words >= 1 AND maximum_words <= %s)', input_storage.maximum),
                        format('CHECK (maximum_serialized_bytes >= 1 AND maximum_serialized_bytes <= %s)', input_storage.maximum)]))=5
                    AND count(*) FILTER (WHERE c.conname='subscription_input_ceiling_events_provider_ref_check' AND c.contype='c')=1
                    FROM pg_constraint c
                    CROSS JOIN (SELECT CASE WHEN EXISTS (
                        SELECT FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
                        WHERE n.nspname='orchestration' AND p.proname='read_subscription_sender_dispatch'
                            AND encode(sha256(convert_to(p.prosrc,'UTF8')),'hex') IN ('{{SenderAuthorityStoredInputBody}}','{{SenderAuthorityCheckpointFlagBody}}','{{SenderAuthorityBuildLifecycleBody}}','{{SenderAuthorityRefusalReasonBody}}','{{SenderAuthorityExecutionWindowBody}}','{{SenderAuthorityRevisionRoundsBody}}')
                    ) THEN {{Confluxor.Core.PersonalBuildTechnicalBounds.StoredInputBytes}} ELSE 65536 END AS maximum) input_storage
                    WHERE c.conrelid=to_regclass('orchestration.subscription_input_ceiling_events'))
           ))
           AND (to_regclass('orchestration.workspace_provider_policy_events') IS NULL OR (
               (SELECT bool_and(a.attnotnull=(a.attnum<=9) AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                   ARRAY['workspace_id:uuid','revision:bigint','operation_id:uuid','actor_id:uuid','deployment_id:uuid',
                         'grant_revision:text','installation_revision:text','allowed_providers:text[]','recorded_at:timestamp with time zone'] ||
                   CASE WHEN to_regclass('orchestration.subscription_input_ceiling_events') IS NULL THEN ARRAY[]::text[]
                        ELSE ARRAY['subscription_input_limits:jsonb','inherits_provider_eligibility:boolean'] END
                FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.workspace_provider_policy_events') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=6 AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                   'PRIMARY KEY (workspace_id, revision)','UNIQUE (workspace_id, operation_id)','CHECK (revision > 0)',
                   'CHECK (grant_revision ~ ''^[a-f0-9]{64}$''::text)','CHECK (installation_revision ~ ''^[a-f0-9]{64}$''::text)',
                   'CHECK (cardinality(allowed_providers) <= 64)']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.workspace_provider_policy_events'))
           ))
           AND (to_regclass('orchestration.workspace_provider_read_delegations') IS NULL OR (
               (SELECT count(*)=12 AND bool_and(a.attnotnull=(a.attname<>'expires_at') AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                   ARRAY['deployment_id:uuid','workspace_id:uuid','principal_id:uuid','actor_id:uuid','revision:bigint','operation_id:uuid',
                        'activation_id:uuid','issuer_revision:bigint','recipient_revision:bigint','active:boolean',
                        'expires_at:timestamp with time zone','command_digest:text']
                FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.workspace_provider_read_delegations') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=7 AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                   'PRIMARY KEY (workspace_id, principal_id, revision)','UNIQUE (workspace_id, operation_id)',
                   'CHECK (revision > 0)','CHECK (issuer_revision > 0)','CHECK (recipient_revision > 0)',
                   'CHECK (active OR expires_at IS NULL)','CHECK (command_digest ~ ''^[a-f0-9]{64}$''::text)']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.workspace_provider_read_delegations'))
           ))
           AND (to_regclass('orchestration.workspace_routing_policy_limits') IS NULL OR (
               (SELECT count(*)=6 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                 AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                    ARRAY['workspace_id:uuid','revision:bigint','model_refs:text[]','maximum_fallbacks:integer','explicit_limit:boolean','funding_classes:text[]']
                FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.workspace_routing_policy_limits') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=5 AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                   'PRIMARY KEY (workspace_id, revision)',
                   'FOREIGN KEY (workspace_id, revision) REFERENCES orchestration.workspace_provider_policy_events(workspace_id, revision)',
                   'CHECK (cardinality(model_refs) <= 64)', 'CHECK (cardinality(funding_classes) <= 4)', 'CHECK (maximum_fallbacks = ANY (ARRAY[0, 1]))']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.workspace_routing_policy_limits'))
           ))
           AND (to_regclass('orchestration.workspace_governance_delegations') IS NULL OR (
               (SELECT count(*)=15 AND bool_and(a.attnotnull=(a.attname<>'expires_at') AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                 AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                    ARRAY['deployment_id:uuid','workspace_id:uuid','principal_id:uuid','rule_id:uuid','policy_version:integer','policy_digest:text',
                          'actor_id:uuid','revision:bigint','operation_id:uuid','activation_id:uuid','issuer_revision:bigint',
                          'recipient_revision:bigint','active:boolean','expires_at:timestamp with time zone','command_digest:text']
                FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.workspace_governance_delegations') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=9 AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                   'PRIMARY KEY (workspace_id, principal_id, rule_id, revision)','UNIQUE (workspace_id, operation_id)',
                   'CHECK (policy_version >= 1 AND policy_version <= 1024)','CHECK (policy_digest ~ ''^[a-f0-9]{64}$''::text)',
                   'CHECK (revision > 0)','CHECK (issuer_revision > 0)','CHECK (recipient_revision > 0)',
                   'CHECK (active = (expires_at IS NOT NULL))','CHECK (command_digest ~ ''^[a-f0-9]{64}$''::text)']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.workspace_governance_delegations'))
           ))
           AND (to_regclass('orchestration.team_workspace_creation') IS NULL OR (
               (SELECT count(*)=5 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                   ARRAY['deployment_id:uuid','actor_id:uuid','operation_id:uuid','workspace_id:uuid','command_digest:text']
                FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.team_workspace_creation') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=3 AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                   'PRIMARY KEY (deployment_id, actor_id, operation_id)','UNIQUE (workspace_id)',
                   'CHECK (command_digest ~ ''^[a-f0-9]{64}$''::text)']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.team_workspace_creation'))
           ))
           AND (projects.project_table IS NULL) = (projects.member_table IS NULL)
           AND (projects.project_table IS NULL OR (
               $8 AND attribution.installed
               AND (SELECT count(*)=8 AND bool_and(a.attnotnull AND a.attidentity=''
                       AND a.atthasdef=(a.attname='legacy_project_id') AND a.atttypmod=-1
                       AND (a.atttypid<>'text'::regtype OR a.attcollation='pg_catalog."C"'::regcollation)
                       AND CASE WHEN a.attname='legacy_project_id' THEN a.attgenerated='s' ELSE a.attgenerated='' END)
                    AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                      ARRAY['workspace_id:uuid','project_id:uuid','owner_id:uuid','owner_revision:bigint','operation_id:uuid',
                            'display_name:text','visibility:smallint','legacy_project_id:text']
                    FROM pg_attribute a WHERE a.attrelid=projects.project_table AND a.attnum>0 AND NOT a.attisdropped)
               AND EXISTS (SELECT FROM pg_attrdef d JOIN pg_attribute a ON a.attrelid=d.adrelid AND a.attnum=d.adnum
                    WHERE a.attrelid=projects.project_table AND a.attname='legacy_project_id'
                      AND pg_get_expr(d.adbin,d.adrelid)='(project_id)::text')
               AND (SELECT count(*)=9 AND count(DISTINCT pg_get_constraintdef(c.oid,true))=9
                    AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                      'PRIMARY KEY (workspace_id, project_id)','UNIQUE (workspace_id, owner_id, operation_id)',
                      'UNIQUE (legacy_project_id)', 'CHECK (project_id <> ''00000000-0000-0000-0000-000000000000''::uuid)',
                      'CHECK (operation_id <> ''00000000-0000-0000-0000-000000000000''::uuid)',
                      'CHECK (length(display_name) >= 1 AND length(display_name) <= 120 AND btrim(display_name) = display_name)',
                      'CHECK (visibility = ANY (ARRAY[0, 1]))',
                      'FOREIGN KEY (legacy_project_id) REFERENCES orchestration.projects(project_id) ON DELETE RESTRICT',
                      'FOREIGN KEY (workspace_id, owner_id, owner_revision) REFERENCES orchestration.workspace_membership_events(workspace_id, principal_id, revision) ON DELETE RESTRICT']))
                    FROM pg_constraint c WHERE c.conrelid=projects.project_table)
               AND (SELECT bool_and(a.attnotnull=(a.attname NOT IN ('actor_id','operation_id')) AND NOT a.atthasdef
                      AND a.attidentity='' AND a.attgenerated='' AND a.atttypmod=-1)
                    AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                      ARRAY['workspace_id:uuid','project_id:uuid','principal_id:uuid','revision:bigint',
                            'workspace_revision:bigint','active:boolean'] ||
                      CASE WHEN projects.profile_table IS NULL THEN ARRAY[]::text[] ELSE ARRAY['actor_id:uuid','operation_id:uuid'] END
                    FROM pg_attribute a WHERE a.attrelid=projects.member_table AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=CASE WHEN projects.profile_table IS NULL THEN 4 ELSE 6 END
                    AND count(DISTINCT pg_get_constraintdef(c.oid,true))=count(*)
                    AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                      'PRIMARY KEY (workspace_id, project_id, principal_id, revision)','CHECK (revision > 0)',
                      'FOREIGN KEY (workspace_id, project_id) REFERENCES orchestration.engineering_projects(workspace_id, project_id) ON DELETE RESTRICT',
                      'FOREIGN KEY (workspace_id, principal_id, workspace_revision) REFERENCES orchestration.workspace_membership_events(workspace_id, principal_id, revision) ON DELETE RESTRICT'] ||
                      CASE WHEN projects.profile_table IS NULL THEN ARRAY[]::text[] ELSE ARRAY[
                        'CHECK ((actor_id IS NULL) = (operation_id IS NULL))',
                        'UNIQUE (workspace_id, project_id, actor_id, operation_id)'] END))
                    FROM pg_constraint c WHERE c.conrelid=projects.member_table)
               AND NOT EXISTS (SELECT FROM pg_class c WHERE c.oid IN (projects.project_table,projects.member_table,projects.profile_table)
                    AND (c.relhasrules OR c.relhassubclass))
               AND NOT EXISTS (SELECT FROM pg_inherits WHERE inhrelid IN (projects.project_table,projects.member_table,projects.profile_table))
               AND (SELECT count(*)=CASE WHEN projects.profile_table IS NULL THEN 4 ELSE 7 END
                      AND bool_and(idx.indisvalid AND idx.indisready AND idx.indislive
                      AND idx.indisunique AND idx.indexprs IS NULL AND idx.indpred IS NULL)
                    FROM pg_index idx WHERE idx.indrelid IN (projects.project_table,projects.member_table,projects.profile_table))
           ))
           AND (projects.profile_table IS NULL OR (
               projects.member_table IS NOT NULL
               AND (SELECT bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='' AND a.atttypmod=-1
                       AND (a.atttypid<>'text'::regtype OR a.attcollation='pg_catalog."C"'::regcollation))
                    AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                      ARRAY['workspace_id:uuid','project_id:uuid','profile_id:uuid','revision:bigint','actor_id:uuid',
                            'operation_id:uuid','display_name:text','policy_id:uuid','policy_digest:text']
                    FROM pg_attribute a WHERE a.attrelid=projects.profile_table AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=6 AND count(DISTINCT pg_get_constraintdef(c.oid,true))=6
                    AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                      'PRIMARY KEY (workspace_id, project_id, profile_id, revision)',
                      'UNIQUE (workspace_id, project_id, actor_id, operation_id)',
                      'FOREIGN KEY (workspace_id, project_id) REFERENCES orchestration.engineering_projects(workspace_id, project_id) ON DELETE RESTRICT',
                      'CHECK (revision > 0)', 'CHECK (policy_digest ~ ''^[a-f0-9]{64}$''::text)',
                      'CHECK (length(display_name) >= 1 AND length(display_name) <= 120 AND btrim(display_name) = display_name)']))
                    FROM pg_constraint c WHERE c.conrelid=projects.profile_table)
           ))
           AND (projects.intent_table IS NULL OR (
               projects.profile_table IS NOT NULL
               AND (SELECT bool_and(a.attnotnull=(a.attname NOT IN ('prompt','supersedes_run','task_content_revision')) AND NOT a.atthasdef AND a.attidentity=''
                       AND a.attgenerated='' AND a.atttypmod=-1
                       AND (a.atttypid<>'text'::regtype OR a.attcollation='pg_catalog."C"'::regcollation))
                    AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                        ARRAY['workspace_id:uuid','principal_id:uuid','operation_id:uuid','project_id:uuid','profile_id:uuid',
                              'profile_revision:bigint','task_id:uuid','task_revision:text','run_id:uuid','mode:smallint',
                              'repository_id:uuid','source_kind:text','source_policy:text','execution_policy:text',
                              'request_digest:text','prompt:text','created_at:timestamp with time zone'] ||
                        CASE WHEN to_regclass('orchestration.engineering_task_heads') IS NULL THEN ARRAY[]::text[]
                             ELSE ARRAY['supersedes_run:uuid'] END ||
                        CASE WHEN projects.build_run_table IS NULL THEN ARRAY[]::text[] ELSE ARRAY['task_content_revision:text'] END
                    FROM pg_attribute a WHERE a.attrelid=projects.intent_table AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=10+(to_regclass('orchestration.engineering_task_heads') IS NOT NULL)::integer
                    +(projects.build_run_table IS NOT NULL)::integer
                    AND count(DISTINCT pg_get_constraintdef(c.oid,true))=count(*)
                    AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                      'PRIMARY KEY (workspace_id, principal_id, operation_id)', 'UNIQUE (run_id)',
                      'FOREIGN KEY (workspace_id, project_id, profile_id, profile_revision) REFERENCES orchestration.engineering_code_profiles(workspace_id, project_id, profile_id, revision) ON DELETE RESTRICT',
                      'CHECK (length(task_revision) >= 1 AND length(task_revision) <= 256)',
                      'CHECK (mode >= 0 AND mode <= 2)',
                      'CHECK (source_kind = ANY (ARRAY[''local-directory''::text, ''local-git''::text, ''remote-git''::text]))',
                      'CHECK (source_policy ~ ''^[a-f0-9]{64}$''::text)', 'CHECK (execution_policy ~ ''^[a-f0-9]{64}$''::text)',
                      'CHECK (request_digest ~ ''^[a-f0-9]{64}$''::text)',
                      'CHECK (octet_length(prompt) >= 1 AND octet_length(prompt) <= 8192)'] ||
                      CASE WHEN to_regclass('orchestration.engineering_task_heads') IS NULL THEN ARRAY[]::text[]
                           ELSE ARRAY['FOREIGN KEY (supersedes_run) REFERENCES orchestration.engineering_run_intents(run_id) ON DELETE RESTRICT'] END ||
                      CASE WHEN projects.build_run_table IS NULL THEN ARRAY[]::text[]
                           ELSE ARRAY['CHECK (task_content_revision ~ ''^[a-f0-9]{64}$''::text)'] END))
                    FROM pg_constraint c WHERE c.conrelid=projects.intent_table)
               AND NOT EXISTS (SELECT FROM pg_class c WHERE c.oid=projects.intent_table AND (c.relhasrules OR c.relhassubclass))
               AND NOT EXISTS (SELECT FROM pg_inherits WHERE inhrelid=projects.intent_table)
               AND (SELECT count(*)=2 AND bool_and(idx.indisvalid AND idx.indisready AND idx.indislive
                      AND idx.indisunique AND idx.indexprs IS NULL AND idx.indpred IS NULL)
                    FROM pg_index idx WHERE idx.indrelid=projects.intent_table)
           ))
           AND (projects.baseline_table IS NULL OR (
               projects.intent_table IS NOT NULL
               AND (SELECT bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity=''
                       AND a.attgenerated='' AND a.atttypmod=-1
                       AND (a.atttypid<>'text'::regtype OR a.attcollation='pg_catalog."C"'::regcollation))
                    AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                        ARRAY['workspace_id:uuid','run_id:uuid','repository_id:uuid','source_policy:text','artifact_digest:text']
                    FROM pg_attribute a WHERE a.attrelid=projects.baseline_table AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=4 AND count(DISTINCT pg_get_constraintdef(c.oid,true))=4
                    AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                      'PRIMARY KEY (run_id)',
                      'FOREIGN KEY (run_id) REFERENCES orchestration.engineering_run_intents(run_id) ON DELETE RESTRICT',
                      'CHECK (source_policy ~ ''^[a-f0-9]{64}$''::text)',
                      'CHECK (artifact_digest ~ ''^[a-f0-9]{64}$''::text)']))
                    FROM pg_constraint c WHERE c.conrelid=projects.baseline_table)
               AND NOT EXISTS (SELECT FROM pg_class c WHERE c.oid=projects.baseline_table AND (c.relhasrules OR c.relhassubclass))
               AND NOT EXISTS (SELECT FROM pg_inherits WHERE inhrelid=projects.baseline_table)
               AND (SELECT count(*)=1 AND bool_and(idx.indisvalid AND idx.indisready AND idx.indislive
                      AND idx.indisunique AND idx.indexprs IS NULL AND idx.indpred IS NULL)
                    FROM pg_index idx WHERE idx.indrelid=projects.baseline_table)
           ))
           AND (to_regclass('orchestration.workspace_name_events') IS NULL OR (
               (SELECT count(*)=7 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                   ARRAY['workspace_id:uuid','revision:bigint','deployment_id:uuid','actor_id:uuid','operation_id:uuid','policy_digest:text','display_name:text']
                FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.workspace_name_events') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=5 AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                   'PRIMARY KEY (workspace_id, revision)','UNIQUE (workspace_id, operation_id)','CHECK (revision > 0)',
                   'CHECK (policy_digest ~ ''^[a-f0-9]{64}$''::text)',
                   'CHECK (length(display_name) >= 1 AND length(display_name) <= 128 AND btrim(display_name) = display_name)']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.workspace_name_events'))
           ))
           AND (to_regclass('accounting.funding_allocation_events') IS NULL OR (
               SELECT count(*)=5 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                  AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum)=
                    ARRAY['pool_id:uuid','version:bigint','operation_id:uuid','deployment_id:uuid','receipt:jsonb']
               FROM pg_attribute a WHERE a.attrelid=to_regclass('accounting.funding_allocation_events') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=5 AND bool_and(c.convalidated AND NOT c.condeferrable
                 AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY['CHECK (version > 0)', 'CHECK (jsonb_typeof(receipt) = ''object''::text)',
                   'PRIMARY KEY (pool_id, version)', 'UNIQUE (operation_id)',
                   'FOREIGN KEY (pool_id) REFERENCES accounting.capacity_accounts(account_id) ON DELETE RESTRICT']))
                 FROM pg_constraint c WHERE c.conrelid=to_regclass('accounting.funding_allocation_events')))
           AND (to_regclass('accounting.funding_allocation_positions') IS NULL OR (
               SELECT count(*)=5 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                  AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum)=
                    ARRAY['account_id:uuid','pool_id:uuid','version:bigint','workspace_id:uuid','ceiling:numeric']
               FROM pg_attribute a WHERE a.attrelid=to_regclass('accounting.funding_allocation_positions') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=6 AND bool_and(c.convalidated AND NOT c.condeferrable
                 AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY['CHECK (version > 0)',
                   'CHECK (ceiling >= 0::numeric AND ceiling < ''Infinity''::numeric AND scale(ceiling) <= 6)',
                   'PRIMARY KEY (account_id, version)', 'UNIQUE (pool_id, version, workspace_id)',
                   'FOREIGN KEY (account_id) REFERENCES accounting.capacity_accounts(account_id) ON DELETE RESTRICT',
                   'FOREIGN KEY (pool_id, version) REFERENCES accounting.funding_allocation_events(pool_id, version) ON DELETE RESTRICT']))
                 FROM pg_constraint c WHERE c.conrelid=to_regclass('accounting.funding_allocation_positions'))
               AND EXISTS (SELECT FROM pg_index i WHERE i.indrelid=to_regclass('accounting.funding_allocation_positions')
                 AND i.indexrelid=to_regclass('accounting.funding_allocation_positions_pool') AND i.indisvalid AND i.indisready
                 AND i.indislive AND NOT i.indisunique AND i.indpred IS NULL AND i.indnkeyatts=3 AND i.indkey::text='2 1 3'
                 AND i.indoption::text='0 0 3'))
           AND (to_regclass('accounting.funding_wake_progress') IS NULL OR (
               (SELECT count(*)=5 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                   ARRAY['sequence:bigint','kind:smallint','request_sequence:bigint','operation_id:uuid','after_id:uuid']
                FROM pg_attribute a WHERE a.attrelid=to_regclass('accounting.funding_wake_progress') AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=6 AND bool_and(c.convalidated AND NOT c.condeferrable AND pg_get_constraintdef(c.oid,true)=ANY(ARRAY[
                   'PRIMARY KEY (sequence)','CHECK (sequence > 0)','CHECK (kind >= 0 AND kind <= 2)',
                   'CHECK (request_sequence > 0 AND request_sequence <= sequence)','CHECK ((kind = 0) = (sequence = request_sequence))',
                   'FOREIGN KEY (operation_id) REFERENCES accounting.global_funding_ceilings(operation_id)']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('accounting.funding_wake_progress'))
               AND NOT EXISTS (
                   SELECT FROM (VALUES ('accounting.funding_wake_requests','accounting.funding_wake_progress','1','0','(kind = 0)'),
                     ('accounting.funding_wake_cursor','accounting.funding_wake_progress','1','3','(kind = ANY (ARRAY[1, 2]))'),
                     ('orchestration.funding_waiters_by_id','orchestration.scheduled_jobs','7 1','0 0','((state = 1) AND (reason = 4))'))
                       requirement(idx,rel,keys,opts,pred)
                   WHERE NOT EXISTS (SELECT FROM pg_index item WHERE item.indexrelid=to_regclass(requirement.idx)
                     AND item.indrelid=to_regclass(requirement.rel) AND item.indkey::text=requirement.keys AND item.indoption::text=requirement.opts
                     AND item.indisvalid AND item.indisready AND item.indislive AND NOT item.indisunique
                     AND pg_get_expr(item.indpred,item.indrelid)=requirement.pred))
           ))
           AND (to_regclass('accounting.global_funding_ceilings') IS NULL OR (
               (SELECT array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum)
                FROM pg_attribute a WHERE a.attrelid=to_regclass('accounting.global_funding_ceilings') AND a.attnum>0 AND NOT a.attisdropped
                    AND a.attnotnull AND a.attgenerated='' AND a.attidentity='' AND NOT a.atthasdef)
               = ARRAY['account_id:uuid','version:bigint','deployment_id:uuid','actor_id:uuid','operation_id:uuid','ceiling:numeric']
               AND (SELECT count(*) FROM pg_attribute a WHERE a.attrelid=to_regclass('accounting.global_funding_ceilings') AND a.attnum>0 AND NOT a.attisdropped)=6
               AND NOT EXISTS (
                   SELECT definition FROM (VALUES ('PRIMARY KEY (account_id, version)'),('UNIQUE (operation_id)'),('CHECK (version > 0)'),
                       ('FOREIGN KEY (account_id) REFERENCES accounting.capacity_accounts(account_id)'),
                       ('CHECK (ceiling >= 0::numeric AND ceiling < ''Infinity''::numeric AND scale(ceiling) <= 6)')
                   ) required(definition)
                   EXCEPT SELECT pg_get_constraintdef(c.oid,true) FROM pg_constraint c
                       WHERE c.conrelid=to_regclass('accounting.global_funding_ceilings') AND c.convalidated AND NOT c.condeferrable)
           ))
           AND (to_regclass('orchestration.bootstrap_owner_fence') IS NULL OR (
               (SELECT array_agg(a.attname::text || ':' || a.atttypid::regtype::text || ':' || a.attnotnull::text ORDER BY a.attnum)
                FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.bootstrap_owner_fence') AND a.attnum>0
                    AND NOT a.attisdropped AND a.attgenerated='' AND a.attidentity='' AND NOT a.atthasdef)
               = ARRAY['revision:bigint:true','owner_id:uuid:true','receipt_id:uuid:true','previous_receipt:uuid:false',
                       'declaration_sha256:text:true','operator_sha256:text:true']
               AND (SELECT count(*) FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.bootstrap_owner_fence')
                    AND a.attnum>0 AND NOT a.attisdropped)=6
               AND NOT EXISTS (
                   SELECT definition FROM (VALUES ('PRIMARY KEY (revision)'),('UNIQUE (receipt_id)'),('CHECK (revision > 0)'),
                       ('CHECK ((revision = 1) = (previous_receipt IS NULL))'),
                       ('CHECK (declaration_sha256 ~ ''^[a-f0-9]{64}$''::text)'),
                       ('CHECK (operator_sha256 ~ ''^[a-f0-9]{64}$''::text)'),
                       ('FOREIGN KEY (previous_receipt) REFERENCES orchestration.bootstrap_owner_fence(receipt_id)')
                   ) required(definition)
                   EXCEPT SELECT pg_get_constraintdef(c.oid,true) FROM pg_constraint c
                       WHERE c.conrelid=to_regclass('orchestration.bootstrap_owner_fence') AND c.convalidated AND NOT c.condeferrable)
           ))
           AND (to_regclass('orchestration.personal_workspace') IS NULL OR (
               (SELECT array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum)
                FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.personal_workspace') AND a.attnum>0
                      AND NOT a.attisdropped AND a.attnotnull AND a.attgenerated='' AND a.attidentity='' AND NOT a.atthasdef)
               = ARRAY['singleton:boolean','workspace_id:uuid','owner_id:uuid','owner_membership_revision:bigint',
                       'operation_id:uuid','receipt_id:uuid','display_name:text']
               AND (SELECT count(*) FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.personal_workspace')
                       AND a.attnum>0 AND NOT a.attisdropped)=7
               AND NOT EXISTS (
                   SELECT definition FROM (VALUES ('PRIMARY KEY (singleton)'), ('CHECK (singleton)'),
                       ('UNIQUE (workspace_id)'), ('UNIQUE (operation_id)'), ('UNIQUE (receipt_id)'),
                       ('CHECK (owner_membership_revision = 1)'),
                       ('CHECK (operation_id <> ''00000000-0000-0000-0000-000000000000''::uuid)'),
                       ('CHECK (receipt_id <> ''00000000-0000-0000-0000-000000000000''::uuid)'),
                       ('CHECK (length(display_name) >= 1 AND length(display_name) <= 128 AND btrim(display_name) = display_name)'),
                       ('FOREIGN KEY (workspace_id, owner_id, owner_membership_revision) REFERENCES orchestration.workspace_membership_events(workspace_id, principal_id, revision) ON DELETE RESTRICT')
                   ) required(definition)
                   EXCEPT SELECT pg_get_constraintdef(c.oid,true) FROM pg_constraint c
                       WHERE c.conrelid=to_regclass('orchestration.personal_workspace') AND c.convalidated AND NOT c.condeferrable)
           ))
           AND (to_regclass('orchestration.engineering_generation') IS NULL OR (
               SELECT count(*)=9 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                   AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                     ARRAY['deployment_id:uuid','version:bigint','operation_id:uuid','actor_id:uuid','action:smallint',
                       'source_version:bigint','inventory_revision:text','generation_id:uuid','generation_revision:text']
               FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.engineering_generation')
                   AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=7 AND bool_and(c.convalidated AND NOT c.condeferrable
                   AND pg_get_constraintdef(c.oid,true) = ANY(ARRAY[
                      'PRIMARY KEY (deployment_id, version)','UNIQUE (deployment_id, operation_id)','CHECK (version > 0)',
                      'CHECK (action >= 1 AND action <= 3)','CHECK (source_version >= 0 AND source_version < version)',
                      'CHECK (inventory_revision ~ ''^[a-f0-9]{64}$''::text)','CHECK (generation_revision ~ ''^[a-f0-9]{64}$''::text)']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.engineering_generation'))
               AND EXISTS (SELECT FROM pg_index idx
                   WHERE idx.indrelid=to_regclass('orchestration.engineering_generation')
                     AND idx.indexrelid=to_regclass('orchestration.engineering_generation_selected')
                     AND idx.indisvalid AND idx.indisready AND idx.indislive AND NOT idx.indisunique
                     AND idx.indnkeyatts=2 AND idx.indkey::text='1 2' AND idx.indoption::text='0 3'
                     AND pg_get_expr(idx.indpred,idx.indrelid)='(action = ANY (ARRAY[2, 3]))'))
           AND (to_regclass('orchestration.telemetry_profiles') IS NULL OR (
               SELECT count(*)=9 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                   AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                     ARRAY['deployment_id:uuid','version:bigint','operation_id:uuid','actor_id:uuid','action:smallint',
                       'source_version:bigint','inventory_revision:text','generation_id:uuid','generation_revision:text']
               FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.telemetry_profiles')
                   AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=7 AND bool_and(c.convalidated AND NOT c.condeferrable
                   AND pg_get_constraintdef(c.oid,true) = ANY(ARRAY[
                      'PRIMARY KEY (deployment_id, version)','UNIQUE (deployment_id, operation_id)','CHECK (version > 0)',
                      'CHECK (action >= 1 AND action <= 3)','CHECK (source_version >= 0 AND source_version < version)',
                      'CHECK (inventory_revision ~ ''^[a-f0-9]{64}$''::text)','CHECK (generation_revision ~ ''^[a-f0-9]{64}$''::text)']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.telemetry_profiles'))
               AND EXISTS (SELECT FROM pg_index idx
                   WHERE idx.indrelid=to_regclass('orchestration.telemetry_profiles')
                     AND idx.indexrelid=to_regclass('orchestration.telemetry_profiles_selected')
                     AND idx.indisvalid AND idx.indisready AND idx.indislive AND NOT idx.indisunique
                     AND idx.indnkeyatts=2 AND idx.indkey::text='1 2' AND idx.indoption::text='0 3'
                     AND pg_get_expr(idx.indpred,idx.indrelid)='(action = ANY (ARRAY[2, 3]))'))
           AND (to_regclass('orchestration.installation_stop_policy') IS NULL OR (
               SELECT count(*)=11 AND bool_and(a.attnotnull AND NOT a.atthasdef AND a.attidentity='' AND a.attgenerated='')
                   AND array_agg(a.attname::text || ':' || a.atttypid::regtype::text ORDER BY a.attnum) =
                     ARRAY['deployment_id:uuid','version:bigint','operation_id:uuid','actor_id:uuid','action:smallint',
                       'source_version:bigint','base_revision:text','admission_enabled:boolean','dispatch_enabled:boolean',
                       'publication_enabled:boolean','disabled_providers:text[]']
               FROM pg_attribute a WHERE a.attrelid=to_regclass('orchestration.installation_stop_policy')
                   AND a.attnum>0 AND NOT a.attisdropped)
               AND (SELECT count(*)=7 AND bool_and(c.convalidated AND NOT c.condeferrable
                   AND pg_get_constraintdef(c.oid,true) = ANY(ARRAY[
                      'PRIMARY KEY (deployment_id, version)','UNIQUE (deployment_id, operation_id)','CHECK (version > 0)',
                      'CHECK (action >= 1 AND action <= 3)','CHECK (source_version >= 0 AND source_version < version)',
                      'CHECK (base_revision ~ ''^[a-f0-9]{64}$''::text)','CHECK (cardinality(disabled_providers) <= 128)']))
                   FROM pg_constraint c WHERE c.conrelid=to_regclass('orchestration.installation_stop_policy'))
               AND EXISTS (SELECT FROM pg_index idx
                   WHERE idx.indrelid=to_regclass('orchestration.installation_stop_policy')
                     AND idx.indexrelid=to_regclass('orchestration.installation_stop_policy_selected')
                     AND idx.indisvalid AND idx.indisready AND idx.indislive AND NOT idx.indisunique
                     AND idx.indnkeyatts=2 AND idx.indkey::text='1 2' AND idx.indoption::text='0 3'
                     AND pg_get_expr(idx.indpred,idx.indrelid)='(action = ANY (ARRAY[2, 3]))'))
           AND (SELECT count(*) FROM tables) - CASE WHEN journal.enabled THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.installation_stop_policy') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.engineering_generation') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.telemetry_profiles') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('accounting.global_funding_ceilings') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('accounting.funding_allocation_events') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('accounting.funding_allocation_positions') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('accounting.funding_wake_progress') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.subscription_input_ceiling_events') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.workspace_provider_policy_events') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.workspace_name_events') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.team_workspace_creation') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN projects.project_table IS NOT NULL THEN 2 ELSE 0 END
               - CASE WHEN projects.profile_table IS NOT NULL THEN 1 ELSE 0 END
               - (to_regclass('orchestration.engineering_task_heads') IS NOT NULL)::integer
               - (to_regclass('orchestration.engineering_run_supersessions') IS NOT NULL)::integer
               - (to_regclass('orchestration.legacy_build_author_adoptions') IS NOT NULL)::integer
               - (to_regclass('orchestration.engineering_verification_failures') IS NOT NULL)::integer
               - (to_regclass('orchestration.engineering_candidate_checks') IS NOT NULL)::integer
               - CASE WHEN projects.build_run_table IS NOT NULL THEN 4 ELSE 0 END
               - CASE WHEN projects.intent_table IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN projects.baseline_table IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN projects.verification_table IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.workspace_provider_read_delegations') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.workspace_routing_policy_limits') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.workspace_governance_delegations') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.bootstrap_owner_fence') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN to_regclass('orchestration.personal_workspace') IS NOT NULL THEN 1 ELSE 0 END
               - CASE WHEN COALESCE($22::boolean, to_regclass('orchestration.draft_publication_continuations') IS NOT NULL) THEN 1 ELSE 0 END
               = CASE WHEN $15 THEN 27 WHEN $14 THEN 23 WHEN $13 THEN 20 WHEN $12 THEN 19 WHEN $11 THEN 18 WHEN $10 THEN 17 WHEN $9 THEN 16 WHEN $8 THEN 15 WHEN $7 THEN 14 WHEN $6 THEN 13 WHEN $5 THEN 8 ELSE 0 END
           AND ((SELECT count(*) FROM sender_function) =
                (to_regclass('orchestration.subscription_sender_authority') IS NOT NULL)::integer +
                (to_regclass('orchestration.metered_sender_authority') IS NOT NULL)::integer)
           AND NOT EXISTS (
               SELECT FROM sender_function p
               WHERE p.proowner <> i.owner_oid OR NOT p.prosecdef OR p.proretset IS NOT TRUE
                  OR p.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog, pg_temp']
                  OR CASE WHEN p.oid=to_regprocedure('{{MeteredSenderAuthoritySignature}}')
                        THEN encode(sha256(convert_to(p.prosrc,'UTF8')),'hex') <> '{{MeteredSenderAuthorityBody}}'
                        ELSE encode(sha256(convert_to(p.prosrc,'UTF8')),'hex') NOT IN
                            ('{{SenderAuthorityStandaloneBody}}','{{SenderAuthorityEngineeringBody}}','{{SenderAuthorityScalarBody}}','{{SenderAuthorityRecoveryBody}}','{{SenderAuthorityRecoveryContinuityBody}}','{{SenderAuthorityExecutionBudgetBody}}','{{SenderAuthorityStoredInputBody}}','{{SenderAuthorityCheckpointFlagBody}}','{{SenderAuthorityBuildLifecycleBody}}','{{SenderAuthorityRefusalReasonBody}}','{{SenderAuthorityExecutionWindowBody}}','{{SenderAuthorityRevisionRoundsBody}}')
                     END
                  OR p.proacl IS NULL
           )
           AND NOT EXISTS (
               SELECT FROM sender_grants a
               LEFT JOIN pg_roles r ON r.oid=a.grantee
               WHERE a.grantor <> i.owner_oid OR a.privilege_type <> 'EXECUTE' OR a.is_grantable
                  OR a.grantee=i.runtime_oid OR r.oid IS NULL OR NOT r.rolcanlogin
                  OR r.rolconnlimit NOT BETWEEN 1 AND 2 OR r.rolvaliduntil IS NOT NULL
                  OR r.rolsuper OR r.rolinherit OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls
                  OR NOT has_database_privilege(r.oid,current_database(),'CONNECT')
                  OR NOT has_schema_privilege(r.oid,'orchestration','USAGE')
                  OR EXISTS (SELECT FROM pg_auth_members m WHERE r.oid IN (m.roleid,m.member))
           )
           AND NOT EXISTS (
               SELECT FROM pg_class t WHERE t.oid IN (to_regclass('orchestration.subscription_sender_authority'),
                   to_regclass('orchestration.metered_sender_authority'))
               AND (t.relowner<>i.owner_oid OR t.relkind<>'r' OR t.relpersistence<>'p'
                    OR t.relrowsecurity OR t.relforcerowsecurity OR t.relispartition
                    OR EXISTS (SELECT FROM pg_trigger tg WHERE tg.tgrelid=t.oid)
                    OR EXISTS (SELECT FROM pg_attribute a WHERE a.attrelid=t.oid AND a.attacl IS NOT NULL)
                    OR EXISTS (SELECT FROM aclexplode(COALESCE(t.relacl,acldefault('r',t.relowner))) a
                               WHERE a.grantee<>t.relowner))
           )
           AND NOT EXISTS (SELECT FROM sender_grants GROUP BY grantee HAVING count(*) > 1)
           AND (SELECT count(*) FROM application_functions) = CASE WHEN $5 THEN 1 ELSE 0 END
           AND NOT EXISTS (
               SELECT FROM application_functions p
               WHERE p.nspname <> 'orchestration' OR p.proname <> 'guard_execution_transition'
                  OR p.pronargs <> 0 OR p.prorettype <> 'trigger'::regtype
                  OR p.proowner <> i.owner_oid OR p.prosecdef
                  OR EXISTS (
                     SELECT FROM aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) a
                     WHERE a.grantee <> i.owner_oid
                  )
           )
           AND NOT EXISTS (
               SELECT FROM tables t JOIN app n ON n.oid = t.relnamespace
               WHERE (n.nspname::text, t.relname::text) NOT IN (SELECT namespace, name FROM expected_tables)
                  OR t.relowner <> i.owner_oid OR t.relkind <> 'r' OR t.relpersistence <> 'p'
                  OR t.relrowsecurity <> (retention.enabled AND t.relname='operational_events') OR t.relforcerowsecurity OR t.relispartition
                  OR NOT has_table_privilege(i.runtime_oid, t.oid, 'SELECT')
                  OR (t.relname IN ('reporting_events','operational_events','incident_transitions') AND NOT has_table_privilege(i.runtime_oid, t.oid, 'DELETE'))
                  OR (t.relname NOT IN ('executions', 'scheduler_state', 'remote_build_verification')
                      AND (t.relname <> 'engineering_project_membership_events' OR projects.profile_table IS NOT NULL)
                      AND NOT has_table_privilege(i.runtime_oid, t.oid, 'INSERT'))
                  OR EXISTS (
                      SELECT FROM aclexplode(COALESCE(t.relacl, acldefault('r', t.relowner))) a
                      WHERE a.grantee <> i.owner_oid
                        AND (a.grantee <> i.runtime_oid OR a.grantor <> i.owner_oid OR a.is_grantable
                             OR (a.privilege_type <> 'SELECT' AND NOT (t.relname IN ('reporting_events','operational_events','incident_transitions') AND a.privilege_type = 'DELETE') AND (t.relname IN ('executions', 'scheduler_state', 'remote_build_verification') OR a.privilege_type <> 'INSERT' OR
                                 (t.relname = 'engineering_project_membership_events' AND projects.profile_table IS NULL))))
                  )
                  OR EXISTS (
                      SELECT FROM pg_attribute c CROSS JOIN LATERAL aclexplode(c.attacl) a
                      WHERE c.attrelid = t.oid
                        AND (a.grantee <> i.runtime_oid
                             OR a.grantor <> i.owner_oid OR a.is_grantable
                             OR (t.relname::text, c.attname::text, a.privilege_type) NOT IN (SELECT table_name, name, privilege FROM permitted_columns))
                  )
                  OR EXISTS (
                      SELECT FROM permitted_columns e WHERE e.table_name = t.relname::text
                        AND NOT EXISTS (
                            SELECT FROM pg_attribute a WHERE a.attrelid = t.oid AND a.attname::text = e.name
                              AND NOT a.attisdropped AND has_column_privilege(i.runtime_oid, t.oid, a.attnum, e.privilege)
                        )
                  )
           )
           AND (SELECT count(*) FROM pg_trigger t
                JOIN tables c ON c.oid = t.tgrelid WHERE NOT t.tgisinternal)
                = CASE WHEN $5 THEN 1 ELSE 0 END + CASE WHEN custody.enabled THEN 1 ELSE 0 END
                    + (projects.build_run_table IS NOT NULL)::integer
           AND NOT EXISTS (
               SELECT FROM pg_trigger t JOIN tables c ON c.oid = t.tgrelid WHERE NOT t.tgisinternal
               AND NOT (custody.enabled AND c.oid=to_regclass('observability.operational_events')
                   AND t.tgname='retain_governance_event')
               AND NOT (c.oid=to_regclass('orchestration.engineering_revocations')
                   AND t.tgname='notify_engineering_revocation' AND t.tgtype=5 AND t.tgenabled='O'
                   AND t.tgfoid=to_regprocedure('orchestration.notify_engineering_revocation()')
                   AND t.tgnargs=0 AND t.tgqual IS NULL)
               AND (c.relname <> 'executions' OR t.tgname <> 'guard_execution_transition' OR t.tgenabled <> 'O'
                    OR t.tgtype <> 19 OR t.tgfoid NOT IN (SELECT oid FROM application_functions))
           )
        FROM identities i
        CROSS JOIN projects
        CROSS JOIN (SELECT
            COALESCE($16::boolean, to_regclass('orchestration.work_sources_task_identity') IS NOT NULL) AS security_decisions,
            COALESCE($17::boolean, to_regclass('orchestration.scheduled_jobs_work_reference') IS NOT NULL) AS stage_indexes
        ) v05
        CROSS JOIN (SELECT COALESCE($18::boolean,
            EXISTS (SELECT FROM pg_policy WHERE polrelid=to_regclass('observability.operational_events'))
            OR EXISTS (SELECT FROM pg_class WHERE oid=to_regclass('observability.operational_events') AND relrowsecurity)) AS enabled
        ) retention
        CROSS JOIN (SELECT COALESCE($19::boolean,
            to_regclass('observability.guardrail_exception_events') IS NOT NULL) AS enabled) journal
        CROSS JOIN (SELECT COALESCE($20::boolean,
            to_regclass('observability.governance_archive') IS NOT NULL OR
            to_regprocedure('observability.archive_governance_event()') IS NOT NULL) AS enabled) custody
        CROSS JOIN (SELECT (SELECT count(*) FROM pg_constraint c JOIN pg_attribute a
            ON a.attrelid=c.conrelid AND c.conkey=ARRAY[a.attnum]
            WHERE a.attrelid IN (to_regclass('observability.governance_archive'),
                                to_regclass('observability.operational_events'))
              AND a.attname='governance' AND NOT a.attisdropped AND a.atttypid='jsonb'::regtype
              AND NOT a.attnotnull AND NOT a.atthasdef AND c.contype='c' AND c.convalidated
              AND pg_get_constraintdef(c.oid,true) =
                 'CHECK (governance IS NULL OR jsonb_typeof(governance) = ''object''::text AND octet_length(governance::text) <= 2048)')
            = 2 AS installed) attribution
        """;
}
