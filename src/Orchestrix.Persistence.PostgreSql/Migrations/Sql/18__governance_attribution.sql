-- Keep the operational row and its transactional archive copy in the same column order.
ALTER TABLE observability.operational_events ADD COLUMN governance jsonb
    CHECK (governance IS NULL OR (jsonb_typeof(governance) = 'object' AND octet_length(governance::text) <= 2048));
ALTER TABLE observability.governance_archive ADD COLUMN governance jsonb
    CHECK (governance IS NULL OR (jsonb_typeof(governance) = 'object' AND octet_length(governance::text) <= 2048));
