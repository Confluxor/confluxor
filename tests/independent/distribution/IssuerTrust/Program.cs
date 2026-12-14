using System.Text.Json;
using System.Security.Authentication;
using Confluxor.Clients;

if (args is not [_, _] and not [_, _, "--code-exchange" or "--reject-metadata" or "--reject-tls"])
    return 2;

using var document = JsonDocument.Parse(File.ReadAllBytes(args[0]));
string Field(string name) => document.RootElement.GetProperty(name).GetString()!;
var registration = new PublicClientRegistration(new(Field("issuer")), new(Field("discovery")),
    new(Field("authorizationEndpoint")), new(Field("tokenEndpoint")), Field("clientId"),
    new(Field("redirectUri")), Field("resourceParameter"), Field("resource"), Field("scope"));
using var anchor = PrivateHttps.ReadIssuerAnchor(args[1]);
var signIn = new PublicClientSignIn(registration);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));

if (args is [_, _, "--reject-metadata" or "--reject-tls"])
{
    try { await signIn.VerifyIssuerAsync(anchor, deadline.Token); }
    catch (InvalidOperationException error) when (args[2] == "--reject-metadata")
    {
        Console.WriteLine("PASS issuer metadata denied: " + error.Message);
        return 0;
    }
    catch (HttpRequestException error) when (args[2] == "--reject-tls" &&
        error.InnerException is AuthenticationException)
    {
        Console.WriteLine("PASS issuer TLS denied: " + error.InnerException.Message);
        return 0;
    }
    throw new InvalidOperationException("An invalid issuer was accepted.");
}

if (args is [_, _, "--code-exchange"])
{
    await signIn.VerifyIssuerAsync(anchor, deadline.Token);
    Console.WriteLine(signIn.AuthorizationUri().AbsoluteUri);
    var returned = new Uri(await Console.In.ReadLineAsync(deadline.Token) ?? throw new InvalidDataException("Missing callback."));
    var fields = returned.Query.TrimStart('?').Split('&')
        .Select(field => field.Split('=', 2)).ToDictionary(field => field[0], field => Uri.UnescapeDataString(field[1]));
    using var request = signIn.Redeem(returned, fields["state"], fields["code"]);
    using var issuerClient = signIn.CreateIssuerClient(anchor);
    using var response = await issuerClient.SendAsync(request, deadline.Token);
    if (!response.IsSuccessStatusCode)
        throw new InvalidOperationException($"Issuer exchange returned HTTP {(int)response.StatusCode}.");
    using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token));
    var token = body.RootElement.GetProperty("access_token").GetString()!.Split('.');
    using var header = Decode(token[0]);
    using var claims = Decode(token[1]);
    if (body.RootElement.GetProperty("token_type").GetString() != "Bearer" ||
        header.RootElement.GetProperty("typ").GetString() != "at+jwt" ||
        claims.RootElement.GetProperty("iss").GetString() != registration.Issuer.OriginalString ||
        claims.RootElement.GetProperty("aud").GetString() != registration.Resource ||
        claims.RootElement.GetProperty("azp").GetString() != registration.ClientId)
        throw new InvalidOperationException("Issuer certificate-scoped exchange returned unexpected token claims.");
    Console.WriteLine("PASS genuine Keycloak authorization-code exchange through the scoped issuer client.");
    return 0;
}

using var http = signIn.CreateIssuerClient(anchor);
await Deny(new PublicClientSignIn(registration with { TokenEndpoint = new("https://127.0.0.1:1/token") }),
    "rejects token endpoint outside the issuer authority");
await Refuse(new HttpRequestMessage(HttpMethod.Get, new Uri(registration.Issuer, "/")));
await Refuse(new HttpRequestMessage(HttpMethod.Post, registration.Discovery));
using var altered = new HttpRequestMessage(HttpMethod.Get, registration.Discovery);
altered.Headers.Host = "other.invalid";
await Refuse(altered);
Console.WriteLine("PASS issuer client refuses unrelated paths, inappropriate methods and an overridden host.");
await signIn.VerifyIssuerAsync(anchor, deadline.Token);
Console.WriteLine("PASS genuine Keycloak issuer discovery and pinned metadata.");
return 0;

async Task Deny(PublicClientSignIn selected, string description)
{
    try { await selected.VerifyIssuerAsync(anchor, deadline.Token); }
    catch (ArgumentException)
    {
        Console.WriteLine("PASS " + description + ".");
        return;
    }
    throw new InvalidOperationException("Foreign issuer authority was accepted.");
}

async Task Refuse(HttpRequestMessage request)
{
    using (request)
    {
        try { using var response = await http.SendAsync(request, deadline.Token); }
        catch (InvalidOperationException) { return; }
    }
    throw new InvalidOperationException("An unrelated issuer HTTP request escaped the configured endpoints.");
}

static JsonDocument Decode(string segment)
{
    var base64 = segment.Replace('-', '+').Replace('_', '/');
    return JsonDocument.Parse(Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '=')));
}
