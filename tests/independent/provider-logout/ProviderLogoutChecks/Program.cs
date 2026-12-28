using System.Text.Json;
using Confluxor.Worker.Inference;

// Synthetic grants only. Nothing here contacts a provider.
if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();

const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
const string Host = "urn:uuid:11111111-1111-1111-1111-111111111111";
const string Client = "oaiusercontentclient_synthetic";
var route = new NativeInferenceRoute("synthetic", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth", 65536, 8192, 30);
var sessionName = route.CredentialVariable + ".json";
int passed = 0;

async Task Check(string name, Func<Fixture, Task> body)
{
    using var fixture = new Fixture();
    await body(fixture);
    passed++;
    Console.WriteLine("PASS " + name);
}
void Require(bool condition, string what) { if (!condition) throw new Exception(what); }

(int Code, string Out, string Error) Logout(string directory, string? model = null)
{
    var previousOut = Console.Out;
    var previousError = Console.Error;
    using var output = new StringWriter();
    using var error = new StringWriter();
    Console.SetOut(output);
    Console.SetError(error);
    try { return (ChatGptCredentialStore.Logout(directory, route.Id, model ?? route.Model), output.ToString(), error.ToString()); }
    finally { Console.SetOut(previousOut); Console.SetError(previousError); }
}

ChatGptRegistration.Session Save(Fixture fixture)
{
    fixture.Write("host.json", JsonSerializer.Serialize(Host));
    var session = new ChatGptRegistration.Session(route.Id, route.Model, Host, Client, "synthetic-user",
        "synthetic-access", "synthetic-refresh", DateTimeOffset.UtcNow.AddHours(1), ["offline_access"]);
    new ChatGptCredentialStore(fixture.Path, route).Replace(session);
    return session;
}
bool Holds(Fixture fixture, string value) => Directory.EnumerateFiles(fixture.Path)
    .Where(path => System.IO.Path.GetFileName(path) != ".registration.lock").Any(path => File.ReadAllText(path).Contains(value));

await Check("sign-out removes the grant and keeps host and issued client", fixture =>
{
    Save(fixture);
    var result = Logout(fixture.Path);
    var store = new ChatGptCredentialStore(fixture.Path, route);
    Require(result.Code == 0 && !fixture.Exists(sessionName) && store.Credential() is null, "grant remained");
    Require(!Holds(fixture, "synthetic-access") && !Holds(fixture, "synthetic-refresh"), "token text remained");
    Require(fixture.Exists("host.json") && store.ReadPendingIssuedClient(Host) == Client, "host or client was lost");
    Require(!(result.Out + result.Error).Contains("synthetic-", StringComparison.Ordinal) && !result.Out.Contains(Client), "output disclosed a value");
    Require(result.Out.Contains("not revoked"), "limit was not stated");
    return Task.CompletedTask;
});

await Check("sign-out also removes staged and temporary copies and the refresh fence", fixture =>
{
    Save(fixture);
    var temporary = Guid.NewGuid().ToString("N") + ".tmp";
    fixture.Write("." + sessionName + ".stage", "synthetic-staged-refresh");
    fixture.Write(temporary, "synthetic-temporary-refresh");
    fixture.Write(sessionName + ".refresh-pending", "pending");
    fixture.Write("unrelated.tmp", "keep");
    Require(Logout(fixture.Path).Code == 0, "sign-out failed");
    Require(new[] { "synthetic-access", "synthetic-refresh", "synthetic-staged", "synthetic-temporary" }
        .All(value => !Holds(fixture, value)), "a secret copy remained");
    Require(!fixture.Exists("." + sessionName + ".stage") && !fixture.Exists(temporary) &&
        !fixture.Exists(sessionName + ".refresh-pending") && fixture.Exists("unrelated.tmp"), "wrong files removed or kept");
    return Task.CompletedTask;
});

await Check("repeating sign-out succeeds and changes nothing", fixture =>
{
    Save(fixture);
    Require(Logout(fixture.Path).Code == 0, "first sign-out failed");
    var second = Logout(fixture.Path);
    Require(second.Code == 0 && second.Out.Contains("No saved"), "second sign-out was not clean");
    Require(new ChatGptCredentialStore(fixture.Path, route).ReadPendingIssuedClient(Host) == Client, "client was lost");
    return Task.CompletedTask;
});

await Check("a mistyped or different model is refused, not reported as signed out", fixture =>
{
    Save(fixture);
    var result = Logout(fixture.Path, "other-model");
    Require(result.Code == 1 && fixture.Exists(sessionName), "foreign grant was removed");
    Require(!result.Error.Contains("synthetic-", StringComparison.Ordinal), "error disclosed a value");
    return Task.CompletedTask;
});

await Check("a grant bound to another host is refused and kept", fixture =>
{
    Save(fixture);
    fixture.Write("host.json", JsonSerializer.Serialize("urn:uuid:22222222-2222-2222-2222-222222222222"));
    Require(Logout(fixture.Path).Code == 1 && fixture.Exists(sessionName), "foreign host grant was removed");
    return Task.CompletedTask;
});

await Check("a held registration lock blocks sign-out", fixture =>
{
    Save(fixture);
    using (new FileStream(System.IO.Path.Combine(fixture.Path, ".registration.lock"), new FileStreamOptions
        { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None, UnixCreateMode = Private }))
        Require(Logout(fixture.Path).Code == 1 && fixture.Exists(sessionName), "lock was ignored");
    Require(Logout(fixture.Path).Code == 0, "sign-out after release failed");
    return Task.CompletedTask;
});

await Check("a directory others can read is refused", fixture =>
{
    Save(fixture);
    File.SetUnixFileMode(fixture.Path, Private | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
    var code = Logout(fixture.Path).Code;
    File.SetUnixFileMode(fixture.Path, Private | UnixFileMode.UserExecute);
    Require(code == 1 && fixture.Exists(sessionName), "open directory was accepted");
    return Task.CompletedTask;
});

await Check("a linked lock or linked directory is refused", fixture =>
{
    Save(fixture);
    var link = fixture.Path + "-link";
    Directory.CreateSymbolicLink(link, fixture.Path);
    try { Require(Logout(link).Code == 1 && fixture.Exists(sessionName), "linked directory was accepted"); }
    finally { File.Delete(link); }
    var lockPath = System.IO.Path.Combine(fixture.Path, ".registration.lock");
    fixture.Write("target", "x");
    File.CreateSymbolicLink(lockPath, System.IO.Path.Combine(fixture.Path, "target"));
    Require(Logout(fixture.Path).Code == 1 && fixture.Exists(sessionName), "linked lock was accepted");
    return Task.CompletedTask;
});

await Check("a linked session file does not delete its target", fixture =>
{
    Save(fixture);
    var session = System.IO.Path.Combine(fixture.Path, sessionName);
    var target = System.IO.Path.Combine(fixture.Path, "target");
    File.Move(session, target);
    File.CreateSymbolicLink(session, target);
    Require(Logout(fixture.Path).Code == 1 && File.Exists(target), "link was followed");
    return Task.CompletedTask;
});

await Check("another model's grant is kept and reported", fixture =>
{
    Save(fixture);
    var second = route with { Model = "second-model" };
    new ChatGptCredentialStore(fixture.Path, second).Replace(new ChatGptRegistration.Session(second.Id, second.Model, Host,
        Client, "synthetic-user", "synthetic-second-access", "synthetic-second-refresh", DateTimeOffset.UtcNow.AddHours(1), ["offline_access"]));
    var result = Logout(fixture.Path);
    Require(result.Code == 0 && result.Out.Contains("another provider or model"), "remaining grant was not reported");
    Require(!fixture.Exists(sessionName) && fixture.Exists(second.CredentialVariable + ".json"), "wrong grant removed");
    return Task.CompletedTask;
});

await Check("an interrupted sign-out is finished, and a mistyped model is refused meanwhile", fixture =>
{
    fixture.Write("host.json", JsonSerializer.Serialize(Host));
    fixture.Write("." + sessionName + ".stage", "synthetic-staged-refresh");
    fixture.Write(sessionName + ".refresh-pending", "pending");
    Require(Logout(fixture.Path, "other-model").Code == 1, "mistyped model reported success");
    var result = Logout(fixture.Path);
    Require(result.Code == 0 && result.Out.StartsWith("Removed") && !Holds(fixture, "synthetic-") &&
        !fixture.Exists(sessionName + ".refresh-pending"), "leftovers remained");
    return Task.CompletedTask;
});

await Check("an unfinished temporary grant alone is removed and reported", fixture =>
{
    fixture.Write("host.json", JsonSerializer.Serialize(Host));
    var temporary = Guid.NewGuid().ToString("N") + ".tmp";
    fixture.Write(temporary, "synthetic-temporary-refresh");
    var result = Logout(fixture.Path);
    Require(result.Code == 0 && result.Out.StartsWith("Removed") && !fixture.Exists(temporary), "temporary grant not reported");
    return Task.CompletedTask;
});

await Check("a damaged session, host file or client checkpoint does not keep the secret", fixture =>
{
    Save(fixture);
    fixture.Write(sessionName + ".issued-client-pending", "not json");
    Require(Logout(fixture.Path).Code == 0 && !fixture.Exists(sessionName), "bad checkpoint blocked removal");
    fixture.Write(sessionName, "{ synthetic-truncated");
    Require(Logout(fixture.Path).Code == 0 && !fixture.Exists(sessionName), "damaged session blocked removal");
    File.Delete(System.IO.Path.Combine(fixture.Path, sessionName + ".issued-client-pending"));
    Save(fixture);
    File.Delete(System.IO.Path.Combine(fixture.Path, "host.json"));
    Require(Logout(fixture.Path).Code == 0 && !fixture.Exists(sessionName), "missing host file blocked removal");
    return Task.CompletedTask;
});

await Check("a directory that never held a registration is refused", fixture =>
{
    var result = Logout(fixture.Path);
    Require(result.Code == 1 && !Directory.EnumerateFileSystemEntries(fixture.Path).Any(), "wrong directory reported success");
    return Task.CompletedTask;
});

// The browser step is captured and cancelled, so nothing leaves this process.
async Task<Uri?> OpenSignIn(Fixture fixture)
{
    Uri? opened = null;
    var previous = Console.Error;
    using var error = new StringWriter();
    Console.SetError(error);
    try
    {
        var code = await ChatGptCredentialStore.Run("provider-login", fixture.Path, route.Id, route.Model,
            _ => throw new Exception("No request expected."),
            (url, _) => { opened = url; throw new OperationCanceledException(); });
        Require(code == 1, "cancelled sign-in succeeded");
    }
    finally { Console.SetError(previous); }
    return opened;
}

await Check("a later sign-in reuses the retained client", async fixture =>
{
    Save(fixture);
    Require(Logout(fixture.Path).Code == 0, "sign-out failed");
    var opened = await OpenSignIn(fixture);
    Require(opened is not null && opened.Query.Contains("client_id=" + Client), "a new client would be registered");
});

foreach (var damage in new[] { "missing-host", "damaged-host", "empty-host", "oversize-host", "damaged-checkpoint", "foreign-checkpoint", "damaged-session" })
    await Check("sign-in can start again after sign-out with " + damage, async fixture =>
    {
        Save(fixture);
        var hostPath = System.IO.Path.Combine(fixture.Path, "host.json");
        if (damage == "missing-host") File.Delete(hostPath);
        if (damage == "damaged-host") fixture.Write("host.json", "not json");
        if (damage == "empty-host") fixture.Write("host.json", "");
        if (damage == "oversize-host") fixture.Write("host.json", new string('x', 200));
        if (damage == "damaged-checkpoint") fixture.Write(sessionName + ".issued-client-pending", "not json");
        if (damage == "foreign-checkpoint") fixture.Write(sessionName + ".issued-client-pending",
            JsonSerializer.Serialize(new { Host = "urn:uuid:33333333-3333-3333-3333-333333333333", Client }));
        if (damage == "damaged-session") fixture.Write(sessionName, "{ synthetic-truncated");
        Require(Logout(fixture.Path).Code == 0 && !fixture.Exists(sessionName), "sign-out failed");
        Require(await OpenSignIn(fixture) is not null, "the next sign-in was blocked");
    });

await Check("an unfinished refresh record is kept aside and reported", fixture =>
{
    Save(fixture);
    Require(!Logout(fixture.Path).Out.Contains("unfinished token refresh"), "notice without a record");
    Save(fixture);
    fixture.Write(sessionName + ".refresh-pending", "pending");
    var result = Logout(fixture.Path);
    Require(result.Code == 0 && result.Out.Contains("unfinished token refresh"), "record was not reported");
    var kept = Directory.GetFiles(fixture.Path, sessionName + ".refresh-signed-out-*");
    Require(kept.Length == 1 && File.ReadAllText(kept[0]) == "pending" && !fixture.Exists(sessionName + ".refresh-pending"),
        "record was not kept aside");
    Require(result.Out.Contains(System.IO.Path.GetFileName(kept[0])), "kept name was not reported");
    Require(Logout(fixture.Path).Code == 0 && File.Exists(kept[0]), "a later sign-out touched the record");
    return Task.CompletedTask;
});

await Check("a host file with loosened permissions is kept and reported", fixture =>
{
    Save(fixture);
    var hostPath = System.IO.Path.Combine(fixture.Path, "host.json");
    File.SetUnixFileMode(hostPath, Private | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    var result = Logout(fixture.Path);
    Require(result.Code == 0 && !fixture.Exists(sessionName) && fixture.Exists("host.json"), "wrong files removed or kept");
    Require(result.Out.Contains("was kept"), "host problem was not reported");
    File.SetUnixFileMode(hostPath, Private);
    Require(new ChatGptCredentialStore(fixture.Path, route).ReadPendingIssuedClient(Host) == Client, "client was lost");
    return Task.CompletedTask;
});

Console.WriteLine($"Provider local sign-out: {passed} passed, 0 failed, 0 skipped.");

sealed class Fixture : IDisposable
{
    internal string Path { get; }
    internal Fixture()
    {
        var root = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY") ?? AppContext.BaseDirectory;
        Path = System.IO.Path.Combine(root, "logout-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
    internal void Write(string name, string contents)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var path = System.IO.Path.Combine(Path, name);
        File.WriteAllText(path, contents);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
    internal bool Exists(string name) => File.Exists(System.IO.Path.Combine(Path, name));
    public void Dispose() => Directory.Delete(Path, true);
}
