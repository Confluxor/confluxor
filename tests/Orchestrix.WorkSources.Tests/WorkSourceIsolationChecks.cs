using System.Net;
using System.Text;
using System.Text.Json;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.WorkSources;

internal static class WorkSourceIsolationChecks
{
    internal static async Task RunAsync(FixtureClock clock, FixtureStore store, WorkSourceKey key, Guid admin, Guid member)
    {
        var snapshot = await store.ReadAsync();
        var state = snapshot.WorkSources.Single(s => s.Registration.Key == key);
        var task = state.Tasks.Single(t => t.Issue.Id == "1");
        var original = task.Issue;
        var altered = original with { Revision = "different-content-at-the-same-update", Assignees = ["verified-account"] };
        await Apply(altered);
        await Apply(original);
        var now = new SchedulingTransaction(await store.ReadAsync(), clock.Now);
        Require(now.ResolveBacklogAuthority(key.Workspace, task.Id, member) == null &&
            now.ReadBacklogItem(key.Workspace, admin, task.Id) is { Ownership: TaskOwnerState.Conflict, Issue: null },
            "A replayed same-timestamp revision restored a disputed issue owner.");
        await Apply(original with { UpdatedAt = original.UpdatedAt.AddSeconds(1), Revision = "later-confirmation" });
        now = new SchedulingTransaction(await store.ReadAsync(), clock.Now);
        Require(now.ResolveBacklogAuthority(key.Workspace, task.Id, member) != null, "Later source observation did not resolve conflict.");
        DateTimeOffset newer = original.UpdatedAt.AddSeconds(2);
        var deleted = original with { UpdatedAt = newer, Revision = "deleted", Availability = IssueAvailability.Deleted };
        await Apply(deleted);
        await Apply(original with { UpdatedAt = newer, Revision = "replayed-visible" });
        Require(new SchedulingTransaction(await store.ReadAsync(), clock.Now).ResolveBacklogAuthority(key.Workspace, task.Id, member) == null,
            "A visible replay resurrected a deleted item at the tombstone timestamp.");

        var cloud = Guid.NewGuid();
        const string jira = "ORCHESTRIX_WORK_SOURCE_TOKEN_FIXTURE_JIRA";
        const string github = "ORCHESTRIX_WORK_SOURCE_TOKEN_FIXTURE_GITHUB";
        int requests = 0;
        using var http = new HttpClient(new FixtureHttp(r =>
        {
            var uri = r.RequestUri!;
            Require(r.Method == HttpMethod.Get && uri.Scheme == "https" &&
                r.Headers.Authorization?.Parameter == (uri.Host == "api.atlassian.com" ? "test-jira" : "test-github"),
                "Incorrect credential or method at work-source boundary.");
            requests++;
            var body = uri.Host switch
            {
                "api.atlassian.com" when uri.AbsolutePath.StartsWith($"/ex/jira/{cloud:D}/", StringComparison.Ordinal)
                    => """{"issues":[],"isLast":true}""",
                "api.github.com" when uri.AbsolutePath == "/repos/fixture/team" => """{"id":55}""",
                "api.github.com" when uri.AbsolutePath == "/repos/fixture/team/issues" => "[]",
                _ => throw new Exception("Unexpected work-source recipient.")
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }));
        var jiraEntry = new { workspace = key.Workspace, connectionId = key.Connection, container = "44", kind = "jira",
            readers = new[] { member }, freshnessMinutes = 15, credential = jira, cloud, site = "fixture" };
        var gitEntry = new { workspace = Guid.NewGuid(), connectionId = Guid.NewGuid(), container = "55", kind = "github",
            readers = new[] { member }, freshnessMinutes = 15, credential = github, owner = "fixture", repository = "team" };
        var allowed = WorkSourceConfiguration.Load(JsonSerializer.Serialize(new object[] { jiraEntry, gitEntry }),
            http, name => name == jira ? "test-jira" : name == github ? "test-github" : throw new Exception("Unexpected credential read."), clock).ToArray();
        foreach (var adapter in allowed)
            Require((await adapter.Source.ReadPageAsync(null, null, default)).Availability == IssueAvailability.Visible, "Read failed.");
        Require(requests == 4, "Each adapter must access only its pinned service.");
        using var ambiguous = new HttpClient(new FixtureHttp(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"issues":[],"issues":[],"isLast":true}""", Encoding.UTF8, "application/json")
        }));
        var duplicateFields = new JiraIssueSource(ambiguous, new("Bearer", "fixture"), clock, cloud, "fixture", "44");
        Require((await duplicateFields.ReadPageAsync(null, null, default)).Availability == IssueAvailability.Inaccessible,
            "A page with duplicate protocol fields established source visibility.");

        var config = JsonSerializer.Serialize(new object[] { jiraEntry, gitEntry with { credential = jira } });
        int reads = 0;
        try { _ = WorkSourceConfiguration.Load(config, http, _ => { reads++; return "fixture"; }, clock).ToArray(); }
        catch (InvalidOperationException) when (reads == 0)
        {
            Console.WriteLine("V03 work-source isolation: 5 scenarios passed.");
            return;
        }
        throw new Exception("Cross-workspace credential reference was accepted or read before validation.");

        async Task Apply(SourceIssue issue)
        {
            var status = await store.TransactAsync(tx =>
            {
                var checkpoint = tx.ReadWorkSource(key, admin)!;
                return tx.ApplyWorkSourcePage(key, admin, checkpoint.Version, new([issue]), clock.Now, null);
            });
            Require(status == SchedulingStatus.Applied, "Source page rejected.");
        }
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
    }
}
