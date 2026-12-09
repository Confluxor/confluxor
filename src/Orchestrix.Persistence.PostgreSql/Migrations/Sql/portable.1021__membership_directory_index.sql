CREATE INDEX membership_directory_by_principal ON orchestration.workspace_membership_events
    (principal_id,workspace_id,revision DESC);
