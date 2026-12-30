using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Confluxor.Worker.Management;

/// <summary>Opt-in static build. Assets and public registration are supplied by the deployment operator.</summary>
internal sealed partial class ConsolePortal
{
    internal const int MaximumRegistrationResponseBytes = 16_384; // Keep aligned with the frontend's registration fetch bound.

    private const string BasePolicy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'";
    private readonly byte[] index;
    private readonly Dictionary<string, (byte[] Bytes, string MediaType)> assets = new(StringComparer.Ordinal);
    private readonly TeamPortalRegistration? registration;
    private readonly byte[]? registrationResponse;
    private readonly byte[]? ownerRegistration;
    private readonly byte[]? exceptionOwnerRegistration;
    private readonly string origin;
    private readonly string policy;

    internal ConsolePortal(string directory, string? registrationPath, string origin, string? configuredPublicOrigin,
        string? ownerPath = null, OwnerReauthentication? owner = null, ManagementIdentity? identity = null)
    {
        if (!Path.IsPathFullyQualified(directory))
            throw new InvalidOperationException("The console asset directory must be absolute.");
        this.origin = origin;
        var publicOrigin = configuredPublicOrigin ?? origin;
        if (!Uri.TryCreate(publicOrigin, UriKind.Absolute, out var publicUri) ||
            publicUri.Scheme != "https" || publicUri.UserInfo.Length != 0 ||
            publicOrigin != publicUri.GetLeftPart(UriPartial.Authority))
            throw new InvalidOperationException("The public console origin must be an exact HTTPS origin.");
        var bundle = new DirectoryInfo(directory);
        var installed = OperatingSystem.IsMacOS() && directory == PosixPrivateStorage.InstalledConsoleRoot;
        RefuseLinks(bundle);
        var files = new DirectoryInfo(Path.Combine(directory, "assets"));
        RefuseLinks(files);
        index = Read(new FileInfo(Path.Combine(directory, "index.html")), 65_536, installed);

        var total = index.Length;
        foreach (var file in files.EnumerateFiles().Take(101))
        {
            if (assets.Count == 100 || !AssetName().IsMatch(file.Name))
                throw new InvalidOperationException("Unexpected console asset identity.");
            var bytes = Read(file, Math.Min(2_097_152, 8_388_608 - total), installed);
            total += bytes.Length;
            var mediaType = file.Extension switch
            {
                ".js" => "text/javascript; charset=utf-8",
                ".svg" => "image/svg+xml",
                _ => "text/css; charset=utf-8",
            };
            assets.Add(file.Name, (bytes, mediaType));
        }
        if (assets.Count == 0)
            throw new InvalidOperationException("The console asset bundle is empty.");

        policy = BasePolicy;
        if (registrationPath is not null)
        {
            registration = ReadRegistration(registrationPath);
            if (identity is not null) registration = identity.AdaptPortalRegistration(registration);
            registrationResponse = SerializeRegistrationResponse(registration);
            policy = TeamPortal.ContentSecurityPolicy(registration, "/console/callback") + "; object-src 'none'";
        }
        if (ownerPath is not null)
        {
            var configured = ReadRegistration(ownerPath);
            var value = identity?.AdaptPortalRegistration(configured) ?? configured;
            var ownerScope = value.ScopeMappings is { } mappings ? mappings.GetValueOrDefault(value.Scope) : value.Scope;
            if (registration is null || owner is null || value.ClientId == registration.ClientId ||
                value.ClientId != owner.Client || value.Issuer != owner.Issuer || value.Resource != owner.Resource ||
                ownerScope != "installation:bootstrap")
                throw new InvalidOperationException("The public owner registration requires the separately enrolled first-owner client.");
            ownerRegistration = SerializeOwnerRegistrationResponse(value, owner.AuthenticationContext);
            var exceptionValue = identity?.AdaptPortalRegistration(configured, "governance:exception") ??
                configured with { Scope = "governance:exception", ScopeMappings = null };
            exceptionOwnerRegistration = SerializeOwnerRegistrationResponse(exceptionValue, owner.AuthenticationContext);
            policy = TeamPortal.ContentSecurityPolicy(registration, "/console/callback", value) + "; object-src 'none'";
        }

        TeamPortalRegistration ReadRegistration(string path)
        {
            if (!Path.IsPathFullyQualified(path)) throw new InvalidOperationException("The console registration must be absolute.");
            var value = JsonSerializer.Deserialize(Read(new FileInfo(path), 16_384), TeamPortalJson.Default.TeamPortalRegistration);
            if (value == null || value.RedirectUri != publicOrigin + "/console/callback")
                throw new InvalidOperationException("The console callback must exactly match the configured public origin.");
            if (value.ScopeMappings is not null)
                throw new InvalidOperationException("Scope mappings belong to the identity issuer, not the console registration.");
            return value;
        }
    }

    internal static byte[] SerializeRegistrationResponse(TeamPortalRegistration value) =>
        EnforceRegistrationResponseLimit(JsonSerializer.SerializeToUtf8Bytes(value,
            TeamPortalJson.Default.TeamPortalRegistration));

