-- Preserve authoritative V05 security decisions across runtime deletes and outbox maintenance.
ALTER TABLE observability.operational_events ENABLE ROW LEVEL SECURITY;
DO $policies$
DECLARE
    runtime_role name := CASE current_database() WHEN 'engineering_orchestrator' THEN 'orchestrator_app'
        WHEN 'engineering_orchestrator_test' THEN 'orchestrator_test' END;
BEGIN
    EXECUTE format('CREATE POLICY operational_read ON observability.operational_events FOR SELECT TO %I USING (true)', runtime_role);
    EXECUTE format('CREATE POLICY operational_append ON observability.operational_events FOR INSERT TO %I WITH CHECK (true)', runtime_role);
    EXECUTE format('CREATE POLICY operational_expire ON observability.operational_events FOR DELETE TO %I USING (kind <> ''security-decision'')', runtime_role);
END;
$policies$;
