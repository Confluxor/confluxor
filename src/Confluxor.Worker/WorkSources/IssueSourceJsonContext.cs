using System.Text.Json.Serialization;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.WorkSources;

// Default serializer options preserve the historical source revision byte representation.
[JsonSerializable(typeof(SourceIssue))]
[JsonSerializable(typeof(GitHubIssueContent))]
internal partial class IssueSourceJsonContext : JsonSerializerContext;
