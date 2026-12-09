using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Orchestrix.Worker.Inference;

namespace Orchestrix.Worker.Management;

internal sealed class InstalledCredentialReferences
{
    internal sealed record View([property:JsonPropertyName("ref")] string Reference, string Provider, string Mechanism,
        string[] Purposes, string Recipient, Guid Version, string State, string UpstreamValidity,
        DateTimeOffset? ExpiresAtUtc, DateTimeOffset? QualifiedAtUtc, DateTimeOffset RouteQualifiedAtUtc,
        DateTimeOffset RouteExpiresAtUtc, string Receipt, string Owner);
    internal sealed record Page(View[] References);
    private readonly ProviderEpochCredentials custody;
    private readonly Dictionary<string,View> views;
    private readonly Func<string,QualifiedGateway?> route;

    internal InstalledCredentialReferences(Guid deployment, ProviderEpochCredentials custody, Func<string,QualifiedGateway?> route)
    {
        if (deployment == Guid.Empty) throw new InvalidDataException("Missing deployment identity.");
        this.custody = custody;
        this.route = route;
        using var lease = custody.HoldInvocation();
        views = new(StringComparer.Ordinal);
        foreach (var (provider, model, version) in custody.SelectedVersions())
        {
            var gateway = route(provider);
            if (gateway == null || gateway.Route.ProviderId != provider || gateway.Route.Model != model)
                throw new InvalidDataException("A public credential selection requires its active qualified gateway route.");
            var reference = Digest($"provider-reference-v1\n{deployment:D}\n{provider}");
            var recipient = Digest($"provider-recipient-v1\n{deployment:D}\n{provider}\n{gateway.Recipient}");
            var receipt = Digest($"provider-enrollment-v1\n{custody.EpochReceipt}\n{reference}\n{version:D}\n{gateway.EvidenceDigest}");
            bool instrument = gateway.Evidence.Native != null;
            views.Add(reference,new(reference,provider,instrument ? "instrument-issuer-bearer" : "gateway-bearer",
                instrument ? ["authorize-native-inference","settle-native-inference"] : ["gateway-inference"],recipient,version,
                "enrolled","unknown",null,null,gateway.VerifiedAt,gateway.ExpiresAt,receipt,"deployment"));
        }
    }

    internal bool Current => custody.Current;
    internal IDisposable? TryHold()
    {
        try { return custody.HoldInvocation(); }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException) { return null; }
    }
    internal bool VerifyCurrentCustody(View selection)
    {
        try
        {
            var gateway = route(selection.Provider);
            if (gateway is null || gateway.Route.ProviderId != selection.Provider ||
                selection.Receipt != Digest($"provider-enrollment-v1\n{custody.EpochReceipt}\n{selection.Reference}\n{selection.Version:D}\n{gateway.EvidenceDigest}") ||
                !gateway.Current || gateway.Clock.GetUtcNow() >= gateway.StatusExpiresAt) return false;
            custody.VerifySelected(selection.Provider, selection.Version);
            return gateway.Current && gateway.Clock.GetUtcNow() < gateway.StatusExpiresAt && Current;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or JsonException or CryptographicException)
        {
            return false;
        }
    }

    internal View? Find(string reference) => views.GetValueOrDefault(reference);
    internal Page List() => new(views.Values.OrderBy(v=>v.Provider,StringComparer.Ordinal).ToArray());
    internal static bool IsDigest(string? value) => value is {Length:64} && value.All(char.IsAsciiHexDigitLower);
    private static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

internal sealed partial class InstallationManagementApi
{
    internal const string ReadCredentials = "installation.credentials.read";
    internal const string ValidateCredentials = "installation.credentials.validate";
    internal const string VerifyCredentialCustody = "installation.credentials.verify-custody";
    private sealed record CredentialCheck([property:JsonRequired] Guid Operation, [property:JsonRequired] Guid ExpectedVersion,
        [property:JsonRequired] string ExpectedReceipt, [property:JsonRequired] string Action);
    private sealed record CredentialResult(Guid Operation, [property:JsonPropertyName("ref")] string Reference, Guid Version, string Receipt, string State,
        [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UpstreamValidity = null);

    private static async Task<CredentialCheck?> ReadCredentialCheck(HttpContext context, string expectedAction)
    {
        var request=context.Request;
        if (!request.HasJsonContentType() || request.ContentLength is not (>0 and <=1024) ||
            request.Headers.ContainsKey("Content-Encoding") || request.Headers.ContainsKey("Transfer-Encoding") ||
            context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not {IsReadOnly:false} size) return null;
        size.MaxRequestBodySize=request.ContentLength;
        var bytes=new byte[(int)request.ContentLength];
        try
        {
            await request.Body.ReadExactlyAsync(bytes,context.RequestAborted);
            if(await request.Body.ReadAsync(new byte[1],context.RequestAborted)!=0) return null;
            var body=JsonSerializer.Deserialize(bytes,CredentialWire.Default.CredentialCheck);
            return body != null && body.Action == expectedAction && body.Operation!=Guid.Empty && body.ExpectedVersion!=Guid.Empty &&
                InstalledCredentialReferences.IsDigest(body.ExpectedReceipt) ? body : null;
        }
        catch(Exception error) when(error is JsonException or EndOfStreamException) {return null;}
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false)]
    [JsonSerializable(typeof(InstalledCredentialReferences.Page))]
    [JsonSerializable(typeof(InstalledCredentialReferences.View))]
    [JsonSerializable(typeof(CredentialCheck))]
    [JsonSerializable(typeof(CredentialResult))]
    private sealed partial class CredentialWire : JsonSerializerContext;
}
