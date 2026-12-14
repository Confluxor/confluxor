using Confluxor.Clients;
using System.Net;
using System.Security.Authentication;

if (args is not [var ca, var otherCa, var correct, var wrongName, var expired, var wrongIssuer, var redirect])
    return 2;

using var anchor = PrivateHttps.ReadIssuerAnchor(ca);
using var alternate = PrivateHttps.ReadIssuerAnchor(otherCa);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));

static PublicClientSignIn Select(string port, string? tokenPort = null)
{
    string realm = "https://127.0.0.1:" + port + "/realm";
    return new(new(new(realm), new(realm + "/discovery"), new(realm + "/authorize"),
        new(tokenPort is null ? realm + "/token" : "https://127.0.0.1:" + tokenPort + "/realm/token"),
        "test-client", new("http://127.0.0.1:24680/callback/"), "audience", "fixture", "openid"));
}

var signIn = Select(correct);
await signIn.VerifyIssuerAsync(anchor, deadline.Token);
using (var issuer = signIn.CreateIssuerClient(anchor))
using (var response = await issuer.PostAsync($"https://127.0.0.1:{correct}/realm/token",
           new StringContent("scoped-synthetic-exchange"), deadline.Token))
{
    if (response.StatusCode != HttpStatusCode.OK || await response.Content.ReadAsStringAsync(deadline.Token) != "fixture")
        throw new InvalidOperationException("The exact issuer token endpoint was not reached.");
}
Console.WriteLine("PASS configured CA permits exact issuer discovery and token endpoint");

await DenyTls(signIn, alternate, "wrong issuer CA is denied before HTTP");
await DenyTls(Select(wrongName), anchor, "wrong issuer hostname is denied before HTTP");
await DenyTls(Select(expired), anchor, "expired issuer certificate is denied before HTTP");

try
{
    await Select(wrongIssuer).VerifyIssuerAsync(anchor, deadline.Token);
    throw new Exception("Wrong discovery issuer was accepted.");
}
catch (InvalidOperationException error) when (error.Message == "Discovery does not meet the pinned client policy.")
{
    Console.WriteLine("PASS verified TLS cannot substitute a different issuer in discovery");
}

try
{
    await Select(redirect).VerifyIssuerAsync(anchor, deadline.Token);
    throw new Exception("Pinned issuer discovery followed a redirect.");
}
catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.TemporaryRedirect) { }

try
{
    await Select(correct, redirect).VerifyIssuerAsync(anchor, deadline.Token);
    throw new Exception("Cross-authority token endpoint was accepted.");
}
catch (ArgumentException error) when (error.Message.Contains("one pinned HTTPS authority", StringComparison.Ordinal))
{
    Console.WriteLine("PASS private trust refuses issuer redirects and cross-authority token endpoints");
}

Console.WriteLine("PASS V09 scoped issuer transport (6 checks)");
return 0;

async Task DenyTls(PublicClientSignIn client, System.Security.Cryptography.X509Certificates.X509Certificate2 trusted, string label)
{
    try { await client.VerifyIssuerAsync(trusted, deadline.Token); }
    catch (HttpRequestException error) when (error.InnerException is AuthenticationException)
    {
        Console.WriteLine("PASS " + label);
        return;
    }
    throw new InvalidOperationException("Expected issuer TLS rejection.");
}
