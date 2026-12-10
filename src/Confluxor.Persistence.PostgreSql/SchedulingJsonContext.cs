using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

[JsonSerializable(typeof(ImmutableArray<ResourceQuantity>))]
[JsonSerializable(typeof(ImmutableArray<ResourceObservation>))]
[JsonSerializable(typeof(ClarificationEvent))]
[JsonSerializable(typeof(WorkSourceState))]
[JsonSerializable(typeof(MemberCreditEvent))]
[JsonSerializable(typeof(DraftPublicationEvent))]
[JsonSerializable(typeof(DraftPublicationIntent))]
internal partial class SchedulingJsonContext : JsonSerializerContext;
