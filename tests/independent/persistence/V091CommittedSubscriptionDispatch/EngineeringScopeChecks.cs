using System.Collections.Immutable;
using System.Text.Json;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Npgsql;

internal static class EngineeringScopeChecks
{
    internal static async Task RunAsync(Func<NpgsqlConnection> ownerConnection, Func<NpgsqlConnection> senderConnection,
        ProviderDispatchBinding binding, string task, Guid deployment, Guid authorityEpoch, CancellationToken token)
    {
        var project = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var policy = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var repository = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var parentCheckpoint = Guid.NewGuid();
        var digest = new string('a', 64);

        async Task Execute(string sql, params object[] values)
        {
            await using var connection = ownerConnection();
            await connection.OpenAsync(token);
            await using var transaction = await connection.BeginTransactionAsync(token);
            await using var fence = new NpgsqlCommand("""
                SET LOCAL ROLE orchestrix_test_owner;
                SELECT singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE
                """, connection, transaction);
            await fence.ExecuteNonQueryAsync(token);
            // Named parameters are remapped per statement in this synthetic multi-statement seed.
            var namedSql = System.Text.RegularExpressions.Regex.Replace(sql, @"\$(\d+)", "@p$1");
            await using var command = new NpgsqlCommand(namedSql, connection, transaction);
            for (var index = 0; index < values.Length; index++)
                command.Parameters.AddWithValue($"p{index + 1}", values[index]);
            await command.ExecuteNonQueryAsync(token);
            await transaction.CommitAsync(token);
        }

        async Task<JsonDocument?> Read()
        {
            await using var connection = senderConnection();
            await connection.OpenAsync(token);
            await using var transaction = await connection.BeginTransactionAsync(token);
            await using var command = new NpgsqlCommand("""
                SELECT evidence::text FROM orchestration.read_subscription_sender_dispatch(
                    $1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,clock_timestamp()+interval '12 seconds')
                """, connection, transaction);
            foreach (var value in new object[] { deployment, binding.Workspace, binding.Provider, binding.Qualification,
                authorityEpoch, binding.Job, binding.LeaseEpoch, binding.Dispatch, binding.Principal, binding.Model,
                task, binding.WorkRevision, binding.ReservationDigest })
                command.Parameters.Add(new NpgsqlParameter { Value = value });
            var result = await command.ExecuteScalarAsync(token) as string;
            await transaction.RollbackAsync(token);
            return result is null ? null : JsonDocument.Parse(result);
        }

        // Synthetic rows extend the exact committed job only inside this disposable database.
        // They exercise the read projection in isolation, without bypassing it for transport.
        var profilePolicy = new EngineeringProfilePolicy(new(policy, digest), repository,
            "local-directory", digest, digest, null);
        var admitted = new EngineeringRunIntent(binding.Workspace, binding.Principal, operation, project, profile, 1,
            Guid.Parse(task), binding.WorkRevision, false, binding.Job, WorkflowMode.Analyze, profilePolicy, digest);
        var admittedSource = new EngineeringSourceBaseline(binding.Workspace, binding.Job, repository, digest, digest);
        var intake = JsonSerializer.Serialize(new EngineeringIntentExecution(admitted, admittedSource,
            new(binding.Provider, binding.Model), "fixture", digest, 0));
        await Execute("""
            INSERT INTO orchestration.projects(project_id,registered_at) VALUES ($1::uuid::text,clock_timestamp());
            INSERT INTO orchestration.engineering_projects(workspace_id,project_id,owner_id,owner_revision,operation_id,display_name,visibility)
            VALUES ($2,$1,$3,2,$4,'Fixture projection',0);
            INSERT INTO orchestration.engineering_code_profiles(workspace_id,project_id,profile_id,revision,actor_id,
                operation_id,display_name,policy_id,policy_digest)
            VALUES ($2,$1,$5,1,$3,$4,'Fixture projection',$6,$7);
            INSERT INTO orchestration.engineering_run_intents(workspace_id,principal_id,operation_id,project_id,profile_id,
                profile_revision,task_id,task_revision,run_id,mode,repository_id,source_kind,source_policy,execution_policy,
                request_digest,prompt,created_at)
            VALUES ($2,$3,$4,$1,$5,1,$8,$9,$10,0,$11,'local-directory',$7,$7,$7,'synthetic fixture',clock_timestamp());
            INSERT INTO orchestration.engineering_source_baselines(workspace_id,run_id,repository_id,source_policy,artifact_digest)
            VALUES ($2,$10,$11,$7,$7);
            UPDATE orchestration.clarification_events
            SET payload=jsonb_set(payload,'{Inputs,EngineeringIntent}',$12::jsonb) WHERE job_id=$10;
            """, project, binding.Workspace, binding.Principal, operation, profile, policy, digest, Guid.Parse(task),
            binding.WorkRevision, binding.Job, repository, intake);
        using (var projected = await Read())
            Require(projected?.RootElement.GetProperty("Authority").GetProperty("Registered").GetProperty("Inputs")
                .GetProperty("EngineeringIntent").GetProperty("Intent").GetProperty("Operation").GetGuid() == operation);
        Console.WriteLine("PASS scoped direct engineering read revalidates recorded project, profile, intent and source");

        await Execute("""
            UPDATE orchestration.clarification_events
            SET payload=jsonb_set(payload,'{Version}',to_jsonb(job_version+1)) WHERE job_id=$1 AND event_kind=5
            """, binding.Job);
        using (var rejected = await Read()) Require(rejected is null);
        await Execute("""
            UPDATE orchestration.clarification_events
            SET payload=jsonb_set(payload,'{Version}',to_jsonb(job_version)) WHERE job_id=$1 AND event_kind=5
            """, binding.Job);
        Console.WriteLine("PASS registered row and payload version mismatch refuses the authority read");

        await Execute("UPDATE orchestration.clarification_events SET event_kind=6 WHERE job_id=$1 AND event_kind=7", binding.Job);
        using (var rejected = await Read()) Require(rejected is null);
        await Execute("UPDATE orchestration.clarification_events SET event_kind=7 WHERE job_id=$1 AND event_kind=6", binding.Job);
        Console.WriteLine("PASS latest row kind mismatch refuses the read without falling back to an older event");

        await using (var writer = ownerConnection())
        {
            await writer.OpenAsync(token);
            await using var transaction = await writer.BeginTransactionAsync(token);
            await using var fence = new NpgsqlCommand("""
                SET LOCAL ROLE orchestrix_test_owner;
                SELECT singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE
                """, writer, transaction);
            await fence.ExecuteNonQueryAsync(token);
            await using var mutation = new NpgsqlCommand("""
                UPDATE orchestration.clarification_events
                SET payload=jsonb_set(payload,'{Id}',to_jsonb($1::uuid)) WHERE job_id=$2 AND event_kind=7
                """, writer, transaction);
            mutation.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = Guid.NewGuid() });
            mutation.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = binding.Job });
            Require(await mutation.ExecuteNonQueryAsync(token) == 1);
            var competing = Read();
            await using var observer = ownerConnection();
            await observer.OpenAsync(token);
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(token);
            observation.CancelAfter(TimeSpan.FromSeconds(1));
            await using var waiting = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity a
                WHERE a.usename='v091_fixture_sender' AND $1=ANY(pg_blocking_pids(a.pid)))
                """, observer);
            waiting.Parameters.Add(new NpgsqlParameter<int> { TypedValue = writer.ProcessID });
            while (await waiting.ExecuteScalarAsync(observation.Token) is not true)
                await Task.Delay(15, observation.Token);
            Require(!competing.IsCompleted);
            await transaction.RollbackAsync(token);
            using var restored = await competing;
            Require(restored is not null);
        }
        Console.WriteLine("PASS scoped authority waits for an inconsistent checkpoint write and observes its coherent rollback");

        await Execute("""
            INSERT INTO orchestration.engineering_code_profiles(workspace_id,project_id,profile_id,revision,actor_id,
                operation_id,display_name,policy_id,policy_digest)
            VALUES ($1,$2,$3,2,$4,$5,'Changed fixture profile',$6,$7);
            """, binding.Workspace, project, profile, binding.Principal, Guid.NewGuid(), policy, digest);
        using (var rejected = await Read()) Require(rejected is null);
        await Execute("""
            UPDATE orchestration.clarification_events SET payload=payload #- '{Inputs,EngineeringIntent}' WHERE job_id=$1
            """, binding.Job);
        Console.WriteLine("PASS scoped direct engineering read refuses the previous profile revision");

        var sourceKey = new WorkSourceKey(binding.Workspace, Guid.NewGuid(), "fixture/repository");
        var now = DateTimeOffset.UtcNow;
        var mapped = new SourceAccountMapping("fixture-assignee", binding.Principal);
        var source = new WorkSourceState(new(sourceKey, "fixture", TimeSpan.FromMinutes(5), [binding.Principal]),
            new(FreshUntil: now.AddMinutes(5), Availability: IssueAvailability.Visible),
            [new(Guid.Parse(task), sourceKey, new("22", "FIX-22", "https://example.invalid/issues/22",
                now, now, "r1", "Fixture source", null, "open", ["fixture-assignee"]), 1, 1)],
            [mapped, new("other-account", Guid.NewGuid())], [], 1);
        await Execute("""
            INSERT INTO orchestration.work_sources(workspace_id,connection_id,container_id,payload) VALUES ($1,$2,$3,$4::jsonb)
            """, binding.Workspace, sourceKey.Connection, sourceKey.Container, JsonSerializer.Serialize(source));
        using (var projected = await Read())
        {
            Require(projected is not null);
            var authority = projected!.RootElement.GetProperty("Authority");
            var saved = authority.GetProperty("TaskSource").Deserialize<WorkSourceState>();
            var members = authority.GetProperty("Members").Deserialize<ImmutableArray<WorkspaceMembership>>();
            Require(saved is not null && saved.Mappings.SequenceEqual([mapped]) &&
                SchedulingTransaction.ResolveBacklogAuthority(binding.Workspace, Guid.Parse(task), binding.Principal,
                    saved, members, now) is not null);
        }
        Console.WriteLine("PASS scoped imported projection includes only the selected task's mappings and resolves current Core authority");

        await Execute("""
            UPDATE orchestration.work_sources SET payload=jsonb_set(payload,'{Enabled}','false'::jsonb)
            WHERE workspace_id=$1 AND connection_id=$2 AND container_id=$3
            """, binding.Workspace, sourceKey.Connection, sourceKey.Container);
        using (var projected = await Read())
        {
            if (projected is not null)
            {
                var authority = projected.RootElement.GetProperty("Authority");
                var saved = authority.GetProperty("TaskSource").Deserialize<WorkSourceState>();
                var members = authority.GetProperty("Members").Deserialize<ImmutableArray<WorkspaceMembership>>();
                Require(saved is { Enabled: false } && SchedulingTransaction.ResolveBacklogAuthority(binding.Workspace,
                    Guid.Parse(task), binding.Principal, saved, members, now) is null);
            }
        }
        Console.WriteLine("PASS retired imported source cannot supply current Core authority");

        await Execute("""
            DELETE FROM orchestration.work_sources WHERE workspace_id=$1 AND connection_id=$2 AND container_id=$3;
            INSERT INTO orchestration.scheduled_jobs(job_id,task_key,provider_id,work_reference,work_version,format_version,
                funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,eligible_at,state,
                claims,version,terminal_confirmed,reason,governed)
            SELECT $5,task_key,provider_id,'fixture-parent',work_version,format_version,4,resource_bounds,
                requested_eligible_at,priority,maximum_claims,enqueued_at,eligible_at,0,0,1,false,0,true
            FROM orchestration.scheduled_jobs WHERE job_id=$4;
            INSERT INTO orchestration.clarification_events(event_id,job_id,job_version,event_kind,payload)
            SELECT $6,$5,job_version,event_kind,payload || jsonb_build_object('Id',$6::uuid,'JobId',$5::uuid)
            FROM orchestration.clarification_events WHERE job_id=$4 AND event_kind=5;
            UPDATE orchestration.scheduled_jobs SET work_reference=$7 WHERE job_id=$4;
            """, binding.Workspace, sourceKey.Connection, sourceKey.Container, binding.Job, parent, parentCheckpoint,
            $"v02-stage:{parent:N}:{parentCheckpoint:N}:author:{digest}");
        using (var projected = await Read())
        {
            Require(projected is not null);
            var authority = projected!.RootElement.GetProperty("Authority");
            Require(authority.GetProperty("Parent").GetProperty("Work").GetProperty("Id").GetGuid() == parent &&
                authority.GetProperty("ParentCheckpoint").GetProperty("Id").GetGuid() == parentCheckpoint);
        }
        Console.WriteLine("PASS scoped generated projection reads its exact current parent and checkpoint");

        await Execute("""
            UPDATE orchestration.clarification_events SET payload=jsonb_set(payload,'{JobId}',to_jsonb($2::uuid))
            WHERE event_id=$1
            """, parentCheckpoint, Guid.NewGuid());
        using (var rejected = await Read()) Require(rejected is null);
        await Execute("""
            UPDATE orchestration.clarification_events SET payload=jsonb_set(payload,'{JobId}',to_jsonb(job_id))
            WHERE event_id=$1
            """, parentCheckpoint);
        Console.WriteLine("PASS parent row and payload job mismatch refuses the generated dispatch");

        await Execute("""
            INSERT INTO orchestration.clarification_events(event_id,job_id,job_version,event_kind,payload)
            SELECT $3,$1,job_version+1,7,
                payload || jsonb_build_object('Id',$3::uuid,'Version',job_version+1,'Kind',7)
            FROM orchestration.clarification_events WHERE event_id=$2;
            """, parent, parentCheckpoint, Guid.NewGuid());
        using (var rejected = await Read()) Require(rejected is null);
        Console.WriteLine("PASS advanced parent checkpoint denies the earlier generated dispatch");
        // Remove the synthetic projection-only rows before resuming the ordinary
        // scheduler fixture, which validates the complete durable state.
        await Execute("""
            UPDATE orchestration.scheduled_jobs SET work_reference='fixture' WHERE job_id=$1;
            DELETE FROM orchestration.clarification_events WHERE job_id=$2;
            DELETE FROM orchestration.scheduled_jobs WHERE job_id=$2;
            DELETE FROM orchestration.engineering_source_baselines WHERE run_id=$1;
            DELETE FROM orchestration.engineering_run_intents WHERE run_id=$1;
            DELETE FROM orchestration.engineering_code_profiles WHERE workspace_id=$3 AND project_id=$4;
            DELETE FROM orchestration.engineering_projects WHERE workspace_id=$3 AND project_id=$4;
            DELETE FROM orchestration.projects WHERE project_id=$4::uuid::text;
            """, binding.Job, parent, binding.Workspace, project);
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Scoped engineering projection fixture failed.");
    }
}
