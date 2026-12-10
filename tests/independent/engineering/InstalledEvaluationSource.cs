using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

internal static class InstalledEvaluationSource
{
    internal static async Task RunAsync(PostgreSqlOrchestrationPersistence store, Guid workspace, Guid reader, Guid admin, string[] args)
    {
        var rule = Guid.Parse(args[1]);
        var tenant = Guid.Parse(args[2]);
        var task = Guid.Parse(args[3]);
        var referenceEnd = DateTimeOffset.FromUnixTimeSeconds(long.Parse(args[4]));
        var baseline = new OperationalBaseline(1, "VerificationPassRate/1", task, new('a', 64),
            "fixture-local", "fixture-model", "fixture-revision", referenceEnd.AddHours(-1), referenceEnd,
            referenceEnd.AddHours(1), 5, 1, 0.01m, 0.1m, 256, "Local", new('b', 64));
        var policy = new OperationalRule(rule, 1, OperationalMetric.VerificationPassRate, true, 120,
            5, 0.1m, false, 1, 120, baseline);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;

        switch (args[0])
        {
            case "enroll":
            case "enroll-portal":
                if (args[0] == "enroll")
                {
                    await store.TransactAsync(tx =>
                    {
                        Require(tx.BootstrapWorkspace(tenant, reader) == SchedulingStatus.Applied);
                        return true;
                    }, token);
                    Require(await store.AddIncidentPolicyAsync(tenant, reader, policy, token));
                    await Evaluate(tenant, 0.1m, 5);
                }
                Require(await store.AddIncidentPolicyAsync(workspace, admin, policy, token));
                Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(
                    JsonSerializer.SerializeToUtf8Bytes(policy, JsonSerializerOptions.Web))));
                break;
            case "grant-role":
            case "withdraw-role":
            case "withdraw-membership":
                await store.TransactAsync(tx =>
                {
                    var member = tx.FindMembership(workspace, reader) ?? throw new InvalidOperationException();
                    var role = args[0] == "grant-role" ? WorkspaceRole.Administrator : WorkspaceRole.Engineer;
                    var change = args[0] == "withdraw-membership" ? MembershipChange.Disable : MembershipChange.ChangeRole;
                    Require(tx.ChangeMembership(workspace, admin, reader, member.Revision, change,
                        change == MembershipChange.Disable ? null : role) == SchedulingStatus.Applied);
                    return true;
                }, token);
                break;
            case "insufficient":
                await Evaluate(workspace, null, 4);
                break;
            case "evaluate":
                await Evaluate(workspace, 0.8m, 5);
                break;
            case "acknowledge":
            case "acknowledge-reader":
                await Evaluate(workspace, 1, 5);
                await Evaluate(workspace, 0.8m, 5);
                var incident = (await store.ReadIncidentsAsync(workspace, token)).Single(row => row.Rule == rule);
                Require(await store.AcknowledgeIncidentAsync(workspace, rule, incident.Revision, args[0] == "acknowledge" ? admin : reader, token));
                break;
            default:
                throw new InvalidOperationException("Unknown installation evaluation fixture step.");
        }

        async Task Evaluate(Guid scope, decimal? value, int samples)
        {
            var now = DateTimeOffset.UtcNow;
            Require(await store.EvaluateIncidentAsync(scope, policy, new(value, samples, now), now, token));
        }
    }

    private static void Require(bool applied)
    {
        if (!applied) throw new InvalidOperationException("The disposable operations evaluation step was rejected.");
    }
}
