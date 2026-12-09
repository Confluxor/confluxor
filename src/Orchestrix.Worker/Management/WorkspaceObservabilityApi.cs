using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Worker.Management;

public sealed record ScopedSpanPage(IReadOnlyList<object> Items, int Retained);

public static class WorkspaceObservabilityApi
{
    internal static void Map(WebApplication app, PostgreSqlOrchestrationPersistence store, EngineeringWorkflowService? workflow,
        ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport, bool rehearsal, RuntimeTelemetry runtime)
    {
        MapViews(app, store, store, workflow, identity, transport, rehearsal, (workspace, task, jobs) =>
        {
            var retained = runtime.ForTask(workspace, task, jobs);
            return new ScopedSpanPage(retained.TakeLast(200).ToArray(), retained.Length);
        }, runtime.QuerySnapshotRows, runtime.QuerySnapshotBytes);
        OperationalIncidentApi.Map(app, store, context => identity.Authorize(context.Request.Headers.Authorization,
            "workspace:admin", ApiIdentityKind.User, transport(context))?.PrincipalId, runtime);
    }

    public static void MapViews(WebApplication app, IAtomicSchedulingStorage storage, IOperationalEvidenceStore evidence,
        EngineeringWorkflowService? workflow, ManagementIdentity identity, Func<HttpContext, CryptoEvidence> transport, bool rehearsal = false,
        Func<Guid, Guid, IReadOnlySet<Guid>, ScopedSpanPage>? readSpans = null, int maximumRows = 25000, int maximumBytes = 16 * 1024 * 1024)
    {
        // Bound expensive historical reads independently of scheduler and stop-control capacity.
        var slots = new SemaphoreSlim(4);
        var routes = app.MapGroup("/api/v1/workspaces/{workspace:guid}/observability")
            .AddEndpointFilter(async (invocation, next) =>
            {
                var context = invocation.HttpContext;
                context.Response.Headers.CacheControl = "no-store";
                if (!slots.Wait(0)) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                var original = context.RequestAborted;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(original);
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                context.RequestAborted = deadline.Token;
                try { return await next(invocation); }
                catch (Exception ex) when (ex is OperationCanceledException or PostgreSqlPersistenceException or System.Data.Common.DbException or TimeoutException)
                { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
                catch (OperationalQueryCapacityException) { return Results.StatusCode(StatusCodes.Status429TooManyRequests); }
                catch (InvalidOperationException ex) when (ex.Message == "Narrow the operational report window.")
                { return Results.UnprocessableEntity(new { Error = "NarrowWindow" }); }
                finally { context.RequestAborted = original; slots.Release(); }
            });

        routes.MapGet("/runs", async (HttpContext context, Guid workspace, Guid? after, Guid? task, string? cohort) =>
        {
            if (Actor(context, "workflow:run") is not {} actor) return Results.Unauthorized();
            if (!Window(context.Request.Query, out var from, out var until, allowRunFilters: true) || task == Guid.Empty ||
                cohort is not null && (cohort.Length != 64 || !cohort.All(char.IsAsciiHexDigit))) return Results.BadRequest();
            if (!await Granted(workspace, actor.PrincipalId, false, context.RequestAborted)) return Results.NotFound();
            var snapshot = await Snapshot(context.RequestAborted);
            var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
            if (!tx.IsActiveMember(workspace, actor.PrincipalId)) return Results.NotFound();
            var admissions = snapshot.Clarifications.Where(e => e.Kind == ClarificationEventKind.Registered &&
                e.Inputs.MembershipRevision.HasValue && e.Inputs.EngineeringPolicyDigest is not null &&
                e.Inputs.Authority.Requester == actor.PrincipalId && e.Inputs.Authority.Scope.Workspace == workspace.ToString("D"))
                .ToLookup(e => e.JobId);
            var cohortRuns = new HashSet<Guid>();
            if (cohort is not null)
            {
                var matched = snapshot.Clarifications.Where(entry =>
                    entry.Inputs.MembershipRevision.HasValue && entry.Inputs.Authority.Requester == actor.PrincipalId &&
                    entry.Inputs.Authority.Scope.Workspace == workspace.ToString("D") &&
                    string.Equals(entry.Inputs.ContextReceipt?.ComparableAuthorInputSha256, cohort, StringComparison.OrdinalIgnoreCase))
                    .Select(entry => entry.JobId).ToHashSet();
                foreach (var job in snapshot.Jobs.Where(j => matched.Contains(j.Work.Id)))
                    if (job.Work.WorkReference.Split(':') is ["v02-stage", var parent, _, _, _] &&
                        Guid.TryParseExact(parent, "N", out var parentId)) cohortRuns.Add(parentId);
            }
            var eligible = snapshot.Jobs.Where(job => job.Work.Id.CompareTo(after ?? Guid.Empty) > 0 &&
                (cohort is null || cohortRuns.Contains(job.Work.Id)) &&
                job.EnqueuedAt >= from && job.EnqueuedAt < until && !job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal))
                .OrderBy(job => job.Work.Id);
            const int limit = 25;
            var result = new List<object>(limit);
            var resources = new List<OperationalRunTarget>(limit);
            Guid? cursor = null;
            bool more = false;
            foreach (var job in eligible)
            {
                var input = admissions[job.Work.Id].FirstOrDefault()?.Inputs;
                if (!Guid.TryParse(input?.Authority.Scope.Task, out var taskId) || task.HasValue && task != taskId ||
                    tx.ResolveBacklogAuthority(workspace, taskId, actor.PrincipalId)?.Scope != input!.Authority.Scope) continue;
                if (result.Count == limit) { more = true; break; }
                resources.Add(new(taskId, job.Work.Id, input.Authority.Scope.Revision));
                result.Add(new { Task = taskId, Run = job.Work.Id, Revision = input.Authority.Scope.Revision,
                    Mode = input.Definition?.Mode.ToString(), State = job.State.ToString(), job.EnqueuedAt });
                cursor = job.Work.Id;
            }
            return await Deliver(context, workspace, actor, "workflow:run", "runs", resources, new { Runs = result, NextAfter = more ? cursor : null });
        });

        routes.MapGet("/{view}", async (HttpContext context, Guid workspace, string view) =>
        {
            if (view is not ("execution" or "quality" or "providers" or "financial" or "self-financial")) return Results.NotFound();
            var personal = view == "self-financial";
            if (Actor(context, personal ? "workspace:read" : "workspace:admin") is not {} actor) return Results.Unauthorized();
            var dimension = context.Request.Query["dimension"].ToString();
            var recipient = context.Request.Query["provider"].ToString();
            if (!Window(context.Request.Query, out var from, out var until, dashboard: view) ||
                dimension.Length != 0 && dimension is not ("provider" or "model" or "model-revision" or "role" or "funding" or "repository" or "repository-base" or "admission-day-utc") ||
                recipient.Length > 128) return Results.BadRequest();
            if (!await Granted(workspace, actor.PrincipalId, !personal, context.RequestAborted)) return Results.NotFound();
            var snapshot = await Snapshot(context.RequestAborted);
            if (personal ? !SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System).IsActiveMember(workspace, actor.PrincipalId)
                : !IsAdministrator(snapshot, workspace, actor.PrincipalId)) return Results.NotFound();
            object data;
            var coverage = "Workspace-bound jobs with a registered admission receipt";
            if (view == "execution")
            {
                var terminalDays = storage is PostgreSqlOrchestrationPersistence historyStore
                    ? await historyStore.ReadWorkflowDaysAsync(workspace, from, until, context.RequestAborted) : null;
                data = Execution(snapshot, workspace, from, until, terminalDays);
            }
            else
            {
                var values = storage is IOrchestrationPersistence history
                    ? await OperationalIntelligence.ProjectAsync(snapshot, history, workspace, from, until, null, personal ? actor.PrincipalId : null, context.RequestAborted)
                    : OperationalIntelligence.Project(snapshot, workspace, from, until, null, personal ? actor.PrincipalId : null);
                var finance = dimension.Length == 0 ? values.Finance : values.Finance with
                    { Attribution = [.. values.Finance.Attribution.Where(row => row.Dimension == dimension)] };
                var comparisons = recipient.Length == 0 ? values.Comparisons :
                    [.. values.Comparisons.Where(row => row.Provider == recipient)];
                if ((view is "financial" or "self-financial") && finance.Attribution.Length > 1200 ||
                    view == "providers" && comparisons.Length > 1200)
                    return Results.UnprocessableEntity(new { Error = "NarrowWindowOrDimension" });
                data = view switch { "financial" or "self-financial" => finance, "quality" => values.Quality, _ => comparisons };
                coverage = view switch
                {
                    "quality" or "providers" when values.Quality.Suppressed => "Suppressed by the technical cohort minimum",
                    "providers" when values.Comparisons.IsEmpty => "No comparable cohort with qualified input and model identity",
                    "providers" => "Matched input cohorts with model revision evidence",
                    "quality" => "Technical outcomes and observed evidence coverage",
                    _ when values.Finance.UnknownCharges > 0 => "Partial charge coverage",
                    _ => "Scoped accounting evidence"
                };
            }
            return await Deliver(context, workspace, actor, personal ? "workspace:read" : "workspace:admin", view, [],
                new { Version = 1, Workspace = workspace, View = view, FromUtc = from, UntilUtc = until,
                AsOfUtc = DateTimeOffset.UtcNow, Source = rehearsal ? "Synthetic provider rehearsal" : "Deployment", Coverage = coverage, Data = data });
        });

