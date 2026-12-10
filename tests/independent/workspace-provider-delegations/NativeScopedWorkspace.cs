using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Worker.Management;

internal static class NativeScopedWorkspace
{
    internal static async Task Run(PostgreSqlConnectionSource connection, Action<bool,string> check, CancellationToken token)
    {
        var store = new PostgreSqlOrchestrationPersistence(connection);
        var workspace = Guid.NewGuid();
        var subjects = new Subjects();
        var installation = Guid.NewGuid();
        const string provider = "native-approved";
        var approved = new string('a', 64);
        var alternate = new string('b', 64);
        var now = DateTimeOffset.UtcNow;
        var baseline = new WorkspaceProviderPolicyApi.Baseline(new('c',64), [provider])
        {
            Models = [new(provider, "fixture-model", "v1", approved, "Local"),
                new(provider, "fixture-model", "v2", alternate, "Local")]
        };
        var rule = new OperationalRule(Guid.NewGuid(), 1, OperationalMetric.FailureRate, true, 300, 1, .5m, true, 2, 90);
        await store.TransactAsync(tx =>
        {
            check(tx.BootstrapWorkspace(workspace, subjects.Admin) == SchedulingStatus.Applied &&
                tx.ChangeMembership(workspace, subjects.Admin, subjects.Member, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
                tx.ChangeMembership(workspace, subjects.Member, subjects.Member, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
                "native scoped workspace has distinct current Administrator and recipient");
            foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
            foreach (var resource in new[] { ResourceKind.OutputTokens, ResourceKind.ConcurrentExecutions })
                check(tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Global ? null : provider,
                    new(resource), 10)).Status == SchedulingStatus.Applied, "native fixture scheduler capacity is present");
            return true;
        }, token);
        check(await store.AddIncidentPolicyAsync(workspace, subjects.Admin, rule, token) &&
            await store.EvaluateIncidentAsync(workspace, rule, new(1, 5, now), now, token),
            "native canonical evaluator persists one transition for the enrolled rule");

        var directory = Directory.CreateTempSubdirectory("native-workspace-policy-");
        try
        {
            var grants = Path.Join(directory.FullName, "grants.json");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment = installation, grants = new[]
            {
                new { principal = subjects.Admin, operation = WorkspaceProviderPolicyApi.Grant, workspace },
                new { principal = subjects.Admin, operation = WorkspaceGovernanceDelegationApi.Grant, workspace }
            } });
            File.WriteAllBytes(grants, bytes);
            InstallationGrantActivation.Activate(grants, installation, InstallationGrantActivation.First,
                Convert.ToHexStringLower(SHA256.HashData(bytes)));

