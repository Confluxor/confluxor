using System.Collections.Immutable;

namespace Confluxor.Core.Observability;

/// <summary>Allowlisted facts from actual review parsing. Finding text and model output never enter this contract.</summary>
public sealed record OperationalReviewEvidence(Guid Workspace, Guid Task, Guid Run, Guid Dispatch,
    string CandidateDigest, string Disposition, int Info, int Warnings, int Errors)
{
    /// <summary>The required checks later failed on this accepted candidate, which returned the run to a revision round.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ChecksFailed { get; init; }

    // An acceptance with open errors is a valid record. Only a run sealed for it may complete with one.
    public bool Valid => Workspace != Guid.Empty && Task != Guid.Empty && Run != Guid.Empty && Dispatch != Guid.Empty &&
        CandidateDigest is { Length: 64 } && CandidateDigest.All(char.IsAsciiHexDigit) &&
        Disposition is "accept" or "reject" or "revise" or "invalid" && Info is >= 0 and <= 8 &&
        Warnings is >= 0 and <= 8 && Errors is >= 0 and <= 8 && Info + Warnings + Errors <= 8 &&
        (Disposition != "invalid" || Info + Warnings + Errors == 0);
}

public interface IOperationalReviewStore
{
    Task<bool> RecordReviewAsync(OperationalReviewEvidence evidence, CancellationToken token);
    Task<ImmutableArray<OperationalReviewEvidence>> ReadReviewsAsync(Guid workspace, Guid[] runs, CancellationToken token);
}
