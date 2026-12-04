using Orchestrix.Worker.Management;

var valid = new TeamPortalRegistration("https://issuer.invalid", "https://issuer.invalid/discovery",
    "https://issuer.invalid/authorize", "https://issuer.invalid/token", "public-client",
    "https://management.invalid/team/callback", "resource", "workspace-api", "workspace:read");
TeamPortal.Validate(valid);
var checks = 1;
foreach (var invalid in new[] {
    valid with { Issuer = "http://issuer.invalid" },
    valid with { Discovery = "https://other.invalid/discovery" },
    valid with { AuthorizationEndpoint = "https://user:password@issuer.invalid/authorize" },
    valid with { TokenEndpoint = "https://issuer.invalid/token?leak=value" },
    valid with { RedirectUri = "https://management.invalid/wrong" },
    valid with { ResourceParameter = "client_secret" },
    valid with { Scope = "scope\r\nheader" }
})
{
    try { TeamPortal.Validate(invalid); throw new Exception("Invalid registration accepted"); }
    catch (InvalidOperationException) { checks++; }
}
var csp = TeamPortal.ContentSecurityPolicy(valid);
if (!csp.Contains("connect-src 'self' https://issuer.invalid;") || csp.Contains("unsafe-inline") || csp.Contains("*"))
    throw new Exception("Unpinned portal CSP");
checks++;
var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
try
{
    File.WriteAllText(path, """
    {"issuer":"https://issuer.invalid","discovery":"https://issuer.invalid/discovery",
    "authorizationEndpoint":"https://issuer.invalid/authorize","tokenEndpoint":"https://issuer.invalid/token",
    "clientId":"public-client","redirectUri":"https://management.invalid/team/callback",
    "resourceParameter":"resource","resource":"workspace-api","scope":"workspace:read"}
    """);
    if (TeamPortal.LoadRegistration(path) != valid) throw new Exception("Registration representation changed");
    checks++;
    File.WriteAllText(path, File.ReadAllText(path).Replace("{", "{\"unexpected\":true,"));
    try { TeamPortal.LoadRegistration(path); throw new Exception("Unknown public registration field accepted"); }
    catch (System.Text.Json.JsonException) { checks++; }
}
finally { File.Delete(path); }
Console.WriteLine($"{checks} portal registration checks passed");
