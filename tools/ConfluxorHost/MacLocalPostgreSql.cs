using System.Net.Sockets;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using static Confluxor.Host.MacLocalInstallation;

namespace Confluxor.Host;

internal static class MacLocalPostgreSql
{
    internal sealed record AcceptedAuthorRebind(Guid Operation, Guid Run, string SourceDigest, AcceptedAuthorRecovery Author)
    {
        public bool Valid => Operation != Guid.Empty && Run != Guid.Empty && Operation != Run &&
            Author is { Valid: true, PreviousQualification: not null } &&
            Author.Job != Run && Author.Dispatch != Run && SourceDigest is { Length: 64 } &&
            SourceDigest.All(char.IsAsciiHexDigitLower);
    }

    private const string Loopback = "127.0.0.1";
    private const string Admin = "confluxor_cluster_admin";
    private const string SubscriptionSender = "confluxor_personal_subscription_sender";
    private const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private static readonly PostgreSqlDeploymentIdentity Identity = PostgreSqlDeploymentIdentity.Orchestrix;
    private static string RuntimeCredential(bool rehearsal) => rehearsal ? "test-runtime" : "production-runtime";
    private static string MigrationCredential(bool rehearsal) => rehearsal ? "test-migration" : "production-migration";

    [SupportedOSPlatform("macos")]
    internal static Task EnrollDisabledSubscriptionSender(string bin, string databaseDirectory, string backup,
        Guid deployment, Guid workspace, string provider, string qualification, Guid epoch, bool rehearsal,
        CancellationToken token) => ConfigureSubscriptionSender(bin, databaseDirectory, backup, deployment, workspace,
            provider, qualification, epoch, rehearsal, null, null, token);

    [SupportedOSPlatform("macos")]
    internal static Task RebindDisabledSubscriptionSender(string bin, string databaseDirectory, string backup,
        Guid deployment, Guid workspace, string provider, string previousQualification, string qualification, Guid epoch,
        CancellationToken token) => ConfigureSubscriptionSender(bin, databaseDirectory, backup, deployment, workspace,
            provider, qualification, epoch, false, null, null, token, previousQualification);

    [SupportedOSPlatform("macos")]
    internal static Task RebindQuarantinedSubscriptionSender(string bin, string databaseDirectory, string backup,
        Guid deployment, Guid workspace, string provider, string previousQualification, string qualification, Guid epoch,
        PersonalQualificationQuarantine[] quarantines, CancellationToken token, AcceptedAuthorRebind? accepted = null,
        PersonalOutputAdmission? mixed = null)
    {
        if (mixed is not null && (accepted is not null || mixed is not { Version: 2, Valid: true, Quarantines: { } plans } ||
                mixed.Owner != deployment || mixed.Workspace != workspace || mixed.Provider != provider ||
                !quarantines.All(plans.Contains)) ||
            accepted is not null && (!accepted.Valid || quarantines.Length != 5 ||
                quarantines.Any(p => p.Operation == accepted.Run || p.Operation == accepted.Author.Job ||
                    p.Dispatch == accepted.Author.Dispatch)) ||
            quarantines.Length is not (2 or 3 or 4 or 5) ||
            quarantines.Select(p => p.Operation).Distinct().Count() != quarantines.Length ||
            quarantines.Select(p => p.Dispatch).Distinct().Count() != quarantines.Length ||
            quarantines.Any(p => p.Version != 1 || p.Owner != deployment || p.Workspace != workspace ||
                p.Provider != provider || p.Qualification is not { Length: 64 } || !p.Qualification.All(char.IsAsciiHexDigitUpper) ||
                p.Operation == Guid.Empty ||
                p.Dispatch == Guid.Empty || p.Dispatch == p.Operation ||
                p.EvidenceSha256 is not { Length: 64 } || !p.EvidenceSha256.All(char.IsAsciiHexDigitLower)))
            throw new LocalSetupException("Exact distinct qualification quarantines are required.");
        return ConfigureSubscriptionSender(bin, databaseDirectory, backup, deployment, workspace,
            provider, qualification, epoch, false, null, null, token, previousQualification, quarantines, accepted,
            mixed?.Quarantines?.Length == quarantines.Length ? null : mixed);
    }

    [SupportedOSPlatform("macos")]
    internal static Task SetSubscriptionAuthority(string bin, string databaseDirectory, string backup,
        Guid deployment, Guid workspace, string provider, string qualification, Guid epoch, bool rehearsal,
        bool enabled, CancellationToken token) => ConfigureSubscriptionSender(bin, databaseDirectory, backup, deployment,
            workspace, provider, qualification, epoch, rehearsal, null, enabled, token);

    [SupportedOSPlatform("macos")]
    internal static Task ConnectInstalledSubscriptionSender(string bin, string databaseDirectory, string backup, Guid deployment,
        Guid workspace, string provider, string qualification, Guid epoch, string verifier, CancellationToken token)
    {
        if (verifier is null || verifier.Split('$') is not ["SCRAM-SHA-256", var parameters, var keys] ||
            parameters.Split(':') is not ["4096", var salt] || keys.Split(':') is not [var stored, var server] ||
            !Canonical(salt, 16) || !Canonical(stored, 32) || !Canonical(server, 32))
            throw new LocalSetupException("Invalid installed sender database verifier.");

        return WithSubscriptionIngress(databaseDirectory, false, () =>
            ConfigureSubscriptionSender(bin, databaseDirectory, backup, deployment, workspace, provider,
                qualification, epoch, false, () => verifier, null, token, installed: true));

        static bool Canonical(string text, int length)
        {
            Span<byte> bytes = stackalloc byte[length];
            return Convert.TryFromBase64String(text, bytes, out var count) && count == length &&
                Convert.ToBase64String(bytes) == text;
        }
    }

    [SupportedOSPlatform("macos")]
    private static async Task WithSubscriptionIngress(string databaseDirectory, bool rehearsal, Func<Task> configure)
    {
        var roles = rehearsal ? Identity.Test : Identity.Production;
        var hba = Path.Combine(databaseDirectory, "pg_hba.conf");
        var closed = $"hostssl {roles.Database} {roles.Migrator},{roles.Runtime} {Loopback}/32 scram-sha-256\n" +
            "local all all reject\nhost all all 0.0.0.0/0 reject\nhost all all ::/0 reject\n";
        var scoped = $"hostssl {roles.Database} {SubscriptionSender} {Loopback}/32 scram-sha-256\n" + closed;
        var current = File.ReadAllText(hba);
        if (current != closed && current != scoped)
            throw new LocalSetupException("Subscription login requires the exact local PostgreSQL ingress policy.");
        await configure();
        if (current != scoped)
        {
            var staged = hba + "." + Guid.NewGuid().ToString("N");
            WritePrivate(staged, scoped);
            if (File.ReadAllText(hba) != current)
                throw new LocalSetupException("PostgreSQL ingress changed during subscription login preparation.");
            File.Move(staged, hba, overwrite: true);
        }
    }

