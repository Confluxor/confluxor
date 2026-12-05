using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Orchestrix.Core;
using Orchestrix.Worker.Inference;

internal static class AppleFoundationModelsChecks
{
    internal static async Task RunAsync()
    {
        static void Check(bool condition)
        {
            if (!condition) throw new Exception("Apple on-device protocol assertion failed.");
        }
        await using var registry = new ProviderRegistry();
        AppleFoundationModelsProvider.RegisterDisabled(registry);
        var registration = registry.ListRegistered().Single();
        Check(!registration.Enabled && registration.Capabilities.Funding == ExecutionFunding.Local &&
              !registration.Capabilities.SupportsExecutionMode(ExecutionMode.PureInference));
        try
        {
            await registry.AcquireAsync(AppleFoundationModelsProvider.ProviderId);
            throw new Exception("Unaccepted native provider acquired.");
        }
        catch (InvalidOperationException) { }

        if (!OperatingSystem.IsMacOSVersionAtLeast(27) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            return;

        // A fixture process implements the byte protocol without importing FoundationModels.
        var root = Directory.CreateTempSubdirectory("orchestrix-native-test-");
        var helper = Path.Combine(root.FullName, "fixture");
        try
        {
            var python = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(directory => Path.Combine(directory, "python3")).First(File.Exists);
            await File.WriteAllTextAsync(helper, "#!" + python + " -I\n" + """
                import json,os,sys,time
                f=sys.stdin.buffer
                n=int.from_bytes(f.read(4),'big')
                r=json.loads(f.read(n))
                assert set(r)=={'version','model','osBuild','variant','requestID','prompt'} and r['osBuild']=='26B131'
                assert not any(k in os.environ for k in ('PATH','HOME','ORCHESTRIX_TEST_SECRET','CODEX_HOME'))
                assert os.getcwd()=='/'
                reply=dict(version=1,model=r['model'],osBuild=r['osBuild'],variant=r['variant'],requestID=r['requestID'],
                    text='fixture result',inputTokens=23,cachedInputTokens=4,outputTokens=11,reasoningTokens=2)
                p=r['prompt']
                if p=='stale': reply['requestID']='different'
                if p=='wrongVariant': reply['variant']='coreAdvanced3'
                if p=='unknown': del reply['inputTokens']
                if p=='duplicate':
                    print(json.dumps(reply)[:-1]+',"inputTokens":23}');sys.exit()
                if p=='authority': reply['tools']=['external']
                if p=='limit': reply['outputTokens']=513
                if p=='oversized': sys.stdout.buffer.write(b'x'*140000);sys.exit()
                if p=='cancel': f.read(1);sys.exit(1)
                if p=='lost': sys.exit(1)
                print(json.dumps(reply))
                """);
            var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(helper)));
            var adapter = new AppleFoundationModelsProvider(helper, hash, "26B131", "core3");
            ExecutionRequest Request(string prompt) => ExecutionRequest.ForPureInference(prompt, AppleFoundationModelsProvider.Model);
            var result = await adapter.ExecuteAsync(Request("valid"));
            Check(result.Status == ExecutionStatus.Succeeded && result.FinalResponse == "fixture result" &&
                  result.Usage == new TokenUsage(23, 4, null, 11, 2) && result.LocalComputeSlotsUsed == 1 && result.ExitCode == 0);
            foreach (var invalid in new[] { "stale", "wrongVariant", "unknown", "duplicate", "authority", "oversized" })
            {
                var failure = await adapter.ExecuteAsync(Request(invalid));
                Check(failure.Status == ExecutionStatus.InvalidOutput && failure.Usage == null && failure.FinalResponse == null);
            }
            var overage = await adapter.ExecuteAsync(Request("limit"));
            Check(overage.Status == ExecutionStatus.InvalidOutput && overage.Usage?.OutputTokens == 513);
            var lost = await adapter.ExecuteAsync(Request("lost"));
            Check(lost.Status == ExecutionStatus.ProcessFailed && lost.Usage == null && lost.LocalComputeSlotsUsed == null);
            var mismatched = new AppleFoundationModelsProvider(helper, new string('0', 64), "26B131", "core3");
            Check((await mismatched.ExecuteAsync(Request("valid"))).Status == ExecutionStatus.PolicyUnavailable);
            foreach (var request in new[] { Request(new string('é', 2049)), Request("valid") with { WorkingDirectory = "/" },
                                             Request("valid") with { Model = "another" } })
                Check((await adapter.ExecuteAsync(request)).Status == ExecutionStatus.PolicyUnavailable);
            Check((await adapter.ExecuteAsync(Request("valid") with { Mode = ExecutionMode.AgentExecution })).Status ==
                  ExecutionStatus.UnsupportedExecutionMode);
            var timeout = await adapter.ExecuteAsync(Request("cancel") with { Timeout = TimeSpan.FromMilliseconds(250) });
            Check(timeout.Status == ExecutionStatus.TimedOut && timeout.Usage == null);
            using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            var operation = await adapter.ExecuteAsync(Request("cancel"), cancelled.Token);
            Check(operation.Status == ExecutionStatus.Cancelled && operation.Usage == null);
        }
        finally
        {
            File.Delete(helper);
            root.Delete();
        }
    }
}
