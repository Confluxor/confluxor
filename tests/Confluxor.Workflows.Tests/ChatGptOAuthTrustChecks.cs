using System.Net;
using System.Text.Json;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Transport;

internal static class ChatGptOAuthTrustChecks
{
    private const string Prefix = "CONFLUXOR_CHATGPT_OAUTH_";
    private static readonly Uri Discovery = new("https://auth.openai.com/.well-known/openid-configuration");

    internal static void Run()
    {
        using var handler = ChatGptOAuthTransport.Configure(_ => null)(Discovery);
        if (handler is not SocketsHttpHandler sockets || sockets.AllowAutoRedirect ||
            sockets.SslOptions.CertificateChainPolicy?.RevocationMode !=
                System.Security.Cryptography.X509Certificates.X509RevocationMode.Offline)
            throw new Exception("Platform trust or revocation changed when the profile was absent.");
        Console.WriteLine("PASS absent OAuth trust profile retains strict platform transport");

        Denied(new() { ["TRUST_ANCHOR_DER"] = "/nonexistent" });
        Console.WriteLine("PASS incomplete OAuth trust profile denied");
        Denied(new()
        {
            ["TRUST_ANCHOR_DER"] = "relative.der",
            ["TRUST_ANCHOR_SHA256"] = new string('a', 64)
        });
        Console.WriteLine("PASS relative OAuth trust path denied");

        var dir = Directory.CreateTempSubdirectory("confluxor-oauth-pin-");
        try
        {
            var file = Path.Combine(dir.FullName, "root.der");
            if (OperatingSystem.IsMacOS() && file.StartsWith("/var/", StringComparison.Ordinal)) file = "/private" + file;
            File.WriteAllBytes(file, [2, 3, 5]);
            Denied(new() { ["TRUST_ANCHOR_DER"] = file, ["TRUST_ANCHOR_SHA256"] = new string('a', 64) });
            Console.WriteLine("PASS OAuth trust pin drift denied");
        }
        finally { dir.Delete(true); }
        Console.WriteLine("PASS ChatGPT OAuth trust configuration (4 checks)");
    }

    private static void Denied(Dictionary<string, string> values)
    {
        try { ChatGptOAuthTransport.Configure(name => values.GetValueOrDefault(name[Prefix.Length..])); }
        catch (InvalidOperationException) { return; }
        throw new Exception("An invalid explicitly configured OAuth trust profile was accepted.");
    }

    internal static async Task PublicDiscovery()
    {
        if (Environment.GetEnvironmentVariable(Prefix + "CRL_BUNDLE_PEM") is null)
            throw new Exception("Public discovery must exercise the configured revocation profile.");
        var factory = ChatGptOAuthTransport.Configure(Environment.GetEnvironmentVariable);
        try
        {
            using var foreign = factory(new("https://api.openai.com/v1/responses"));
            throw new Exception("The OAuth transport accepted an inference endpoint.");
        }
        catch (InvalidOperationException) { }
        Console.WriteLine("PASS OAuth transport denies the unrelated inference endpoint");
        using var client = new HttpClient(factory(Discovery)) { Timeout = TimeSpan.FromSeconds(8) };
        using var response = await client.GetAsync(Discovery);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new Exception($"Strict public OAuth discovery received HTTP {(int)response.StatusCode}.");
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
        if (document.RootElement.GetProperty("issuer").GetString() != ChatGptRegistration.Issuer ||
            document.RootElement.GetProperty("token_endpoint").GetString() != ChatGptRegistration.TokenEndpoint.AbsoluteUri ||
            document.RootElement.GetProperty("jwks_uri").GetString() != ChatGptRegistration.KeysEndpoint.AbsoluteUri)
            throw new Exception("Public discovery did not confirm the exact OAuth identity and endpoints.");
        Console.WriteLine("PASS exact public OAuth discovery over the pinned revocation transport");
    }

    internal static async Task Fixture(string address, string root, string crls, string expected)
    {
        var endpoint = new Uri(address);
        if (endpoint.Scheme != "https" || endpoint.Host != "localhost" || expected is not ("pass" or "deny" or "legacy-pass"))
            throw new Exception("Invalid isolated revocation fixture input.");
        var bridge = HybridCurlTransport.RequireConfigured();
        using var handler = expected == "legacy-pass"
            ? bridge.Handler(uri => uri == endpoint, File.ReadAllBytes(root))
            : bridge.HandlerWithRevocation(uri => uri == endpoint, File.ReadAllBytes(root), File.ReadAllBytes(crls),
                ChatGptRegistration.OAuthDocumentMaximumBytes);
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(8) };
        try
        {
            using var response = await client.GetAsync(endpoint);
            if (expected == "deny" || response.StatusCode != HttpStatusCode.OK)
                throw new Exception("The fixture produced an unexpected HTTP response.");
        }
        catch (HttpRequestException error) when (expected == "deny" &&
            error.HttpRequestError == HttpRequestError.SecureConnectionError) { }
        Console.WriteLine($"PASS exact isolated TLS revocation fixture {expected}");
    }
}
