using System.Collections.Immutable;
using Orchestrix.Core.Context;

namespace Orchestrix.Core.Workflows;

public enum WorkflowMode { Analyze, Build, Assist }
public enum WorkflowBoundary { Enqueue, Dispatch, ToolAction, Retry, Resume, PreparePublication }
public enum StepInputIssue { InvalidContract, UnassignedOwner, Missing, Contradictory, UnsupportedValue }

public sealed record StepInputScope(string Workspace, string Task, string Revision);
public sealed record StepInputAction(string DefinitionRevision, string Step, WorkflowMode Mode, WorkflowBoundary Boundary);
public sealed record StepInputSource(ContextOrigin Origin, string SourceId);
public sealed record StepInputRequirement(string Key, string Question, TimeSpan MaximumAge,
    ImmutableArray<StepInputSource> AcceptedSources, ImmutableArray<string> AcceptedValues);

/// <summary>A definition supplied by trusted composition for the exact dependent action.</summary>
public sealed record StepInputDefinition(int FormatVersion, string DefinitionRevision, string Step,
    WorkflowMode Mode, ImmutableArray<WorkflowBoundary> Boundaries, ImmutableArray<StepInputRequirement> Requirements);

public sealed record StepInputAuthority(StepInputScope Scope, Guid Requester, Guid? Owner,
    ImmutableArray<Guid> Delegates)
{
    // Evaluate against current server authority on every operation. No implicit requester or admin grant.
    public bool MayAnswer(StepInputScope answerScope, Guid actor) =>
        Scope == answerScope && actor != Guid.Empty && Owner is { } owner && owner != Guid.Empty &&
        (owner == actor || (!Delegates.IsDefault && Delegates.Contains(actor)));
}

/// <summary>Typed, attributable assertion supplied by an authorised evidence resolver.</summary>
public sealed record StepInputEvidence(StepInputScope Scope, string Key, string Value, ContextProvenance Provenance);
public sealed record StepInputGap(string Key, string Question, StepInputIssue Issue);
public sealed record StepInputEvaluation(ImmutableArray<StepInputGap> Gaps,
    ImmutableArray<StepInputEvidence> Citations)
{
    public bool Covered => Gaps.IsEmpty;
}

/// <summary>Pure prerequisite evaluation. Coverage conveys no execution, tool, budget or publication authority.</summary>
public static class StepInputGate
{
    public static StepInputEvaluation Evaluate(StepInputDefinition? definition, StepInputAuthority authority,
        StepInputAction action, IEnumerable<StepInputEvidence> evidence, DateTimeOffset now)
    {
        if (definition is null || definition.FormatVersion != 1 || definition.Mode != action.Mode ||
            definition.DefinitionRevision != action.DefinitionRevision || definition.Step != action.Step ||
            !Enum.IsDefined(action.Mode) || !Enum.IsDefined(action.Boundary) || string.IsNullOrWhiteSpace(definition.DefinitionRevision) ||
            string.IsNullOrWhiteSpace(definition.Step) || definition.Boundaries.IsDefaultOrEmpty ||
            !definition.Boundaries.Contains(action.Boundary) || definition.Requirements.IsDefaultOrEmpty ||
            !ValidScope(authority.Scope) || authority.Requester == Guid.Empty ||
            definition.Requirements.Any(r => !Valid(r)) ||
            definition.Requirements.Select(r => r.Key).Distinct(StringComparer.Ordinal).Count() != definition.Requirements.Length)
            return new([new("definition", "Which approved prerequisite definition applies to this action?", StepInputIssue.InvalidContract)], []);

        if (authority.Owner is null || authority.Owner == Guid.Empty)
            return new([new("owner", "Who is authorised to own this task?", StepInputIssue.UnassignedOwner)], []);

        var scoped = evidence.Where(e => e.Scope == authority.Scope).ToLookup(e => e.Key, StringComparer.Ordinal);
        var gaps = ImmutableArray.CreateBuilder<StepInputGap>();
        var citations = ImmutableArray.CreateBuilder<StepInputEvidence>();
        foreach (var rule in definition.Requirements)
        {
            var eligible = scoped[rule.Key].Where(e => !string.IsNullOrWhiteSpace(e.Value) &&
                !string.IsNullOrWhiteSpace(e.Provenance.ContentVersion) &&
                (e.Provenance.Origin != ContextOrigin.ReviewedExecution || e.Provenance.Review is not null) &&
                e.Provenance.ObservedAt <= now && now - e.Provenance.ObservedAt <= rule.MaximumAge &&
                rule.AcceptedSources.Contains(new(e.Provenance.Origin, e.Provenance.SourceId))).ToArray();
            var values = eligible.Select(e => e.Value).Distinct(StringComparer.Ordinal).ToArray();
            switch (values.Length)
            {
                case 0:
                    gaps.Add(new(rule.Key, rule.Question, StepInputIssue.Missing));
                    break;
                case 1 when rule.AcceptedValues.Contains(values[0], StringComparer.Ordinal):
                    citations.AddRange(eligible);
                    break;
                case 1:
                    gaps.Add(new(rule.Key, rule.Question, StepInputIssue.UnsupportedValue));
                    break;
                default:
                    gaps.Add(new(rule.Key, rule.Question, StepInputIssue.Contradictory));
                    break;
            }
        }
        return new(gaps.ToImmutable(), citations.ToImmutable());
    }

    private static bool ValidScope(StepInputScope scope) =>
        !string.IsNullOrWhiteSpace(scope.Workspace) && !string.IsNullOrWhiteSpace(scope.Task) &&
        !string.IsNullOrWhiteSpace(scope.Revision);

    private static bool Valid(StepInputRequirement rule) =>
        !string.IsNullOrWhiteSpace(rule.Key) && !string.IsNullOrWhiteSpace(rule.Question) &&
        rule.MaximumAge > TimeSpan.Zero && !rule.AcceptedSources.IsDefaultOrEmpty &&
        rule.AcceptedSources.All(s => Enum.IsDefined(s.Origin) && !string.IsNullOrWhiteSpace(s.SourceId)) &&
        !rule.AcceptedValues.IsDefaultOrEmpty && rule.AcceptedValues.All(value => !string.IsNullOrWhiteSpace(value));
}
