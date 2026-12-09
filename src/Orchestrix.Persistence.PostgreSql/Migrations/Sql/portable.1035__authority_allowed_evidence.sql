-- Keep both copies of a security decision on the same closed classification vocabulary.
-- Code 13 is AuthorityAllowed. The original twelve codes keep their existing meanings.
ALTER TABLE observability.operational_events
    DROP CONSTRAINT operational_security_decision,
    ADD CONSTRAINT operational_security_decision CHECK (kind <> 'security-decision' OR
        (state IS NOT NULL AND state IN (1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13)
         AND source_id IS NULL AND source_version IS NULL AND (reason IS NULL OR reason BETWEEN 0 AND 16)));

ALTER TABLE observability.governance_archive
    DROP CONSTRAINT operational_security_decision,
    ADD CONSTRAINT operational_security_decision CHECK (kind <> 'security-decision' OR
        (state IS NOT NULL AND state IN (1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13)
         AND source_id IS NULL AND source_version IS NULL AND (reason IS NULL OR reason BETWEEN 0 AND 16)));
