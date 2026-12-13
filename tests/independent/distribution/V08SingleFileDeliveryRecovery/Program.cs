using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;

if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
{
    Console.Error.WriteLine("The single-file recovery fixture requires macOS ARM64 and APFS exchange support.");
    return 2;
}
await Recovery.RunAsync();
return 0;

[SupportedOSPlatform("macos")]
static class Recovery
{
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode SourceMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
    private const string Relative = "work.txt";
    private const string Original = "frozen preimage";
    private const string Revised = "exact reviewed bytes";

    internal static async Task RunAsync()
    {
        var cases = new (string Name, Func<Fixture, Task> Check)[]
        {
            ("prepared replacement resumes only with current authority and preserves later edits on replay", ResumePreparedAsync),
            ("native exchange without a verified receipt reconciles by exact displaced-file identity", ResumeExchangedAsync),
            ("verified displacement removal without terminal receipt reconstitutes the original completion", ResumeVerifiedAsync),
            ("same-byte preimage at a different inode cannot resume prepared delivery", RefuseDifferentInodeAsync),
            ("mismatched completion marker cannot acknowledge or reapply a replacement", RefuseCompletionAsync),
        };

        foreach (var (name, check) in cases)
        {
            using var fixture = new Fixture();
            await fixture.InitializeAsync();
            await check(fixture);
            Need(File.ReadAllText(Path.Combine(fixture.Source, "unrelated.txt")) == "unrelated bytes",
                "Recovery altered an unrelated file.");
            Console.WriteLine("PASS " + name);
        }
        Console.WriteLine($"V08 single-file delivery recovery: {cases.Length} passed, 0 failed, 0 skipped.");
    }

    private static async Task ResumePreparedAsync(Fixture fixture)
    {
        await fixture.PrepareAsync();
        Need(await fixture.ApplyAsync(() => false) == LocalDeliveryOutcome.Denied && fixture.ReadTarget() == Original &&
            !fixture.HasReceipt("verified") && !fixture.HasReceipt("complete"),
            "A stale authority advanced the prepared operation.");
        Need(await fixture.ApplyAsync() == LocalDeliveryOutcome.Delivered, "Fresh exact authority did not complete preparation.");
        fixture.CheckComplete();
        var before = fixture.ReceiptBytes("complete");
        File.WriteAllText(fixture.Target, "later user edit");
        Need(await fixture.ApplyAsync() == LocalDeliveryOutcome.Delivered && fixture.ReadTarget() == "later user edit" &&
            fixture.ReceiptBytes("complete").SequenceEqual(before) && fixture.Stages().Length == 0,
            "Replay changed later working bytes or the completion receipt.");
    }

    private static async Task ResumeExchangedAsync(Fixture fixture)
    {
        await fixture.PrepareAsync();
        var stage = fixture.Stages().Single();
        Need(Swap(-2, stage, -2, fixture.Target, 2) == 0 && fixture.ReadTarget() == Revised &&
            File.ReadAllText(stage) == Original && !fixture.HasReceipt("verified"),
            "Native fixture could not reach exchange before verification.");
        var installed = fixture.TargetIdentity();
        Need(await fixture.ApplyAsync() == LocalDeliveryOutcome.Delivered &&
            fixture.TargetIdentity() == installed, "Resume exchanged the target again.");
        fixture.CheckComplete();
    }

    private static async Task ResumeVerifiedAsync(Fixture fixture)
    {
        Need(await fixture.ApplyAsync() == LocalDeliveryOutcome.Delivered, "Initial delivery did not complete.");
        fixture.CheckComplete();
        var installed = fixture.TargetIdentity();
        var completion = fixture.ReceiptBytes("complete");
        File.Move(fixture.ReceiptPath("complete"), Path.Combine(fixture.Directory, "fixture-completion-evidence"));
        Need(fixture.HasReceipt("verified") && fixture.Stages().Length == 0, "Wrong verified cleanup boundary.");
        Need(await fixture.ApplyAsync() == LocalDeliveryOutcome.Delivered &&
            fixture.TargetIdentity() == installed && fixture.ReceiptBytes("complete").SequenceEqual(completion),
            "Recovery rebuilt the completion record from a different identity or repeated the exchange.");
        fixture.CheckComplete();
    }

    private static async Task RefuseDifferentInodeAsync(Fixture fixture)
    {
        await fixture.PrepareAsync();
        var originalIdentity = fixture.TargetIdentity();
        var plan = fixture.ReceiptBytes("prepared");
        var staged = fixture.Stages().Single();
        var displaced = Path.Combine(fixture.Directory, "retained-original");
        File.Move(fixture.Target, displaced);
        File.Copy(displaced, fixture.Target);
        File.SetUnixFileMode(fixture.Target, SourceMode);
        var replacementIdentity = fixture.TargetIdentity();
        Need(replacementIdentity != originalIdentity && fixture.ReadTarget() == Original,
            "Fixture did not replace the inode with identical working bytes.");
        Need(await fixture.ApplyAsync() == LocalDeliveryOutcome.Retry && fixture.ReadTarget() == Original &&
            fixture.TargetIdentity() == replacementIdentity && File.ReadAllText(displaced) == Original &&
            File.ReadAllText(staged) == Revised && fixture.ReceiptBytes("prepared").SequenceEqual(plan) &&
            !fixture.HasReceipt("verified") && !fixture.HasReceipt("complete"),
            "Recovery advanced a plan whose exact original inode was no longer present.");
    }

