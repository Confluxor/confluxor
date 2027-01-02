using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Confluxor.CredentialGuard;

internal enum GuardOperation { Announce, Renew, Token, Connect, SignIn, Status, SignOut, Cancel, Confirm, Challenge, Approve, Decline }

internal enum GuardRefusal { InvalidRequest, NotPermitted, Busy, Unavailable, Outdated, Conflict }

internal sealed record GuardRequest(string Provider, GuardOperation Operation, JsonElement? Details = null);

internal sealed record GuardReply(GuardRefusal? Refusal, JsonElement? Details = null)
{
    /// <summary>Takes over the connection after the reply. Only "connect" uses it.</summary>
    internal GuardTunnel? Tunnel { get; private init; }
    internal static GuardReply Connected(GuardTunnel tunnel) => new(null, null) { Tunnel = tunnel };
    internal static GuardReply Done(JsonElement? details = null) => new(null, details);
    internal static GuardReply Refused(GuardRefusal reason) => new(reason);
}

/// <summary>
/// The guard's messages. Each one is a 4-byte big-endian length followed by that many bytes of UTF-8 JSON.
/// A connection carries one request and one reply. Anything not listed here is refused.
/// </summary>
internal static class GuardMessages
{
    internal const int MaximumBytes = 32 * 1024;
    internal const string ChatGpt = "chatgpt";
    private const int Version = 1;

    private static readonly (string Name, GuardOperation Operation)[] Operations =
    [
        ("announce", GuardOperation.Announce), ("renew", GuardOperation.Renew), ("token", GuardOperation.Token), ("connect", GuardOperation.Connect),
        ("sign-in", GuardOperation.SignIn), ("status", GuardOperation.Status), ("sign-out", GuardOperation.SignOut),
        ("cancel", GuardOperation.Cancel), ("confirm", GuardOperation.Confirm), ("challenge", GuardOperation.Challenge),
        ("approve", GuardOperation.Approve), ("decline", GuardOperation.Decline)
    ];

    private static readonly (string Name, GuardRefusal Refusal)[] Refusals =
    [
        ("invalid-request", GuardRefusal.InvalidRequest), ("not-permitted", GuardRefusal.NotPermitted),
        ("busy", GuardRefusal.Busy), ("unavailable", GuardRefusal.Unavailable),
        ("outdated", GuardRefusal.Outdated), ("conflict", GuardRefusal.Conflict)
    ];

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8, AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record RequestMessage(int Version, string Provider, string Operation,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Details = default);
    private sealed record ReplyMessage(int Version, string? Refused = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Details = default);

    internal static GuardRequest? ReadRequest(ReadOnlySpan<byte> message)
    {
        var read = Read<RequestMessage>(message);
        var operation = Array.FindIndex(Operations, known => known.Name == read?.Operation);
        return read is { Version: Version, Provider: ChatGpt } && operation >= 0 && ObjectOrNothing(read.Details)
            ? new(read.Provider, Operations[operation].Operation, Given(read.Details)) : null;
    }

    internal static GuardReply? ReadReply(ReadOnlySpan<byte> message)
    {
        if (Read<ReplyMessage>(message) is not { Version: Version } read || !ObjectOrNothing(read.Details)) return null;
        if (read.Refused is null) return new(null, Given(read.Details));
        var refusal = Array.FindIndex(Refusals, known => known.Name == read.Refused);
        return refusal >= 0 && Given(read.Details) is null ? new(Refusals[refusal].Refusal) : null;
    }

    internal static byte[] Write(GuardRequest request) => JsonSerializer.SerializeToUtf8Bytes(new RequestMessage(Version,
        request.Provider, Operations.Single(known => known.Operation == request.Operation).Name, request.Details ?? default), Json);

    internal static byte[] Write(GuardReply reply) => JsonSerializer.SerializeToUtf8Bytes(new ReplyMessage(Version,
        reply.Refusal is { } refusal ? Refusals.Single(known => known.Refusal == refusal).Name : null, reply.Details ?? default), Json);

    // A missing field is Undefined. A field that says null is not the same and is refused.
    private static bool ObjectOrNothing(JsonElement details) => details.ValueKind is JsonValueKind.Undefined or JsonValueKind.Object;
    private static JsonElement? Given(JsonElement details) => details.ValueKind == JsonValueKind.Undefined ? null : details;

    /// <summary>A request's details in exactly the given form, or null.</summary>
    internal static T? Details<T>(JsonElement? details) where T : class
    {
        try { return details?.Deserialize<T>(Json); }
        catch (JsonException) { return null; }
    }

    private static T? Read<T>(ReadOnlySpan<byte> message) where T : class
    {
        if (message.Length == 0 || message.Length > MaximumBytes || !Utf8.IsValid(message)) return null;
        try { return JsonSerializer.Deserialize<T>(message, Json); }
        catch (JsonException) { return null; }
    }
}
