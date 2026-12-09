using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Workflows;

// The existing loopback SSH harness provides an ephemeral Git peer, independently observes
// actual refs and auth, and demands zero effects for each negative case.
if (args.Length != 10 || OperatingSystem.IsWindows()) return 2;
string git = args[0], fixture = args[1], oid = args[2], client = args[4], helper = args[5], identity = args[6];
string hostKey = args[7], branch = args[8], expected = args[9];
var root = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(fixture)!, "stock-" + Guid.NewGuid().ToString("N")), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var workspace = Guid.NewGuid();
    var reviewer = Guid.NewGuid();
    var mirror = Path.Combine(root.FullName, "mirror.git");
    using var init = Process.Start(new ProcessStartInfo(git) {
        ArgumentList = { "init", "--quiet", "--bare", "--template=", mirror } })!;
    await init.WaitForExitAsync();
    if (init.ExitCode != 0) throw new InvalidOperationException("Synthetic mirror initialization failed.");
    var output = Path.Combine(root.FullName, "output");
    Directory.CreateDirectory(output, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var draft = new StockDraftTarget("7", "fixture/project", "main", [reviewer]);
    var settings = new StockEngineeringSettings(1, StockEngineeringCatalog.SubscriptionProfile, workspace, Guid.NewGuid(),
        "fixture", "repo", mirror, git, new string('b', 40), ["src/item.json"], ["src/item.json"], ["json-property"],
        output, "src/item.json", "v", "true", draft);
    var catalogFile = Path.Combine(root.FullName, "catalog.json");
    var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    File.WriteAllBytes(catalogFile, JsonSerializer.SerializeToUtf8Bytes(settings, options));
    var catalog = StockEngineeringCatalog.Load(catalogFile, new Storage(), TimeProvider.System);
    var artifacts = new StockDraftArtifacts(catalog, new FileEngineeringCandidateStore(output, workspace));
    var sourceObjects = Path.Combine(fixture, "objects");
    foreach (var blob in Directory.EnumerateFiles(sourceObjects, "*", SearchOption.AllDirectories))
    {
        var copy = Path.Combine(artifacts.ObjectDirectory, Path.GetRelativePath(sourceObjects, blob));
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(blob, copy);
    }

    string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    string PrivateFile(string name, string value)
    {
        var path = Path.Combine(root.FullName, name);
        File.WriteAllText(path, value);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return path;
    }
    var api = PrivateFile("api", "synthetic-api");
    var transfer = PrivateFile("transfer", "synthetic-transfer");
    var selectionFile = Path.Combine(root.FullName, "selection.json");
    var profile = new StockDraftPublication.Selection(1, workspace, catalog.RepositoryKey, draft.RepositoryId,
        draft.Repository, draft.TargetBranch, "classical", api, "ssh-hybrid", null, null,
        new(client, Hash(client), helper, Hash(helper), identity, hostKey), false);
    void Select(StockDraftPublication.Selection selection) =>
        File.WriteAllBytes(selectionFile, JsonSerializer.SerializeToUtf8Bytes(selection, options));

    var epoch = true;
    var source = new GitReviewBinding(catalog.RepositoryKey, draft.RepositoryId, draft.Repository, draft.TargetBranch, new('b',40), oid);
    var manifest = new DraftReviewManifest(workspace, Guid.NewGuid(), Guid.NewGuid(), reviewer, "1",
        source, "diff", "report", "policy", "evidence", ["build"]);
    var intent = new DraftPublicationIntent(manifest, manifest.Seal(), DateTimeOffset.UtcNow);
    var classical = profile with { GitTransport = "https-classical", Ssh = null,
        GitHttpsCredentialFile = transfer, GitHttpsPublicKeyPin = "sha256//" + Convert.ToBase64String(new byte[32]) };
    GitHubPublishTarget Bind() => StockDraftPublication.Bind(selectionFile, Hash(selectionFile), workspace, catalog.RepositoryKey,
        mirror, output, artifacts.ObjectDirectory, draft, () => epoch).Target;
    void Refuse(StockDraftPublication.Selection selection)
    {
        Select(selection);
        try { Bind(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid publication selection was admitted.");
    }
    Refuse(classical with { Workspace = Guid.NewGuid() });
    Refuse(classical with { RepositoryId = "77" });
    Refuse(classical with { TargetBranch = "other" });
    Refuse(classical with { ApiCredentialFile = transfer });
    Refuse(classical with { ApiCredentialFile = Path.Combine(output, "artifact") });
    Refuse(classical with { GitTransport = "https-hybrid" });
    Select(classical);
    var https = Bind();
    if (await https.Credential(default) != "synthetic-api" || await https.HttpsBranchCredential!(default) != "synthetic-transfer")
        throw new Exception("Repository credential scopes crossed.");
    epoch = false;
    if (await https.Credential(default) != null || await https.HttpsBranchCredential!(default) != null)
        throw new Exception("Withdrawn epoch released a credential.");
    epoch = true;
    Select(classical with { BranchContinuationApproved = true });
    if (https.Current!() || await https.Credential(default) != null) throw new Exception("Replaced profile reopened old credentials.");
    Select(profile);
    try
    {
        // Drive the same production composition method as ManagementHost. A stale exact intent must
        // terminate before opening HTTP or touching any repository.
        using var publisher = StockDraftPublication.Create(selectionFile, Hash(selectionFile), catalog, artifacts, () => epoch);
        var denied = await publisher.PublishAsync(intent with { Digest = "unapproved" },
            _ => throw new Exception("Stale intent reached authorization."), _ => throw new Exception("Stale intent claimed a ref."), default);
        if (denied.State != DraftPublishState.Conflict) throw new Exception("Stock publication admitted a stale proposal.");
        var binding = Bind();
        if (binding.HttpsBranchCredential != null) throw new Exception("SSH received an HTTPS credential.");
        var transport = new GitCreateDraftBranch(git);
        var withdrawn = false;
        try
        {
            await transport.CreateAuthorizedAsync(binding.ReviewTarget, intent, branch, "",
                _ => { withdrawn = true; return Task.FromResult(false); }, default);
            throw new Exception("Lost authority launched a branch transfer.");
        }
        catch (IOException) when (withdrawn) { }
        await transport.CreateAuthorizedAsync(binding.ReviewTarget, intent, branch, "",
            _ => Task.FromResult(binding.Current!()), default);
        return expected == "allow" ? 0 : 1;
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
    {
        Console.Error.WriteLine(ex.Message);
        return expected == "deny" ? 0 : 1;
    }
}
finally { root.Delete(true); }

sealed class Storage : IAtomicSchedulingStorage
{
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> transition, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Catalog composition attempted to mutate scheduling.");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Catalog composition attempted to read scheduling.");
}
