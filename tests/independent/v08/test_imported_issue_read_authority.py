"""Let only the person behind an imported task make Confluxor read its issue again."""
import importlib.util
import json
from pathlib import Path
import unittest

HERE = Path(__file__).resolve().parent
_SPEC = importlib.util.spec_from_file_location("issue_read_base", HERE / "test_imported_issue_isolation.py")
isolation = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(isolation)
qualified = isolation.qualified

# Asks the real rule in PostgreSQL directly, below the approve and publish routes.
DRIVER = r'''
using System;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Worker.WorkSources;

string Setting(string name) => Environment.GetEnvironmentVariable("CONFLUXOR_MANAGEMENT_" + name)!;
if (args is ["other-source"])
{
    // An imported task that its requester may no longer act on, from a source that is not GitHub.
    var other = WorkSourceConfiguration.Load(Setting("WORK_SOURCES"), new HttpClient(), _ => null, TimeProvider.System).ToArray();
    var stored = DispatchProxy.Create<IStore, StoredIssue>();
    ((StoredIssue)(object)stored).Issue = new(other.Single().Registration.Key, new(), null);
    Console.WriteLine(await new WorkSourceBacklog(stored, other, TimeProvider.System)
        .CheckAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, () => true, default,
            issue => Console.WriteLine("A draft would link to " + issue)));
    return 0;
}
if (args is not [var port, var workspaceText, var taskText, var ownerText, .. var actors] ||
    !WorkSourceConfiguration.SelectMacTlsBackend(Environment.GetEnvironmentVariable)) return 2;
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
var ct = timeout.Token;
var deployment = PostgreSqlDeploymentIdentity.Orchestrix;
await using var database = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, deployment, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = int.Parse(port), Database = deployment.Test.Database,
    Username = deployment.Test.Runtime, ApplicationName = "IssueReadAuthority"
}, Console.ReadLine()!);
var store = new PostgreSqlOrchestrationPersistence(database);
using var fixture = new WorkSourceLoopbackFixture(Setting("WORK_SOURCE_FIXTURE_FILE"), Setting("WORK_SOURCE_FIXTURE_SHA256"));
using var http = WorkSourceConfiguration.CreateFixtureClient(fixture);
var adapters = WorkSourceConfiguration.Load(Setting("WORK_SOURCES"), http, Environment.GetEnvironmentVariable,
    TimeProvider.System, githubFixture: true).ToArray();
var backlog = new WorkSourceBacklog(store, adapters, TimeProvider.System) { RequireInvocationAuthority = true };
var (workspace, task) = (Guid.Parse(workspaceText), Guid.Parse(taskText));
var imported = (await store.ReadImportedIssueAsync(workspace, task, Guid.Parse(ownerText), null, ct))!;
var issue = adapters.Single().Registration;
async Task<string> Decide(Guid actor, IssueRead? read, WorkSourcePage? page = null) => (await store.DecideWorkSourceAsync(
    new WorkSourceDecision(imported.Source, actor, imported.Checkpoint.Version, Guid.NewGuid(), issue.Binding, false,
        DateTimeOffset.UtcNow, null) { Issue = read }, page, () => true, ct)).ToString();
var id = Environment.GetEnvironmentVariable("ISSUE_ID")!;
foreach (var actor in actors.Select(Guid.Parse))
    Console.WriteLine(JsonSerializer.Serialize(new[]
    {
        (await backlog.CheckAsync(workspace, task, actor, null, () => true, ct)).ToString(),
        await Decide(actor, new(task, id, null)),
        await Decide(actor, new(task, "another-issue", null)),
        await Decide(actor, null),
        await Decide(actor, new(task, id, null), new WorkSourcePage([]))
    }));
return 0;

public interface IStore : IAtomicSchedulingStorage, IImportedIssueReader, IWorkSourceDecisionStore, IWorkSourceInvocationStorage;

public class StoredIssue : DispatchProxy
{
    public ImportedIssue? Issue;
    protected override object? Invoke(MethodInfo? method, object?[]? arguments) =>
        method?.Name == nameof(IImportedIssueReader.ReadImportedIssueAsync) ? Task.FromResult(Issue) : throw new NotSupportedException(method?.Name);
}
'''


