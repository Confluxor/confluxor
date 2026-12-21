-- Preserve prior checkpoints while admitting an explicit renewed-authority receipt.
ALTER TABLE orchestration.clarification_events
    DROP CONSTRAINT clarification_events_event_kind_check,
    ADD CONSTRAINT clarification_events_event_kind_check CHECK (event_kind BETWEEN 0 AND 8);
