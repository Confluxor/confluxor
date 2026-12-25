"""Issue #50 D3: one execution per imported task, with exactly one successor per task head.

The funded imported GitHub fixture admits an original Subscription Build R. Capacity stays available
throughout, so every refusal below must come from the task execution fence and not from funding.

While R is the admitted, unlaunched head:
* four concurrent successors of R, each with its own profile, admit exactly one successor S;
* duplicates without a predecessor, sequential and concurrent, and a second successor of R are refused
  with TaskExecutionConflict and roll back completely: no job, reservation, head change, supersession
  or checkpoint;
* R's continuation is fenced, and supersession leaves R's job, stage jobs and checkpoints unchanged.

S then executes its first stage. The fixture stops the process once that stage's output has settled,
which leaves S idle with lease-epoch reservations. A new process:
* replays S's operation without a new job and rejects the same operation with another predecessor;
* refuses a duplicate and a second successor of R;
* admits exactly one of four concurrent successors of the stopped S, while S's jobs, reservations and
  checkpoints stay byte-identical;
* then refuses sequential and concurrent duplicates and successors of the superseded R and S, and fences
  both R and S, once before and once after every stage grant of R, S and the new head has expired.
No provider is called after the restart. A gateway qualification must be current when a process
starts, so the restart comes before expiry. Stored admission decisions are read before any new grant
is issued, so expired grants cannot hide the fence. Once a run's grant can no longer cover an execution,
its continuation is refused as not current before the fence is reached, which is equally safe.
"""
from datetime import datetime, timedelta, timezone
import importlib.util
import json
from pathlib import Path
import subprocess
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
_spec = importlib.util.spec_from_file_location("successor_inflight", HERE / "test_personal_build_inflight_authority.py")
inflight = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(inflight)
funded = inflight.funded

# Every process must start within the qualification's 59 s subscription status window. Stage grants
# outlive it, so they expire while the restarted process is running. Until 30 s before expiry they still
# cover an execution, so the fence, not currency, refuses continuation of a superseded run.
GRANT_SECONDS = 150
EXECUTION_SECONDS = 30  # PersonalBuildLimits.Compatibility.ExecutionSeconds
RACERS = 4
CONFLICT = "Denied/TaskExecutionConflict"