            var identity = new ManagementIdentity(new ScopedApiIdentity(subjects,
                new(TimeSpan.FromMinutes(2), CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System), [subjects], "native-fixture");
            var appBuilder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
            appBuilder.Services.AddRouting();
            appBuilder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
            await using var app = appBuilder.Build();
            CryptoEvidence Transport(HttpContext _) => CryptoEvidence.VerifiedClassical;
            WorkspaceApi.MapHosted(app, store, identity, Transport);
            WorkspaceProviderPolicyApi.Map(app, identity, store, grants, installation, () => baseline, Transport);
            WorkspaceGovernanceDelegationApi.Map(app, store, identity, grants, installation, Transport);
            await app.StartAsync(token);
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                BaseAddress = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
            };
            async Task<(int Status, string Body)> Call(string path, string bearer = "native-administrator", object? body = null)
            {
                using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
                request.Headers.Authorization = new("Bearer", bearer);
                if (body is not null)
                {
                    request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
                    request.Content.Headers.ContentType = new("application/json");
                }
                using var response = await http.SendAsync(request, token);
                return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(token));
            }

            var routing = $"/api/v1/configuration/workspaces/{workspace:D}/providers/routing";
            var exact = new { version = 2, operation = Guid.NewGuid(), expectedRevision = 0,
                expectedInstallationRevision = baseline.RoutingRevision, allowedProviderRefs = new[] { provider },
                routingLimit = new { modelRevisionRefs = new[] { approved }, maximumFallbacks = 0, fundingClasses = new[] { "Local" } } };
            var written = await Call(routing, body:exact);
            check(written.Status == 200 && (await Call(routing, body:exact)) == written &&
                (await Call(routing, body:exact with { operation = Guid.NewGuid() })).Status == 409 &&
                (await Call(routing, "native-member")) == (404,""), "native stock routing preserves exact replay, revision and workspace administration");
            var unrelated = Guid.NewGuid();
            check((await Call(routing.Replace(workspace.ToString("D"), unrelated.ToString("D")))) == (404,""),
                "native foreign workspace routing policy is concealed");

            var task = Guid.NewGuid().ToString("D");
            await store.RegisterTaskAsync(new(task, null, now), token);
            var work = new ScheduledWork(Guid.NewGuid(), provider, task, null, "synthetic", "v1",
                ExecutionFunding.Local, [new(new(ResourceKind.OutputTokens), 1)], now);
            var scope = new StepInputScope(workspace.ToString("D"), task, "v1");
            var route = new RouteIdentity(provider, "fixture-model");
            var ranked = new RoutingDecision(task, "fixture", "fixture", "fixture", now, RoutingRationale.OnlyComparableRoute,
                route, null, [new(route, approved, RouteGate.Eligible)]);
            var inputs = new ScheduledStepInputs(new(1, "synthetic", "analyze", WorkflowMode.Analyze,
                [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
                [new("ready", "Ready?", TimeSpan.FromMinutes(2), [new(ContextOrigin.Repository, "synthetic")], ["yes"])]),
                new(scope, subjects.Member, subjects.Member, []), "synthetic",
                [new(scope, "ready", "yes", new(ContextOrigin.Repository, "synthetic", now, "v1"))])
                { RoutingEvidence = ranked };
            var scheduler = new DurableScheduling(store);
            check((await scheduler.EnqueueWorkspaceAsync(work with { Funding = ExecutionFunding.Subscription }, inputs, token)).Status == SchedulingStatus.Denied &&
                (await scheduler.EnqueueWorkspaceAsync(work, inputs with { FallbackFrom = Guid.NewGuid() }, token)).Status == SchedulingStatus.Denied &&
                (await scheduler.EnqueueWorkspaceAsync(work, inputs with
                { RoutingEvidence = ranked with { Assessments = [new(route, alternate, RouteGate.Eligible)] } }, token)).Status == SchedulingStatus.Denied,
                "native persisted policy refuses unauthorized funding, fallback and substituted model before admission");
            check((await scheduler.EnqueueWorkspaceAsync(work, inputs, token)).Status == SchedulingStatus.Applied,
                "native approved model and local funding can reserve");
            var lease = await scheduler.AcquireAsync(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30), token);
            check(lease.Status == SchedulingStatus.Applied && lease.Job?.Lease != null, "native approved job acquires its scoped lease");
            var dispatch = Guid.NewGuid();
            var context = new ExecutionContextReceipt(1, "synthetic", approved, route.Model, provider, "analyze",
                new(100,100,100,0), [], approved) { ModelRevision = "v1", ModelRevisionReference = approved };
            check((await scheduler.DispatchGovernedAsync(lease.Job!, dispatch, inputs with { ContextReceipt = context }, token)).Status == SchedulingStatus.Applied, "native prepared dispatch binds the approved model revision");
            var invoked = 0;
            Task<bool> Probe(CancellationToken ct) { ct.ThrowIfCancellationRequested(); invoked++; return Task.FromResult(true); }
            var ready = await store.BeginDispatchHandoffAsync(lease.Job!.Lease!, dispatch, Probe, token);
            check(ready != null && await ready && invoked == 1, "native authorized exact dispatch reaches guarded launch");
            var tightened = exact with { operation = Guid.NewGuid(), expectedRevision = 1,
                routingLimit = exact.routingLimit with { modelRevisionRefs = new[] { alternate } } };
            check((await Call(routing, body:tightened)).Status == 200 &&
                await store.BeginDispatchHandoffAsync(lease.Job.Lease!, dispatch, Probe, token) == null && invoked == 1,
                "native workspace revision withdraws prepared model before stock provider handoff");

            var admin = $"/api/v1/workspaces/{workspace:D}/governance/delegations/{subjects.Member:D}/{rule.Rule:D}";
            var evidence = $"/api/v1/workspaces/{workspace:D}/governance/evidence/{rule.Rule:D}/1";
            check((await Call(evidence, "native-member")) == (404,""), "native active member has no implicit delegated evidence");
            var published = await Call(admin);
            check(published.Status == 200, "native delegation plan reads the exact stock incident policy");
            using var plan = JsonDocument.Parse(published.Body);
            var grant = new { version = 1, operation = Guid.NewGuid(), expectedRevision = 0, policyVersion = 1,
                expectedGrantRevision = plan.RootElement.GetProperty("grantRevision").GetString(),
                policyDigest = plan.RootElement.GetProperty("policyDigest").GetString(),
                state = "active", expiresAtUtc = (DateTimeOffset?)DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()+1200) };
            var assigned = await Call(admin, body:grant);
            check(assigned.Status == 201 && (await Call(admin, body:grant)) == (200,assigned.Body),
                "native exact incident delegation commits one receipt and replays it");
            var observed = await Call(evidence, "native-member");
            check(observed.Status == 200 && (await Call(evidence, "native-outsider")) == (404,"") &&
                (await Call(evidence[..^1] + "2", "native-member")) == (404,""),
                "native incident transition read requires exact recipient and current policy version");
            using var page = JsonDocument.Parse(observed.Body);
            var row = page.RootElement.GetProperty("rows").EnumerateArray().Single();
            check(row.GetProperty("transition").GetString() == "Opened" && row.EnumerateObject().Count() == 4,
                "native exact transition exposes only its bounded public evidence");
            using var relay = new HttpClient(new LoopbackClient(http));
            using var output = new StringWriter();
            var cli = new EngineerClient(relay, new Uri("https://native-fixture.invalid/"), output);
            cli.SignIn("native-member");
            // The CLI's JSON envelope re-encodes the Worker payload with its default JSON writer.
            check(await cli.SelectWorkspaceAsync(workspace, token) &&
                await cli.ExecuteAsync(["workspace","governance-evidence",rule.Rule.ToString("D"),"1"], true, true, cancellationToken:token) == 0 &&
                JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("data").GetRawText() ==
                    JsonSerializer.Serialize(page.RootElement),
                "native CLI and Worker read the same scoped transition encoded for the CLI envelope");

            var selected = await store.ReadGovernanceEvidenceAsync(workspace, subjects.Member, rule.Rule, 1, _ => true, token);
            check(selected != null, "native persisted transition is current before withdrawal");
            var withdraw = grant with { operation = Guid.NewGuid(), expectedRevision = 1, state = "withdrawn", expiresAtUtc = null };
            check((await Call(admin, body:withdraw)).Status == 201 && (await Call(evidence, "native-member")) == (404,""),
                "native withdrawn incident delegation refuses new HTTP disclosure");
            var handedOff = false;
            var stale = await store.DeliverWorkspaceResponseAsync(subjects.Member,
                new WorkspaceProjection.DelegatedGovernanceRead(selected!), Encoding.UTF8.GetBytes(observed.Body), () => true,
                _ => { handedOff = true; return Task.CompletedTask; }, token);
            check(stale == SchedulingStatus.Denied && !handedOff,
                "native withdrawn delegation fences selected incident bytes at handoff");
            await app.StopAsync(token);
        }
        finally { directory.Delete(recursive:true); }
    }

    private sealed class Subjects : IApiIdentityLinks, IApiIssuerAdapter
    {
        public Guid Admin { get; } = Guid.NewGuid();
        public Guid Member { get; } = Guid.NewGuid();
        private readonly Guid outsider = Guid.NewGuid();
        public string Issuer => "native-workspace-policy";
        public bool IsVerifiedUser(Guid principal) => principal == Admin || principal == Member || principal == outsider;
        public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer != Issuer ? null : subject switch
        {
            "native-administrator" => new(Admin,ApiIdentityKind.User),
            "native-member" => new(Member,ApiIdentityKind.User),
            "native-outsider" => new(outsider,ApiIdentityKind.User),
            _ => null
        };
        public VerifiedApiToken? VerifyAccessToken(string bearer)
        {
            if (FindVerified(Issuer, bearer) == null) return null;
            var now = DateTimeOffset.UtcNow.AddSeconds(-1);
            string[] scopes = bearer == "native-administrator"
                ? ["workspace:read", "workspace:admin", "workspace:routing:manage", WorkspaceProviderPolicyApi.Scope, WorkspaceGovernanceDelegationApi.Scope]
                : ["workspace:read", "workspace:governance:read"];
            return new(Issuer,bearer,"native-fixture",[..scopes],now,now,now.AddMinutes(1),CryptoEvidence.VerifiedClassical);
        }
    }
}
