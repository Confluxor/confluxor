using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Persistence.PostgreSql;

[JsonSerializable(typeof(ImmutableArray<ResourceQuantity>))]
[JsonSerializable(typeof(ImmutableArray<ResourceObservation>))]
[JsonSerializable(typeof(ClarificationEvent))]
[JsonSerializable(typeof(WorkSourceState))]
[JsonSerializable(typeof(MemberCreditEvent))]
[JsonSerializable(typeof(DraftPublicationEvent))]
[JsonSerializable(typeof(DraftPublicationIntent))]
internal partial class SchedulingJsonContext : JsonSerializerContext;