HELPERS = r'''

// ---- Issue #50 D3: successor execution safety ----
Npgsql.NpgsqlConnection SuccessorDatabase() => new(new Npgsql.NpgsqlConnectionStringBuilder { Host = "127.0.0.1",
    Port = int.Parse(port), Database = deployment.Test.Database, Username = Env("PGUSER"), Password = password,
    SslMode = Npgsql.SslMode.Disable, Pooling = false }.ConnectionString);
async Task<string> SuccessorRead(string sql, params object[] values)
{
    await using var connection = SuccessorDatabase();
    await connection.OpenAsync(ct);
    await using var command = new Npgsql.NpgsqlCommand(sql, connection);
    foreach (var value in values) command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = value });
    return (await command.ExecuteScalarAsync(ct))?.ToString() ?? "";
}
// Every durable effect of an admission: jobs, reservations, the task head, supersessions and checkpoints.
Task<string> SuccessorState() => SuccessorRead("""
    SELECT concat_ws(' | ',
        (SELECT string_agg(row_to_json(j)::text, ',' ORDER BY j.job_id) FROM orchestration.scheduled_jobs j),
        (SELECT string_agg(row_to_json(r)::text, ',' ORDER BY r.job_id, r.lease_epoch, r.account_id)
            FROM accounting.resource_reservations r),
        (SELECT string_agg(row_to_json(h)::text, ',' ORDER BY h.task_key) FROM orchestration.engineering_task_heads h),
        (SELECT string_agg(row_to_json(s)::text, ',' ORDER BY s.predecessor_run)
            FROM orchestration.engineering_run_supersessions s),
        (SELECT count(*)::text FROM orchestration.clarification_events))
    """);
// One run's own rows: its job and stage jobs, their lease-epoch reservations and checkpoints.
const string SuccessorJobs = """
    (SELECT job_id FROM orchestration.scheduled_jobs WHERE job_id = $1 OR work_reference LIKE $2)
    """;
Task<string> SuccessorRun(Guid run) => SuccessorRead($"""
    SELECT concat_ws(' | ',
        (SELECT string_agg(row_to_json(j)::text, ',' ORDER BY j.job_id) FROM orchestration.scheduled_jobs j
            WHERE j.job_id IN {SuccessorJobs}),
        (SELECT string_agg(row_to_json(r)::text, ',' ORDER BY r.job_id, r.lease_epoch, r.account_id)
            FROM accounting.resource_reservations r WHERE r.job_id IN {SuccessorJobs}),
        (SELECT string_agg(row_to_json(c)::text, ',' ORDER BY c.event_id)
            FROM orchestration.clarification_events c WHERE c.job_id IN {SuccessorJobs}))
    """, run, $"v02-stage:{run:N}:%");
Task<string> SuccessorHolds(Guid run) => SuccessorRead(
    $"SELECT count(*) FROM accounting.resource_reservations WHERE job_id IN {SuccessorJobs}", run, $"v02-stage:{run:N}:%");
Task<string> SuccessorHead() => SuccessorRead("SELECT string_agg(run_id || ':' || version, ',') FROM orchestration.engineering_task_heads");
// Whether every stage grant recorded for the run has expired: "false", "true", or "" when none is recorded.
Task<string> SuccessorGrant(Guid run) => SuccessorRead($$"""
    SELECT (max(coalesce(payload#>>'{Inputs,StageGraph,QualifiedGrantExpiresAt}',
                         payload#>>'{inputs,stageGraph,qualifiedGrantExpiresAt}')::timestamptz) < clock_timestamp())::text
    FROM orchestration.clarification_events WHERE job_id IN {{SuccessorJobs}}
    """, run, $"v02-stage:{run:N}:%");
void SuccessorTrace(Dictionary<string, object?> row)
{
    row["utc"] = DateTimeOffset.UtcNow.ToString("O");
    Console.WriteLine("SUCCESSOR " + JsonSerializer.Serialize(row));
    Console.Out.Flush();
}
async Task<EngineeringCodeProfile> SuccessorProfile(string name) =>
    (await store.SaveEngineeringCodeProfileAsync(workspaceId, project, actor, null, Guid.NewGuid(), 0, name, policyBinding,
        false, Current, ct)).Profile ?? throw new InvalidOperationException("save " + name);
EngineeringRunIntentRequest SuccessorRequest(Guid id, Guid profile, long revision, Guid item, string itemRevision, Guid? predecessor) =>
    new(id, project, profile, revision, WorkflowMode.Build, item, itemRevision, null) { Supersedes = predecessor };
async Task<(EngineeringRunIntent? Intent, EngineeringSourceBaseline? Seal, string Created)> SuccessorPrepare(
    EngineeringRunIntentRequest request)
{
    var created = await store.CreateEngineeringRunIntentAsync(workspaceId, actor, request, Resolve, Current, ct);
    if (created is not { Status: SchedulingStatus.Applied, Intent: { } admissible })
        return (null, null, $"{created.Status}/{created.Reason}");
    var captured = await capture.CaptureRemoteAsync(admissible, allowLoopbackFixture: true, _ => Task.FromResult(true), ct,
        (await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, request.Operation, ResolveForProject, Current, ct))?.Instruction)
        ?? throw new InvalidOperationException("capture competing Build source");
    var sealedSource = await store.SealEngineeringSourceAsync(admissible, captured, ResolveForProject, Current, ct)
        ?? throw new InvalidOperationException("seal competing Build source");
    return (admissible, sealedSource, $"{created.Status}/{created.Reason}");
}
async Task<Dictionary<string, object?>> SuccessorSubmit(string label,
    (EngineeringRunIntent? Intent, EngineeringSourceBaseline? Seal, string Created) prepared)
{
    var row = new Dictionary<string, object?> { ["label"] = label, ["created"] = prepared.Created, ["job"] = false };
    if (prepared is not { Intent: { } submitted, Seal: { } sealedSource }) return row;
    row["run"] = submitted.Run;
    var result = await workflow.SubmitIntentAsync(submitted, sealedSource, Resolve, Current, ct);
    // The host-wide Docker readiness lock is not a duplicate fence. Resubmit until it is released.
    for (var retry = 0; retry < 10 && result.Reason == SchedulingReason.WorkUnavailable; retry++)
    {
        row.TryAdd("first", $"{result.Status}/{result.Reason}");
        await Task.Delay(300, ct);
        result = await workflow.SubmitIntentAsync(submitted, sealedSource, Resolve, Current, ct);
    }
    row["submitted"] = $"{result.Status}/{result.Reason}";
    row["job"] = result.Job is not null;
    row["refused"] = result.RefusedResource?.Kind.ToString();
    return row;
}
async Task<Dictionary<string, object?>> SuccessorAttempt(string label, EngineeringRunIntentRequest request)
{
    var before = await SuccessorState();
    var row = await SuccessorSubmit(label, await SuccessorPrepare(request));
    row["unchanged"] = before == await SuccessorState();
    SuccessorTrace(row);
    return row;
}
async Task<Dictionary<string, object?>[]> SuccessorConcurrent(string label, IReadOnlyList<EngineeringRunIntentRequest> requests)
{
    var before = await SuccessorState();
    var prepared = await Task.WhenAll(requests.Select(SuccessorPrepare));
    var rows = await Task.WhenAll(prepared.Select((item, index) => SuccessorSubmit($"{label}-{index}", item)));
    var unchanged = before == await SuccessorState();
    foreach (var row in rows)
    {
        row["unchanged"] = unchanged;
        SuccessorTrace(row);
    }
    return rows;
}
async Task SuccessorContinue(string label, Guid run, Guid item)
{
    var before = await SuccessorState();
    var (result, _) = await workflow.ContinueAsync(workspaceId, item, actor, run, ct, Current);
    SuccessorTrace(new() { ["label"] = label, ["submitted"] = $"{result.Status}/{result.Reason}",
        ["job"] = result.Job is not null, ["unchanged"] = before == await SuccessorState() });
}
'''

