#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj

using System.Collections.Immutable;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;
using NpgsqlTypes;

if (args is not [var portText, var anchor] || !int.TryParse(portText, out var port) ||
    port is < 1024 or > 65535 or 60012 || !Path.IsPathFullyQualified(anchor) ||
    Console.ReadLine() is not { Length: >= 24 } password)
    throw new ArgumentException("Provide a disposable loopback PostgreSQL port, trust anchor and test password.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = deadline.Token;
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Open(PostgreSqlConnectionPurpose purpose, string username) =>
    new(new(purpose, PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
    {
        Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = username, RootCertificateFile = anchor
    }, password);
await using (var migration = Open(PostgreSqlConnectionPurpose.TestMigration, identity.Test.Migrator))
{
    var outcome = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
        .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true), token);
    if (outcome.Error != MigrationError.None) throw new InvalidOperationException("Disposable migration failed.");
}
await using var runtime = Open(PostgreSqlConnectionPurpose.TestRuntime, identity.Test.Runtime);
var store = new PostgreSqlOrchestrationPersistence(runtime);
var now = DateTimeOffset.UtcNow;
var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var sourceKey = new WorkSourceKey(workspace, Guid.NewGuid(), "4242");
var task = await store.TransactAsync(tx =>
{
    Require(tx.BootstrapWorkspace(workspace, actor) == SchedulingStatus.Applied, "workspace");
    tx.ConfigureWorkSources([new(sourceKey, "fixture-source", TimeSpan.FromMinutes(30), [actor])]);
    var issue = new SourceIssue("123", "9", "https://fixture.invalid/issues/9", now, now, "fixture-v1",
        "Synthetic acceptance", "Fixture data", "open", ["42"]);
    Require(tx.ApplyWorkSourcePage(sourceKey, actor, 0, new([issue]), now, null) == SchedulingStatus.Applied, "source");
    Require(tx.SetSourceMapping(sourceKey, actor, "42", actor, 1) == SchedulingStatus.Applied, "mapping");
    return tx.Snapshot.WorkSources.Single().Tasks.Single();
}, token);
var project = (await store.CreateEngineeringProjectAsync(workspace, actor, Guid.NewGuid(), "Fixture export",
    EngineeringProjectVisibility.Personal, () => true, token)).Project ?? throw new InvalidOperationException("project");
var pin = new string('a', 64);
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), pin), Guid.NewGuid(), "remote-git", pin, pin, sourceKey);
var profile = (await store.SaveEngineeringCodeProfileAsync(workspace, project.Id, actor, null, Guid.NewGuid(), 0,
    "Fixture Build", policy.Binding, false, () => true, token)).Profile ?? throw new InvalidOperationException("profile");
var authority = await store.ReadBacklogAuthorityAsync(workspace, task.Id, actor, token) ??
    throw new InvalidOperationException("backlog authority");
var intent = (await store.CreateEngineeringRunIntentAsync(workspace, actor,
    new(Guid.NewGuid(), project.Id, profile.Id, profile.Revision, WorkflowMode.Build, task.Id, authority.Scope.Revision, null),
    _ => policy, () => true, token)).Intent ?? throw new InvalidOperationException("intent");
var baseline = new EngineeringSourceBaseline(workspace, intent.Run, policy.Repository, pin, new string('b', 64));
Require(await store.SealEngineeringSourceAsync(intent, baseline, (_, _) => policy, () => true, token) == baseline, "baseline");

// After real intake, seed only the terminal role observations needed by the delivery test.
// No provider, publication or file-export effect is used to construct these synthetic observations.
await using var connection = await runtime.OpenConnectionAsync(token);
var binding = new EngineeringIntentExecution(intent, baseline, new("fixture", "model"), pin, pin, 0);
var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false)
    .Select(role => new EngineeringStageGrant(role, "fixture", "model", ExecutionFunding.Local, 0, 1024))]);
var inputs = new ScheduledStepInputs(new(1, pin, "build", WorkflowMode.Build, [], []), authority, "fixture", [])
    { MembershipRevision = 1, StageGraph = graph, EngineeringIntent = binding, EngineeringPolicyDigest = pin };
var checkpoint = Guid.NewGuid();
var taskKey = Guid.NewGuid();
await Execute("INSERT INTO orchestration.tasks(task_key,task_id,project_id,registered_at) VALUES ($1,$2,$3,$4)",
    taskKey, intent.Task.ToString("D"), project.Id.ToString("D"), now);
var author = await Stage("author");
var review = await Stage("review");
var reference = "t04-candidate:" + new string('C', 64);
await Job(intent.Run, Guid.NewGuid(), "fixture-parent");
await Checkpoint(intent.Run, checkpoint, 1, ClarificationEventKind.Registered, inputs);
await Checkpoint(intent.Run, Guid.NewGuid(), 3, ClarificationEventKind.Dispatched, inputs);
await Settlement(intent.Run, reference);
var candidate = EngineeringCandidate.Capture(intent.Run, intent.TaskRevision,
    ImmutableDictionary<string, string>.Empty.Add(policy.Repository.ToString("D"), baseline.Digest),
    ["README.md"], "synthetic artifact bytes"u8, [new("protected", 0)], []) with
    { AuthorDispatch = author.Dispatch, ReviewDispatch = review.Dispatch };