    internal static byte[] SerializeOwnerRegistrationResponse(TeamPortalRegistration value, string authenticationContext)
    {
        var node = JsonSerializer.SerializeToNode(value, TeamPortalJson.Default.TeamPortalRegistration)!.AsObject();
        node["authenticationContext"] = authenticationContext;
        return EnforceRegistrationResponseLimit(System.Text.Encoding.UTF8.GetBytes(node.ToJsonString()));
    }

    private static byte[] EnforceRegistrationResponseLimit(byte[] bytes)
    {
        if (bytes.Length > MaximumRegistrationResponseBytes)
            throw new InvalidOperationException($"Portal registration response exceeds {MaximumRegistrationResponseBytes} bytes.");
        return bytes;
    }

    internal void Map(WebApplication app)
    {
        foreach (var route in new[] { "/", "/console", "/console/callback",
            "/console/admin", "/console/admin/{workspace:guid}/{page}",
            "/console/admin/{workspace:guid}/backlog/{task:guid}",
            "/console/user", "/console/user/{workspace:guid}/{page}",
            "/console/user/{workspace:guid}/tasks/{task:guid}",
            "/console/user/{workspace:guid}/runs/{task:guid}/{run:guid}",
            "/console/platform", "/console/platform/{page}",
            "/console/engineer", "/console/engineer/{page}", "/console/engineer/{workspace:guid}/{page}",
            "/console/engineer/{workspace:guid}/tasks/{task:guid}",
            "/console/engineer/{workspace:guid}/runs/{task:guid}/{run:guid}",
            "/console/workspace", "/console/workspace/{page}", "/console/workspace/{workspace:guid}/{page}",
            "/console/workspace/{workspace:guid}/backlog/{task:guid}" })
            app.MapGet(route, (HttpContext context) => AllowedPage(context)
                ? Reply(context, index, "text/html; charset=utf-8", false) : Results.NotFound());
        app.MapGet("/console/registration", (HttpContext context) => Allowed(context) && registrationResponse is not null
            ? Reply(context, registrationResponse, "application/json; charset=utf-8", false) : Results.NotFound());
        app.MapGet("/console/owner-registration", (HttpContext context) => Allowed(context) && ownerRegistration != null
            ? Reply(context, ownerRegistration, "application/json; charset=utf-8", false) : Results.NotFound());
        app.MapGet("/console/exception-owner-registration", (HttpContext context) => Allowed(context) && exceptionOwnerRegistration != null
            ? Reply(context, exceptionOwnerRegistration, "application/json; charset=utf-8", false) : Results.NotFound());
        app.MapGet("/console/assets/{name}", (HttpContext context, string name) => Allowed(context) && assets.TryGetValue(name, out var asset)
            ? Reply(context, asset.Bytes, asset.MediaType, true) : Results.NotFound());
    }

    private bool Allowed(HttpContext context) => context.Request.IsHttps &&
        context.Request.Scheme + "://" + context.Request.Host == origin;

    private bool AllowedPage(HttpContext context)
    {
        if (!Allowed(context)) return false;
        var path = context.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (path.Length <= 1) return true;
        var area = path[1];
        if (area == "callback") return path.Length == 2 && registration is not null;
        if (path.Length == 2) return true;
        var page = path.Length > 3 ? path[3] : path[2];
        return area switch
        {
            "platform" => page is "overview" or "operations" or "providers" or "finance" or "governance" or "incidents" or "configuration",
            "admin" or "workspace" => page is "setup" or "overview" or "backlog" or "members" or "sources" or "finance" or "providers" or "quality" or "governance" or "incidents" or "recovery",
            "user" or "engineer" => page is "overview" or "projects" or "tasks" or "runs" or "clarifications" or "usage" or "quality" or "recovery",
            _ => false
        };
    }

    private IResult Reply(HttpContext context, byte[] bytes, string mediaType, bool immutable)
    {
        context.Response.Headers["Content-Security-Policy"] = policy + "; img-src 'self'";
        context.Response.Headers.CacheControl = immutable ? "public, max-age=31536000, immutable" : "no-store";
        return Results.Bytes(bytes, mediaType);
    }

    private static byte[] Read(FileInfo file, int limit, bool installed = false)
    {
        RefuseLinks(file);
        using var stream = OperatingSystem.IsWindows()
            ? WindowsManagementStorage.OpenPrivateFile(file.FullName)
            : installed ? PosixPrivateStorage.OpenInstalledConsoleAsset(file.FullName) :
                PosixPrivateStorage.OpenDeploymentFile(file.FullName);
        var length = stream.Length;
        if (length < 1 || length > limit)
            throw new InvalidOperationException("The console asset exceeded its size bound.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new InvalidOperationException("The console asset changed while loading.");
        return bytes;
    }

    private static void RefuseLinks(FileSystemInfo path)
    {
        if (!path.Exists || path.LinkTarget is not null || path.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The static console requires an ordinary asset path.");
    }

    [GeneratedRegex(@"\A(?:[A-Za-z0-9_-]+-[A-Za-z0-9_-]{8,}\.(?:js|css)|symbol-dark-[A-Za-z0-9_-]{8,}\.svg)\z", RegexOptions.CultureInvariant)]
    private static partial Regex AssetName();
}
