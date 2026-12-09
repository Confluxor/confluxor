using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Orchestrix.Worker.Management;

[UnsupportedOSPlatform("windows")]
internal static partial class ManagedOidcCutover
{
    private const string Observation = "orchestrix-management-oidc-v1";
    private const int StateLimit = 64 * 1024;
    private static readonly JsonDocumentOptions StrictJson = new() { MaxDepth = 6, AllowDuplicateProperties = false };

    private sealed record Journal(string Epoch, string Approval, string Direction, string Artifact, string Revocations, bool Confirmed)
    {
        internal byte[] Encode()
        {
            using var bytes = new MemoryStream();
            using (var json = new Utf8JsonWriter(bytes))
            {
                json.WriteStartObject();
                json.WriteNumber("version", 1);
                json.WriteString("epoch", Epoch);
                json.WriteString("approval", Approval);
                json.WriteString("direction", Direction);
                json.WriteString("artifact", Artifact);
                json.WriteString("revocations", Revocations);
                json.WriteString("observation", Observation);
                json.WriteBoolean("confirmed", Confirmed);
                json.WriteEndObject();
            }
            return bytes.ToArray();
        }

        internal static Journal Decode(byte[] bytes)
        {
            using var document = JsonDocument.Parse(bytes, StrictJson);
            var value = document.RootElement;
            RequireVersion(value, 8);
            if (Text(value, "observation") != Observation)
                throw new InvalidDataException("Unexpected OIDC observation.");
            return new(Text(value, "epoch"), Text(value, "approval"), Text(value, "direction"),
                Text(value, "artifact"), Text(value, "revocations"), value.GetProperty("confirmed").GetBoolean());
        }
    }

    internal static int Run(string[] args)
    {
        try
        {
            if (args is not [var root, var plan, var approval, var witnesses])
                throw new InvalidDataException("An exact OIDC plan and private witness file are required.");
            Console.WriteLine("Management OIDC observation SHA-256 " + Observe(root, plan, approval, witnesses));
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or FormatException or JsonException or KeyNotFoundException or System.Security.Cryptography.CryptographicException)
        {
            Console.Error.WriteLine("Management OIDC observation refused or interrupted. Preserve the fence and its private journal.");
            return 1;
        }
    }

    private static string Observe(string root, string planPath, string approval, string witnessesPath)
    {
        using var directory = PosixPrivateStorage.OpenDirectory(ManagedOidcConfiguration.CanonicalPath(root));
        using var rotation = PosixPrivateStorage.OpenReceipt(directory, "rotation.lock") ??
            throw new InvalidDataException("The active credential coordinator is unavailable.");
        PosixPrivateStorage.Lock(rotation);
        using var plan = ReadApproved(planPath, approval, StateLimit);
        var authorization = plan.RootElement;
        RequireVersion(authorization, 6);
        var fencedPin = Text(authorization, "epoch");
        var fenced = Read(directory, "credential-epoch.json") ?? throw new InvalidDataException("The credential fence is missing.");
        using var marker = JsonDocument.Parse(ManagedOidcConfiguration.Verify(fenced, fencedPin), StrictJson);
        var state = marker.RootElement;
        var generation = state.GetProperty("generation").GetInt32();
        if (state.GetProperty("version").GetInt32() != 1 || Text(state, "phase") != "fenced" || generation <= 1)
            throw new InvalidDataException("The OIDC observation requires the exact credential fence.");
        var managed = ManagedOidcConfiguration.Read(state.GetProperty("managementOidc"));
        if (state.TryGetProperty("oidcWithdrawal", out var withdrawal))
            return ObserveWithdrawal(root, directory, state, withdrawal, authorization, approval, witnessesPath);
        var direction = Text(authorization, "direction");
        if (Text(authorization, "operation") != "management-oidc-cutover" || direction is not ("activate" or "rollback"))
            throw new InvalidDataException("The OIDC approval has an invalid direction.");
        var prior = Text(state.GetProperty("priorArtifacts"), "oidc");
        var replacement = Text(state.GetProperty("artifacts"), "oidc");
        if (prior == replacement)
            throw new InvalidDataException("The OIDC cutover requires a changed profile.");
        var (former, selected) = direction == "activate" ? (prior, replacement) : (replacement, prior);
        var floor = ManagedOidcConfiguration.Digest(Text(authorization, "revocations"));
        var checkpoint = Read(directory, $"credential-{generation}-active.json");
        if (checkpoint != null)
        {
            using var pending = JsonDocument.Parse(checkpoint, StrictJson);
            if (Text(pending.RootElement, "phase") != "active" || pending.RootElement.GetProperty("generation").GetInt32() != generation ||
                Text(pending.RootElement.GetProperty("artifacts"), "oidc") != selected || Text(pending.RootElement, "oidcRevocations") != floor)
                throw new InvalidDataException("Finish publishing the retained active checkpoint before changing OIDC direction or floor.");
        }
        var prefix = $"credential-{generation}-oidc-";
        if (direction == "activate" && Read(directory, prefix + "rollback.json") != null)
            throw new InvalidDataException("A retained OIDC rollback supersedes forward publication.");

        var name = prefix + direction + ".json";
        var expected = new Journal(fencedPin, approval, direction, selected, floor, Confirmed: false);
        string? pendingFloor = null;
        if (Read(directory, name) is { } saved)
        {
            var previous = Journal.Decode(saved);
            if (previous with { Approval = approval, Revocations = floor, Confirmed = false } != expected)
                throw new InvalidDataException("The retained OIDC observation belongs to another transition.");
            if (previous.Confirmed)
                return previous.Approval == approval && previous.Revocations == floor ? ManagedOidcConfiguration.Seal(saved) :
                    throw new InvalidDataException("The completed OIDC observation is bound to its original approval.");
            pendingFloor = previous.Revocations;
        }

        var formerFloor = Text(state, "oidcRevocations");
        if (direction == "rollback" && Read(directory, prefix + "activate.json") is { } forwardBytes)
        {
            var forward = Journal.Decode(forwardBytes);
            if (forward.Epoch != fencedPin || forward.Direction != "activate" || forward.Artifact != replacement)
                throw new InvalidDataException("The forward OIDC observation differs from the current fence.");
            if (forward.Confirmed) formerFloor = forward.Revocations;
        }
        var (beforeFloor, afterFloor) = ManagementIdentity.RequireManagedOidcFloor(managed, formerFloor, floor, pendingFloor);
        using var witnesses = ReadApproved(witnessesPath, Text(authorization, "witnesses"), StateLimit);
        RequireVersion(witnesses.RootElement, 4);
        var before = ReadWitness(witnesses.RootElement.GetProperty("former"));
        var after = ReadWitness(witnesses.RootElement.GetProperty("selected"));
        var revoked = ReadWitness(witnesses.RootElement.GetProperty("withdrawn"));
        Write(root, directory, name, expected.Encode());
        ManagementIdentity.ObserveOidc(managed, former, selected, beforeFloor, afterFloor, before, after, revoked);
        ManagementIdentity.RequireExactLiveOidcFloor(managed, floor);
        var confirmed = (expected with { Confirmed = true }).Encode();
        Write(root, directory, name, confirmed);
        return ManagedOidcConfiguration.Seal(confirmed);
    }