LAUNCH = r'''
    // ---- D3 launch: R, the admitted and unlaunched original Build, is the task head ----
    var original = intent.Run;
    var originalRun = await SuccessorRun(original);
    SuccessorTrace(new() { ["label"] = "original", ["run"] = original, ["head"] = await SuccessorHead(),
        ["holds"] = await SuccessorHolds(original), ["expired"] = await SuccessorGrant(original) });
    // A successor's profile must differ from its predecessor's, so each racer has its own profile.
    var racers = new List<EngineeringRunIntentRequest>();
    for (var index = 0; index < 4; index++)
    {
        var racer = await SuccessorProfile($"Successor profile {index}");
        racers.Add(SuccessorRequest(Guid.NewGuid(), racer.Id, racer.Revision, task.Id, task.Revision, original));
    }
    var jobsBefore = await SuccessorRead("SELECT count(*) FROM orchestration.scheduled_jobs");
    var raced = await SuccessorConcurrent("successor-race", racers);
    var winners = Enumerable.Range(0, raced.Length).Where(index => raced[index]["job"] is true).ToArray();
    Require(winners.Length == 1, $"exactly one concurrent successor ({winners.Length})");
    var winner = racers[winners[0]];
    var successor = (Guid)raced[winners[0]]["run"]!;
    SuccessorTrace(new() { ["label"] = "after-race", ["head"] = await SuccessorHead(), ["jobsBefore"] = jobsBefore,
        ["jobs"] = await SuccessorRead("SELECT count(*) FROM orchestration.scheduled_jobs"),
        ["supersessions"] = await SuccessorRead(
            "SELECT string_agg(predecessor_run || '>' || successor_run, ',') FROM orchestration.engineering_run_supersessions"),
        ["originalUnchanged"] = originalRun == await SuccessorRun(original) });
    var rival = await SuccessorProfile("Competing profile");
    await SuccessorAttempt("duplicate-same-profile",
        SuccessorRequest(Guid.NewGuid(), saved.Id, saved.Revision, task.Id, task.Revision, null));
    await SuccessorAttempt("duplicate-new-profile",
        SuccessorRequest(Guid.NewGuid(), rival.Id, rival.Revision, task.Id, task.Revision, null));
    await SuccessorConcurrent("duplicate-race", [.. Enumerable.Range(0, 4).Select(_ =>
        SuccessorRequest(Guid.NewGuid(), rival.Id, rival.Revision, task.Id, task.Revision, null))]);
    var second = await SuccessorProfile("Second successor profile");
    await SuccessorAttempt("second-successor",
        SuccessorRequest(Guid.NewGuid(), second.Id, second.Revision, task.Id, task.Revision, original));
    Require(await SuccessorRead("""
        SELECT EXISTS (SELECT FROM observability.operational_events
            WHERE kind = 'security-decision' AND reason = 17 AND governance->>'request' = $1)
        """, racers.First(request => request != winner).Operation.ToString("D")) == "True",
        "a losing successor persists its exact TaskExecutionConflict governance reason");
    await SuccessorContinue("fenced-original", original, task.Id);
    File.WriteAllText(Env("FIXTURE_SUCCESSOR_STATE"), JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["original"] = original.ToString("D"), ["successor"] = successor.ToString("D"),
        ["operation"] = winner.Operation.ToString("D"), ["profile"] = winner.Profile.ToString("D"),
        ["revision"] = winner.ProfileRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["originalRun"] = originalRun
    }));
    SuccessorTrace(new() { ["label"] = "launch", ["originalUnchanged"] = originalRun == await SuccessorRun(original) });
    // S executes its first stage. The fixture stops this process once that output has settled (exit 73).
    var (launched, _) = await workflow.ContinueAsync(workspaceId, task.Id, actor, successor, ct, Current);
    throw new InvalidOperationException($"Fixture failed at successor launch ({launched.Status}/{launched.Reason})");
'''

