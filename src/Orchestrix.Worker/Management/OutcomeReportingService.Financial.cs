using System.Text.Json.Serialization;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

public sealed record SelfOutcomeCost(string State, string Currency, int? EligibleTasks, int? AcceptedTasks,
    int? UnknownCharges, decimal? CompleteCohortUsd, decimal? UsdPerAcceptedTask, bool Provisional);
[JsonSerializable(typeof(SelfOutcomeCost))]
[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
internal partial class SelfCostJson : JsonSerializerContext;

public sealed partial class OutcomeReportingService
{
    public async Task<SelfOutcomeCost?> ReadSelfCostAsync(Guid workspace, Guid actor, DateOnly week, CancellationToken token,
        Func<bool>? currentIdentity = null)
    {
        var response = await ReadAsync(workspace, actor, "self", actor, week, token, currentIdentity);
        if (response is null) return null;
        if (response.Report is not { } report) return new("suppressed", "USD", null, null, null, null, null, true);
        var state = scheduling is IOperationalSnapshotReader reader
            ? await reader.ReadOperationalSnapshotAsync(20_000, 16 * 1024 * 1024, token) : await scheduling.ReadAsync(token);
        var ids = report.Tasks.Select(t => t.Task.ToString("D")).ToHashSet(StringComparer.Ordinal);
        var selected = state.Clarifications.Where(c => c.Inputs.MembershipRevision.HasValue &&
            c.Inputs.Authority.Scope.Workspace == workspace.ToString("D") && ids.Contains(c.Inputs.Authority.Scope.Task)).ToArray();
        var expected = report.Tasks.Sum(t => t.ExpectedAttempts);
        var accepted = report.Tasks.Count(t => t.Disposition == OutcomeDisposition.Accepted);
        var known = 0m;
        var unknown = 0;
        var covered = 0;
        // Group once by the authorized, unredacted task cohort. Exclude unrelated later tasks even when the
        // same requester or workspace funded them. A mixed requester requires independent attribution.
        var scope = state with { Clarifications = [.. selected] };
        var ambiguous = report.Tasks.Any(t => t.Requester != actor) || selected.Any(c => c.Inputs.Authority.Requester != actor);
        for (var start = report.FromUtc; start <= report.AsOfUtc;)
        {
            var end = start.AddDays(90);
            if (end > report.AsOfUtc) end = report.AsOfUtc.AddTicks(1);
            var value = OperationalIntelligence.Project(scope, workspace, start, end, null, actor);
            known += value.Finance.KnownSettledUsd;
            unknown += value.Finance.UnknownCharges;
            covered += value.Finance.Consumption.Sum(c => c.DispatchIntents);
            start = end;
        }
        var current = await Current(token);
        if (!current.IsActiveMember(workspace, actor) || report.Tasks.Any(t => !Resource(current, workspace, actor, t.Task)) ||
            !await RecordDisclosureAsync(Policy(workspace)!, actor, "financial", actor, week, null, null, true,
                async () =>
                {
                    var latest = await Current(token);
                    return latest.IsActiveMember(workspace, actor) && report.Tasks.All(t => Resource(latest, workspace, actor, t.Task)) &&
                        !await Redacted(workspace, report.Tasks.Select(t => t.Task), token);
                }, currentIdentity, token)) return null;
        var complete = !ambiguous && unknown == 0 && covered == expected;
        return new(complete ? "complete" : "incomplete", "USD", ids.Count, accepted, unknown, complete ? known : null,
            complete && accepted > 0 ? known / accepted : null, report.Provisional);
    }
}
