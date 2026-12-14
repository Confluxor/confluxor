using Confluxor.Worker.Management;
using System.Reflection;
using Microsoft.AspNetCore.Http;

if (OperatingSystem.IsWindows()) return 77;
const string host = "127.0.0.1:8443";
const string shell = "<title>Console routing fixture</title>";
const string workspace = "3a6125ee-4d48-46b4-89e5-12599254b6ab";
var root = Directory.CreateTempSubdirectory("confluxor-project-shell-");
try
{
    File.WriteAllText(Path.Combine(root.FullName, "index.html"), shell);
    var assets = Directory.CreateDirectory(Path.Combine(root.FullName, "assets"));
    File.WriteAllText(Path.Combine(assets.FullName, "app-abcdefgh.js"), "/* fixture */");
    var portal = new ConsolePortal(root.FullName, null, "https://" + host, null);
    var allowed = typeof(ConsolePortal).GetMethod("AllowedPage", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("Production console route boundary unavailable.");

    foreach (var area in new[] { "user", "engineer" })
    {
        Require(Read(area, "projects"), $"Exact HTTPS {area} project deep link was rejected.");
    }
    Console.WriteLine("PASS managed and legacy engineering project deep links pass the console shell allowlist");

    Require(!Read("user", "private-unknown") && !Read("admin", "projects") && !Read("workspace", "projects"),
        "Unknown or administrative page gained a project shell route.");
    Console.WriteLine("PASS unknown and unrelated namespace routes stay denied");

    Require(!Read("user", "projects", scheme: "http") && !Read("user", "projects", authority: "127.0.0.1:8444"),
        "The project page bypassed the exact HTTPS authority.");
    Console.WriteLine("PASS project deep links require the exact HTTPS authority");

    bool Read(string area, string page, string scheme = "https", string authority = host)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = scheme;
        context.Request.Host = new HostString(authority);
        context.Request.Path = $"/console/{area}/{workspace}/{page}";
        return allowed.Invoke(portal, [context]) is true;
    }
}
catch (InvalidOperationException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
finally
{
    root.Delete(recursive: true);
}
return 0;

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