RESTART = r'''if (action == "successor-restart")
{
    // ---- D3 restart: a new process after S stopped mid-stage, then expiry of every stage grant ----
    var recorded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Env("FIXTURE_SUCCESSOR_STATE")))!;
    var original = Guid.Parse(recorded["original"]);
    var successor = Guid.Parse(recorded["successor"]);
    var replayed = Guid.Parse(recorded["operation"]);
    var replayProfile = Guid.Parse(recorded["profile"]);
    var replayRevision = long.Parse(recorded["revision"], System.Globalization.CultureInfo.InvariantCulture);
    var task = await store.TransactAsync(tx => tx.ReadBacklog(workspaceId, actor, Guid.Empty, 20)!.Value
        .Single(item => item.Source == scope), ct);
    var restarted = await SuccessorState();
    var successorRun = await SuccessorRun(successor);
    SuccessorTrace(new() { ["label"] = "restart", ["head"] = await SuccessorHead(),
        ["originalUnchanged"] = recorded["originalRun"] == await SuccessorRun(original),
        ["holds"] = await SuccessorHolds(original), ["successorHolds"] = await SuccessorHolds(successor),
        ["expired"] = await SuccessorGrant(original), ["successorExpired"] = await SuccessorGrant(successor) });
    var jobsBefore = long.Parse(await SuccessorRead("SELECT count(*) FROM orchestration.scheduled_jobs"));
    var replay = await store.CreateEngineeringRunIntentAsync(workspaceId, actor,
        SuccessorRequest(replayed, replayProfile, replayRevision, task.Id, task.Revision, original), Resolve, Current, ct);
    var acquired = await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, replayed, ResolveForProject, Current, ct);
    var resubmitted = acquired is { Baseline: { } replaySource }
        ? await workflow.SubmitIntentAsync(acquired.Intent, replaySource, Resolve, Current, ct) : null;
    SuccessorTrace(new() { ["label"] = "replay", ["created"] = $"{replay.Status}/{replay.Reason}",
        ["sameRun"] = replay.Intent?.Run == successor,
        ["submitted"] = resubmitted is null ? null : $"{resubmitted.Status}/{resubmitted.Reason}",
        ["newJobs"] = long.Parse(await SuccessorRead("SELECT count(*) FROM orchestration.scheduled_jobs")) - jobsBefore });
    var mismatch = await store.CreateEngineeringRunIntentAsync(workspaceId, actor,
        SuccessorRequest(replayed, replayProfile, replayRevision, task.Id, task.Revision, null), Resolve, Current, ct);
    SuccessorTrace(new() { ["label"] = "replay-mismatch", ["created"] = $"{mismatch.Status}/{mismatch.Reason}" });
    var later = await SuccessorProfile("Restarted competing profile");
    await SuccessorAttempt("restart-duplicate",
        SuccessorRequest(Guid.NewGuid(), later.Id, later.Revision, task.Id, task.Revision, null));
    await SuccessorAttempt("restart-second-successor",
        SuccessorRequest(Guid.NewGuid(), later.Id, later.Revision, task.Id, task.Revision, original));
    // S stopped after its settled first stage, so it is idle and may be superseded exactly once.
    var restartRace = await SuccessorConcurrent("restart-successor-race", [.. Enumerable.Range(0, 4).Select(_ =>
        SuccessorRequest(Guid.NewGuid(), later.Id, later.Revision, task.Id, task.Revision, successor))]);
    var restartWinners = restartRace.Where(row => row["job"] is true).ToArray();
    Require(restartWinners.Length == 1, $"exactly one successor of the stopped successor ({restartWinners.Length})");
    var head = (Guid)restartWinners[0]["run"]!;
    SuccessorTrace(new() { ["label"] = "after-restart-race", ["run"] = head, ["head"] = await SuccessorHead(),
        ["supersessions"] = await SuccessorRead(
            "SELECT string_agg(predecessor_run || '>' || successor_run, ',') FROM orchestration.engineering_run_supersessions"),
        ["successorUnchanged"] = successorRun == await SuccessorRun(successor),
        ["successorHolds"] = await SuccessorHolds(successor) });
    var settled = await SuccessorState();
    async Task Refuse(string phase)
    {
        await SuccessorAttempt($"{phase}-duplicate",
            SuccessorRequest(Guid.NewGuid(), later.Id, later.Revision, task.Id, task.Revision, null));
        await SuccessorConcurrent($"{phase}-race", [.. Enumerable.Range(0, 4).Select(_ =>
            SuccessorRequest(Guid.NewGuid(), later.Id, later.Revision, task.Id, task.Revision, null))]);
        await SuccessorAttempt($"{phase}-superseded-successor",
            SuccessorRequest(Guid.NewGuid(), later.Id, later.Revision, task.Id, task.Revision, successor));
        await SuccessorAttempt($"{phase}-second-successor",
            SuccessorRequest(Guid.NewGuid(), later.Id, later.Revision, task.Id, task.Revision, original));
        await SuccessorContinue($"{phase}-fenced-original", original, task.Id);
        await SuccessorContinue($"{phase}-fenced-successor", successor, task.Id);
    }
    await Refuse("superseded");
    // Wait until every recorded stage grant of R, S and the new head has expired, then refuse and fence again.
    async Task<bool> Expired() => await SuccessorGrant(original) == "true" && await SuccessorGrant(successor) == "true" &&
        await SuccessorGrant(head) == "true";
    for (var wait = 0; wait < 330 && !await Expired(); wait++)
        await Task.Delay(500, ct);
    SuccessorTrace(new() { ["label"] = "expired", ["expired"] = await SuccessorGrant(original),
        ["successorExpired"] = await SuccessorGrant(successor), ["headExpired"] = await SuccessorGrant(head) });
    await Refuse("expired");
    SuccessorTrace(new() { ["label"] = "restart-end", ["unchanged"] = settled == await SuccessorState(),
        ["successorUnchanged"] = successorRun == await SuccessorRun(successor),
        ["successorHolds"] = await SuccessorHolds(successor),
        ["originalUnchanged"] = recorded["originalRun"] == await SuccessorRun(original) });
    return 0;
}
'''


