using System.Collections.Immutable;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

if (!OperatingSystem.IsMacOS()) return 2;
await Projection.RunAsync();
return 0;

[SupportedOSPlatform("macos")]
static class Projection
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    internal static async Task RunAsync()
    {
        var root = Path.Combine("/private/tmp", $"confluxor-v09-receipt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root, Private);
        bool passed = false;
        try
        {
            foreach (var manifest in new[] { false, true })
            {
                var name = manifest ? "manifest" : "single-file";
                var area = Path.Combine(root, name);
                var source = Path.Combine(area, "source");
                var policies = Path.Combine(area, "policies");
                var custody = Path.Combine(area, "custody");
                foreach (var path in new[] { area, source, policies, custody }) Directory.CreateDirectory(path, Private);
                Directory.CreateDirectory(Path.Combine(source, "src"), Private);
                var one = Path.Combine(source, "src/one.py");
                var two = Path.Combine(source, "src/two.py");
                File.WriteAllText(one, "before one");
                File.WriteAllText(two, "before two");
                var repository = Guid.NewGuid();
                var policy = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    version = 1, repository, directory = source, files = new[] { "src/one.py", "src/two.py" }, allowGuardedDelivery = true,
                });
                var pin = Convert.ToHexStringLower(SHA256.HashData(policy));
                File.WriteAllBytes(Path.Combine(policies, pin + ".json"), policy);
                var intent = new EngineeringRunIntent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                    Guid.NewGuid(), 1, Guid.NewGuid(), "frozen-input", false, Guid.NewGuid(), WorkflowMode.Build,
                    new(new(Guid.NewGuid(), "fixture"), repository, "local-directory", pin, pin, null), "receipt-fixture");
                var capture = new LocalDirectorySourceCapture(policies, custody);
                var baseline = await capture.CaptureAsync(intent, _ => Task.FromResult(true), default) ??
                    throw new InvalidOperationException("Unable to freeze the fixture.");
                var original = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
                    .Add("src/one.py", [.."before one"u8]).Add("src/two.py", [.."before two"u8]);
                var revised = original.SetItem("src/one.py", [.."after one"u8]);
                if (manifest) revised = revised.SetItem("src/two.py", [.."after two"u8]);
                var (paths, diff) = EngineeringBuild.EncodeDiff(original, revised);
                var candidate = EngineeringCandidate.Capture(intent.Run, intent.TaskRevision,
                    ImmutableDictionary<string, string>.Empty.Add(repository.ToString("D"), baseline.Digest),
                    paths, diff.Span, [new("pinned-check", 0)], []);
                var build = new ReviewedBuild(candidate, diff);
                var delivery = new LocalEngineeringDelivery(capture);
                var before = Directory.GetFiles(custody).Order().ToArray();
                Need(delivery.ReadCompletion(baseline, build) == false && before.SequenceEqual(Directory.GetFiles(custody).Order()) &&
                    File.ReadAllText(one) == "before one", $"{name} pending receipt read is read-only");
                Need(await delivery.ApplyAsync(baseline, build, () => true, default) == LocalDeliveryOutcome.Delivered &&
                    delivery.ReadCompletion(baseline, build) == true && File.ReadAllText(one) == "after one" &&
                    File.ReadAllText(two) == (manifest ? "after two" : "before two"), $"{name} exact completion is visible");
                var (otherPaths, otherDiff) = EngineeringBuild.EncodeDiff(original, revised.SetItem("src/one.py", [.."different"u8]));
                var other = new ReviewedBuild(EngineeringCandidate.Capture(intent.Run, intent.TaskRevision,
                    candidate.BaseRevisions, otherPaths, otherDiff.Span, [new("pinned-check", 0)], []), otherDiff);
                Need(delivery.ReadCompletion(baseline with { Workspace = Guid.NewGuid() }, build) == false &&
                    delivery.ReadCompletion(baseline with { Run = Guid.NewGuid() }, build) == false &&
                    delivery.ReadCompletion(baseline, other) == false,
                    $"{name} receipt cannot cross workspace, run or candidate");
                string marker = Directory.GetFiles(custody, "*.complete").Single();
                File.AppendAllText(marker, "!");
                Need(delivery.ReadCompletion(baseline, build) is null && File.ReadAllText(one) == "after one",
                    $"{name} invalid receipt is unconfirmed and leaves source intact");
            }
            Console.WriteLine("Delivery completion projection: 8 passed.");
            passed = true;
        }
        finally
        {
            if (passed) Directory.Delete(root, recursive: true);
            else Console.Error.WriteLine("Retained disposable receipt fixture at " + root);
        }
    }

    private static void Need(bool value, string description)
    {
        if (!value) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }
}
