#:include PublicClientSignIn.cs

using System.Net.Http.Headers;
using Orchestrix.Clients;

if (args.Length != 10 || !Guid.TryParseExact(args[9], "D", out var workspace) || workspace == Guid.Empty)
{
    Console.Error.WriteLine("Usage: WorkspaceSignIn <issuer> <discovery> <authorize> <token> <client-id> <callback> <resource|audience> <api-resource> <management-origin> <workspace-id>");
    return 2;
}

try
{
    var origin = new Uri(args[8], UriKind.Absolute);
    if (!PublicClientSignIn.IsHttps(origin) || origin.AbsolutePath != "/")
        return 2;
    var registration = new PublicClientRegistration(new(args[0]), new(args[1]), new(args[2]), new(args[3]),
        args[4], new(args[5]), args[6], args[7], "workspace:read");
    var signIn = new PublicClientSignIn(registration);
    var bearer = await signIn.SignInAsync(CancellationToken.None);
    using var http = PublicClientSignIn.CreateClient();
    using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, $"api/v1/workspaces/{workspace:D}/membership"));
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
    using var response = await http.SendAsync(request);
    Console.WriteLine(response.IsSuccessStatusCode ? "Workspace membership found." : "Workspace membership unavailable.");
    return response.IsSuccessStatusCode ? 0 : 1;
}
catch (Exception)
{
    Console.Error.WriteLine("Workspace sign-in failed.");
    return 1;
}
