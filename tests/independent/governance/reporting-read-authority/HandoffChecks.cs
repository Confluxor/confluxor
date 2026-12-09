using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

internal static class HandoffChecks
{
    internal static async Task Run(Guid workspace, Guid actor, Guid member, ReportingConfiguration config,
        SchedulingSnapshot snapshot, DateTimeOffset now, DateOnly week)
    {
        const string resource = "report-fixture";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var identity = new ReportIdentity(actor);
        var gate = new ReportingStore(snapshot, now);
        var authority = new ManagementIdentity(new ScopedApiIdentity(identity,
            new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System),
            [identity], resource);
        config = config with { Workspaces = [config.Workspaces[0] with { ExportEnabled = true,
            Grants = [.. config.Workspaces[0].Grants.Select(grant => grant with { Export = true })] }] };
        var service = new OutcomeReportingService(gate, gate, null!, config, clock: new Clock(now));
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        app.Use(async (ctx,next) =>
        {
            if (ctx.Request.Headers.ContainsKey("Fixture-Withdraw"))
                ctx.Response.OnStarting(() => { identity.Current = false; return Task.CompletedTask; });
            await next(ctx);
        });
        OutcomeReportingApi.Map(app, service, authority, _ => CryptoEvidence.VerifiedClassical, requireDurable: true);
        await app.StartAsync(timeout.Token);
        var origin = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri(origin) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "reporter");
        var prefix = $"/api/v1/workspaces/{workspace:D}/reports";
        var count = 0;
        foreach (var (route, scope) in new[] { ("self", "self"), ("self/financial","financial"),
            ($"members/{member:D}","member"), ("aggregate","aggregate"), ("export","export") })
        {
            var path = $"{prefix}/{route}?week={week:yyyy-MM-dd}";
            gate.RejectRevision = false;
            using (var answer = await client.GetAsync(path, timeout.Token))
            {
                var bytes = await answer.Content.ReadAsByteArrayAsync(timeout.Token);
                Check(answer.StatusCode == HttpStatusCode.OK && gate.Last is { SchedulerVersion: 91 } last &&
                    last.Workspace == workspace && last.Scope == scope && last.Week == week &&
                    last.ExpiresAt == new DateTimeOffset(week.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)).AddDays(90) &&
                    gate.Sent.SequenceEqual(bytes), scope + " actual response matches selected scope and bytes");
                using var body = JsonDocument.Parse(bytes);
                if (scope == "aggregate")
                    Check(!body.RootElement.GetProperty("report").TryGetProperty("tasks", out _),
                        "aggregate transfers no task identifiers");
            }
            gate.RejectRevision = true;
            gate.Sent = [];
            using (var refused = await client.GetAsync(path, timeout.Token))
                Check(refused.StatusCode == HttpStatusCode.Conflict && (await refused.Content.ReadAsByteArrayAsync()).Length == 0 &&
                    gate.Sent.Length == 0, scope + " changed evidence suppressed at delivery");
        }
        gate.RejectRevision = false;
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"{prefix}/self?week={week:yyyy-MM-dd}"))
        {
            request.Headers.Add("Fixture-Withdraw","after-selection");
            gate.Sent = [];
            var received = new List<byte>();
            try
            {
                using var answer = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                await using var stream = await answer.Content.ReadAsStreamAsync(timeout.Token);
                var buffer = new byte[256];
                int n;
                while ((n = await stream.ReadAsync(buffer, timeout.Token)) != 0) received.AddRange(buffer.Take(n));
            }
            catch (Exception e) when (e is HttpRequestException or IOException) { }
            Check(!identity.Current && received.Count == 0 && gate.Sent.Length == 0, "identity withdrawn at Kestrel start releases no body");
        }
        await app.StopAsync(timeout.Token);
        var unsupported = new DeliveryOnlyStore(snapshot,now);
        var incomplete = new OutcomeReportingService(unsupported, unsupported, null!, config, clock: new Clock(now));
        foreach (var scope in new[] { "aggregate", "export" })
        {
            var refused = await incomplete.DeliverReportAsync(new DefaultHttpContext(), workspace, actor, scope, null, week,
                true, () => true, () => throw new InvalidOperationException("An unguarded selector ran."));
            Check(refused is IStatusCodeHttpResult { StatusCode: 503 }, $"hosted {scope} requires guarded release");
        }
        foreach (var result in new[] { ReportingWriteStatus.Conflict, ReportingWriteStatus.Denied })
        {
            var racing = new ReportingStore(snapshot, now) { ReleaseRefusal = result };
            var competing = new OutcomeReportingService(racing, racing, null!, config, clock: new Clock(now));
            var rejected = await competing.ReadAsync(workspace, actor, "aggregate", null, week, timeout.Token, () => true);
            Check(racing.ReleaseAttempts == 1 && racing.Entries.IsEmpty && rejected?.Report == null,
                $"aggregate {result} leaves no immutable release");
        }
        Console.WriteLine($"Reporting HTTP handoff: {count} passed.");

        void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException(name);
            count++;
            Console.WriteLine("PASS " + name);
        }
    }

    private sealed class DeliveryOnlyStore(SchedulingSnapshot snapshot, DateTimeOffset now) : Store(snapshot,now),
        IWorkspaceResponseDelivery, IWorkspaceResourceObservations
    {
        public Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(Func<SchedulingTransaction,
            WorkspaceResourceValue<T>?> project, CancellationToken token) => throw new InvalidOperationException("Started source read.");
        public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
            Func<bool> current, Func<CancellationToken,Task> beginWrite, CancellationToken token) => throw new InvalidOperationException("Started delivery.");
    }

    private sealed class ReportingStore(SchedulingSnapshot snapshot, DateTimeOffset now) : Store(snapshot, now),
        IWorkspaceResponseDelivery, IWorkspaceResourceObservations, IReportingReleaseStorage
    {
        internal WorkspaceProjection.OutcomeReport? Last;
        internal bool RejectRevision;
        internal byte[] Sent = [];
        internal ReportingWriteStatus? ReleaseRefusal;
        internal int ReleaseAttempts;
        public Task<ReportingWriteStatus> AppendSelectedReleaseAsync(ReportingEntry entry, long expectedRevision,
            WorkspaceProjection.OutcomeReport selected, Func<SchedulingTransaction,bool> authorize, CancellationToken token)
        {
            ReleaseAttempts++;
            if (selected.SchedulerVersion != 91 || selected.Scope != "aggregate" || selected.Workspace != entry.Workspace ||
                selected.ExpiresAt == null) throw new InvalidOperationException("Aggregate release was not bound to observed authority.");
            return ReleaseRefusal is { } refusal ? Task.FromResult(refusal) : AppendReportingAsync(entry, expectedRevision, authorize, token);
        }
        public Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(
            Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project, CancellationToken token) =>
            Task.FromResult(new WorkspaceResourceObservation<T>(91, project(Transaction())));
        public async Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection projection,
            ReadOnlyMemory<byte> payload, Func<bool> current, Func<Func<bool>,CancellationToken,Task> write, CancellationToken token)
        {
            Last = (WorkspaceProjection.OutcomeReport)projection;
            if (RejectRevision) return SchedulingStatus.Conflict;
            if (!current()) return SchedulingStatus.Denied;
            await write(current, token);
            Sent = payload.ToArray();
            return SchedulingStatus.Applied;
        }
        public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection,
            ReadOnlyMemory<byte> payload, Func<bool> current, Func<CancellationToken,Task> write, CancellationToken token)
            => throw new NotSupportedException();
    }

    private sealed class ReportIdentity(Guid principal) : IApiIdentityLinks, IApiIssuerAdapter
    {
        public bool Current = true;
        public string Issuer => "fixture-issuer";
        public ApiIdentityLink? FindVerified(string issuer, string subject) =>
            Current && issuer == Issuer && subject == "reporter" ? new(principal, ApiIdentityKind.User) : null;
        public bool IsVerifiedUser(Guid id) => Current && id == principal;
        public VerifiedApiToken? VerifyAccessToken(string token)
        {
            var utc = DateTimeOffset.UtcNow;
            return Current && token == "reporter" ? new(Issuer, token, "report-fixture", ["report:read"],
                utc.AddSeconds(-1), utc.AddSeconds(-1), utc.AddMinutes(1), CryptoEvidence.VerifiedClassical) : null;
        }
    }
}
