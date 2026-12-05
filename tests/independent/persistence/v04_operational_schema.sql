-- Run only on an explicitly disposable fixture as the least-privileged runtime role.
-- All synthetic rows are rolled back. Public application acceptance runs separately.
BEGIN;
DO $checks$
DECLARE
    scope uuid := '0c6ef956-561a-4aed-9535-5557e02ccc1c';
    destination uuid := 'f8515b29-e1a0-49ae-a298-c036ffc9cac6';
    allocated bigint;
BEGIN
    IF NOT has_table_privilege(current_user,'observability.operational_events','SELECT')
       OR NOT has_table_privilege(current_user,'observability.operational_events','INSERT')
       OR NOT has_table_privilege(current_user,'observability.operational_events','DELETE')
       OR has_any_column_privilege(current_user,'observability.operational_events','UPDATE')
       OR has_table_privilege(current_user,'observability.operational_events','TRUNCATE,TRIGGER,REFERENCES')
       OR has_any_column_privilege(current_user,'observability.incident_policies','UPDATE')
       OR has_table_privilege(current_user,'observability.incident_policies','DELETE')
       OR has_any_column_privilege(current_user,'observability.review_observations','UPDATE')
       OR has_table_privilege(current_user,'observability.review_observations','DELETE')
    THEN RAISE EXCEPTION 'Unexpected operational schema privileges'; END IF;
    INSERT INTO observability.operational_streams AS streams VALUES (scope,2)
      ON CONFLICT (workspace_id) DO UPDATE SET last_sequence=streams.last_sequence+EXCLUDED.last_sequence
      RETURNING last_sequence INTO allocated;
    IF allocated <> 2 THEN RAISE EXCEPTION 'Fixture failed to allocate expected sequence'; END IF;
    INSERT INTO observability.operational_events(workspace_id,sequence,schema_version,kind,observed_at)
      VALUES (scope,1,1,'job',clock_timestamp());
    BEGIN
        INSERT INTO observability.operational_events(workspace_id,sequence,schema_version,kind,observed_at)
          VALUES (scope,1,1,'job',clock_timestamp());
        RAISE EXCEPTION 'Duplicate stream identity accepted';
    EXCEPTION WHEN unique_violation THEN NULL; END;
    BEGIN
        INSERT INTO observability.operational_events(workspace_id,sequence,schema_version,kind,observed_at)
          VALUES (scope,2,1,'fixture-untrusted-label',clock_timestamp());
        RAISE EXCEPTION 'Untrusted event label accepted';
    EXCEPTION WHEN check_violation THEN NULL; END;
    BEGIN
        INSERT INTO observability.operational_events(workspace_id,sequence,schema_version,kind,observed_at)
          VALUES (scope,2,2,'job',clock_timestamp());
        RAISE EXCEPTION 'Unknown schema version accepted';
    EXCEPTION WHEN check_violation THEN NULL; END;
    BEGIN
        INSERT INTO observability.operational_events(workspace_id,sequence,schema_version,kind,observed_at,trace_id,span_id)
          VALUES (scope,2,1,'job',clock_timestamp(),'fixture-untrusted-content','0123456789abcdef');
        RAISE EXCEPTION 'Untrusted trace attribute accepted';
    EXCEPTION WHEN check_violation THEN NULL; END;
    INSERT INTO observability.operational_consumers(workspace_id,destination_id) VALUES(scope,destination);
    PERFORM cursor_value FROM observability.operational_consumers
      WHERE workspace_id=scope AND destination_id=destination FOR UPDATE;
    UPDATE observability.operational_consumers SET offered_through=1 WHERE workspace_id=scope;
    UPDATE observability.operational_consumers SET cursor_value=1 WHERE workspace_id=scope AND offered_through>=1;
    IF NOT FOUND THEN RAISE EXCEPTION 'Runtime cannot acknowledge its offered batch'; END IF;
END;
$checks$;
ROLLBACK;
