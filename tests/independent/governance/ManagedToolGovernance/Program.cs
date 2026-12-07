using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

var actor = Guid.NewGuid();
var run = Guid.NewGuid();
var scope = new StepInputScope(Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), "fixture-revision");
var definition = new StepInputDefinition(1, "v1", "test-tool", WorkflowMode.Analyze, [WorkflowBoundary.ToolAction],
    [new("purpose", "Purpose?", TimeSpan.FromMinutes(5), [new(ContextOrigin.Repository, "policy")], ["review"])]);
var inputs = new ScheduledStepInputs(definition, new(scope, actor, actor, []), "test-tool",
    [new(scope, "purpose", "review", new(ContextOrigin.Repository, "policy", DateTimeOffset.UtcNow, "v1"))]);
const string path = "synthetic.txt";
const string body = "protected synthetic reference";
var tool = new ManagedToolSession([new(path, body)], [new(ManagedToolOperation.ReadRepositoryText, path)], inputs);
var journal = new FixtureJournal();
var read = new ManagedToolRequest(ManagedToolOperation.ReadRepositoryText, ExecutionAccess.FilesystemRead, path);
var allowed = await tool.InvokeGovernedAsync(read, journal, run);
var refused = await tool.InvokeGovernedAsync(read with { Path = "other.txt" }, journal, run);
if (allowed.ReferenceText != body || refused.Status != ManagedToolStatus.Denied || refused.ReferenceText is not null ||
    journal.Events.Count != 2 || journal.Events.Any(e => e.Run != run || e.Governance?.Actor != actor) ||
    journal.Events[0].Governance?.Outcome != GovernanceOutcome.Allowed ||
    journal.Events[1].Governance?.Outcome != GovernanceOutcome.Denied ||
    journal.Events.Any(e => e.ToString().Contains(body) || e.ToString().Contains(path)))
    throw new InvalidOperationException("Managed tool audit attribution failed.");

journal.Unavailable = true;
try
{
    await tool.InvokeGovernedAsync(read, journal, run);
    throw new InvalidOperationException("A result escaped mandatory audit failure.");
}
catch (IOException) { }

Console.WriteLine("Managed tool governance: 3 checks passed.");

sealed class FixtureJournal : IScopedGovernanceJournal
{
    public bool Unavailable { get; set; }
    public List<OperationalEvent> Events { get; } = [];
    public Task AppendGovernanceAsync(OperationalEvent entry, CancellationToken token)
    {
        if (Unavailable) throw new IOException("Synthetic durable journal failure.");
        Events.Add(entry);
        return Task.CompletedTask;
    }
}