class ImportedIssueReadAuthority(isolation.ImportedIssueIsolation):
    runtime_log_directory = "v02/v08-imported-issue-read-authority"
    test_second_issue_cannot_use_first_issues_changes_or_approval = None
    test_issue_edited_after_review_cannot_be_approved_or_published = None
    test_code_altered_after_review_cannot_be_approved_or_published = None

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        f = cls.Runtime
        f.command("dotnet", str(f.seed), "v08-developer", *f.seed_args, f.outsider, data=f.password + "\n")
        directory = f.root / "issue-read"
        directory.mkdir(mode=0o700)
        worker = qualified.journey.ROOT / "src/Confluxor.Worker/Confluxor.Worker.csproj"
        (directory / "IssueRead.csproj").write_text(qualified.DRIVER_PROJECT.replace("@WORKER_PROJECT@", str(worker)))
        (directory / "Program.cs").write_text(DRIVER)
        cls.driver = f.root / "issue-read-driver"
        built = f.command("dotnet", "publish", str(directory / "IssueRead.csproj"), "-c", "Release", "--no-self-contained",
                          "--disable-build-servers", "-m:1", "-o", str(cls.driver), expected=None)
        if built.returncode:
            raise RuntimeError("\n".join(line for line in built.stdout.splitlines() if "error" in line)[:2000])

    def readers(self, *people):
        """Restart the Worker with other readers of the source, and import the issues again."""
        key = "CONFLUXOR_MANAGEMENT_WORK_SOURCES"
        source, = json.loads(self.config[key])
        self.config = self.config | {key: json.dumps([source | {"readers": list(people)}])}
        self.runtime.stop()
        self.runtime.start_worker(engineering_env=self.config)
        self.sync()

    def rule(self, task, *people):
        f = self.runtime
        environment = f.env | self.config | {"ISSUE_ID": self.issue_id}
        answer = f.command("dotnet", str(self.driver / "Confluxor.Workflows.Tests.dll"), str(f.port), f.workspace, task,
                           f.owner, *people, data=f.password + "\n", env=environment)
        return [json.loads(line) for line in answer.stdout.splitlines()]

    def issue_reads(self):
        """Count the requests for one issue that reached the fake GitHub."""
        return sum("/issues/" in line for line in Path(self.peer["requests"]).read_text().splitlines())

    def test_only_the_person_behind_the_task_can_cause_an_issue_read(self):
        f = self.runtime
        self.import_issues("A")
        self.readers(f.owner, f.outsider)
        run = self.build("A", self.task("A"))
        task, digest = run["task"], self.cli("candidate", "manifest", run["task"], run["run"])["digest"]
        self.issue_id = str(self.issue_row("A")["id"])
        before = self.issue_reads()

        # The administrator is not a reader. The other developer is a reader, but this is not that person's Build.
        for subject in ("admin", "outsider"):
            for action in ("approve", "publish"):
                with self.subTest(subject=subject, action=action):
                    status, _ = f.api("POST", f"/api/v1/workspaces/{f.workspace}/backlog/{task}/runs/{run['run']}"
                                      f"/candidate/publication/{digest}/{action}", subject=subject)
                    self.assertEqual(409, status)
        self.assertEqual(0, self.approvals())

        # Reading one issue is refused below the routes too. Reading a whole source still needs an administrator.
        # The last answer is about an import under a one-issue decision, which nobody may do.
        refused = ["Changed", "Denied", "Denied", "Denied", "Denied"]
        self.assertEqual([["Changed", "Denied", "Denied", "Applied", "Denied"], refused], self.rule(task, f.admin, f.outsider))
        self.assertEqual(before, self.issue_reads(), "no refused request may reach GitHub")

        # The person behind the task may read this issue, but no other issue and not the whole source.
        allowed = ["Current", "Applied", "Denied", "Denied", "Denied"]
        self.assertEqual([allowed], self.rule(task, f.owner))
        self.assertEqual(before + 1, self.issue_reads())

        # When the synced copy gets old, only a Build that was already accepted keeps the right.
        f.sql("orchestrix_test", "UPDATE orchestration.work_sources SET payload=jsonb_set(payload,'{Checkpoint,FreshUntil}',"
              f"to_jsonb('2026-01-01T00:00:00+00:00'::text)) WHERE connection_id='{self.connection}'")
        self.assertEqual([refused], self.rule(task, f.owner))
        self.assertEqual(202, self.publication(task, run["run"], digest, "approve"))
        self.assertEqual(before + 2, self.issue_reads())

        # The delegate of the task may read its issue as well.
        self.sync()
        self.assertEqual([refused], self.rule(task, f.outsider))
        self.assertEqual(204, self.result("task", "assign", task, self.task("A")["revision"], f.owner, f.outsider,
                                          subject="admin")[0])
        self.assertEqual([allowed], self.rule(task, f.outsider))
        self.assertEqual(before + 3, self.issue_reads())

        # Someone who is no longer a reader of the source loses this right.
        self.readers(f.outsider)
        self.assertEqual([refused], self.rule(task, f.owner))
        self.assertEqual(409, self.publication(task, run["run"], digest, "publish"))
        self.assertEqual(before + 3, self.issue_reads())
        self.assert_nothing_published()

    def test_a_task_from_another_source_is_never_reported_as_changed_on_github(self):
        f = self.runtime
        source = dict(workspace=f.workspace, connectionId=f.source, container="team/release", kind="synthetic",
                      readers=[f.owner], freshnessMinutes=60)
        answer = f.command("dotnet", str(self.driver / "Confluxor.Workflows.Tests.dll"), "other-source",
                           env=f.env | {"CONFLUXOR_MANAGEMENT_WORK_SOURCES": json.dumps([source])})
        self.assertEqual("Current", answer.stdout.strip())


def load_tests(loader, tests, pattern):
    return loader.loadTestsFromTestCase(ImportedIssueReadAuthority)


if __name__ == "__main__":
    unittest.main()
