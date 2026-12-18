#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../MacLocalInstallation.cs
#:include ../MacLocalPostgreSql.cs
#:project ../../../src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj

using System.Reflection;
using System.Text.Json;
using Confluxor.Host;

using var input = JsonDocument.Parse("""
    [
      {
        "repository": " fixture ",
        "nested": {
          "description": "line one\nline two } => value",
          "scope": ["read"]
        }
      }
    ]
    """);
var method = typeof(MacLocalInstallation).GetMethod("CompactWorkSources", BindingFlags.NonPublic | BindingFlags.Static)
    ?? throw new InvalidOperationException("Missing work-source environment serializer.");
var compact = (string?)method.Invoke(null, [input.RootElement]);
if (compact is null || compact.Contains('\n') || compact.Contains('\r'))
    throw new InvalidOperationException("Work sources spanned multiple launchd output lines.");
using var actual = JsonDocument.Parse(compact);
if (!JsonElement.DeepEquals(input.RootElement, actual.RootElement))
    throw new InvalidOperationException("Work-source serialization changed a configured value.");
Console.WriteLine("Two personal work-source environment checks passed.");