Require(await store.RecordReviewAsync(new(workspace, intent.Task, intent.Run, review.Dispatch, candidate.DiffDigest,
    "accept", 0, 0, 0), token), "review");
var writes = 0;
int passed = 0;
var rows = await store.ReadPresentationRowsAsync(workspace, intent.Task, actor, intent.Run,
    EngineeringPresentationKind.Candidate, token);
Check(rows?.Binding.CandidateReference == reference && rows.Binding.ExpiresAt > now,
    "the mapped issue owner can locate its exact accepted imported candidate");
Check(await store.ReadPresentationRowsAsync(workspace, intent.Task, Guid.NewGuid(), intent.Run,
    EngineeringPresentationKind.Candidate, token) is null, "another principal cannot read the candidate");
Check(await store.ReadPresentationRowsAsync(workspace, intent.Task, actor, intent.Run,
    EngineeringPresentationKind.PublicationManifest, token) is null &&
    await store.ReadPublicationEvidenceAsync(workspace, intent.Task, actor, intent.Run,
        intent.TaskRevision, pin, token) is null, "the imported candidate cannot become publication evidence");
var presentation = new WorkspaceProjection.EngineeringRead(rows!.Binding) { Candidate = candidate };
Check(await Deliver(presentation) == SchedulingStatus.Applied && writes == 1,
    "exact accepted imported candidate metadata can reach the owner");
Check(await Deliver(presentation with { Candidate = null }) == SchedulingStatus.Denied &&
      await Deliver(presentation with { Candidate = candidate with { ReviewDispatch = Guid.NewGuid() } }) == SchedulingStatus.Denied &&
      writes == 1, "candidate delivery denies missing or substituted review evidence");
await Settlement(author.Id, $"Execution:{Guid.NewGuid():N}");
Check(await Deliver(presentation) == SchedulingStatus.Denied && writes == 1,
    "a conflicting terminal receipt blocks the candidate at response handoff");
Console.WriteLine($"PASS Imported candidate presentation ({passed} checks)");
return 0;

Task<SchedulingStatus> Deliver(WorkspaceProjection.EngineeringRead evidence) =>
    store.DeliverWorkspaceResponseAsync(actor, evidence, new byte[] { 1 }, () => true,
        _ => { writes++; return Task.CompletedTask; }, token);

async Task<(Guid Id, Guid Dispatch)> Stage(string role)
{
    var id = Guid.NewGuid();
    var dispatch = Guid.NewGuid();
    await Job(id, dispatch, $"v02-stage:{intent.Run:N}:{checkpoint:N}:{role}:{pin}");
    await Checkpoint(id, Guid.NewGuid(), 2, ClarificationEventKind.Dispatched, inputs with
        { Definition = inputs.Definition! with { Step = role, Mode = WorkflowMode.Analyze },
            StageGraph = null, EngineeringIntent = null });
    await Settlement(id, $"execution:{dispatch:N}");
    return (id, dispatch);
}

Task Job(Guid id, Guid dispatch, string reference) => Execute("""
    INSERT INTO orchestration.scheduled_jobs
      (job_id,task_key,provider_id,work_reference,work_version,format_version,funding,resource_bounds,
       requested_eligible_at,priority,maximum_claims,enqueued_at,state,claims,version,lease_owner,
       lease_token,lease_epoch,lease_expires_at,dispatch_id,terminal_confirmed,reason,governed)
    VALUES ($1,$2,'fixture',$3,$4,1,$5,'[]',$6,0,3,$6,$7,1,4,'fixture',$8,1,$6,$9,true,0,true)
    """, id, taskKey, reference, intent.TaskRevision, (short)ExecutionFunding.Local, now,
    (short)ScheduledState.Completed, Guid.NewGuid(), dispatch);

Task Checkpoint(Guid job, Guid id, long version, ClarificationEventKind kind, ScheduledStepInputs selected) =>
    Execute("""
        INSERT INTO orchestration.clarification_events(event_id,job_id,job_version,event_kind,payload)
        VALUES ($1,$2,$3,$4,$5)
        """, id, job, version, (short)kind,
        new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb,
            Value = JsonSerializer.Serialize(new ClarificationEvent(id, job, version, kind, now, actor, selected, [])) });

Task Settlement(Guid job, string reference) => Execute("""
    INSERT INTO accounting.settlement_events(event_id,job_id,format_version,terminal_confirmed,
        observations,evidence_reference,recorded_at) VALUES ($1,$2,1,true,'[]',$3,$4)
    """, Guid.NewGuid(), job, reference, now);

async Task Execute(string sql, params object[] arguments)
{
    await using var command = new NpgsqlCommand(sql, connection);
    foreach (var value in arguments)
        command.Parameters.Add(value is NpgsqlParameter parameter ? parameter : new NpgsqlParameter { Value = value });
    await command.ExecuteNonQueryAsync(token);
}

static void Require(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
}

void Check(bool condition, string label)
{
    Require(condition, label);
    passed++;
    Console.WriteLine("PASS " + label);
}