    private static async Task RefuseCompletionAsync(Fixture fixture)
    {
        Need(await fixture.ApplyAsync() == LocalDeliveryOutcome.Delivered, "Initial delivery did not complete.");
        fixture.CheckComplete();
        var marker = fixture.ReceiptBytes("complete");
        marker[0] ^= 1;
        File.WriteAllBytes(fixture.ReceiptPath("complete"), marker);
        File.WriteAllText(fixture.Target, "edited after delivery");
        Need(await fixture.ApplyAsync() == LocalDeliveryOutcome.Retry && fixture.ReadTarget() == "edited after delivery" &&
            fixture.ReceiptBytes("complete").SequenceEqual(marker) && fixture.Stages().Length == 0,
            "A mismatched marker acknowledged, repaired, or replayed an untrusted operation.");
    }

    private static void Need(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static ImmutableArray<byte> Bytes(string value) => [.. Encoding.UTF8.GetBytes(value)];

    private sealed class Fixture : IDisposable
    {
        internal string Directory { get; } = Path.Combine("/private/tmp", $"confluxor-v08-single-recovery-{Guid.NewGuid():N}");
        internal string Source => Path.Combine(Directory, "source");
        internal string Target => Path.Combine(Source, Relative);
        private string Policy => Path.Combine(Directory, "policy");
        private string Custody => Path.Combine(Directory, "custody");
        private EngineeringSourceBaseline baseline = null!;
        private ReviewedBuild build = null!;

        internal async Task InitializeAsync()
        {
            foreach (var path in new[] { Directory, Source, Policy, Custody })
                System.IO.Directory.CreateDirectory(path, PrivateDirectory);
            File.WriteAllText(Target, Original);
            File.SetUnixFileMode(Target, SourceMode);
            File.WriteAllText(Path.Combine(Source, "unrelated.txt"), "unrelated bytes");

            var repository = Guid.NewGuid();
            var policy = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, repository, directory = Source, files = new[] { Relative, "unrelated.txt" }, allowGuardedDelivery = true,
            });
            var pin = Convert.ToHexStringLower(SHA256.HashData(policy));
            File.WriteAllBytes(Path.Combine(Policy, pin + ".json"), policy);
            var intent = new EngineeringRunIntent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                Guid.NewGuid(), 1, Guid.NewGuid(), "exact-source-version", false, Guid.NewGuid(), WorkflowMode.Build,
                new(new(Guid.NewGuid(), "fixture"), repository, "local-directory", pin, pin, null), "draft-provenance");
            baseline = await Capture().CaptureAsync(intent, _ => Task.FromResult(true), default)
                ?? throw new InvalidOperationException("Fixture could not freeze its exact preimage.");
            var before = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
                .Add(Relative, Bytes(Original)).Add("unrelated.txt", Bytes("unrelated bytes"));
            var (changed, diff) = EngineeringBuild.EncodeDiff(before, before.SetItem(Relative, Bytes(Revised)));
            build = new(EngineeringCandidate.Capture(intent.Run, intent.TaskRevision,
                ImmutableDictionary<string, string>.Empty.Add(repository.ToString("D"), baseline.Digest), changed,
                diff.Span, [new("fixture-independent-check", 0)], []), diff);
            Need(LocalEngineeringDelivery.Matches(intent, baseline, build) &&
                build.ReadChanges() is [{ Before: not null, After: not null }],
                "Fixture was not bound to the optimized single-file replacement path.");
        }

        internal async Task PrepareAsync()
        {
            var outcome = await ApplyAsync(() => !HasReceipt("prepared"));
            Need(outcome == LocalDeliveryOutcome.Denied && HasReceipt("prepared") && ReadTarget() == Original &&
                File.ReadAllText(Stages().Single()) == Revised && !HasReceipt("verified") && !HasReceipt("complete"),
                "The fixture did not reach the durable preparation boundary.");
        }

        internal Task<LocalDeliveryOutcome> ApplyAsync(Func<bool>? current = null) =>
            new LocalEngineeringDelivery(Capture()).ApplyAsync(baseline, build, current ?? (() => true), default);

        internal string TargetIdentity()
        {
            using var source = PosixPrivateStorage.OpenDirectory(Source);
            using var file = PosixPrivateStorage.OpenSourceFile(source, Relative);
            return PosixPrivateStorage.Identity(file.SafeFileHandle);
        }

        internal void CheckComplete()
        {
            var prepared = ReceiptBytes("prepared");
            Need(ReadTarget() == Revised && File.GetUnixFileMode(Target) == SourceMode && Stages().Length == 0 &&
                ReceiptBytes("verified").SequenceEqual(prepared) && ReceiptBytes("complete").SequenceEqual(prepared),
                "Completed replacement or receipt custody differs from the exact plan.");
        }

        internal string ReadTarget() => File.ReadAllText(Target);
        internal string[] Stages() => System.IO.Directory.GetFiles(Source, ".confluxor-delivery-*");
        internal bool HasReceipt(string kind) => Receipts(kind).Length == 1;
        internal string ReceiptPath(string kind) => Receipts(kind).Single();
        internal byte[] ReceiptBytes(string kind) => File.ReadAllBytes(ReceiptPath(kind));
        private string[] Receipts(string kind) => System.IO.Directory.GetFiles(Custody, $"delivery-*.{kind}");
        private LocalDirectorySourceCapture Capture() => new(Policy, Custody);
        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }

    [DllImport("libc", EntryPoint = "renameatx_np", SetLastError = true)]
    private static extern int Swap(int from, [MarshalAs(UnmanagedType.LPUTF8Str)] string former,
        int to, [MarshalAs(UnmanagedType.LPUTF8Str)] string target, uint flags);
}
