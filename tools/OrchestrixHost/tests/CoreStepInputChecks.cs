#:project ../../../src/Orchestrix.Core/Orchestrix.Core.csproj

using System.Collections.Immutable;
using Orchestrix.Core.Context;
using Orchestrix.Core.Workflows;

var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
var scope = new StepInputScope("fixture-workspace", "csv-export", "revision-2");
var owner = Guid.NewGuid();
var requester = Guid.NewGuid();
var delegateId = Guid.NewGuid();
var authority = new StepInputAuthority(scope, requester, owner, [delegateId]);
var rule = new StepInputRequirement("archived", "Should the export include archived customers?",
    TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "export-policy")], ["include", "exclude"]);
var evidence = new StepInputEvidence(scope, "archived", "exclude",
    new(ContextOrigin.Repository, "export-policy", now.AddMinutes(-10), "policy-3"));

foreach (var mode in Enum.GetValues<WorkflowMode>())
{
    var definition = new StepInputDefinition(1, "workflow-1", "csv", mode,
        Enum.GetValues<WorkflowBoundary>().ToImmutableArray(), [rule]);
    foreach (var boundary in Enum.GetValues<WorkflowBoundary>())
    {
        var action = new StepInputAction("workflow-1", "csv", mode, boundary);
        StepInputEvaluation Check(params StepInputEvidence[] entries) =>
            StepInputGate.Evaluate(definition, authority, action, entries, now);

        Require(Check().Gaps.Single().Issue == StepInputIssue.Missing, "Missing CSV rule");
        var documented = Check(evidence);
        Require(documented.Covered && documented.Citations.Single() == evidence, "Cite applicable CSV rule");
        Require(Check(evidence, evidence with { Value = "include" }).Gaps.Single().Issue ==
            StepInputIssue.Contradictory, "Contradicting rules block");
        Require(Check(evidence with { Scope = scope with { Revision = "revision-1" } }).Gaps.Single().Issue ==
            StepInputIssue.Missing, "Prior task revision cannot supply evidence");
        Require(Check(evidence with { Provenance = evidence.Provenance with
            { ObservedAt = now.AddHours(-2) } }).Gaps.Single().Issue == StepInputIssue.Missing, "Stale rule");
        Require(Check(evidence with { Provenance = evidence.Provenance with
            { SourceId = "unapproved-source" } }).Gaps.Single().Issue == StepInputIssue.Missing, "Unapproved source");
        Require(Check(evidence with { Value = "fix the CSV" }).Gaps.Single().Issue ==
            StepInputIssue.UnsupportedValue, "Insufficient answer");
        Require(!StepInputGate.Evaluate(definition, authority, action with { Step = "other-step" },
            [evidence], now).Covered, "Another step's declaration gives no coverage");
        Require(!StepInputGate.Evaluate(definition, authority with { Owner = null }, action,
            [evidence], now).Covered, "Missing owner blocks coverage");
        Require(!StepInputGate.Evaluate(definition with { Requirements = [] }, authority, action,
            [evidence], now).Covered, "An undeclared requirement cannot permit an effect");
    }
}

Require(authority.MayAnswer(scope, owner), "Current owner");
Require(authority.MayAnswer(scope, delegateId), "Current delegate");
Require(!authority.MayAnswer(scope, requester), "Requester does not inherit decision authority");
Require(!authority.MayAnswer(scope, Guid.NewGuid()), "Unassigned workspace actor");
Require(!(authority with { Delegates = [] }).MayAnswer(scope, delegateId), "Revoked delegate");
Require(!authority.MayAnswer(scope with { Revision = "revision-1" }, owner), "Old revision");
Require(!(authority with { Owner = null }).MayAnswer(scope, delegateId), "Unknown owner");
Console.WriteLine("PASS CoreStepInputChecks scenario");
return 0;

static void Require(bool condition, string contract)
{
    if (!condition)
        throw new InvalidOperationException(contract);
}
