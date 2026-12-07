using System.Collections.Immutable;
using System.Text;
using Orchestrix.Core.Observability;

namespace Orchestrix.Core;

public enum ManagedToolOperation
{
    ReadRepositoryText = 1,
    SyntheticRun = 2
}

public sealed record ManagedToolRequest(ManagedToolOperation Operation, ExecutionAccess Access, string? Path = null);

/// <summary>An exact operation and target approved for one trusted caller's session.</summary>
public sealed record ManagedToolGrant(ManagedToolOperation Operation, string? Path = null);

public enum ManagedToolStatus
{
    Denied,
    Unsupported,
    Unavailable,
    Succeeded
}

public sealed record ManagedToolResult(ManagedToolStatus Status)
{
    // Local reference data for the trusted host. Excluded from this record's diagnostic representation.
    public string? ReferenceText { get; internal init; }

    public override string ToString() => Status.ToString();
}

/// <summary>
/// Task-local dispatch over a trusted, immutable projection of repository text.
/// No host paths, executable names, URLs, or callbacks are accepted by dispatch.
/// </summary>
public sealed class ManagedToolSession
{
    private const int MaximumEntries = 128;
    private const int MaximumTextBytes = 64 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly ImmutableDictionary<string, string> repository;
    private readonly ImmutableHashSet<ManagedToolGrant> grants;
    private readonly Scheduling.ScheduledStepInputs? stepInputs;
    private readonly TimeProvider clock;

    public ManagedToolSession(IEnumerable<KeyValuePair<string, string>> repositoryText,
        IEnumerable<ManagedToolGrant> approvedGrants, Scheduling.ScheduledStepInputs? stepInputs = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(repositoryText);
        ArgumentNullException.ThrowIfNull(approvedGrants);

        var files = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var (path, text) in repositoryText)
        {
            if (files.Count == MaximumEntries || !IsRepositoryPath(path) ||
                !IsBoundedText(text) || !files.TryAdd(path, text))
                throw new ArgumentException("Invalid repository projection.", nameof(repositoryText));
        }

        var permissions = ImmutableHashSet.CreateBuilder<ManagedToolGrant>();
        foreach (var grant in approvedGrants)
        {
            if (permissions.Count == MaximumEntries || grant is null ||
                !HasValidTarget(grant.Operation, grant.Path) || !permissions.Add(grant))
                throw new ArgumentException("Invalid managed tool grant.", nameof(approvedGrants));
        }

        this.stepInputs = stepInputs;
        this.clock = clock ?? TimeProvider.System;
        repository = files.ToImmutable();
        grants = permissions.ToImmutable();
    }

    /// <summary>Return a governed tool result only after recording the decision in the trusted journal.</summary>
    public async Task<ManagedToolResult> InvokeGovernedAsync(ManagedToolRequest request, IScopedGovernanceJournal journal,
        Guid run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        if (run == Guid.Empty) throw new ArgumentException("A run identity is required.", nameof(run));
        if (stepInputs is null) throw new InvalidOperationException("Trusted tool inputs are required.");

        var result = Invoke(request, cancellationToken);
        var scope = stepInputs.Authority.Scope;
        var entry = new OperationalEvent(0, 1, "job",
            Guid.TryParse(scope.Workspace, out var workspace) ? workspace : null,
            Guid.TryParse(scope.Task, out var task) ? task : null,
            run, run, null, null, null, null, null, null, clock.GetUtcNow(), default, null, null)
        {
            Governance = new(GovernanceRule.ManagedTool,
                result.Status == ManagedToolStatus.Succeeded ? GovernanceOutcome.Allowed : GovernanceOutcome.Denied,
                Guid.NewGuid(), stepInputs.Authority.Requester, PolicyDigest: stepInputs.EngineeringPolicyDigest,
                Before: Enum.IsDefined(request.Operation) ? (int)request.Operation : null, After: (int)result.Status)
        };
        await journal.AppendGovernanceAsync(entry, cancellationToken);
        return result;
    }

    public ManagedToolResult Invoke(ManagedToolRequest request, CancellationToken cancellationToken = default)
    {
        using var span = Orchestrix.Core.Observability.EngineTrace.Start(Orchestrix.Core.Observability.EngineOperation.ManagedTool);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (stepInputs is not null && (stepInputs.MembershipRevision is not null ||
            !stepInputs.Evaluate(Workflows.WorkflowBoundary.ToolAction, clock.GetUtcNow()).Covered))
            return new(ManagedToolStatus.Denied);

        // Every access dimension outside the operation's exact envelope is unavailable.
        // Repository reads resolve logical snapshot keys only. Neither operation has host file,
        // process, network, external disclosure, or external-effect capabilities.
        var supported = request.Operation switch
        {
            ManagedToolOperation.ReadRepositoryText => request.Access == ExecutionAccess.FilesystemRead,
            ManagedToolOperation.SyntheticRun => request.Access == ExecutionAccess.None,
            _ => false
        };
        if (!supported)
            return new(ManagedToolStatus.Unsupported);
        if (!HasValidTarget(request.Operation, request.Path) ||
            !grants.Contains(new ManagedToolGrant(request.Operation, request.Path)))
            return new(ManagedToolStatus.Denied);

        cancellationToken.ThrowIfCancellationRequested();
        if (request.Operation == ManagedToolOperation.SyntheticRun)
            return new(ManagedToolStatus.Succeeded) { ReferenceText = "synthetic result" };

        return repository.TryGetValue(request.Path!, out var text)
            ? new(ManagedToolStatus.Succeeded) { ReferenceText = text }
            : new(ManagedToolStatus.Unavailable);
    }

    private static bool HasValidTarget(ManagedToolOperation operation, string? path) => operation switch
    {
        ManagedToolOperation.ReadRepositoryText => IsRepositoryPath(path),
        ManagedToolOperation.SyntheticRun => path is null,
        _ => false
    };

    private static bool IsRepositoryPath(string? path) =>
        path is { Length: > 0 and <= 1024 } &&
        path.Split('/').All(segment =>
            segment is { Length: > 0 } && char.IsAsciiLetterOrDigit(segment[0]) &&
            segment[^1] != '.' && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'));

    private static bool IsBoundedText(string? value)
    {
        if (value is null || value.Length > MaximumTextBytes)
            return false;

        try
        {
            return Utf8.GetByteCount(value) <= MaximumTextBytes;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }
}
