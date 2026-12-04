using System.Text.Json.Serialization;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.WorkSources;

// Default serializer options preserve the historical source revision byte representation.
[JsonSerializable(typeof(SourceIssue))]
internal partial class IssueSourceJsonContext : JsonSerializerContext;