        routes.MapGet("/tasks/{task:guid}/runs/{run:guid}", async (HttpContext context, Guid workspace, Guid task, Guid run, long? after) =>
        {
            if (Actor(context, "workflow:run") is not {} actor) return Results.Unauthorized();
            if (after < 0 || context.Request.Query.Any(pair => pair.Key != "after" || pair.Value.Count != 1))
                return Results.BadRequest();
            if (workflow is null) return Results.NotFound();
            var token = context.RequestAborted;
            if (!await Granted(workspace, actor.PrincipalId, false, token)) return Results.NotFound();
            var snapshot = await Snapshot(token);
            if (!snapshot.Clarifications.Any(entry => entry.JobId == run && entry.Kind == ClarificationEventKind.Registered &&
                entry.Inputs.MembershipRevision.HasValue && entry.Inputs.Authority.Requester == actor.PrincipalId &&
                entry.Inputs.Authority.Scope.Workspace == workspace.ToString("D") && entry.Inputs.Authority.Scope.Task == task.ToString("D")))
                return Results.NotFound();
            var graph = workflow.DescribeGraph(SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System), workspace, task, actor.PrincipalId, run);
            if (graph is null) return Results.NotFound();
            const int pageSize = 50;
            var events = await evidence.ReadRunEventsAsync(workspace, task, run, after ?? 0, pageSize + 1, DateTimeOffset.UnixEpoch, token);
            var candidate = await workflow.ReadCandidateAsync(workspace, task, actor.PrincipalId, run, token, maximumRows, maximumBytes);
            var timings = storage is PostgreSqlOrchestrationPersistence timingStore
                ? await timingStore.ReadJobTimingsAsync(workspace, task, run, token) : [];
            var parent = snapshot.Jobs.FirstOrDefault(job => job.Work.Id == run);
            if (parent is null) return Results.NotFound();
            // Select this admission instant. A concurrent run for the same task can share its timestamp.
            var start = parent.EnqueuedAt;
            var finances = storage is IOrchestrationPersistence receipts
                ? await OperationalIntelligence.ProjectAsync(snapshot, receipts, workspace, start, start.AddTicks(1), task, actor.PrincipalId, token)
                : OperationalIntelligence.Project(snapshot, workspace, start, start.AddTicks(1), task, actor.PrincipalId);
            var reviews = storage is IOperationalReviewStore reviewStore
                ? await reviewStore.ReadReviewsAsync(workspace, [run], token) : [];
            var spans = readSpans?.Invoke(workspace, task, graph.Stages.Where(stage => stage.Job.HasValue)
                .Select(stage => stage.Job!.Value).Append(run).ToHashSet());
            return await Deliver(context, workspace, actor, "workflow:run", "run", [new(task, run, graph.Revision)], new
            {
                Version = 1, Source = rehearsal ? "Synthetic provider rehearsal" : "Deployment", Workspace = workspace, Task = task, Run = run, graph.Revision, graph.State,
                Stages = graph.Stages.Select(stage => new
                {
                    stage.Role, stage.Prerequisites, stage.State, stage.Job, stage.Dispatch, stage.Reason, stage.Claims,
                    stage.Provider, stage.Model, ActualProvider = stage.Dispatch.HasValue ? stage.Provider : null,
                    stage.PlannedFunding, stage.Funding, stage.MaximumUsd, Resources = stage.Resources.Take(256),
                    TotalResourceRows = stage.Resources.Length,
                    stage.Settlement, stage.SettledAt, stage.TerminalConfirmed, stage.InputDigest,
                    Context = stage.Context is {} contextReceipt ? new
                    {
                        contextReceipt.Version, contextReceipt.RepositoryRevision, contextReceipt.PromptSha256,
                        contextReceipt.PolicyDigest, SourceCount = contextReceipt.Sources.Length, contextReceipt.Budget
                    } : null
                }),
                Timings = timings.Where(timing => timing.Job == run || graph.Stages.Any(stage => stage.Job == timing.Job)),
                ElapsedMs = timings.FirstOrDefault(timing => timing.Job == run)?.ElapsedMs,
                Effects = finances.Effects.Where(effect => effect.Run == run),
                Reviews = reviews.Where(review => review.Valid && review.Workspace == workspace && review.Task == task &&
                    review.Run == run && graph.Stages.Any(stage => stage.Dispatch == review.Dispatch)),
                Spans = spans?.Items, RetainedSpans = spans?.Retained,
                Candidate = candidate is null ? null : new { candidate.DiffDigest, candidate.AuthorDispatch,
                    candidate.CoauthorDispatch, candidate.ReviewDispatch,
                    Checks = candidate.Checks.Select(check => new { check.Name, check.ExitCode, Outcome = check.Outcome.ToString() }) },
                Events = events.Take(pageSize), NextAfter = events.Length > pageSize ? (long?)events[pageSize - 1].Sequence : null
            });
        });

        async Task<IResult> Deliver<T>(HttpContext context, Guid workspace, ApiActor actor, string scope, string view,
            IReadOnlyList<OperationalRunTarget> targets, T value)
        {
            bool Current() => Actor(context, scope) == actor;
            var decision = new OperationalDisclosure(workspace, actor.PrincipalId, view, context.Request.QueryString.Value ?? "", targets);
            using var stream = new ResponseBuffer(maximumBytes);
            var options = context.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
            JsonSerializer.Serialize(stream, value, options);
            var payload = stream.GetBuffer().AsMemory(0, checked((int)stream.Length));

            if (storage is PostgreSqlOrchestrationPersistence database)
            {
                var began = false;
                try
                {
                    var allowed = await database.DeliverWithCurrentAuthorityAsync(decision, payload, Current, (current,authority) =>
                    {
                        began = true;
                        return BoundedResponseHandoff.WriteAsync(context,payload,current,authority);
                    }, context.RequestAborted);
                    return allowed ? Results.Empty : Results.NotFound();
                }
                catch when (began)
                {
                    // The peer may have received a prefix. Never append an error document or
                    // classify a partially delivered response as successfully received.
                    context.Abort();
                    throw;
                }
            }

            // Custom in-process adapters use their own serialized scheduling transaction. Stock
            // Worker construction always selects the journal-backed PostgreSQL adapter above.
            var clock = TimeProvider.System;
            var start = clock.GetTimestamp();
            var delivered = await storage.TransactAsync(current =>
            {
                var member = current.FindMembership(workspace, actor.PrincipalId);
                if (!Current() || member is not { Status: MembershipStatus.Active } ||
                    decision.RequiresAdministrator && member.Role != WorkspaceRole.Administrator) return false;
                DateTimeOffset? expiry = null;
                foreach (var target in targets)
                {
                    if (current.ResolveBacklogAuthority(workspace,target.Task,actor.PrincipalId)?.Scope.Revision != target.Revision ||
                        current.BacklogSourceFreshUntil(workspace,target.Task) is not { } until) return false;
                    if (expiry is null || until < expiry) expiry = until;
                }
                // This adapter uses the transaction's own clock. The callback must finish while its lock is held.
                var valid = new OperationalDisclosureWindow(expiry,current.TransactionTime,start,clock);
                bool CurrentDuringWrite() => Current() && valid.Open;
                if (!CurrentDuringWrite()) return false;
                BoundedResponseHandoff.WriteAsync(context,payload,CurrentDuringWrite,context.RequestAborted)
                    .GetAwaiter().GetResult();
                return true;
            }, context.RequestAborted);
            return delivered ? Results.Empty : Results.NotFound();

        }

        Task<SchedulingSnapshot> Snapshot(CancellationToken token) =>
            storage is IOperationalSnapshotReader bounded
                ? bounded.ReadOperationalSnapshotAsync(maximumRows, maximumBytes, token)
                : storage.ReadAsync(token);

        async Task<bool> Granted(Guid workspace, Guid actor, bool administrator, CancellationToken token)
        {
            if (storage is PostgreSqlOrchestrationPersistence database)
                return await database.HasOperationalGrantAsync(workspace, actor, administrator, token);
            var membership = SchedulingTransaction.ReadAtCurrentTime(await storage.ReadAsync(token), TimeProvider.System).FindMembership(workspace, actor);
            return membership is { Status: MembershipStatus.Active } && (!administrator || membership.Role == WorkspaceRole.Administrator);
        }

        ApiActor? Actor(HttpContext context, string scope) =>
            identity.Authorize(context.Request.Headers.Authorization, scope, ApiIdentityKind.User, transport(context));
    }

    internal static object Timing(string operation, IEnumerable<double> milliseconds) =>
        OperationTiming.From(operation, milliseconds);

    private static bool IsAdministrator(SchedulingSnapshot snapshot, Guid workspace, Guid actor) =>
        SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System).FindMembership(workspace, actor) is
            { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator };

    private static bool Window(IQueryCollection query, out DateTimeOffset from, out DateTimeOffset until,
        bool allowRunFilters = false, string? dashboard = null)
    {
        from = until = default;
        if (query.Any(pair => pair.Value.Count != 1 || pair.Key is not ("from" or "until") &&
            !(allowRunFilters && pair.Key is ("after" or "task" or "cohort")) &&
            !(dashboard is ("financial" or "self-financial") && pair.Key == "dimension") &&
            !(dashboard == "providers" && pair.Key == "provider")) || !Date("from", out from) || !Date("until", out until)) return false;
        return until > from && until - from <= TimeSpan.FromDays(31);
        bool Date(string field, out DateTimeOffset result)
        {
            result = default;
            return query.TryGetValue(field, out var value) && value.Count == 1 &&
                DateTimeOffset.TryParseExact(value[0], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out result);
        }
    }

    private static object Execution(SchedulingSnapshot snapshot, Guid workspace, DateTimeOffset from, DateTimeOffset until,
        List<PostgreSqlOrchestrationPersistence.WorkflowDay>? terminalDays)
    {
        var bound = snapshot.Clarifications.Where(e => e.Kind == ClarificationEventKind.Registered && e.Inputs.MembershipRevision.HasValue &&
            Guid.TryParse(e.Inputs.Authority.Scope.Workspace, out var scope) && scope == workspace)
            .Select(e => e.JobId).ToHashSet();
        var jobs = snapshot.Jobs.Where(j => bound.Contains(j.Work.Id) && j.EnqueuedAt >= from && j.EnqueuedAt < until).ToArray();
        var workflows = jobs.Where(j => !j.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)).ToArray();
        var now = DateTimeOffset.UtcNow;
        var pending = jobs.Where(j => (j.State is ScheduledState.Queued or ScheduledState.Deferred) && j.EligibleAt <= now).ToArray();
        return new
        {
            Cohort = "Jobs admitted in the selected UTC interval, evaluated in their current durable state",
            Workflows = workflows.Length, ScheduledJobs = jobs.Length,
            RetainedTerminalWorkflowsByUtcDay = terminalDays,
            TerminalCoverage = "First retained terminal transition per parent run. Days without retained evidence are unknown. Elapsed samples require a retained registered admission.",
            WorkflowStates = workflows.GroupBy(j => j.State == ScheduledState.Completed && j.Reason != SchedulingReason.None ?
                "Failed" : j.State.ToString()).Select(g => new { State = g.Key, Count = g.Count() }).OrderBy(g => g.State),
            EligibleQueuedJobs = pending.Length,
            OldestEligibleUtc = pending.Select(j => j.EligibleAt).Min(),
            ActiveLeases = jobs.Count(j => j.Lease is not null && j.LeaseExpiresAt > now),
            PendingClarification = jobs.Count(j => j.State == ScheduledState.AwaitingClarification),
            AdditionalClaims = jobs.Sum(j => Math.Max(0, j.Claims - 1)),
            UnresolvedEffects = jobs.Count(j => j.State == ScheduledState.ReconciliationRequired),
            Cancellations = jobs.Count(j => j.State == ScheduledState.Cancelled),
            AdmissionsByUtcDay = workflows.GroupBy(j => j.EnqueuedAt.UtcDateTime.Date)
                .OrderBy(g => g.Key).Select(g => new { Day = DateOnly.FromDateTime(g.Key), Admissions = g.Count() })
        };
    }

    private sealed class ResponseBuffer(int capacity) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count > capacity - Length) throw new OperationalQueryCapacityException();
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length > capacity - Length) throw new OperationalQueryCapacityException();
            base.Write(buffer);
        }
    }

}