    [SupportedOSPlatform("macos")]
    internal static async Task PrepareSubscriptionLogin(string bin, string databaseDirectory, string backup,
        Guid deployment, Guid workspace, string provider, string qualification, Guid epoch, bool rehearsal,
        string receiverDirectory, CancellationToken token)
    {
        await WithSubscriptionIngress(databaseDirectory, rehearsal, () =>
            ConfigureSubscriptionSender(bin, databaseDirectory, backup, deployment, workspace, provider,
                qualification, epoch, rehearsal, CreateVerifier, null, token));

        string CreateVerifier()
        {
            var password = ReadOrCreate("database-password", RandomSecret);
            var salt = Convert.FromHexString(ReadOrCreate("database-scram-salt",
                () => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))));
            var salted = Rfc2898DeriveBytes.Pbkdf2(password, salt, 4096, HashAlgorithmName.SHA256, 32);
            try
            {
                var storedKey = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
                var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
                return $"SCRAM-SHA-256$4096:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
            }
            finally { CryptographicOperations.ZeroMemory(salted); }
        }

        string ReadOrCreate(string name, Func<string> create)
        {
            var path = Path.Combine(receiverDirectory, name);
            if (!File.Exists(path) && new FileInfo(path).LinkTarget is null)
                WritePrivate(path, create());
            var value = PostgreSqlMountedCredential.Read(receiverDirectory, name, token);
            if (value.Length != (name == "database-password" ? 64 : 32) || !value.All(char.IsAsciiHexDigitLower))
                throw new LocalSetupException("The protected subscription login material has unexpected contents.");
            return value;
        }
    }

    private static string QuarantinedSubscriptionHistory(string provider, Guid owner,
        Guid workspace, PersonalQualificationQuarantine[] quarantines, AcceptedAuthorRebind? accepted,
        PersonalOutputAdmission? mixed)
    {
        var expectedRows = quarantines.Length + (accepted is null ? 0 : 2);
        var pairs = string.Join(", ", quarantines.Select(p => $"('{p.Operation:D}'::uuid, '{p.Dispatch:D}'::uuid, '{p.Qualification}')"));
        var coverage = mixed is null ? $"""
            (SELECT count(*) FROM orchestration.scheduled_jobs j
                WHERE j.provider_id='{provider}' AND NOT (
                    j.state={(int)ScheduledState.Completed} AND j.terminal_confirmed
                    AND EXISTS (SELECT FROM accounting.settlement_events s
                        WHERE s.job_id=j.job_id AND s.terminal_confirmed)
                    AND NOT EXISTS (SELECT FROM accounting.resource_reservations r
                        WHERE r.job_id=j.job_id AND r.held_amount<>0))) <> {expectedRows}
            """ : "false";
        return $"""
            IF {coverage} OR (SELECT count(*)
                FROM (VALUES {pairs}) AS expected(job, dispatch, qualification)
                JOIN orchestration.scheduled_jobs j ON j.job_id=expected.job AND j.dispatch_id=expected.dispatch
                CROSS JOIN LATERAL (
                    SELECT payload->'ProviderDispatch' AS binding, payload->'PersonalProviderManagedSubscription' AS personal
                    FROM orchestration.clarification_events
                    WHERE job_id=j.job_id AND event_kind={(int)ClarificationEventKind.Dispatched}
                    ORDER BY job_version DESC LIMIT 1
                ) sent
                CROSS JOIN LATERAL (
                    SELECT count(*) AS rows, bool_and(r.actual_amount IS NULL AND r.held_amount=r.reserved_amount) AS intact,
                        upper(encode(sha256(convert_to('orchestrix-provider-reservations-v1' || chr(10) ||
                            string_agg(replace(a.account_id::text, '-', '') || ':' || a.resource_kind || ':' ||
                                coalesce(a.currency, '') || ':' || coalesce(a.quota_window, '') || ':' ||
                                trim_scale(r.reserved_amount)::text || chr(10), '' ORDER BY a.account_id), 'UTF8')), 'hex')) AS digest
                    FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
                    WHERE r.job_id=j.job_id AND r.lease_epoch=j.lease_epoch
                ) held
                WHERE j.provider_id='{provider}' AND j.work_reference='{PersonalProviderQualification.WorkReference}'
                    AND j.governed AND j.funding=1 AND j.state={(int)ScheduledState.ReconciliationRequired}
                    AND j.claims=1 AND NOT j.terminal_confirmed AND j.lease_expires_at <= clock_timestamp()
                    AND sent.binding @> jsonb_build_object('Workspace','{workspace:D}','Principal','{owner:D}',
                        'Job',j.job_id,'Dispatch',j.dispatch_id,'LeaseEpoch',j.lease_epoch,
                        'Provider',j.provider_id,'WorkRevision',j.work_version,'Qualification',expected.qualification,
                        'Funding',1)
                    AND sent.personal='true'::jsonb
                    AND held.rows > 0 AND held.intact AND held.digest=sent.binding->>'ReservationDigest') <> {quarantines.Length} THEN
                RAISE EXCEPTION 'Subscription sender history does not match the preserved quarantines';
            END IF;
            {(accepted is null ? string.Empty : AcceptedAuthorHistory(provider, owner, workspace, accepted))}
            {(mixed is null ? string.Empty : MixedSubscriptionHistory(provider, owner, workspace, quarantines, mixed))}
            """;
    }

    private static string MixedSubscriptionHistory(string provider, Guid owner, Guid workspace,
        PersonalQualificationQuarantine[] qualifications, PersonalOutputAdmission policy)
    {
        var authors = policy.Quarantines!.Except(qualifications).ToArray();
        var expected = string.Join(", ", authors.Select(plan =>
            $"('{plan.Operation:D}'::uuid, '{plan.Dispatch:D}'::uuid, '{plan.Qualification}')"));
        var qualificationIds = string.Join(", ", qualifications.Select(plan => $"'{plan.Operation:D}'::uuid"));
        // Keep expired, never-claimed qualification records, while allowing the
        // mixed-history guard to ignore them during disabled-sender rotation.
        // A sealed adopted successor is also inert until a review child exists.
        // Its original uncertain review must remain in the verified manifest.
        // A terminal Build run whose every stage attempt settled with nothing held is
        // likewise inert; an unsettled or holding stage still blocks the rebind.
        // So is a run blocked on a deadline at Review whose author attempts all settled,
        // until a carried-author renewal proves continuity and resumes it.
        return $$"""
            IF EXISTS (
                WITH expected(job, dispatch, qualification) AS (VALUES {{expected}}),
                verified AS (
                    SELECT j.job_id AS child, p.job_id AS parent, j.dispatch_id, x.qualification,
                           root.event_kind, root.job_version, split_part(j.work_reference, ':', 5) AS prompt_digest,
                           root.payload#>>'{Inputs,EngineeringIntent,Route,Model}' AS model,
                           root.payload#>'{Inputs,EngineeringIntent,AuthorRecovery}' AS recovery
                    FROM expected x
                    JOIN orchestration.scheduled_jobs j ON j.job_id=x.job AND j.dispatch_id=x.dispatch
                    JOIN orchestration.scheduled_jobs p ON
                        split_part(j.work_reference, ':', 2)=replace(p.job_id::text, '-', '')
                    JOIN orchestration.clarification_events root ON root.job_id=p.job_id AND
                        split_part(j.work_reference, ':', 3)=replace(root.event_id::text, '-', '')
                    JOIN orchestration.engineering_run_intents i ON i.run_id=p.job_id
                    JOIN orchestration.tasks t ON t.task_key=p.task_key AND t.task_id=i.task_id::text
                        AND t.project_id=i.project_id::text
                    JOIN orchestration.engineering_source_baselines b USING(workspace_id, run_id)
                    CROSS JOIN LATERAL (
                        SELECT payload FROM orchestration.clarification_events
                        WHERE job_id=j.job_id ORDER BY job_version DESC LIMIT 1
                    ) author
                    CROSS JOIN LATERAL (
                        SELECT bool_and(r.held_amount=r.reserved_amount AND r.actual_amount IS NULL) AS intact,
                            count(DISTINCT (a.scope,a.resource_kind)) FILTER (
                                WHERE (a.scope=0 AND a.account_id='{{policy.GlobalAccount:D}}' OR
                                       a.scope=1 AND a.account_id='{{policy.ProviderAccount:D}}' AND a.scope_id=j.provider_id)
                                          AND a.resource_kind=5 AND r.held_amount>0
                                   OR (a.scope=0 OR a.scope=1 AND a.scope_id=j.provider_id)
                                          AND a.resource_kind=9 AND r.held_amount=1) AS required,
                            upper(encode(sha256(convert_to('orchestrix-provider-reservations-v1' || chr(10) ||
                                string_agg(replace(a.account_id::text, '-', '') || ':' || a.resource_kind || ':' ||
                                    coalesce(a.currency, '') || ':' || coalesce(a.quota_window, '') || ':' ||
                                    trim_scale(r.reserved_amount)::text || chr(10), '' ORDER BY a.account_id), 'UTF8')), 'hex')) AS digest
                        FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
                        WHERE r.job_id=j.job_id AND r.lease_epoch=j.lease_epoch
                    ) held
                    WHERE i.workspace_id='{{workspace:D}}' AND i.principal_id='{{owner:D}}'
                        AND i.mode={{(int)Confluxor.Core.Workflows.WorkflowMode.Build}} AND i.source_kind='remote-git'
                        AND b.repository_id=i.repository_id AND b.source_policy=i.source_policy
                        AND p.provider_id='{{provider}}' AND p.governed AND p.state={{(int)ScheduledState.Queued}}
                        AND p.claims=0 AND p.dispatch_id IS NULL AND p.lease_token IS NULL AND NOT p.terminal_confirmed
                        AND p.work_version=i.task_revision
                        AND root.payload#>'{Inputs,EngineeringIntent,Intent}' @> jsonb_build_object(
                            'Workspace',i.workspace_id,'Principal',i.principal_id,'Operation',i.operation_id,
                            'Run',i.run_id,'Project',i.project_id,'Task',i.task_id,'TaskRevision',i.task_revision,
                            'Imported',true,'Mode',i.mode)
                        AND root.payload#>>'{Inputs,EngineeringIntent,Source,Digest}'=b.artifact_digest
                        AND root.payload#>>'{Inputs,EngineeringIntent,RouteVersion}'=x.qualification
                        AND (root.event_kind={{(int)ClarificationEventKind.Registered}}
                                AND root.payload#>'{Inputs,EngineeringIntent,AuthorRecovery}' IS NULL
                             OR root.event_kind={{(int)ClarificationEventKind.Superseded}}
                                AND jsonb_typeof(root.payload#>'{Inputs,EngineeringIntent,AuthorRecovery}')='object'
                                AND root.payload#>>'{Inputs,EngineeringIntent,AuthorRecovery,PermitSha256}' COLLATE "C" ~ '^[0-9a-f]{64}$')
                        AND j.work_reference ~ '^v02-stage:[a-f0-9]{32}:[a-f0-9]{32}:(author|review):[a-fA-F0-9]{64}$'
                        AND (split_part(j.work_reference, ':', 4) = 'author' OR EXISTS (
                            SELECT FROM orchestration.scheduled_jobs completed_author
                            JOIN accounting.settlement_events settled
                              ON settled.job_id = completed_author.job_id AND settled.terminal_confirmed
                            WHERE completed_author.provider_id = j.provider_id
                              AND completed_author.task_key = j.task_key
                              AND completed_author.work_version = j.work_version
                              AND completed_author.terminal_confirmed
                              AND completed_author.work_reference LIKE
                                  'v02-stage:' || replace(p.job_id::text, '-', '') || ':' ||
                                  split_part(j.work_reference, ':', 3) || ':author:%'
                              AND NOT EXISTS (SELECT FROM accounting.resource_reservations retained
                                  WHERE retained.job_id = completed_author.job_id AND retained.held_amount <> 0)))
                        AND j.provider_id=p.provider_id AND j.task_key=p.task_key AND j.work_version=p.work_version
                        AND j.governed AND j.funding=1 AND j.state={{(int)ScheduledState.ReconciliationRequired}}
                        AND j.reason={{(int)SchedulingReason.UncertainDispatch}} AND j.claims=1
                        AND NOT j.terminal_confirmed AND j.lease_token IS NOT NULL AND j.lease_expires_at <= clock_timestamp()
                        AND author.payload->'PersonalProviderManagedSubscription'='true'::jsonb
                        AND coalesce(author.payload->'RetainsEngineeringOutput', 'false'::jsonb)='false'::jsonb
                        AND author.payload#>>'{ProviderDispatch,Model}'=root.payload#>>'{Inputs,EngineeringIntent,Route,Model}'
                        AND author.payload#>>'{ProviderDispatch,FundingAuthority}' IS NULL
                        AND author.payload->'ProviderDispatch' @> jsonb_build_object(
                            'Workspace','{{workspace:D}}','Principal','{{owner:D}}','Job',j.job_id,'Dispatch',j.dispatch_id,
                            'LeaseEpoch',j.lease_epoch,'Provider',j.provider_id,'WorkRevision',j.work_version,
                            'Qualification',x.qualification,'Funding',1)
                        AND held.intact AND held.required=4 AND held.digest=author.payload#>>'{ProviderDispatch,ReservationDigest}'
                        AND NOT EXISTS (SELECT FROM accounting.settlement_events e WHERE e.job_id=j.job_id
                            AND (e.terminal_confirmed OR EXISTS (SELECT FROM jsonb_array_elements(e.observations) observation
                                WHERE observation->>'Amount' IS NOT NULL
                                    AND (observation#>>'{Resource,Kind}' IS DISTINCT FROM '11' OR observation->>'Amount'<>'0'))))
                        AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents d WHERE d.job_id=p.job_id)
                )
                SELECT FROM expected x WHERE NOT EXISTS (SELECT FROM verified v WHERE v.child=x.job)
                UNION ALL
                SELECT FROM verified v
                WHERE v.event_kind={{(int)ClarificationEventKind.Superseded}} AND NOT EXISTS (
                    SELECT FROM verified prior
                    WHERE prior.parent=v.parent AND prior.child<>v.child AND prior.dispatch_id<>v.dispatch_id
                      AND prior.event_kind={{(int)ClarificationEventKind.Registered}} AND prior.job_version<v.job_version
                      AND prior.prompt_digest=v.prompt_digest AND prior.model=v.model
                      AND prior.child::text=v.recovery->>'Job' AND prior.dispatch_id::text=v.recovery->>'Dispatch'
                      AND (NOT (v.recovery ? 'PreviousQualification') AND prior.qualification=v.qualification
                           OR prior.qualification<>v.qualification
                              AND prior.qualification=v.recovery->>'PreviousQualification'))
                UNION ALL
                SELECT FROM orchestration.scheduled_jobs j
                WHERE j.provider_id='{{provider}}' AND j.job_id NOT IN ({{qualificationIds}})
                    AND NOT EXISTS (SELECT FROM verified v WHERE j.job_id IN (v.child,v.parent))
                    AND NOT (j.work_reference='{{PersonalProviderQualification.WorkReference}}'
                        AND j.state={{(int)ScheduledState.Deferred}}
                        AND j.reason={{(int)SchedulingReason.CapacityExhausted}}
                        AND j.claims=0 AND j.dispatch_id IS NULL AND j.lease_token IS NULL
                        AND NOT j.terminal_confirmed
                        AND EXISTS (SELECT FROM orchestration.clarification_events registered
                            WHERE registered.job_id=j.job_id
                              AND registered.event_kind={{(int)ClarificationEventKind.Registered}}
                              AND (registered.payload#>>'{Inputs,UsageQuote,ExpiresAt}')::timestamptz < clock_timestamp())
                        AND NOT EXISTS (SELECT FROM accounting.resource_reservations r WHERE r.job_id=j.job_id)
                        AND NOT EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id))
                    AND NOT (j.state={{(int)ScheduledState.Completed}} AND j.terminal_confirmed
                        AND EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id AND s.terminal_confirmed)
                        AND NOT EXISTS (SELECT FROM accounting.resource_reservations r WHERE r.job_id=j.job_id AND r.held_amount<>0))
                    AND NOT (j.state={{(int)ScheduledState.Queued}} AND j.governed
                        AND j.claims=0 AND j.dispatch_id IS NULL AND j.lease_token IS NULL
                        AND NOT j.terminal_confirmed
                        AND EXISTS (SELECT FROM orchestration.legacy_build_author_adoptions a
                            JOIN orchestration.engineering_run_intents i ON i.run_id=a.successor_run
                            JOIN orchestration.engineering_source_baselines b USING(workspace_id,run_id)
                            JOIN orchestration.engineering_runs run ON run.run_id=i.run_id
                            WHERE a.successor_run=j.job_id
                              AND i.workspace_id='{{workspace:D}}' AND i.principal_id='{{owner:D}}'
                              AND i.mode={{(int)Confluxor.Core.Workflows.WorkflowMode.Build}}
                              AND i.source_kind='remote-git' AND b.artifact_digest=a.source_digest
                              AND run.stage={{(int)Confluxor.Core.Workflows.BuildStage.Review}}
                              AND run.policy_digest IS NOT NULL
                              AND (run.state={{(int)Confluxor.Core.Workflows.BuildRunState.Reviewing}}
                                   OR run.state={{(int)Confluxor.Core.Workflows.BuildRunState.Blocked}}
                                      AND run.resume_to={{(int)Confluxor.Core.Workflows.BuildRunState.Reviewing}}
                                      AND run.blocked_reason IN (
                                          {{(int)Confluxor.Core.Workflows.BuildReasonCode.ExecutionDeadlineExceeded}},
                                          {{(int)Confluxor.Core.Workflows.BuildReasonCode.RunDeadlineExceeded}}))
                              AND EXISTS (SELECT FROM verified v
                                  WHERE v.child=a.review_job AND v.parent=a.predecessor_run))
                        /* A successor stays inert only while each of its stage attempts is an exact,
                           authenticated non-send: Completed, governed, terminally settled solely as
                           build-not-sent for its own dispatch and holding nothing. Any other terminal
                           outcome, or a provisional record that reports usage, blocks. A provisional
                           record of unknown or zero usage (written before the attestation) does not.
                           Block comment: operators run this guard with its lines joined. */
                        AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs child
                            WHERE starts_with(child.work_reference,
                                'v02-stage:' || replace(j.job_id::text, '-', '') || ':')
                              AND NOT (child.provider_id=j.provider_id AND child.governed
                                  AND child.state={{(int)ScheduledState.Completed}} AND child.terminal_confirmed
                                  AND child.dispatch_id IS NOT NULL
                                  AND EXISTS (SELECT FROM accounting.settlement_events s
                                      WHERE s.job_id=child.job_id AND s.terminal_confirmed
                                        AND s.evidence_reference='build-not-sent:' || replace(child.dispatch_id::text, '-', ''))
                                  AND NOT EXISTS (SELECT FROM accounting.settlement_events s
                                      WHERE s.job_id=child.job_id AND (s.terminal_confirmed
                                          AND s.evidence_reference IS DISTINCT FROM
                                              'build-not-sent:' || replace(child.dispatch_id::text, '-', '')
                                          OR NOT s.terminal_confirmed AND EXISTS (
                                              SELECT FROM jsonb_array_elements(s.observations) observation
                                              WHERE observation->>'Amount' IS NOT NULL
                                                AND (observation#>>'{Resource,Kind}' IS DISTINCT FROM '11'
                                                     OR observation->>'Amount'<>'0'))))
                                  AND NOT EXISTS (SELECT FROM accounting.resource_reservations r
                                      WHERE r.job_id=child.job_id
                                        AND (r.held_amount<>0 OR r.actual_amount IS DISTINCT FROM 0))))
                        AND NOT EXISTS (SELECT FROM accounting.resource_reservations r WHERE r.job_id=j.job_id)
                        AND NOT EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id)
                        AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents d WHERE d.job_id=j.job_id))
                    /* A Build run the scheduler blocked on a pinned deadline at Review, after its author attempts
                       finished and before any review attempt, is inert until an explicit carried-author renewal
                       resumes it. Its job is Queued, governed and never claimed, dispatched or leased; its lifecycle
                       is Blocked at Review and resumes to Reviewing; it holds, settles and publishes nothing itself;
                       and each stage attempt (there is at least one) is an author attempt that is Completed, governed,
                       confirmed and terminally settled for this provider with nothing held. Its sealed policy names
                       its former qualification, so it sends nothing under a new one unless that renewal proves
                       continuity. A review or other attempt, a claimed, leased, unsettled or holding shape, and any
                       other lifecycle, stage, reason or resume target still block. */
                    AND NOT (j.state={{(int)ScheduledState.Queued}} AND j.governed
                        AND j.claims=0 AND j.dispatch_id IS NULL AND j.lease_token IS NULL
                        AND NOT j.terminal_confirmed
                        AND EXISTS (SELECT FROM orchestration.engineering_run_intents i
                            JOIN orchestration.engineering_source_baselines b USING(workspace_id,run_id)
                            JOIN orchestration.engineering_runs run ON run.run_id=i.run_id
                            WHERE i.run_id=j.job_id
                              AND i.workspace_id='{{workspace:D}}' AND i.principal_id='{{owner:D}}'
                              AND i.mode={{(int)Confluxor.Core.Workflows.WorkflowMode.Build}}
                              AND i.source_kind='remote-git' AND run.policy_digest IS NOT NULL
                              AND run.state={{(int)Confluxor.Core.Workflows.BuildRunState.Blocked}}
                              AND run.stage={{(int)Confluxor.Core.Workflows.BuildStage.Review}}
                              AND run.resume_to={{(int)Confluxor.Core.Workflows.BuildRunState.Reviewing}}
                              AND run.blocked_reason IN (
                                  {{(int)Confluxor.Core.Workflows.BuildReasonCode.ExecutionDeadlineExceeded}},
                                  {{(int)Confluxor.Core.Workflows.BuildReasonCode.RunDeadlineExceeded}}))
                        AND EXISTS (SELECT FROM orchestration.scheduled_jobs authored
                            WHERE starts_with(authored.work_reference,
                                'v02-stage:' || replace(j.job_id::text, '-', '') || ':'))
                        AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs stage
                            WHERE starts_with(stage.work_reference,
                                'v02-stage:' || replace(j.job_id::text, '-', '') || ':')
                              AND NOT (split_part(stage.work_reference, ':', 4)='author'
                                  AND stage.provider_id=j.provider_id AND stage.governed
                                  AND stage.state={{(int)ScheduledState.Completed}} AND stage.terminal_confirmed
                                  AND stage.dispatch_id IS NOT NULL
                                  AND EXISTS (SELECT FROM accounting.settlement_events settled
                                      WHERE settled.job_id=stage.job_id AND settled.terminal_confirmed)
                                  AND NOT EXISTS (SELECT FROM accounting.resource_reservations held
                                      WHERE held.job_id=stage.job_id AND held.held_amount<>0)))
                        AND NOT EXISTS (SELECT FROM accounting.resource_reservations r WHERE r.job_id=j.job_id)
                        AND NOT EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id)
                        AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents d WHERE d.job_id=j.job_id))
                    /* A Build run interrupted at or before a provider stage is inert once `run cancel` confirmed its
                       never-claimed job terminal, it holds, settles and publishes nothing itself, and each stage
                       attempt (there is at least one) is either Completed, confirmed and terminally settled for this
                       provider with nothing held, or an unresolved personal subscription request (below). A run
                       cancelled before any stage attempt keeps the narrower Blocked branch further down.
                       Cancellation does not settle or attest that request: it stays uncertain, counted at its
                       full assumed ceiling, and its sender claim still refuses any second send. */
                    AND NOT ({{CancelledRunJob("j")}}
                        AND EXISTS (SELECT FROM orchestration.engineering_run_intents i
                            JOIN orchestration.engineering_source_baselines b USING(workspace_id,run_id)
                            JOIN orchestration.engineering_runs run ON run.run_id=i.run_id
                            WHERE i.run_id=j.job_id
                              AND i.workspace_id='{{workspace:D}}' AND i.principal_id='{{owner:D}}'
                              AND i.mode={{(int)Confluxor.Core.Workflows.WorkflowMode.Build}}
                              AND i.source_kind='remote-git' AND run.policy_digest IS NOT NULL
                              AND {{InterruptedLifecycle("run")}})
                        AND EXISTS (SELECT FROM orchestration.scheduled_jobs staged
                            WHERE starts_with(staged.work_reference,
                                'v02-stage:' || replace(j.job_id::text, '-', '') || ':'))
                        AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs stage
                            WHERE starts_with(stage.work_reference,
                                'v02-stage:' || replace(j.job_id::text, '-', '') || ':')
                              AND NOT (stage.provider_id=j.provider_id AND stage.governed
                                  AND stage.state={{(int)ScheduledState.Completed}} AND stage.terminal_confirmed
                                  AND stage.dispatch_id IS NOT NULL
                                  AND EXISTS (SELECT FROM accounting.settlement_events settled
                                      WHERE settled.job_id=stage.job_id AND settled.terminal_confirmed)
                                  AND NOT EXISTS (SELECT FROM accounting.resource_reservations held
                                      WHERE held.job_id=stage.job_id AND held.held_amount<>0))
                              AND NOT ({{UnresolvedSubscriptionStage("stage", provider, owner, workspace, policy)}}))
                        AND NOT EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id)
                        AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents d WHERE d.job_id=j.job_id))
                    /* A Build run whose stage attempt was sent and remains unresolved is likewise inert while it
                       waits, uncancelled, for an explicit admitted stage renewal and an explicitly authorized recovery
                       (RecoverableUncertainRun below). */
                    AND NOT ({{RecoverableUncertainRun("j", provider, owner, workspace, policy)}})
                    /* So is a run the scheduler blocked between revision stages (WaitingRevisionRun below). */
                    AND NOT ({{WaitingRevisionRun("j", provider, owner, workspace, policy)}})
                    /* The unresolved request itself is listed here only while its own run job is a confirmed
                       cancellation, such a waiting run or a finished run; that run job is checked by the exemptions above, so any
                       other stage, holding or reporting attempt, or reservation of the run still blocks. */
                    AND NOT ({{UnresolvedSubscriptionStage("j", provider, owner, workspace, policy)}}
                        AND EXISTS (SELECT FROM orchestration.scheduled_jobs parent
                            WHERE split_part(j.work_reference, ':', 2)=replace(parent.job_id::text, '-', '')
                              AND parent.provider_id=j.provider_id AND parent.task_key=j.task_key
                              AND parent.work_version=j.work_version AND ({{CancelledRunJob("parent")}}
                                  OR {{RecoverableUncertainRun("parent", provider, owner, workspace, policy)}}
                                  OR {{WaitingRevisionRun("parent", provider, owner, workspace, policy)}}
                                  OR {{FailedRunJob("parent")}})))
                    /* A finished Build run is inert only when its job and its lifecycle are both terminal,
                       it was never claimed, it holds, settles and publishes nothing itself, and every one
                       of its stage attempts is Completed, governed, confirmed and terminally settled for
                       this provider with nothing held. A failed run may also keep an unresolved personal
                       subscription request, as a cancelled one may: a retried stage finished without it, and it
                       stays uncertain at its full assumed ceiling. Any other unsettled, holding, foreign or ungoverned stage,
                       or any reservation, settlement or publication intent of the run itself, blocks. */
                    AND NOT (j.state IN ({{(int)ScheduledState.Cancelled}}, {{(int)ScheduledState.Rejected}})
                        AND j.governed AND {{OnlyReleasedClaims("j")}} AND j.dispatch_id IS NULL AND j.lease_token IS NULL
                        AND EXISTS (SELECT FROM orchestration.engineering_run_intents i
                            JOIN orchestration.engineering_source_baselines b USING(workspace_id,run_id)
                            JOIN orchestration.engineering_runs run ON run.run_id=i.run_id
                            WHERE i.run_id=j.job_id
                              AND i.workspace_id='{{workspace:D}}' AND i.principal_id='{{owner:D}}'
                              AND i.mode={{(int)Confluxor.Core.Workflows.WorkflowMode.Build}}
                              AND i.source_kind='remote-git' AND run.policy_digest IS NOT NULL
                              AND run.state IN ({{(int)Confluxor.Core.Workflows.BuildRunState.Failed}},
                                                {{(int)Confluxor.Core.Workflows.BuildRunState.Cancelled}},
                                                {{(int)Confluxor.Core.Workflows.BuildRunState.Blocked}})
                              /* A finished lifecycle's job is unconfirmed. A Blocked lifecycle is inert only after
                                 `run cancel` confirmed its undispatched job terminal, when the scheduler blocked it on a
                                 pinned deadline before any stage attempt existed. */
                              AND (run.state<>{{(int)Confluxor.Core.Workflows.BuildRunState.Blocked}} AND NOT j.terminal_confirmed
                                   OR run.state={{(int)Confluxor.Core.Workflows.BuildRunState.Blocked}}
                                      AND j.state={{(int)ScheduledState.Cancelled}} AND j.terminal_confirmed
                                      AND run.blocked_reason IN (
                                          {{(int)Confluxor.Core.Workflows.BuildReasonCode.ExecutionDeadlineExceeded}},
                                          {{(int)Confluxor.Core.Workflows.BuildReasonCode.RunDeadlineExceeded}})
                                      AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs attempted
                                          WHERE starts_with(attempted.work_reference,
                                              'v02-stage:' || replace(j.job_id::text, '-', '') || ':'))))
                        AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs stage
                            WHERE starts_with(stage.work_reference,
                                'v02-stage:' || replace(j.job_id::text, '-', '') || ':')
                              AND NOT (stage.provider_id=j.provider_id AND stage.governed
                                  AND stage.state={{(int)ScheduledState.Completed}} AND stage.terminal_confirmed
                                  AND stage.dispatch_id IS NOT NULL
                                  AND EXISTS (SELECT FROM accounting.settlement_events settled
                                      WHERE settled.job_id=stage.job_id AND settled.terminal_confirmed)
                                  AND NOT EXISTS (SELECT FROM accounting.resource_reservations held
                                      WHERE held.job_id=stage.job_id AND held.held_amount<>0))
                              AND NOT ({{FailedRunJob("j")}}
                                  AND {{UnresolvedSubscriptionStage("stage", provider, owner, workspace, policy)}}))
                        AND NOT EXISTS (SELECT FROM accounting.settlement_events s WHERE s.job_id=j.job_id)
                        AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents d WHERE d.job_id=j.job_id))
                UNION ALL
                SELECT FROM orchestration.scheduled_jobs j JOIN verified v ON
                    starts_with(j.work_reference, 'v02-stage:' || replace(v.parent::text, '-', '') || ':')
                WHERE NOT EXISTS (SELECT FROM verified child WHERE child.child=j.job_id)
                    AND NOT (j.state={{(int)ScheduledState.Completed}} AND j.terminal_confirmed
                        AND EXISTS (SELECT FROM accounting.settlement_events s
                        WHERE s.job_id=j.job_id AND s.terminal_confirmed)
                        AND NOT EXISTS (SELECT FROM accounting.resource_reservations r
                            WHERE r.job_id=j.job_id AND r.held_amount<>0))
            ) THEN
                RAISE EXCEPTION 'Subscription sender history does not match the preserved mixed quarantines';
            END IF;
            """;
    }

    /// <summary>
    /// The claims of a Build run job that never left this host. A run job is claimed only for the local contained checks,
    /// and a failed check returns the run to its author with that claim's reservations released at zero use. So each
    /// claim must have its own released reservation, and no reservation may hold or have used anything. A job that was
    /// never claimed must have no reservation at all.
    /// </summary>
    private static string OnlyReleasedClaims(string job) => $"""
        {job}.claims=(SELECT count(DISTINCT own.lease_epoch) FROM accounting.resource_reservations own WHERE own.job_id={job}.job_id)
            AND NOT EXISTS (SELECT FROM accounting.resource_reservations own WHERE own.job_id={job}.job_id
                AND (own.held_amount<>0 OR own.actual_amount IS DISTINCT FROM 0))
        """;

    /// <summary>A governed Build run job that `run cancel` cancelled and confirmed, claimed at most for local checks.</summary>
    private static string CancelledRunJob(string job) => $"""
        ({job}.state={(int)ScheduledState.Cancelled} AND {job}.terminal_confirmed AND {job}.governed AND {OnlyReleasedClaims(job)}
            AND {job}.dispatch_id IS NULL AND {job}.lease_token IS NULL
            AND {job}.work_reference NOT LIKE 'v02-stage:%')
        """;

    /// <summary>A Build run job, claimed at most for local checks, that its Failed lifecycle rejected.</summary>
    private static string FailedRunJob(string job) => $"""
        ({job}.state={(int)ScheduledState.Rejected} AND NOT {job}.terminal_confirmed AND {job}.governed AND {OnlyReleasedClaims(job)}
            AND {job}.dispatch_id IS NULL AND {job}.lease_token IS NULL
            AND {job}.work_reference NOT LIKE 'v02-stage:%'
            AND EXISTS (SELECT FROM orchestration.engineering_runs failed WHERE failed.run_id={job}.job_id
                AND failed.policy_digest IS NOT NULL AND failed.state={(int)BuildRunState.Failed}))
        """;

    /// <summary>
    /// A Build run at an author or review revision that was never registered: its grant lapsed first (the lifecycle stays
    /// Revising or Reviewing), or the scheduler blocked it on a pinned deadline or because its request exceeded an input limit. Its job is Queued, governed and never claimed, dispatched or leased; it holds, settles and publishes
    /// nothing itself; each stage attempt belongs to an earlier stage of the run and is either Completed, confirmed and
    /// terminally settled for this provider with nothing held, or an unresolved personal subscription request. The waiting
    /// stage itself may have only a confirmed output-limited attempt that blocks the run or that a renewal retired, or, while
    /// it is open or blocked on a pinned deadline, attempts that the sender attested as never sent. It sends
    /// nothing until an admitted stage renewal proves continuity under the new qualification. A run that waits for its final
    /// verification, or whose verification missed its deadline, has only finished stages and sends nothing.
    /// </summary>
    private static string WaitingRevisionRun(string job, string provider, Guid owner, Guid workspace,
        PersonalOutputAdmission policy) => $$"""
        ({{job}}.work_reference NOT LIKE 'v02-stage:%' AND {{job}}.state={{(int)ScheduledState.Queued}}
            AND {{job}}.governed AND {{OnlyReleasedClaims(job)}} AND {{job}}.dispatch_id IS NULL AND {{job}}.lease_token IS NULL
            AND NOT {{job}}.terminal_confirmed
            AND EXISTS (SELECT FROM orchestration.engineering_run_intents i
                JOIN orchestration.engineering_source_baselines b USING(workspace_id,run_id)
                JOIN orchestration.engineering_runs run ON run.run_id=i.run_id
                WHERE i.run_id={{job}}.job_id
                  AND i.workspace_id='{{workspace:D}}' AND i.principal_id='{{owner:D}}'
                  AND i.mode={{(int)Confluxor.Core.Workflows.WorkflowMode.Build}}
                  AND i.source_kind='remote-git' AND run.policy_digest IS NOT NULL
                  AND (run.stage={{(int)BuildStage.AuthorRevision}} AND run.state={{(int)BuildRunState.Revising}}
                      OR run.stage={{(int)BuildStage.ReviewRevision}} AND run.state={{(int)BuildRunState.Reviewing}}
                      OR run.stage={{(int)BuildStage.Verify}} AND run.state={{(int)BuildRunState.Verifying}}
                      OR run.state={{(int)BuildRunState.Blocked}} AND run.stage={{(int)BuildStage.Verify}}
                          AND run.resume_to={{(int)BuildRunState.Verifying}}
                          AND run.blocked_reason IN ({{(int)BuildReasonCode.ExecutionDeadlineExceeded}},
                              {{(int)BuildReasonCode.RunDeadlineExceeded}})
                      OR run.state={{(int)BuildRunState.Blocked}}
                          AND (run.stage={{(int)BuildStage.AuthorRevision}} AND run.resume_to={{(int)BuildRunState.Revising}}
                              OR run.stage={{(int)BuildStage.ReviewRevision}} AND run.resume_to={{(int)BuildRunState.Reviewing}})
                          AND run.blocked_reason IN ({{(int)BuildReasonCode.ExecutionDeadlineExceeded}},
                              {{(int)BuildReasonCode.RunDeadlineExceeded}}, {{(int)BuildReasonCode.InputLimitExceeded}},
                              {{(int)BuildReasonCode.BudgetExhausted}}))
                  /* Only a confirmed output limit blocks a run with this reason, so its attempt must be there. */
                  AND (run.state<>{{(int)BuildRunState.Blocked}} OR run.blocked_reason<>{{(int)BuildReasonCode.BudgetExhausted}}
                      OR EXISTS (SELECT FROM orchestration.scheduled_jobs stage
                          WHERE stage.step_key=concat_ws(':', replace({{job}}.job_id::text, '-', ''), run.stage, run.stage_ordinal)
                            AND {{OutputLimitedAttempt("stage", job)}}))
                  AND EXISTS (SELECT FROM orchestration.scheduled_jobs earlier
                      WHERE starts_with(earlier.work_reference, 'v02-stage:' || replace({{job}}.job_id::text, '-', '') || ':'))
                  AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs stage
                      CROSS JOIN LATERAL (SELECT split_part(stage.work_reference, ':', 4) AS name) role
                      WHERE starts_with(stage.work_reference, 'v02-stage:' || replace({{job}}.job_id::text, '-', '') || ':')
                        AND (role.name !~ '^(author|review)(-revision(-[2-8])?)?$'
                            OR (CASE WHEN role.name ~ '-[2-8]$' THEN right(role.name, 1)::integer
                                    WHEN role.name ~ '-revision$' THEN 1 ELSE 0 END,
                                CASE role.name WHEN 'author' THEN {{(int)BuildStage.Author}} WHEN 'review' THEN {{(int)BuildStage.Review}}
                                    ELSE CASE WHEN starts_with(role.name, 'author') THEN {{(int)BuildStage.AuthorRevision}}
                                        ELSE {{(int)BuildStage.ReviewRevision}} END END)
                                >= (run.stage_ordinal, run.stage::integer)
                              /* The waiting stage itself may have attempts that the sender attested as never sent: they
                                 used and hold nothing, and only an approved recovery can register a successor. */
                              AND NOT (stage.step_key=concat_ws(':', replace({{job}}.job_id::text, '-', ''), run.stage, run.stage_ordinal)
                                  AND {{UnsentAttempt("stage", job)}}
                                  AND (run.state<>{{(int)BuildRunState.Blocked}} OR run.blocked_reason IN (
                                      {{(int)BuildReasonCode.ExecutionDeadlineExceeded}}, {{(int)BuildReasonCode.RunDeadlineExceeded}})))
                              /* Otherwise it may have only a confirmed output-limited attempt, which the run is
                                 blocked on or which its current checkpoint records as retired. */
                              AND NOT (stage.step_key=concat_ws(':', replace({{job}}.job_id::text, '-', ''), run.stage, run.stage_ordinal)
                                  AND {{OutputLimitedAttempt("stage", job)}}
                                  AND (run.state={{(int)BuildRunState.Blocked}} AND run.blocked_reason={{(int)BuildReasonCode.BudgetExhausted}}
                                      OR EXISTS (SELECT FROM jsonb_array_elements((SELECT current.payload#>'{Inputs,RetiredBuildStages}'
                                              FROM orchestration.clarification_events current WHERE current.job_id={{job}}.job_id
                                              ORDER BY current.job_version DESC LIMIT 1)) retired
                                          WHERE retired->>'Job'=stage.job_id::text AND retired->>'Dispatch'=stage.dispatch_id::text)))
                            OR NOT (stage.provider_id={{job}}.provider_id AND stage.governed
                                AND stage.state={{(int)ScheduledState.Completed}} AND stage.terminal_confirmed
                                AND stage.dispatch_id IS NOT NULL
                                AND EXISTS (SELECT FROM accounting.settlement_events settled
                                    WHERE settled.job_id=stage.job_id AND settled.terminal_confirmed)
                                AND NOT EXISTS (SELECT FROM accounting.resource_reservations held
                                    WHERE held.job_id=stage.job_id AND held.held_amount<>0))
                              AND NOT ({{UnresolvedSubscriptionStage("stage", provider, owner, workspace, policy)}}))))
            AND NOT EXISTS (SELECT FROM accounting.settlement_events own WHERE own.job_id={{job}}.job_id)
            AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents own WHERE own.job_id={{job}}.job_id))
        """;

    /// <summary>
    /// A stage attempt that the sender attested as never sent: that attestation is its only terminal settlement, no
    /// record of it reports usage, and it holds, used and supplied nothing.
    /// </summary>
    private static string UnsentAttempt(string stage, string job) => $$"""
        ({{stage}}.provider_id={{job}}.provider_id AND {{stage}}.governed AND {{stage}}.state={{(int)ScheduledState.Completed}}
            AND {{stage}}.terminal_confirmed AND {{stage}}.dispatch_id IS NOT NULL
            AND EXISTS (SELECT FROM accounting.settlement_events unsent WHERE unsent.job_id={{stage}}.job_id AND unsent.terminal_confirmed
                AND unsent.evidence_reference='build-not-sent:' || replace({{stage}}.dispatch_id::text, '-', ''))
            AND NOT EXISTS (SELECT FROM accounting.settlement_events other WHERE other.job_id={{stage}}.job_id
                AND (other.terminal_confirmed AND other.evidence_reference IS DISTINCT FROM
                        'build-not-sent:' || replace({{stage}}.dispatch_id::text, '-', '')
                    OR EXISTS (SELECT FROM jsonb_array_elements(other.observations) observation
                        WHERE (observation->>'Amount')::numeric<>0)))
            AND NOT EXISTS (SELECT FROM accounting.resource_reservations used WHERE used.job_id={{stage}}.job_id
                AND (used.held_amount<>0 OR used.actual_amount IS DISTINCT FROM 0))
            AND NOT EXISTS (SELECT FROM orchestration.engineering_stage_outputs accepted WHERE accepted.job_id={{stage}}.job_id))
        """;

    /// <summary>
    /// A stage attempt whose only terminal settlement confirms that its response exceeded the sealed limit. It holds
    /// nothing and has no accepted output, so it can neither send nor supply anything again.
    /// </summary>
    private static string OutputLimitedAttempt(string stage, string job) => $"""
        ({stage}.provider_id={job}.provider_id AND {stage}.governed AND {stage}.state={(int)ScheduledState.Completed}
            AND {stage}.reason={(int)SchedulingReason.None} AND {stage}.terminal_confirmed AND {stage}.claims=1
            AND EXISTS (SELECT FROM accounting.settlement_events limited WHERE limited.job_id={stage}.job_id AND limited.terminal_confirmed)
            AND NOT EXISTS (SELECT FROM accounting.settlement_events other WHERE other.job_id={stage}.job_id AND other.terminal_confirmed
                AND other.evidence_reference IS DISTINCT FROM 'build-output-limit:' || replace({stage}.dispatch_id::text, '-', ''))
            AND NOT EXISTS (SELECT FROM accounting.resource_reservations held WHERE held.job_id={stage}.job_id AND held.held_amount<>0)
            AND NOT EXISTS (SELECT FROM orchestration.engineering_stage_outputs accepted WHERE accepted.job_id={stage}.job_id))
        """;

    /// <summary>
    /// A Build run waiting, uncancelled, to retry a sent stage attempt whose outcome is unresolved. Its job is Queued,
    /// governed and never claimed, dispatched or leased; its lifecycle is at or before a provider stage; it holds,
    /// settles and publishes nothing itself; each stage attempt is either Completed, confirmed and terminally settled
    /// for this provider with nothing held, or an unresolved personal subscription request, and at least one is
    /// unresolved. The scheduler cannot retry that request without an explicitly authorized recovery, which follows an
    /// admitted stage renewal proving continuity under the new qualification, and no later stage can start before it
    /// settles. The request stays uncertain, counted at its full assumed ceiling, and its sender claim still refuses a
    /// second send.
    /// </summary>
    private static string RecoverableUncertainRun(string job, string provider, Guid owner, Guid workspace,
        PersonalOutputAdmission policy) => $$"""
        ({{job}}.state={{(int)ScheduledState.Queued}} AND {{job}}.governed AND {{OnlyReleasedClaims(job)}}
            AND {{job}}.dispatch_id IS NULL AND {{job}}.lease_token IS NULL AND NOT {{job}}.terminal_confirmed
            AND {{job}}.work_reference NOT LIKE 'v02-stage:%'
            AND EXISTS (SELECT FROM orchestration.engineering_run_intents i
                JOIN orchestration.engineering_source_baselines b USING(workspace_id,run_id)
                JOIN orchestration.engineering_runs run ON run.run_id=i.run_id
                WHERE i.run_id={{job}}.job_id
                  AND i.workspace_id='{{workspace:D}}' AND i.principal_id='{{owner:D}}'
                  AND i.mode={{(int)Confluxor.Core.Workflows.WorkflowMode.Build}}
                  AND i.source_kind='remote-git' AND run.policy_digest IS NOT NULL
                  AND {{InterruptedLifecycle("run")}})
            AND EXISTS (SELECT FROM orchestration.scheduled_jobs unresolved
                WHERE starts_with(unresolved.work_reference, 'v02-stage:' || replace({{job}}.job_id::text, '-', '') || ':')
                  AND {{UnresolvedSubscriptionStage("unresolved", provider, owner, workspace, policy)}})
            AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs stage
                WHERE starts_with(stage.work_reference, 'v02-stage:' || replace({{job}}.job_id::text, '-', '') || ':')
                  AND NOT (stage.provider_id={{job}}.provider_id AND stage.governed
                      AND stage.state={{(int)ScheduledState.Completed}} AND stage.terminal_confirmed
                      AND stage.dispatch_id IS NOT NULL
                      AND EXISTS (SELECT FROM accounting.settlement_events settled
                          WHERE settled.job_id=stage.job_id AND settled.terminal_confirmed)
                      AND NOT EXISTS (SELECT FROM accounting.resource_reservations held
                          WHERE held.job_id=stage.job_id AND held.held_amount<>0))
                  AND NOT ({{UnresolvedSubscriptionStage("stage", provider, owner, workspace, policy)}}))
            AND NOT EXISTS (SELECT FROM accounting.settlement_events own WHERE own.job_id={{job}}.job_id)
            AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents own WHERE own.job_id={{job}}.job_id))
        """;

    /// <summary>A lifecycle stopped at or before a provider stage, directly or through a non-integrity block.</summary>
    private static string InterruptedLifecycle(string run)
    {
        var provider = string.Join(", ", new[] { BuildRunState.Admitted, BuildRunState.SourceSealed,
            BuildRunState.Authoring, BuildRunState.Reviewing, BuildRunState.Revising }.Select(state => (int)state));
        var reasons = string.Join(", ", new[] { BuildReasonCode.AuthorityRevoked, BuildReasonCode.RunDeadlineExceeded,
            BuildReasonCode.BudgetExhausted, BuildReasonCode.AuthorityRenewalPending, BuildReasonCode.ResourceBusy,
            BuildReasonCode.AwaitingOperator, BuildReasonCode.UncertainDispatch, BuildReasonCode.ExecutionDeadlineExceeded,
            BuildReasonCode.CoordinationDeadlineExceeded, BuildReasonCode.BaseAdvanced, BuildReasonCode.TaskExecutionConflict,
            BuildReasonCode.SourceChanged }.Select(reason => (int)reason));
        return $"""
            ({run}.state IN ({provider}) OR {run}.state={(int)BuildRunState.Blocked}
                AND {run}.resume_to IN ({provider}) AND {run}.blocked_reason IN ({reasons}))
            """;
    }

    /// <summary>
    /// A sent personal subscription request whose outcome is unknown: the sender recorded no outcome, so the
    /// scheduler kept it uncertain and settled each token reservation at its assumed ceiling. It holds nothing,
    /// reports no usage, is terminally settled by nothing, and was never adopted by a successor.
    /// </summary>
    private static string UnresolvedSubscriptionStage(string stage, string provider, Guid owner, Guid workspace,
        PersonalOutputAdmission policy)
    {
        var tokens = $"{(int)ResourceKind.InputTokens}, {(int)ResourceKind.OutputTokens}, {(int)ResourceKind.TotalTokens}";
        var occupancy = $"{(int)ResourceKind.ConcurrentExecutions}, {(int)ResourceKind.LocalComputeSlots}";
        return $$"""
            ({{stage}}.provider_id='{{provider}}' AND {{stage}}.governed AND {{stage}}.funding={{(int)ExecutionFunding.Subscription}}
                AND {{stage}}.state={{(int)ScheduledState.ReconciliationRequired}}
                AND {{stage}}.reason={{(int)SchedulingReason.UncertainDispatch}} AND {{stage}}.claims=1
                AND NOT {{stage}}.terminal_confirmed AND {{stage}}.dispatch_id IS NOT NULL AND {{stage}}.lease_token IS NOT NULL
                AND {{stage}}.lease_expires_at <= clock_timestamp()
                AND {{stage}}.work_reference ~ '^v02-stage:[a-f0-9]{32}:[a-f0-9]{32}:[a-z]+(-[a-z]+(-[2-8])?)?:[a-fA-F0-9]{64}$'
                AND EXISTS (SELECT FROM orchestration.clarification_events sent
                    WHERE sent.job_id={{stage}}.job_id AND sent.event_kind={{(int)ClarificationEventKind.Dispatched}}
                      AND sent.job_version=(SELECT max(latest.job_version) FROM orchestration.clarification_events latest
                          WHERE latest.job_id={{stage}}.job_id)
                      AND sent.payload->'PersonalProviderManagedSubscription'='true'::jsonb
                      AND sent.payload#>>'{ProviderDispatch,FundingAuthority}' IS NULL
                      AND sent.payload->'ProviderDispatch' @> jsonb_build_object(
                          'Workspace','{{workspace:D}}','Principal','{{owner:D}}','Job',{{stage}}.job_id,
                          'Dispatch',{{stage}}.dispatch_id,'LeaseEpoch',{{stage}}.lease_epoch,'Provider',{{stage}}.provider_id,
                          'WorkRevision',{{stage}}.work_version,'Funding',{{(int)ExecutionFunding.Subscription}})
                      AND sent.payload#>>'{ProviderDispatch,ReservationDigest}'=(
                          SELECT upper(encode(sha256(convert_to('orchestrix-provider-reservations-v1' || chr(10) ||
                              string_agg(replace(a.account_id::text, '-', '') || ':' || a.resource_kind || ':' ||
                                  coalesce(a.currency, '') || ':' || coalesce(a.quota_window, '') || ':' ||
                                  trim_scale(r.reserved_amount)::text || chr(10), '' ORDER BY a.account_id), 'UTF8')), 'hex'))
                          FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
                          WHERE r.job_id={{stage}}.job_id AND r.lease_epoch={{stage}}.lease_epoch))
                AND (SELECT count(DISTINCT a.scope) FROM accounting.resource_reservations r
                        JOIN accounting.capacity_accounts a USING (account_id)
                        WHERE r.job_id={{stage}}.job_id AND r.lease_epoch={{stage}}.lease_epoch
                          AND a.resource_kind={{(int)ResourceKind.OutputTokens}} AND r.reserved_amount>0
                          AND r.settlement_basis={{(int)BuildSettlementBasis.AssumedCeiling}}
                          AND (a.scope={{(int)CapacityScope.Global}} AND a.account_id='{{policy.GlobalAccount:D}}'
                               OR a.scope={{(int)CapacityScope.Provider}} AND a.account_id='{{policy.ProviderAccount:D}}'
                                  AND a.scope_id={{stage}}.provider_id))=2
                AND NOT EXISTS (SELECT FROM accounting.resource_reservations r
                    JOIN accounting.capacity_accounts a USING (account_id)
                    WHERE r.job_id={{stage}}.job_id AND NOT (r.lease_epoch={{stage}}.lease_epoch AND r.held_amount=0 AND (
                        a.resource_kind IN ({{tokens}}) AND r.reserved_amount>0 AND r.actual_amount IS NULL
                            AND r.settlement_basis={{(int)BuildSettlementBasis.AssumedCeiling}}
                        OR a.resource_kind IN ({{occupancy}}) AND r.actual_amount=0
                        OR a.resource_kind NOT IN ({{tokens}}, {{occupancy}}) AND r.reserved_amount=0
                            AND coalesce(r.actual_amount, 0)=0)))
                AND NOT EXISTS (SELECT FROM accounting.settlement_events e WHERE e.job_id={{stage}}.job_id
                    AND (e.terminal_confirmed OR EXISTS (SELECT FROM jsonb_array_elements(e.observations) observation
                        WHERE observation->>'Amount' IS NOT NULL
                            AND (observation#>>'{Resource,Kind}' IS DISTINCT FROM '{{(int)ResourceKind.MemberAllowanceUsd}}'
                                 OR observation->>'Amount'<>'0'))))
                AND NOT EXISTS (SELECT FROM orchestration.legacy_build_author_adoptions adopted
                    WHERE {{stage}}.job_id IN (adopted.author_job, adopted.review_job)))
            """;
    }

    private static string AcceptedAuthorHistory(string provider, Guid owner, Guid workspace, AcceptedAuthorRebind accepted) => $$"""
        IF NOT EXISTS (
            SELECT 1
            FROM orchestration.engineering_run_intents i
            JOIN orchestration.engineering_source_baselines b USING(workspace_id, run_id)
            JOIN orchestration.scheduled_jobs p ON p.job_id=i.run_id
            JOIN orchestration.scheduled_jobs j ON j.job_id='{{accepted.Author.Job:D}}'
            CROSS JOIN LATERAL (
                SELECT e.payload FROM orchestration.clarification_events e
                WHERE e.job_id=p.job_id ORDER BY e.job_version DESC LIMIT 1
            ) root
            CROSS JOIN LATERAL (
                SELECT e.payload FROM orchestration.clarification_events e
                WHERE e.job_id=j.job_id ORDER BY e.job_version DESC LIMIT 1
            ) author
            CROSS JOIN LATERAL (
                SELECT bool_and(r.held_amount=r.reserved_amount AND r.actual_amount IS NULL) AS intact,
                    count(DISTINCT (a.scope,a.resource_kind)) FILTER (
                        WHERE (a.scope=0 OR a.scope=1 AND a.scope_id=j.provider_id)
                        AND (a.resource_kind=5 AND r.held_amount>0 OR a.resource_kind=9 AND r.held_amount=1)) AS required,
                    upper(encode(sha256(convert_to('orchestrix-provider-reservations-v1' || chr(10) ||
                        string_agg(replace(a.account_id::text, '-', '') || ':' || a.resource_kind || ':' ||
                            coalesce(a.currency, '') || ':' || coalesce(a.quota_window, '') || ':' ||
                            trim_scale(r.reserved_amount)::text || chr(10), '' ORDER BY a.account_id), 'UTF8')), 'hex')) AS digest
                FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING(account_id)
                WHERE r.job_id=j.job_id AND r.lease_epoch=j.lease_epoch
            ) held
            WHERE i.workspace_id='{{workspace:D}}' AND i.principal_id='{{owner:D}}'
                AND i.operation_id='{{accepted.Operation:D}}' AND i.run_id='{{accepted.Run:D}}'
                AND i.mode={{(int)Confluxor.Core.Workflows.WorkflowMode.Build}} AND i.source_kind='remote-git'
                AND b.repository_id=i.repository_id AND b.source_policy=i.source_policy
                AND b.artifact_digest='{{accepted.SourceDigest}}'
                AND p.provider_id='{{provider}}' AND p.governed AND p.state={{(int)ScheduledState.Queued}}
                AND p.claims=0 AND p.dispatch_id IS NULL AND p.lease_token IS NULL AND NOT p.terminal_confirmed
                AND root.payload#>>'{Inputs,EngineeringIntent,Intent,Operation}'=i.operation_id::text
                AND root.payload#>>'{Inputs,EngineeringIntent,Source,Digest}'=b.artifact_digest
                AND root.payload#>>'{Inputs,EngineeringIntent,RouteVersion}'='{{accepted.Author.PreviousQualification}}'
                AND root.payload#>>'{Inputs,EngineeringIntent,AuthorRecovery}' IS NULL
                AND j.provider_id=p.provider_id AND j.task_key=p.task_key AND j.work_version=p.work_version
                AND j.work_reference LIKE 'v02-stage:' || replace(p.job_id::text, '-', '') || ':' ||
                    replace(root.payload->>'Id', '-', '') || ':author:%'
                AND j.dispatch_id='{{accepted.Author.Dispatch:D}}' AND j.governed AND j.funding=1
                AND j.state={{(int)ScheduledState.ReconciliationRequired}} AND j.reason={{(int)SchedulingReason.UncertainDispatch}}
                AND j.claims=1 AND NOT j.terminal_confirmed AND j.lease_expires_at <= clock_timestamp()
                AND author.payload->'PersonalProviderManagedSubscription'='true'::jsonb
                AND coalesce(author.payload->'RetainsEngineeringOutput', 'false'::jsonb)='false'::jsonb
                AND author.payload->'ProviderDispatch' @> jsonb_build_object(
                    'Workspace','{{workspace:D}}','Principal','{{owner:D}}','Job',j.job_id,'Dispatch',j.dispatch_id,
                    'LeaseEpoch',j.lease_epoch,'Provider',j.provider_id,'WorkRevision',j.work_version,
                    'Qualification','{{accepted.Author.PreviousQualification}}','Funding',1)
                AND held.intact AND held.required=4 AND held.digest=author.payload#>>'{ProviderDispatch,ReservationDigest}'
                AND NOT EXISTS (SELECT FROM accounting.settlement_events e WHERE e.job_id=j.job_id
                    AND (e.terminal_confirmed OR EXISTS (SELECT FROM jsonb_array_elements(e.observations) observation
                        WHERE observation->>'Amount' IS NOT NULL
                            AND (observation#>>'{Resource,Kind}' IS DISTINCT FROM '11' OR observation->>'Amount'<>'0'))))
                AND NOT EXISTS (SELECT FROM orchestration.scheduled_jobs child WHERE child.job_id<>j.job_id
                    AND child.work_reference LIKE 'v02-stage:' || replace(p.job_id::text, '-', '') || ':%')
                AND NOT EXISTS (SELECT FROM orchestration.draft_publication_intents d WHERE d.job_id=p.job_id)
        ) THEN
            RAISE EXCEPTION 'Subscription sender history does not match the accepted author rebind proof';
        END IF;
        """;

    [SupportedOSPlatform("macos")]
    private static async Task ConfigureSubscriptionSender(string bin, string databaseDirectory, string backup,
        Guid deployment, Guid workspace, string provider, string qualification, Guid epoch, bool rehearsal,
        Func<string>? prepareVerifier, bool? authorityEnabled, CancellationToken token,
        string? previousQualification = null, PersonalQualificationQuarantine[]? quarantines = null, AcceptedAuthorRebind? accepted = null,
        PersonalOutputAdmission? mixed = null, bool installed = false)
    {
        const string login = SubscriptionSender;
        if (workspace == Guid.Empty || epoch == Guid.Empty || qualification.Length != 64 ||
            !qualification.All(char.IsAsciiHexDigit) ||
            previousQualification is not null && (previousQualification.Length != 64 ||
                !previousQualification.All(char.IsAsciiHexDigit) ||
                previousQualification.Equals(qualification, StringComparison.OrdinalIgnoreCase)) ||
            provider.Length is < 1 or > 128 ||
            !char.IsAsciiLetterOrDigit(provider[0]) ||
            provider.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or ':' or '/' or '-')))
            throw new LocalSetupException("Invalid subscription sender scope.");

        bin = await Find(bin, token);
        if (!PostgreSqlMountedCredential.ValidDirectory(backup) || backup == databaseDirectory ||
            backup.StartsWith(databaseDirectory + "/", StringComparison.Ordinal) ||
            databaseDirectory.StartsWith(backup + "/", StringComparison.Ordinal) ||
            File.GetUnixFileMode(backup) != DirectoryMode)
            throw new LocalSetupException("Select an exact private cold database copy outside the active database directory.");
        for (var ancestor = new DirectoryInfo(backup); ancestor is not null; ancestor = ancestor.Parent)
            if (!ancestor.Exists || ancestor.LinkTarget is not null)
                throw new LocalSetupException("The cold backup must be in a physical directory.");
        await RequireExactColdCopy(databaseDirectory, backup, token);
        foreach (var directory in new[] { databaseDirectory, backup })
        {
            if (HasPostmasterFile(directory) || Directory.EnumerateFileSystemEntries(Path.Combine(directory, "pg_tblspc")).Any() ||
                await Process(Path.Combine(bin, "pg_controldata"), [directory], token) is not { Code: 0 } control ||
                !control.Output.Split('\n').Any(line => line.StartsWith("Database cluster state:", StringComparison.Ordinal) &&
                    line.Split(':', 2)[1].Trim() == "shut down") ||
                (await Process(Path.Combine(bin, "pg_checksums"), ["--check", "-D", directory], token)).Code != 0)
                throw new LocalSetupException("The database and backup must both be cold and pass page checksums.");
        }
        var database = (rehearsal ? Identity.Test : Identity.Production).Database;
        const string dispatch = "orchestration.read_subscription_sender_dispatch(uuid,uuid,text,text,uuid,uuid,bigint,uuid,uuid,text,text,text,text,timestamptz)";
        var exact = $"""
            deployment_id='{deployment:D}' AND workspace_id='{workspace:D}' AND provider_ref='{provider}'
            AND qualification_sha256='{qualification}' AND authority_epoch='{epoch:D}'
            """;
        var requiredState = authorityEnabled == true ? "enabled" : "NOT enabled";
        var selectedScope = $"{exact} AND {requiredState}";
        var loginVerifier = prepareVerifier?.Invoke();
        var narrow = $"""
            NOT rolsuper AND NOT rolcreaterole AND NOT rolcreatedb AND NOT rolreplication
            AND NOT rolbypassrls AND NOT rolinherit AND rolconnlimit=2
            AND NOT EXISTS (SELECT FROM pg_auth_members WHERE member=pg_roles.oid OR roleid=pg_roles.oid)
            AND NOT has_table_privilege(rolname,'orchestration.subscription_sender_authority','SELECT,INSERT,UPDATE,DELETE')
            AND NOT has_table_privilege(rolname,'orchestration.scheduler_state','SELECT,INSERT,UPDATE,DELETE')
            AND has_database_privilege(rolname,'{database}','CONNECT')
            AND has_schema_privilege(rolname,'orchestration','USAGE')
            AND has_function_privilege(rolname,'{dispatch}','EXECUTE')
            """;
        var loginReady = authorityEnabled is not null || previousQualification is not null ? "rolcanlogin" : loginVerifier is null ? "NOT rolcanlogin" :
            $"rolcanlogin AND EXISTS (SELECT FROM pg_authid WHERE oid=pg_roles.oid AND rolpassword='{loginVerifier}')";
        var enroll = $"""
            IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname='{login}')
                AND NOT EXISTS (SELECT FROM orchestration.subscription_sender_authority WHERE login_role='{login}') THEN
                CREATE ROLE {login} NOLOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS CONNECTION LIMIT 2;
                GRANT CONNECT ON DATABASE {database} TO {login};
                GRANT USAGE ON SCHEMA orchestration TO {login};
                GRANT EXECUTE ON FUNCTION {dispatch} TO {login};
                INSERT INTO orchestration.subscription_sender_authority
                    (login_role,deployment_id,workspace_id,provider_ref,qualification_sha256,authority_epoch,enabled)
                    VALUES ('{login}','{deployment:D}','{workspace:D}','{provider}','{qualification}','{epoch:D}',false);
            END IF;
            """;
        var change = loginVerifier is null ? enroll : $"""
            IF EXISTS (SELECT FROM orchestration.subscription_sender_authority WHERE login_role='{login}' AND {selectedScope})
                AND EXISTS (SELECT FROM pg_roles WHERE rolname='{login}' AND NOT rolcanlogin AND {narrow}) THEN
                ALTER ROLE {login} LOGIN PASSWORD '{loginVerifier}';
            END IF;
            """;
        if (installed)
            change = $"""
                IF EXISTS (SELECT FROM orchestration.subscription_sender_authority WHERE login_role='{login}'
                    AND (enabled OR deployment_id<>'{deployment:D}' OR workspace_id<>'{workspace:D}')) THEN
                    RAISE EXCEPTION 'Conflicting installed sender authority';
                END IF;
                {enroll}
                IF EXISTS (SELECT FROM orchestration.subscription_sender_authority WHERE login_role='{login}' AND NOT ({exact})) THEN
                    IF EXISTS (SELECT FROM orchestration.subscription_sender_authority a
                        JOIN orchestration.scheduled_jobs j ON j.provider_id IN (a.provider_ref,'{provider}')
                        WHERE a.login_role='{login}') THEN
                        RAISE EXCEPTION 'Subscription sender has scheduler history';
                    END IF;
                    UPDATE orchestration.subscription_sender_authority
                    SET provider_ref='{provider}', qualification_sha256='{qualification}', authority_epoch='{epoch:D}'
                    WHERE login_role='{login}' AND NOT enabled AND deployment_id='{deployment:D}' AND workspace_id='{workspace:D}';
                END IF;
                IF EXISTS (SELECT FROM orchestration.subscription_sender_authority WHERE login_role='{login}' AND {selectedScope})
                    AND EXISTS (SELECT FROM pg_roles WHERE rolname='{login}' AND {narrow}) THEN
                    ALTER ROLE {login} LOGIN PASSWORD '{loginVerifier}';
                END IF;
                """;
        if (authorityEnabled is not null)
            change = $"""
                UPDATE orchestration.subscription_sender_authority SET enabled={authorityEnabled.Value.ToString().ToLowerInvariant()}
                WHERE login_role='{login}' AND {exact} AND NOT ({requiredState})
                    AND EXISTS (SELECT FROM pg_roles WHERE rolname='{login}' AND {narrow} AND {loginReady});
                """;
        if (previousQualification is not null)
        {
            var historyGuard = quarantines is null ? $"""
                IF EXISTS (SELECT FROM orchestration.scheduled_jobs WHERE provider_id='{provider}') THEN
                    RAISE EXCEPTION 'Subscription sender has scheduler history';
                END IF;
                """ : QuarantinedSubscriptionHistory(provider, deployment, workspace, quarantines, accepted, mixed);
            change = $"""
                {historyGuard}
                UPDATE orchestration.subscription_sender_authority
                SET qualification_sha256='{qualification}'
                WHERE login_role='{login}' AND deployment_id='{deployment:D}' AND workspace_id='{workspace:D}'
                    AND provider_ref='{provider}' AND authority_epoch='{epoch:D}' AND NOT enabled
                    AND qualification_sha256='{previousQualification}'
                    AND EXISTS (SELECT FROM pg_roles WHERE rolname='{login}' AND {narrow} AND {loginReady});
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'Previous disabled subscription qualification does not match';
                END IF;
                """;
        }
        var transaction = $"""
            DO $enroll$ BEGIN
                PERFORM singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE;
                IF NOT FOUND OR NOT EXISTS (SELECT FROM orchestration.personal_workspace
                    WHERE singleton AND workspace_id='{workspace:D}' AND owner_id='{deployment:D}') THEN
                    RAISE EXCEPTION 'Personal owner and workspace required';
                END IF;
                {change}
                IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname='{login}' AND {narrow} AND {loginReady})
                    OR NOT EXISTS (SELECT FROM orchestration.subscription_sender_authority WHERE login_role='{login}' AND {selectedScope}) THEN
                    RAISE EXCEPTION 'Conflicting subscription sender enrollment';
                END IF;
            END $enroll$;
            """;
        var readback = $"""
            SELECT CASE WHEN EXISTS (SELECT FROM orchestration.personal_workspace WHERE singleton
                    AND workspace_id='{workspace:D}' AND owner_id='{deployment:D}')
                AND EXISTS (SELECT FROM pg_roles WHERE rolname='{login}' AND {narrow} AND {loginReady})
                AND EXISTS (SELECT FROM orchestration.subscription_sender_authority WHERE login_role='{login}' AND {selectedScope})
                THEN 'scope_exact' ELSE 'refused' END AS enrollment_result;
            """;
        var mutation = transaction.ReplaceLineEndings(" ") + "\n" + readback.ReplaceLineEndings(" ") + "\n";
        if (installed || previousQualification is not null)
            mutation = "BEGIN;\n" + mutation + "COMMIT;\n";
        var operation = await Process(Path.Combine(bin, "postgres"), ["--single", "-D", databaseDirectory, database],
            token, mutation);
        if (operation.Code != 0 || !operation.Output.Contains("enrollment_result = \"scope_exact\"", StringComparison.Ordinal) ||
            HasPostmasterFile(databaseDirectory) ||
            (await Process(Path.Combine(bin, "pg_checksums"), ["--check", "-D", databaseDirectory], token)).Code != 0)
            throw new LocalSetupException("Sender authority was not verified. Keep the profile stopped and preserve its cold backup.");
    }

    private static async Task RequireExactColdCopy(string source, string backup, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var files = new List<string>();
        var copies = Directory.EnumerateFileSystemEntries(backup).ToDictionary(path => Path.GetFileName(path)!, StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFileSystemEntries(source))
        {
            if (!copies.Remove(Path.GetFileName(path), out var copy))
                throw new LocalSetupException("The cold backup differs from the selected database.");
            var attributes = File.GetAttributes(path);
            if (attributes != File.GetAttributes(copy) || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new LocalSetupException("The cold backup must contain physical files and directories.");
            if ((attributes & FileAttributes.Directory) != 0)
            {
                await RequireExactColdCopy(path, copy, token);
                continue;
            }
            files.Add(path);
            files.Add(copy);
            using var original = File.OpenRead(path);
            using var saved = File.OpenRead(copy);
            if (original.Length != saved.Length || !SHA256.HashData(original).AsSpan().SequenceEqual(SHA256.HashData(saved)))
                throw new LocalSetupException("The cold backup differs from the selected database.");
        }
        if (copies.Count != 0)
            throw new LocalSetupException("The cold backup differs from the selected database.");
        foreach (var batch in files.Chunk(128))
        {
            var links = await Process("/usr/bin/stat", ["-f", "%l", .. batch], token);
            var counts = links.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (links.Code != 0 || counts.Length != batch.Length || counts.Any(count => count != "1"))
                throw new LocalSetupException("The cold backup and database must have independent file links.");
        }
    }

    internal static bool HasPostmasterFile(string directory)
    {
        var file = new FileInfo(Path.Combine(directory, "postmaster.pid"));
        return file.Exists || file.LinkTarget is not null;
    }

    internal static int? ReadPostmasterPid(string directory, int port)
    {
        var state = ReadPostmasterFile(directory);
        return state is null ? null : ParsePostmasterPid(state, directory, port);
    }

    private static string? ReadPostmasterFile(string directory)
    {
        if (!HasPostmasterFile(directory)) return null;
        var path = Path.Combine(directory, "postmaster.pid");
        Span<byte> data = stackalloc byte[8193];
        try
        {
            if (new FileInfo(path).Length == 0) return null;
            var length = PostgreSqlMountedCredential.ReadListenerKey(path, data);
            return System.Text.Encoding.UTF8.GetString(data[..length]);
        }
        catch (Exception error) when ((error is IOException or InvalidOperationException) && !HasPostmasterFile(directory))
        { return null; }
    }

    internal static async Task WaitForPostmasterReady(string directory, int port, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var state = ReadPostmasterFile(directory);
                if (state?.Split('\n') is { Length: >= 9 } lines &&
                    lines[7].TrimEnd() == "ready")
                {
                    _ = ParsePostmasterPid(state, directory, port);
                    return;
                }
                await Task.Delay(100, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new LocalSetupException("The private PostgreSQL postmaster did not report ready. Inspect the PostgreSQL service log in the selected local profile before retrying.");
        }
    }

    internal static int ParsePostmasterPid(string value, string directory, int port)
    {
        var lines = value.Split('\n');
        if (lines.Length < 5 || !int.TryParse(lines[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
            pid <= 1 || lines[1] != directory ||
            !int.TryParse(lines[3], NumberStyles.None, CultureInfo.InvariantCulture, out var actualPort) || actualPort != port)
            throw new LocalSetupException("The PostgreSQL PID file does not identify the prepared private cluster. Preserve it for diagnosis.");
        return pid;
    }

    internal static async Task RequestSmartShutdown(string bin, string directory, CancellationToken token)
    {
        var tool = Path.Combine(bin, "pg_ctl");
        if (!File.Exists(tool) || await Process(tool, ["-D", directory, "-m", "smart", "-t", "30", "-w", "stop"], token)
            is not { Code: 0 })
            throw new LocalSetupException("PostgreSQL did not complete smart shutdown. Preserve the cluster and inspect its private log.");
    }

    internal static async Task<string> Find(string? bin, CancellationToken token)
    {
        bin ??= "/opt/homebrew/opt/postgresql@17/bin";
        if (!PostgreSqlMountedCredential.ValidDirectory(bin) || !Directory.Exists(bin) ||
            bin.Any(character => character is '"' or '\'' or '\\'))
            throw new LocalSetupException("PostgreSQL 17 was not found. Install the approved PostgreSQL 17 distribution or supply its absolute bin directory.");
        foreach (var tool in new[] { "postgres", "initdb", "pg_ctl", "psql" })
        {
            var executable = Path.Combine(bin, tool);
            if (!File.Exists(executable))
                throw new LocalSetupException("The selected PostgreSQL 17 binary directory is incomplete.");
            var (code, version) = await Process(executable, ["--version"], token);
            if (code != 0 || !version.StartsWith($"{tool} (PostgreSQL) 17.", StringComparison.Ordinal))
                throw new LocalSetupException("The selected executable is not PostgreSQL 17.");
        }
        return bin;
    }

    [SupportedOSPlatform("macos")]
    internal static async Task Prepare(string root, string bin, int port, CancellationToken token, bool rehearsal = false)
    {
        var roles = rehearsal ? Identity.Test : Identity.Production;
        var connectionLimit = rehearsal ? 10 : 20;
        var directory = Path.Combine(root, "postgres");
        var runtime = Path.Combine(root, "runtime");
        var migration = Path.Combine(root, "migration");
        Directory.CreateDirectory(runtime, DirectoryMode);
        Directory.CreateDirectory(migration, DirectoryMode);
        var runtimePassword = RandomSecret();
        var migrationPassword = RandomSecret();
        WritePrivate(Path.Combine(runtime, RuntimeCredential(rehearsal)), runtimePassword);
        WritePrivate(Path.Combine(migration, MigrationCredential(rehearsal)), migrationPassword);
        var adminPassword = RandomSecret();
        var bootstrapPassword = Path.Combine(root, "bootstrap-password");
        var bootstrapPassfile = Path.Combine(root, "bootstrap-passfile");
        var hba = Path.Combine(directory, "pg_hba.conf");
        var logfile = Path.Combine(root, "postgres-setup.log");
        var startAttempted = false;
        try
        {
            WritePrivate(bootstrapPassword, adminPassword + "\n");
            WritePrivate(bootstrapPassfile, FormattableString.Invariant($"{Loopback}:{port}:*:{Admin}:{adminPassword}\n"));
            WritePrivate(logfile, "");
            await Command("initdb",
                ["--pgdata", directory, "--username", Admin, "--no-locale", "--encoding=UTF8",
                    "--auth-local=reject", "--auth-host=scram-sha-256", "--data-checksums", "--pwfile", bootstrapPassword],
                "PostgreSQL could not initialize its new private cluster.");
            File.Delete(bootstrapPassword);
            File.AppendAllText(Path.Combine(directory, "postgresql.conf"), FormattableString.Invariant($"""

                listen_addresses = '{Loopback}'
                port = {port}
                unix_socket_directories = ''
                ssl = on
                ssl_cert_file = '../postgres.pem'
                ssl_key_file = '../postgres.key'
                ssl_min_protocol_version = 'TLSv1.2'
                password_encryption = 'scram-sha-256'
                log_statement = 'none'
                log_min_error_statement = 'panic'
                """) + "\n");
            File.WriteAllText(hba, $"hostssl all {Admin} {Loopback}/32 scram-sha-256\n" + RuntimeHba());
            startAttempted = true;
            await Command("pg_ctl", ["-D", directory, "-l", logfile, "-t", "30", "-w", "start"],
                "The new private PostgreSQL cluster could not start. Inspect postgres-setup.log.");
            await Sql("postgres", $"""
                BEGIN;
                CREATE ROLE {roles.Owner} NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS;
                CREATE ROLE {roles.Migrator} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS CONNECTION LIMIT 3 PASSWORD '{migrationPassword}';
                CREATE ROLE {roles.Runtime} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS CONNECTION LIMIT {connectionLimit} PASSWORD '{runtimePassword}';
                GRANT {roles.Owner} TO {roles.Migrator} WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;
                COMMIT;
                CREATE DATABASE {roles.Database} OWNER {roles.Owner} TEMPLATE template0 ALLOW_CONNECTIONS false;
                SET ROLE {roles.Owner};
                REVOKE ALL ON DATABASE {roles.Database} FROM PUBLIC;
                GRANT CONNECT ON DATABASE {roles.Database} TO {roles.Migrator}, {roles.Runtime};
                ALTER DATABASE {roles.Database} ALLOW_CONNECTIONS true;
                """);
            await Sql(roles.Database, $"""
                SET ROLE {roles.Owner};
                REVOKE ALL ON SCHEMA public FROM PUBLIC;
                """);
            // Keep a separately authenticated migration login and remove the setup administrator from runtime ingress.
            File.WriteAllText(hba, RuntimeHba());
            await Command("pg_ctl", ["-D", directory, "reload"], "PostgreSQL could not remove setup-only ingress.");
            await Migrate(root, port, token, rehearsal);
            await VerifyRuntime(root, port, token, wait: false, rehearsal: rehearsal);
        }
        finally
        {
            try
            {
                if (startAttempted && File.Exists(Path.Combine(directory, "postmaster.pid")))
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var result = await Process(Path.Combine(bin, "pg_ctl"),
                        ["-D", directory, "-m", "fast", "-t", "30", "-w", "stop"], cleanup.Token);
                    if (result.Code != 0)
                        throw new LocalSetupException("The private setup database could not be confirmed stopped. Inspect postgres-setup.log and preserve the directory.");
                }
            }
            finally
            {
                File.Delete(bootstrapPassword);
                File.Delete(bootstrapPassfile);
            }
        }

        string RuntimeHba() =>
            $"hostssl {roles.Database} {roles.Migrator},{roles.Runtime} {Loopback}/32 scram-sha-256\n" +
            "local all all reject\nhost all all 0.0.0.0/0 reject\nhost all all ::/0 reject\n";

        async Task Command(string tool, string[] arguments, string failure)
        {
            if ((await Process(Path.Combine(bin, tool), arguments, token)).Code != 0)
                throw new LocalSetupException(failure);
        }

        async Task Sql(string database, string statement)
        {
            var environment = new Dictionary<string, string>
            {
                ["PGSSLMODE"] = "verify-full",
                ["PGSSLROOTCERT"] = Path.Combine(root, "postgres-ca.pem"),
                ["PGREQUIREAUTH"] = "scram-sha-256",
                ["PGPASSFILE"] = bootstrapPassfile,
                ["PGCONNECT_TIMEOUT"] = "5",
            };
            if ((await Process(Path.Combine(bin, "psql"), ["-Xwq", "-h", Loopback, "-p",
                    FormattableString.Invariant($"{port}"), "-U", Admin, "-d", database, "-v", "ON_ERROR_STOP=1", "-f", "-"],
                    token, statement, environment)).Code != 0)
                throw new LocalSetupException("PostgreSQL refused the fresh database or purpose-bound roles. Inspect postgres-setup.log.");
        }
    }

    private static async Task Migrate(string root, int port, CancellationToken token, bool rehearsal)
    {
        AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
        var purpose = rehearsal ? PostgreSqlConnectionPurpose.TestMigration : PostgreSqlConnectionPurpose.ProductionMigration;
        var password = PostgreSqlMountedCredential.Read(Path.Combine(root, "migration"), MigrationCredential(rehearsal), token);
        await using var source = new PostgreSqlConnectionSource(Options(root, port, purpose), password);
        var migrations = new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1));
        var result = await migrations.RunAsync(source, new(MigrationAction.Apply, AllowMigration: true, AllowProduction: !rehearsal), token);
        if (result.Error != MigrationError.None)
            throw new LocalSetupException($"The isolated database migration stopped at {result.Error}. Preserve the private cluster before retrying.");
        result = await migrations.RunAsync(source, new(MigrationAction.Validate), token);
        if (result.Error != MigrationError.None)
            throw new LocalSetupException($"The isolated PostgreSQL migration lineage did not validate ({result.Error}). Preserve the private cluster.");
        if (result.Plan is null || result.Plan.Pending.Length != 0)
            throw new LocalSetupException("The isolated PostgreSQL migration plan is incomplete. Preserve the private cluster.");
    }

    internal static async Task VerifyRuntime(string root, int port, CancellationToken token, bool wait, bool rehearsal = false)
    {
        AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
        var purpose = rehearsal ? PostgreSqlConnectionPurpose.TestRuntime : PostgreSqlConnectionPurpose.ProductionRuntime;
        string password;
        try
        {
            password = PostgreSqlMountedCredential.Read(Path.Combine(root, "runtime"), RuntimeCredential(rehearsal), token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new LocalSetupException("PostgreSQL runtime credential custody could not be verified. Check the private runtime credential mount and its permissions.");
        }
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var source = new PostgreSqlConnectionSource(Options(root, port, purpose), password);
                await using var connection = await source.OpenConnectionAsync(token);
                return;
            }
            catch (Exception error) when (error is NpgsqlException or InvalidOperationException or SocketException or
                CryptographicException or AuthenticationException or IOException or UnauthorizedAccessException)
            {
                if (!wait || attempt == 9 || !ListenerUnavailable(error))
                    throw new LocalSetupException(RuntimeFailure(error));
                await Task.Delay(300, token);
            }
        }
    }

    internal static bool ListenerUnavailable(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
            switch (cause)
            {
                case PostgresException server: return server.SqlState == "57P03";
                case AuthenticationException or CryptographicException: return false;
                case SocketException or TimeoutException or EndOfStreamException: return true;
            }
        return false;
    }

    internal static string RuntimeFailure(Exception error)
    {
        if (error is PostgreSqlRuntimeBoundaryException boundary)
            return boundary.SessionRejected
                ? "PostgreSQL refused the expected runtime session or role privileges. Preserve the private cluster for diagnosis."
                : "PostgreSQL rejected the expected portable catalog, schema grants or governance objects. Preserve the private cluster for diagnosis.";

        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is AuthenticationException or CryptographicException)
                return "PostgreSQL TLS verification failed. Check the private PostgreSQL certificate and loopback trust anchor.";
            if (cause is PostgresException server)
                return server.SqlState switch
                {
                    "28000" or "28P01" => "PostgreSQL refused runtime authentication. Check the private role and credential mount.",
                    "42501" or "3D000" => "PostgreSQL refused access to the intended database. Check the private database and runtime grants.",
                    "57P03" => "PostgreSQL is not yet accepting runtime connections. Inspect the private PostgreSQL log.",
                    _ => "PostgreSQL returned an error during runtime verification. Inspect the private PostgreSQL log.",
                };
        }
        return ListenerUnavailable(error)
            ? "PostgreSQL did not accept a loopback connection. Inspect the PostgreSQL service log in the selected local profile for a launch or startup failure."
            : "PostgreSQL connection configuration or verification failed. Inspect the private PostgreSQL log and runtime profile.";
    }

    private static PostgreSqlConnectionOptions Options(string root, int port, PostgreSqlConnectionPurpose purpose)
    {
        var (database, user) = Identity.GetConnectionIdentity(purpose);
        return new(purpose, PostgreSqlTlsMode.VerifyFull, Identity, PostgreSqlMigrationLineage.PortableV1)
        {
            Host = Loopback, Port = port, Database = database, Username = user,
            RootCertificateFile = Path.Combine(root, "postgres-ca.pem"), ConnectionTimeoutSeconds = 2,
            RequireDecisionRetention = purpose is PostgreSqlConnectionPurpose.ProductionRuntime or PostgreSqlConnectionPurpose.TestRuntime,
            RequireGovernanceArchive = purpose is PostgreSqlConnectionPurpose.ProductionRuntime or PostgreSqlConnectionPurpose.TestRuntime,
        };
    }
}
