using System.Security.Cryptography;
using System.Text;

namespace Orchestrix.Core.Observability;

public sealed record OperationalRunTarget(Guid Task, Guid Run, string Revision);

public sealed record OperationalDisclosure(Guid Workspace, Guid Actor, string View, string Query,
    IReadOnlyList<OperationalRunTarget> Runs)
{
    public bool RequiresAdministrator => View is "execution" or "financial" or "providers" or "quality";
    public bool Valid => Workspace != Guid.Empty && Actor != Guid.Empty &&
        View is "runs" or "run" or "self-financial" or "execution" or "financial" or "providers" or "quality" &&
        Runs.Count <= 25 && (View switch { "run" => Runs.Count == 1, "runs" => true, _ => Runs.Count == 0 }) &&
        Runs.All(r => r.Run != Guid.Empty && r.Task != Guid.Empty && !string.IsNullOrEmpty(r.Revision));

    public string ResourceDigest()
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, true);
        writer.Write("operational-disclosure-v1");
        writer.Write(Workspace.ToByteArray());
        writer.Write(View);
        writer.Write(Query);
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

/// <summary>Commit intent before the time-of-use check. Begin the local write while the grant
/// is owned, then release it before waiting for the transport and recording local completion.</summary>
public static class OperationalResponseDelivery
{
    public static async Task<bool> RunAsync(Func<GovernanceOutcome, Action?, Task<bool>> mediate,
        Func<Task> beginWrite, Func<Task> recordCompletion)
    {
        if (!await mediate(GovernanceOutcome.Unconfirmed, null)) return false;
        Task? sending = null;
        try
        {
            if (!await mediate(GovernanceOutcome.Allowed, () => sending = beginWrite())) return false;
        }
        catch
        {
            // The database can lose its commit acknowledgement after seeing a write handoff.
            // Observe the outstanding write without converting the original intent to success.
            if (sending != null) await sending;
            throw;
        }
        if (sending == null) throw new InvalidOperationException("Missing response delivery grant.");
        await sending;
        await recordCompletion();
        return true;
    }
}
