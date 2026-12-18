using Confluxor.Core.Workflows;

internal static class SealedIntentContinuity
{
    internal static void Verify(EngineeringRunIntent historical, AcceptedTaskProjection proof)
    {
        var seal = new EngineeringSourceBaseline(historical.Workspace, historical.Run, historical.Policy.Repository,
            historical.Policy.SourcePolicy, proof.SourceDigest);
        var current = historical with { AcceptedProjection = proof with { CurrentTaskRevision = "14:0" } };
        if (!current.MatchesAcceptedSource(historical, seal))
            throw new InvalidOperationException("A newer equivalent projection must preserve accepted source identity.");
        foreach (var changed in new[]
        {
            current with { AcceptedProjection = null },
            current with { AcceptedProjection = proof with { ProviderIssueRevision = "different-provider-revision" } },
            current with { AcceptedProjection = proof with { InstructionSha256 = new('e', 64) } },
            current with { AcceptedProjection = proof with { SourceDigest = new('f', 64) } },
            current with { Principal = Guid.NewGuid() },
            current with { Policy = current.Policy with { ExecutionPolicy = new('e', 64) } },
            current with { Policy = current.Policy with { SourcePolicy = new('e', 64) } },
            current with { TaskRevision = "14:0" }
        })
            if (changed.MatchesAcceptedSource(historical, seal))
                throw new InvalidOperationException("Changed accepted identity must refuse source acquisition.");
        Console.WriteLine("9 sealed intent continuity checks passed.");
    }
}
