using System.Security.Cryptography;
using System.Text;

namespace Confluxor.Core.Observability;

/// <summary>Commits intent before one response handoff, holds current resource and recipient authority
/// through the write, then records its outcome. A retryable state transition cannot perform the write.</summary>
public interface IOperationalResponseDelivery
{
    Task<bool> DeliverWithCurrentAuthorityAsync(OperationalDisclosure disclosure, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<Func<bool>, CancellationToken, Task> write, CancellationToken token) =>
        throw new IOException("The adapter cannot establish current resource authority during disclosure.");
}

public sealed record OperationalRunTarget(Guid Task, Guid Run, string Revision);

public sealed record OperationalDisclosure(Guid Workspace, Guid Actor, string View, string Query,
    IReadOnlyList<OperationalRunTarget> Runs)
{
    public IReadOnlyList<PersonalRunCase>? ExpectedRunCases { get; init; }
    public IReadOnlyList<PersonalProviderEvidence>? ExpectedProviderEvidence { get; init; }
    public IReadOnlyList<PersonalIncident>? ExpectedIncidents { get; init; }
    public Guid? ExceptionGrant { get; init; }
    public bool IncidentsTruncated { get; init; }
    private bool IncidentAdministration => View is "incident-notifications" or "incident-policies" or
        "incident-policy-versions" or "incidents" or "incident-history";
    public bool RequiresAdministrator => IncidentAdministration || View is "execution" or "financial" or "providers" or "quality";
    public bool Valid => Workspace != Guid.Empty && Actor != Guid.Empty &&
        (IncidentAdministration || View is "runs" or "run" or "self-unresolved" or "self-governance" or "self-provider-evidence" or "self-incidents" or "self-financial" or "exception-history" or "execution" or "financial" or "providers" or "quality") &&
        (View=="self-unresolved" ? ExpectedRunCases is {Count:<=65} : ExpectedRunCases is null) &&
        (View=="self-provider-evidence" ? ExpectedProviderEvidence is {Count:<=65} : ExpectedProviderEvidence is null) &&
        (View == "self-incidents" ? ExpectedIncidents is { Count: <= 25 } : ExpectedIncidents is null && !IncidentsTruncated) &&
        (View == "exception-history" ? ExceptionGrant.HasValue && ExceptionGrant != Guid.Empty : ExceptionGrant is null) &&
        Runs.Count <= 25 && (View switch { "run" or "self-unresolved" or "self-governance" or "self-provider-evidence" or "self-incidents" => Runs.Count == 1, "runs" => true, _ => Runs.Count == 0 }) &&
        Runs.All(r => r.Run != Guid.Empty && r.Task != Guid.Empty && !string.IsNullOrEmpty(r.Revision));

    public string ResourceDigest()
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, true);
        writer.Write("operational-disclosure-v1");
        writer.Write(Workspace.ToByteArray());
        writer.Write(View);
        writer.Write(Query);
        if (ExceptionGrant is { } grant) writer.Write(grant.ToByteArray());
        foreach (var target in Runs)
        {
            writer.Write(target.Task.ToByteArray());
            writer.Write(target.Run.ToByteArray());
            writer.Write(target.Revision);
        }
        writer.Flush();
        return Convert.ToHexStringLower(SHA256.HashData(input.GetBuffer().AsSpan(0, checked((int)input.Length))));
    }
}

/// <summary>Commit the exact intent before admission. The bounded local write and flush
/// finish under the resource grant. A failed or incomplete handoff leaves the intent uncertain.</summary>
public static class OperationalResponseDelivery
{
    public static Task<bool> RunAsync(Func<GovernanceOutcome, Func<CancellationToken,Task>?, Task<bool>> mediate,
        Func<CancellationToken,Task> write, Func<Task> recordCompletion) =>
        RunWithGrantAsync(mediate, write, recordCompletion);

    public static async Task<bool> RunWithGrantAsync<TGrant>(Func<GovernanceOutcome, Func<TGrant,Task>?, Task<bool>> mediate,
        Func<TGrant,Task> write, Func<Task> recordCompletion)
    {
        if (!await mediate(GovernanceOutcome.Unconfirmed, null)) return false;
        var delivered = false;
        if (!await mediate(GovernanceOutcome.Allowed, async token =>
        {
            await write(token);
            delivered = true;
        })) return false;
        if (!delivered) throw new InvalidOperationException("Missing response delivery handoff.");
        await recordCompletion();
        return true;
    }
}
