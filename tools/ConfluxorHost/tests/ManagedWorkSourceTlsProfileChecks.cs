#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../MacLocalInstallation.cs
#:include ../MacLocalPostgreSql.cs
#:project ../../../src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj

using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Host;

if (!OperatingSystem.IsMacOS()) return 77;
var fixture = Directory.CreateDirectory(Path.Combine("/private/tmp", $"confluxor-managed-source-tls-{Guid.NewGuid():N}"),
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
int passed = 0;
try
{
    var catalog = Path.Combine(fixture.FullName, "catalog.json");
    var grant = Path.Combine(fixture.FullName, "grant.json");
    File.WriteAllText(catalog, "{}");
    File.WriteAllText(grant, "{}");
    File.SetUnixFileMode(catalog, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    File.SetUnixFileMode(grant, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    var managedReader = typeof(MacLocalInstallation).GetMethod("AddManagedEngineeringSettings",
        BindingFlags.NonPublic | BindingFlags.Static) ?? throw new InvalidOperationException("Missing managed settings reader.");
    var validSource = new object[] { new { kind = "github" } };

    var supplied = Read(Payload(validSource, "platform"));
    Check(supplied["WORK_SOURCE_TLS_BACKEND"] == "platform" && supplied["LOCAL_ENGINEERING_MANAGED"] == "enabled",
        "the pinned managed profile forwards the explicit platform TLS backend");
    Check(!Read(Payload(validSource)).ContainsKey("WORK_SOURCE_TLS_BACKEND"),
        "an omitted selector keeps the default TLS backend");
    Check(Denied(Payload([], "platform")) &&
        Denied(new() { ["INSTALLATION_GRANTS_FILE"] = "grant.json", ["WORK_SOURCE_TLS_BACKEND"] = "platform" }),
        "the explicit backend requires a selected work source");
    Check(Denied(Payload(validSource, "hybrid-required")) && Denied(Payload(validSource, "Platform")) &&
        Denied(Payload(validSource, true)), "only the exact typed platform option is accepted");
    Check(Denied(Payload(validSource, "platform"), useIncorrectPin: true),
        "the selector still requires an exact managed configuration pin");
    Console.WriteLine($"PASS Managed work source TLS profile ({passed} checks)");
    return 0;

    Dictionary<string, object> Payload(object[] sources, object? backend = null)
    {
        var value = new Dictionary<string, object> { ["INSTALLATION_GRANTS_FILE"] = "grant.json", ["WORK_SOURCES"] = sources };
        if (backend is not null) value["WORK_SOURCE_TLS_BACKEND"] = backend;
        return value;
    }

    Dictionary<string, string> Read(Dictionary<string, object> value, bool useIncorrectPin = false)
    {
        var path = Path.Combine(fixture.FullName, "managed.json");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        File.WriteAllBytes(path, bytes);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var settings = new Dictionary<string, string> { ["ENGINEERING_FILE"] = catalog,
            ["LOCAL_ENGINEERING_CATALOG_SHA256"] = Digest(File.ReadAllBytes(catalog)) };
        try
        {
            managedReader.Invoke(null, [fixture.FullName, useIncorrectPin ? new string('0', 64) : Digest(bytes), settings]);
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
        }
        return settings;
    }

    bool Denied(Dictionary<string, object> value, bool useIncorrectPin = false)
    {
        try { Read(value, useIncorrectPin); return false; }
        catch (Exception error) when (error.GetType().Name == "LocalSetupException") { return true; }
    }
}
finally { fixture.Delete(recursive: true); }

static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    passed++;
    Console.WriteLine("PASS " + label);
}
