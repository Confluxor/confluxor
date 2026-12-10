using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.WorkSources;

// Default serializer options preserve the historical source revision byte representation.
[JsonSerializable(typeof(SourceIssue))]
internal partial class IssueSourceJsonContext : JsonSerializerContext;
