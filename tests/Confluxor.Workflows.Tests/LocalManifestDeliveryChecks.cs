using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

internal static class LocalManifestDeliveryChecks
{
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    internal static async Task RunAsync()
    {
        var root = Path.Combine("/private/tmp", "confluxor-manifest-checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try { await VerifyAsync(root); }
        finally { Directory.Delete(root, recursive: true); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static async Task VerifyAsync(string tempRoot)
    {
        const string Existing = "src/work.py";
        const string Deleted = "src/old.py";
        const string Renamed = "src/old.js";
        const string RenamedTo = "src/renamed.js";
        const string Created = "src/nested/deep/created.py";
        const string Unchanged = "src/unrelated.cs";
        const UnixFileMode PrivateDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        const UnixFileMode OriginalFile = PrivateFile | UnixFileMode.GroupRead;
        var assertions = 0;
        const string Outside = "outside-selection.txt";

        var all = await PrepareAsync();
        Assert(all.Build.ReadChanges().Count == 5, "exact diff has create, replace, delete and both rename endpoints");
        var outcome = await ApplyAsync(all);
        Assert(outcome == LocalDeliveryOutcome.Delivered, $"mixed manifest delivered, received {outcome}");
        CheckComplete(all);
        Assert(Journals(all, "*.applied").Length == 7, "five file and two directory effects individually recorded");
        Assert(Journals(all, "*.complete").Length == 1 && Stages(all).Length == 0, "terminal receipt and stage cleanup");
        Assert(await ApplyAsync(all) == LocalDeliveryOutcome.Delivered, "whole manifest replay idempotent");
        Write(all, Existing, "user edit after completed delivery");
        Assert(await ApplyAsync(all) == LocalDeliveryOutcome.Delivered &&
            Read(all, Existing) == "user edit after completed delivery", "completed replay preserves a subsequent edit");

        var boundary = await PrepareAsync();
        Write(boundary, RenamedTo, "unapproved destination");
        Assert(await ApplyAsync(boundary) == LocalDeliveryOutcome.Conflict, "whole preflight rejects preexisting destination");
        Assert(Read(boundary, RenamedTo) == "unapproved destination" && Read(boundary, Existing) == "before replace" &&
            Read(boundary, Deleted) == "before delete" && Read(boundary, Renamed) == "rename unchanged" && Read(boundary, Unchanged) == "unrelated",
            "whole preflight leaves target, other intended effects and unrelated bytes intact");
        Assert(!Directory.Exists(Path.Combine(boundary.Source, "src", "nested")) && Stages(boundary).Length == 0 &&
            Journals(boundary, "*.manifest").Length == 0, "preflight conflict creates neither nested directory nor durable effect journal");

        var prefix = await PrepareAsync();
        outcome = await ApplyAsync(prefix, () => Journals(prefix, "*.applied").Length < 3);
        Assert(outcome == LocalDeliveryOutcome.Partial, $"authority stops after durable prefix, received {outcome}");
        Assert(Journals(prefix, "*.applied").Length == 3 && Read(prefix, Created) == "created" &&
            !Exists(prefix, RenamedTo) && Read(prefix, Existing) == "before replace" && Read(prefix, Deleted) == "before delete",
            "only nested directories and first new file are present at prefix");
        Assert(await ApplyAsync(prefix) == LocalDeliveryOutcome.Delivered, "authorized resume completes exact remainder");
        CheckComplete(prefix);
        Assert(await ApplyAsync(prefix) == LocalDeliveryOutcome.Delivered, "completed resumed operation replays");

        var interference = await PrepareAsync();
        Assert(await ApplyAsync(interference, () => Journals(interference, "*.applied").Length < 3) == LocalDeliveryOutcome.Partial,
            "partial prefix prepared to examine later user write");
        Write(interference, Created, "user edited completed prefix");
        Assert(await ApplyAsync(interference) == LocalDeliveryOutcome.Partial, "later edit to applied prefix prevents resume");
        Assert(Read(interference, Created) == "user edited completed prefix" && !Exists(interference, RenamedTo) &&
            Read(interference, Existing) == "before replace" && Read(interference, Deleted) == "before delete" &&
            Read(interference, Renamed) == "rename unchanged" && Read(interference, Unchanged) == "unrelated",
            "resume preserves edited prefix, unapplied effects, and unrelated bytes");
        Assert(Journals(interference, "*.applied").Length == 3 && Journals(interference, "*.complete").Length == 0,
            "later user edit did not advance private effect journal");

        var concurrent = await PrepareAsync();
        var editedDestination = false;
        outcome = await ApplyAsync(concurrent, () =>
        {
            if (!editedDestination && Journals(concurrent, "*.3.applied").Length == 1)
            {
                Write(concurrent, RenamedTo, "user edit during delivery");
                editedDestination = true;
            }
            return true;
        });
        Assert(outcome == LocalDeliveryOutcome.Partial && editedDestination &&
            Read(concurrent, RenamedTo) == "user edit during delivery" && Read(concurrent, Renamed) == "rename unchanged" &&
            Read(concurrent, Existing) == "before replace" && Journals(concurrent, "*.applied").Length == 4,
            "an in-flight destination edit stops subsequent effects and preserves the rename source");

        var malformed = await PrepareAsync();
        outcome = await ApplyAsync(malformed, () => Journals(malformed, "*.5.started").Length == 0);
        Assert(outcome == LocalDeliveryOutcome.Partial && Read(malformed, Renamed) == "rename unchanged",
            "deletion has a durable start before removing the preimage");
        File.WriteAllText(Journals(malformed, "*.5.started").Single(), "{}");
        Assert(await ApplyAsync(malformed) == LocalDeliveryOutcome.Partial &&
            Read(malformed, Renamed) == "rename unchanged" && Journals(malformed, "*.complete").Length == 0,
            "a corrupt deletion receipt cannot authorize removal");

        var interruption = await PrepareAsync();
        outcome = await ApplyAsync(interruption, () => Journals(interruption, "*.4.started").Length == 0);
        Assert(outcome == LocalDeliveryOutcome.Partial && Journals(interruption, "*.4.applied").Length == 0 &&
            Read(interruption, Existing) == "before replace", $"interruption before replacement native call, received {outcome}");
        var stagePath = Stages(interruption).Single(path => path.EndsWith("-4", StringComparison.Ordinal));
        Assert(Exchange(-2, stagePath, -2, Path.Combine(interruption.Source, Existing), 2) == 0 &&
            File.ReadAllText(stagePath) == "before replace" && Read(interruption, Existing) == "after replace",
            "fixture emulates real APFS exchange before applied receipt");
        Assert(await ApplyAsync(interruption) == LocalDeliveryOutcome.Delivered, "resume recognizes already-applied syscall by displacement identity");
        CheckComplete(interruption);
        Assert(Stages(interruption).Length == 0 && Journals(interruption, "*.applied").Length == 7,
            "syscall reconciliation writes missing receipt and cleans displaced files");

        Console.WriteLine($"{assertions} native manifest delivery assertions passed.");
        return;

        async Task<Fixture> PrepareAsync()
        {
            var temp = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
            var source = Path.Combine(temp, "source");
            var policyDirectory = Path.Combine(temp, "policy");
            var custody = Path.Combine(temp, "custody");
            foreach (var path in new[] { temp, source, policyDirectory, custody, Path.Combine(source, "src") })
                Directory.CreateDirectory(path, PrivateDir);
            File.WriteAllText(Path.Combine(source, Outside), "unselected source");
            var workspace = Guid.NewGuid();
            var repository = Guid.NewGuid();
            var before = ImmutableDictionary.CreateBuilder<string, ImmutableArray<byte>>(StringComparer.Ordinal);
            foreach (var (path, data) in new[] { (Existing, "before replace"), (Deleted, "before delete"),
                (Renamed, "rename unchanged"), (Unchanged, "unrelated") })
            {
                var local = Path.Combine(source, path);
                File.WriteAllText(local, data);
                File.SetUnixFileMode(local, OriginalFile);
                before.Add(path, Bytes(data));
            }
            var encoded = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, repository, directory = source,
                files = before.Keys.Order(StringComparer.Ordinal).ToArray(), allowGuardedDelivery = true,
                absentPaths = new[] { Created, RenamedTo } });
            var pin = Convert.ToHexStringLower(SHA256.HashData(encoded));
            File.WriteAllBytes(Path.Combine(policyDirectory, pin + ".json"), encoded);
            var intent = new EngineeringRunIntent(workspace, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                1, Guid.NewGuid(), "disposable-fixture-revision", false, Guid.NewGuid(), WorkflowMode.Build,
                new(new(Guid.NewGuid(), "binding"), repository, "local-directory", pin, pin, null), "disposable-fixture");
            var capture = new LocalDirectorySourceCapture(policyDirectory, custody);
            var baseline = await capture.CaptureAsync(intent, _ => Task.FromResult(true), default)
                ?? throw new Exception("Could not seal fixture baseline.");
            var sealedSource = await capture.ReadAsync(baseline, default);
            if (sealedSource?.AbsentPaths is not { Length: 2 }) throw new Exception("Fixture did not seal absent destinations.");
            var original = before.ToImmutable();
            var after = original.SetItem(Existing, Bytes("after replace")).Remove(Deleted).Remove(Renamed)
                .Add(RenamedTo, original[Renamed]).Add(Created, Bytes("created"));
            var (changed, diff) = EngineeringBuild.EncodeDiff(original, after);
            var checkedBuild = new ReviewedBuild(EngineeringCandidate.Capture(intent.Run, intent.TaskRevision,
                ImmutableDictionary<string, string>.Empty.Add(repository.ToString("D"), baseline.Digest), changed, diff.Span,
                [new("trusted-fixture-check", 0)], []), diff);
            var adapter = new LocalEngineeringDelivery(capture);
            if (!LocalEngineeringDelivery.Matches(intent, baseline, checkedBuild)) throw new InvalidOperationException("Fixture approval mismatch.");
            return new(source, custody, adapter, baseline, checkedBuild);
        }

        void CheckComplete(Fixture fixture)
        {
            Assert(Read(fixture, Created) == "created" && Read(fixture, Existing) == "after replace" &&
                !Exists(fixture, Deleted) && !Exists(fixture, Renamed) && Read(fixture, RenamedTo) == "rename unchanged",
                "all reviewed effect bytes and absences applied");
            Assert(Read(fixture, Unchanged) == "unrelated" && Read(fixture, Outside) == "unselected source",
                "unrelated selected and unselected files unchanged");
            Assert(File.GetUnixFileMode(Path.Combine(fixture.Source, Existing)) == OriginalFile &&
                File.GetUnixFileMode(Path.Combine(fixture.Source, Created)) == PrivateFile &&
                File.GetUnixFileMode(Path.Combine(fixture.Source, "src/nested/deep")) == PrivateDir,
                "replacement metadata preserved and new paths staged privately");
        }

        void Assert(bool value, string name)
        {
            if (!value) throw new Exception(name);
            assertions++;
            Console.WriteLine("PASS " + name);
        }

        static ImmutableArray<byte> Bytes(string text) => [.. Encoding.UTF8.GetBytes(text)];
        static bool Exists(Fixture f, string path) => File.Exists(Path.Combine(f.Source, path));
        static string Read(Fixture f, string path) => File.ReadAllText(Path.Combine(f.Source, path));
        static void Write(Fixture f, string path, string value) => File.WriteAllText(Path.Combine(f.Source, path), value);
        static string[] Journals(Fixture f, string pattern) => Directory.GetFiles(f.Custody, pattern);
        static string[] Stages(Fixture f) => Directory.GetFileSystemEntries(f.Source, ".confluxor-delivery-*", SearchOption.AllDirectories);
        static Task<LocalDeliveryOutcome> ApplyAsync(Fixture f, Func<bool>? authority = null) =>
            f.Adapter.ApplyAsync(f.Baseline, f.Build, authority ?? (() => true), default);

    }

    private sealed record Fixture(string Source, string Custody, LocalEngineeringDelivery Adapter,
        EngineeringSourceBaseline Baseline, ReviewedBuild Build);

    [DllImport("libc", EntryPoint = "renameatx_np")]
    private static extern int Exchange(int from, string oldName, int to, string newName, uint flags);
}
