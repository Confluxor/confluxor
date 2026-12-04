using Orchestrix.Core;
using Orchestrix.Providers.Codex;
using static Orchestrix.Core.ManagedToolOperation;

const string path = "docs/notes.md";
const string text = "Synthetic repository note.";
var files = new Dictionary<string, string>(StringComparer.Ordinal)
{
    [path] = text,
    ["docs/private.md"] = "Synthetic private note."
};
var grants = new List<ManagedToolGrant> { new(ReadRepositoryText, path), new(ReadRepositoryText, "missing.md") };
var session = new ManagedToolSession(files, grants);
var read = new ManagedToolRequest(ReadRepositoryText, ExecutionAccess.FilesystemRead, path);
var synthetic = new ManagedToolRequest(SyntheticRun, ExecutionAccess.None);
var cases = new (string Name, Func<Task> Run)[]
{
    ("Exact snapshot read", () =>
    {
        var result = session.Invoke(read);
        Expect(result.Status == ManagedToolStatus.Succeeded && result.ReferenceText == text);
        Expect(result.ToString() == nameof(ManagedToolStatus.Succeeded));
        return Task.CompletedTask;
    }),
    ("Reject ungranted targets and aliases", () =>
    {
        foreach (var target in new[] { "docs/private.md", "docs/other.md", "Docs/notes.md", "./docs/notes.md",
                     "docs/../docs/notes.md", "/docs/notes.md", @"docs\notes.md", "docs/notes.md:stream" })
            ExpectStatus(session.Invoke(read with { Path = target }), ManagedToolStatus.Denied);
        ExpectStatus(session.Invoke(read with { Path = "missing.md" }), ManagedToolStatus.Unavailable);
        return Task.CompletedTask;
    }),
    ("Deny unsupported operations and access", () =>
    {
        foreach (var access in Enum.GetValues<ExecutionAccess>().Where(access => access != ExecutionAccess.None &&
                     access != ExecutionAccess.FilesystemRead).Append((ExecutionAccess)(1 << 20)))
            ExpectStatus(session.Invoke(read with { Access = read.Access | access }), ManagedToolStatus.Unsupported);
        ExpectStatus(session.Invoke(read with { Operation = (ManagedToolOperation)0 }), ManagedToolStatus.Unsupported);
        ExpectStatus(session.Invoke(read with { Access = ExecutionAccess.None }), ManagedToolStatus.Unsupported);
        return Task.CompletedTask;
    }),
    ("Require exact opt-in for synthetic execution", () =>
    {
        ExpectStatus(session.Invoke(synthetic), ManagedToolStatus.Denied);
        var syntheticSession = new ManagedToolSession([], [new(SyntheticRun)]);
        Expect(syntheticSession.Invoke(synthetic).ReferenceText == "synthetic result");
        ExpectStatus(syntheticSession.Invoke(synthetic with { Path = path }), ManagedToolStatus.Denied);
        ExpectStatus(syntheticSession.Invoke(synthetic with { Access = ExecutionAccess.Shell }),
            ManagedToolStatus.Unsupported);
        return Task.CompletedTask;
    }),
    ("Snapshot and grant inputs are copied", () =>
    {
        var mutableFiles = new Dictionary<string, string> { [path] = text };
        var mutableGrants = new List<ManagedToolGrant> { new(ReadRepositoryText, path) };
        var frozen = new ManagedToolSession(mutableFiles, mutableGrants);
        mutableFiles[path] = "replacement";
        mutableGrants.Clear();
        mutableGrants.Add(new(SyntheticRun));
        Expect(frozen.Invoke(read).ReferenceText == text);
        ExpectStatus(frozen.Invoke(synthetic), ManagedToolStatus.Denied);
        return Task.CompletedTask;
    }),
    ("Reject oversized text and invalid grants", () =>
    {
        ExpectThrows<ArgumentException>(() => new ManagedToolSession(
            [new(path, new string('é', 32769))], grants));
        ExpectThrows<ArgumentException>(() => new ManagedToolSession(files, [new(ReadRepositoryText, "../notes.md")]));
        return Task.CompletedTask;
    }),
    ("Honour cancellation", () =>
    {
        ExpectThrows<OperationCanceledException>(() => session.Invoke(read, new CancellationToken(true)));
        return Task.CompletedTask;
    }),
    ("Codex containment denies before provider acquisition", async () =>
    {
        await using var registry = new ProviderRegistry();
        var acquired = false;
        var descriptor = CodexProvider.Descriptor;
        registry.Register(descriptor, true, _ =>
        {
            acquired = true;
            throw new InvalidOperationException("Synthetic factory must stay inactive.");
        });
        var scope = new ExecutionAccessScope
        {
            Access = ExecutionAccess.FilesystemRead,
            ReadPaths = ["/repository/docs/notes.md"]
        };
        var coordinator = new ExecutionCoordinator(registry, TimeProvider.System);
        var request = new CoordinatedExecutionRequest(descriptor.ProviderId, "synthetic-task",
            new("synthetic prompt", "synthetic-model", new("synthetic-effort"), "/repository"),
            new(ExecutionMode.AgentExecution), new() { AllowedModes = [ExecutionMode.AgentExecution] },
            new(), new(), new(), TimeSpan.FromMinutes(1));
        var empty = await coordinator.ExecuteAsync(request);
        var boundedRead = await coordinator.ExecuteAsync(request with
        {
            Requirements = request.Requirements with { RequiredAccess = scope },
            ExecutionAuthorisation = request.ExecutionAuthorisation with { GrantedAccess = scope }
        });
        Expect(!acquired);
        Expect(empty.Outcome == CoordinatedExecutionOutcome.CapabilityIncompatible &&
            empty.Reason == CoordinationReason.ExecutionPolicy);
        Expect(boundedRead.Outcome == CoordinatedExecutionOutcome.CapabilityIncompatible &&
            boundedRead.Reason == CoordinationReason.PolicyBindingUnsupported);
    })
};

var failed = 0;
foreach (var (name, run) in cases)
{
    try
    {
        await run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception exception)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {exception.GetType().Name}");
    }
}

Console.WriteLine($"Managed tool tests: {cases.Length - failed} passed, {failed} failed, 0 skipped.");
return failed == 0 ? 0 : 1;

static void Expect(bool condition)
{
    if (!condition)
        throw new InvalidOperationException("Synthetic assertion failed.");
}

static void ExpectStatus(ManagedToolResult result, ManagedToolStatus status) =>
    Expect(result.Status == status && result.ReferenceText is null);

static void ExpectThrows<TException>(Action action) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException("Expected synthetic exception.");
}
