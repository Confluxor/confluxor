-- Retain the typed transition in its originating transaction, before outbox expiry.
CREATE TABLE observability.governance_archive (
    LIKE observability.operational_events INCLUDING CONSTRAINTS INCLUDING DEFAULTS,
    PRIMARY KEY (workspace_id, sequence)
);
REVOKE ALL ON observability.governance_archive FROM PUBLIC;

CREATE FUNCTION observability.archive_governance_event() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $archive$
BEGIN
    INSERT INTO observability.governance_archive SELECT NEW.*;
    RETURN NULL;
END;
$archive$;
REVOKE ALL ON FUNCTION observability.archive_governance_event() FROM PUBLIC;

-- The migration transaction holds the source access-exclusive lock while backfilling.
LOCK TABLE observability.operational_events IN ACCESS EXCLUSIVE MODE;
INSERT INTO observability.governance_archive SELECT * FROM observability.operational_events;
CREATE TRIGGER retain_governance_event AFTER INSERT ON observability.operational_events
    FOR EACH ROW EXECUTE FUNCTION observability.archive_governance_event();
ALTER TABLE observability.operational_events ENABLE ALWAYS TRIGGER retain_governance_event;