def successor_driver():
    driver = "using System.Collections.Generic;\n" + funded.DRIVER
    scope = 'var scope = Resolve(policyBinding)?.WorkSource ?? throw new InvalidOperationException("resolve fixture WorkSource");'
    driver = inflight._replace_once(driver, scope, scope + HELPERS)
    launch = '\n    var (returned, _) = await workflow.ContinueAsync(workspaceId, task.Id, actor, intent.Run, ct, Current);'
    driver = inflight._replace_once(driver, launch, LAUNCH + launch)
    # Only a Build with a sealed policy may dispatch. Its driver stops before the first dispatch, which the launch replaces.
    driver = inflight._replace_once(driver,
        '    if (intent.Policy.BuildPolicy is not null) return 76; // Restart once before the first author dispatch.\n', '')
    export = 'var acquisition = await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, operation, ResolveForProject'
    return inflight._replace_once(driver, export, RESTART + export)


class _Stopped(Exception):
    pass


class ImportedBuildSuccessorSafety(funded.FundedImportedBuild):
    test_subscription = None
    test_metered_monetary = None

    class Runtime(inflight.InflightRuntime):  # Nested, so unittest does not collect its inherited tests.
        @classmethod
        def prepare(cls, case):
            # The funded Subscription driver with the D3 checks, not the personal catalogue composition.
            with patch.object(funded, "DRIVER", successor_driver()):
                super(inflight.InflightRuntime, cls).prepare(case)

        @classmethod
        def prepare_databases(cls):
            count = len(list(inflight.MIGRATIONS.glob("portable.*.sql")))
            if f"Enumerable.Range(1001, {count})" in inflight.SEED_PROJECT.with_name("Program.cs").read_text():
                super(inflight.InflightRuntime, cls).prepare_databases()  # The tracked seed is current.
            else:
                super().prepare_databases()  # A private seed copy with the current migration inventory.

    def funded_qualification(self, funding, provider, endpoint, der):
        env, evidence, _ = super().funded_qualification(funding, provider, endpoint, der)
        self.grant_expires = datetime.now(timezone.utc) + timedelta(seconds=GRANT_SECONDS)
        return env, evidence, self.grant_expires.isoformat()

    def funded_recipient(self, funding, provider, calls, failures):
        self.recipient_calls = calls
        return super().funded_recipient(funding, provider, calls, failures)

    def test_one_successor_durable_refusal_restart_and_expired_grants(self):
        runtime, results = self.runtime, {}
        command = runtime.command

        def launch_then_restart(tool, *arguments, **options):
            # Reuse the funded fixture's whole setup. Its execute step becomes the D3 launch, followed at
            # once by a new process.
            if tool != "dotnet" or arguments[1:2] != ("execute",):
                return command(tool, *arguments, **options)
            options["env"] = {**options["env"], "FIXTURE_SUCCESSOR_STATE": str(self.local / "successor-state.json")}
            results["launch"] = command(tool, *arguments, **options)
            results["calls"] = len(self.recipient_calls)
            if results["launch"].returncode == 73:
                results["started"] = GRANT_SECONDS - (self.grant_expires - datetime.now(timezone.utc)).total_seconds()
                # The restart outlives the stage grants, so it is bounded by the driver's own 3 minute token.
                results["restart"] = subprocess.run(
                    [runtime.tools[tool], arguments[0], "successor-restart", *arguments[2:]], input=options["data"],
                    text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=options["env"], timeout=200)
                runtime.record(f"{tool}: exit {results['restart'].returncode}", "")
            raise _Stopped

        with patch.object(runtime, "command", launch_then_restart), self.assertRaises(_Stopped):
            self.run_build("Subscription", "fixture-subscription", 0, durable=True)
        stages = inflight.InflightScenario.stages
        self.assertEqual(73, results["launch"].returncode, stages(results["launch"].stdout))
        # The restarted process loads the same gateway qualification, so it must start within its 59 s status.
        self.assertEqual(0, results["restart"].returncode,
                         [f"restart {results['started']:.0f}s after qualification", *stages(results["restart"].stdout)])
        rows = {}
        for line in (results["launch"].stdout + results["restart"].stdout).splitlines():
            if line.startswith("SUCCESSOR "):
                row = json.loads(line[len("SUCCESSOR "):])
                rows[row["label"]] = row
        refusals = []

        def refused(label):
            row = rows[label]
            self.assertIn(CONFLICT, (row["created"], row.get("submitted")), row)
            self.assertFalse(row["job"], row)
            self.assertIsNone(row.get("refused"), row)  # Not a capacity refusal.
            self.assertTrue(row["unchanged"], row)  # Rolled back: no job, reservation, head, supersession or checkpoint.
            refusals.append(label)

        covered = self.grant_expires - timedelta(seconds=EXECUTION_SECONDS)

        def fenced(label):
            row = rows[label]
            self.assertEqual((False, True), (row["job"], row["unchanged"]), row)
            if datetime.fromisoformat(row["utc"]) < covered - timedelta(seconds=2):
                self.assertEqual(CONFLICT, row["submitted"], (row, covered))  # The run is current: the fence refuses.
            else:
                self.assertTrue(row["submitted"] == CONFLICT or row["submitted"].startswith("NotFound/"), (row, covered))

        original = rows["original"]
        self.assertEqual((f"{original['run']}:1", "0", "false"), (original["head"], original["holds"], original["expired"]))

        race = [rows[f"successor-race-{index}"] for index in range(RACERS)]
        admitted = [row for row in race if row["job"]]
        self.assertEqual(1, len(admitted), race)
        self.assertEqual("Applied/None", admitted[0]["submitted"])
        successor = admitted[0]["run"]
        for row in race:
            if row is not admitted[0]:
                self.assertIn(CONFLICT, (row["created"], row.get("submitted")), row)
                self.assertFalse(row["job"], row)
                self.assertIn(row.get("first"), (None, "Denied/WorkUnavailable"), row)
                refusals.append(row["label"])
        after = rows["after-race"]
        self.assertEqual(f"{successor}:2", after["head"])
        self.assertEqual(f"{original['run']}>{successor}", after["supersessions"])
        self.assertEqual(int(after["jobsBefore"]) + 1, int(after["jobs"]))
        self.assertTrue(after["originalUnchanged"], "supersession changed R's job, stage jobs or checkpoints")

        for label in ["duplicate-same-profile", "duplicate-new-profile", "second-successor",
                      *(f"duplicate-race-{index}" for index in range(RACERS))]:
            refused(label)
        fenced("fenced-original")
        self.assertTrue(rows["launch"]["originalUnchanged"])
        self.assertEqual(1, results["calls"])  # S's first stage reached the synthetic recipient once.

        restart = rows["restart"]
        self.assertEqual((f"{successor}:2", True, "0", "false", "false"),
                         (restart["head"], restart["originalUnchanged"], restart["holds"], restart["expired"],
                          restart["successorExpired"]))
        self.assertGreater(int(restart["successorHolds"]), 0)  # S's lease-epoch reservations from the stopped process.
        replay = rows["replay"]
        self.assertTrue(replay["created"].startswith("AlreadyApplied/"), replay)
        self.assertEqual((True, "AlreadyApplied/Replay", 0), (replay["sameRun"], replay["submitted"], replay["newJobs"]))
        self.assertTrue(rows["replay-mismatch"]["created"].startswith("Conflict/"), rows["replay-mismatch"])
        refused("restart-duplicate")
        refused("restart-second-successor")

        race = [rows[f"restart-successor-race-{index}"] for index in range(RACERS)]
        admitted = [row for row in race if row["job"]]
        self.assertEqual(1, len(admitted), race)
        self.assertEqual("Applied/None", admitted[0]["submitted"])
        for row in race:
            if row is not admitted[0]:
                self.assertIn(CONFLICT, (row["created"], row.get("submitted")), row)
                self.assertFalse(row["job"], row)
                refusals.append(row["label"])
        head = admitted[0]["run"]
        superseded = rows["after-restart-race"]
        self.assertEqual(f"{head}:3", superseded["head"])
        self.assertEqual({f"{original['run']}>{successor}", f"{successor}>{head}"}, set(superseded["supersessions"].split(",")))
        # R7: superseding the stopped S leaves its jobs, lease-epoch reservations and checkpoints unchanged.
        self.assertEqual((True, restart["successorHolds"]), (superseded["successorUnchanged"], superseded["successorHolds"]))
        for phase in ("superseded", "expired"):
            for label in [f"{phase}-duplicate", f"{phase}-superseded-successor", f"{phase}-second-successor",
                          *(f"{phase}-race-{index}" for index in range(RACERS))]:
                refused(label)
            fenced(f"{phase}-fenced-original")
            fenced(f"{phase}-fenced-successor")  # R4: the stopped S cannot resume once superseded.
        self.assertEqual(("true", "true", "true"),
                         tuple(rows["expired"][key] for key in ("expired", "successorExpired", "headExpired")))
        end = rows["restart-end"]
        self.assertEqual((True, True, True, restart["successorHolds"]),
                         (end["unchanged"], end["successorUnchanged"], end["originalUnchanged"], end["successorHolds"]), end)
        self.assertEqual(1, len(self.recipient_calls))  # The restart called no provider.
        print(f"D3: one of {RACERS} concurrent successors admitted twice, before launch and after restart; "
              f"{len(refusals)} competitors refused with TaskExecutionConflict and rolled back; R and S fenced; "
              f"S's {restart['successorHolds']} reservations preserved across supersession and stage-grant expiry "
              f"(restart {results['started']:.0f}s after qualification)", flush=True)


if __name__ == "__main__":
    unittest.main()
