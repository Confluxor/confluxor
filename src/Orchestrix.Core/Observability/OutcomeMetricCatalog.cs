using System.Collections.Immutable;

namespace Orchestrix.Core.Observability;

/// <summary>Versioned interpretation metadata; values never confer execution or personnel authority.</summary>
public sealed class OutcomeMetricCatalog : IOutcomeMetricCatalog
{
    public int Version => 1;
    public ImmutableArray<OutcomeMetricDefinition> Definitions { get; } =
    [
        new("adoption", 1, "fraction", "Distinct eligible humans with at least the configured eligible hours in the UTC week",
            "Only verified human initiation while eligible; login, import, synthetic and service activity excluded"),
        new("repeat", 1, "fraction", "Prior-week active humans still eligible in this week",
            "Recompute from distinct identities; do not average member percentages"),
        new("acceptance", 1, "fraction", "Distinct tasks first admitted in the cohort week",
            "Explicit reviewed acceptance; open, cancelled and rejected remain visible"),
        new("first-pass", 1, "fraction", "Tasks with known completed submission-one review",
            "Missing first review is unknown, never inferred from the minimum available later submission"),
        new("tokens-per-accepted", 1, "tokens/task", "Distinct explicitly accepted tasks",
            "All attempts, full normalized metering and compatible mode/type/risk/regime; cache counted once; no ratio for zero acceptance"),
        new("linked-regressions", 1, "fraction", "Accepted reviewed Build outputs with mature, explicitly complete follow-up",
            "Human-confirmed introducing-revision link; immature and unknown follow-up shown separately")
    ];
}
