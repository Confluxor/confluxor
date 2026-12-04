using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Orchestrix.Core.Observability;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(OutcomeSignal))]
[JsonSerializable(typeof(ImmutableArray<OutcomeSignal>))]
[JsonSerializable(typeof(OutcomeReport))]
[JsonSerializable(typeof(OutcomeAggregateExport))]
[JsonSerializable(typeof(OutcomeQuery))]
[JsonSerializable(typeof(ImmutableArray<OutcomeMembership>))]
public partial class OutcomeJsonContext : JsonSerializerContext;
