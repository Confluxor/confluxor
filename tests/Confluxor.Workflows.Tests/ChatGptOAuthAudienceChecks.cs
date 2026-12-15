using System.Text.Json;
using Confluxor.Worker.Inference;

internal static class ChatGptOAuthAudienceChecks
{
    internal static void Run()
    {
        Check("exact string", """{"aud":"issued-client"}""", true);
        Check("exact singleton array", """{"aud":["issued-client"]}""", true);
        Check("exact authorized party", """{"aud":["issued-client"],"azp":"issued-client"}""", true);
        Check("foreign audience", """{"aud":["foreign-client"]}""", false);
        Check("additional audience", """{"aud":["issued-client","other-client"]}""", false);
        Check("mismatched authorized party", """{"aud":"issued-client","azp":"foreign-client"}""", false);
        Check("missing audience", """{"azp":"issued-client"}""", false);
        Console.WriteLine("PASS ChatGPT OAuth audience binding (7 checks)");
    }

    private static void Check(string name, string json, bool expectsMatch)
    {
        using var claims = JsonDocument.Parse(json);
        if (ChatGptRegistration.HasExactAudience(claims.RootElement, "issued-client") != expectsMatch)
            throw new InvalidOperationException($"OAuth audience fixture disagreed for {name}.");
        Console.WriteLine($"PASS OAuth audience {name}");
    }
}