    private static OidcWitness ReadWitness(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 3 ||
            !Guid.TryParseExact(Text(value, "principal"), "D", out var principal) || principal == Guid.Empty)
            throw new InvalidDataException("A witness must bind a specific enrolled principal.");
        var kind = Text(value, "kind") switch
        {
            "User" => ApiIdentityKind.User,
            "Service" => ApiIdentityKind.Service,
            _ => throw new InvalidDataException("Invalid witness identity kind.")
        };
        var bearer = Text(value, "bearer");
        if (bearer.Length is < 1 or > 8185 || !bearer.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw new InvalidDataException("An exact compact access-token witness is required.");
        return new(principal, kind, bearer);
    }

    private static void RequireVersion(JsonElement value, int fields)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != fields ||
            value.GetProperty("version").GetInt32() != 1)
            throw new InvalidDataException("The OIDC evidence schema differs from its approved version.");
    }

    private static string Text(JsonElement value, string property) =>
        value.GetProperty(property).GetString() ?? throw new InvalidDataException("Missing OIDC evidence field.");

    private static JsonDocument ReadApproved(string path, string pin, int maximum)
    {
        path = ManagedOidcConfiguration.CanonicalPath(path);
        using var directory = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(path)!);
        var bytes = Read(directory, Path.GetFileName(path), maximum) ?? throw new InvalidDataException("Missing private OIDC input.");
        return JsonDocument.Parse(ManagedOidcConfiguration.Verify(bytes, pin), StrictJson);
    }

    private static byte[]? Read(SafeFileHandle directory, string name, int maximum = StateLimit)
    {
        using var handle = PosixPrivateStorage.OpenReceipt(directory, name);
        if (handle == null) return null;
        using var input = new FileStream(handle, FileAccess.Read);
        return ManagedOidcConfiguration.ReadBytes(input, maximum);
    }

    private static void Write(string root, SafeFileHandle directory, string name, byte[] bytes)
    {
        var temporary = Path.Combine(root, ".oidc-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var input = new FileStream(temporary, new FileStreamOptions { Mode = FileMode.CreateNew,
                Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            {
                input.Write(bytes);
                input.Flush(flushToDisk: true);
            }
            File.Move(temporary, Path.Combine(root, name), overwrite: true);
            PosixPrivateStorage.Sync(directory);
        }
        finally { File.Delete(temporary); }
    }
}
