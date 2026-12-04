#:property PublishAot=false
#:property PackAsTool=false
#:property PackageLicenseExpression=Apache-2.0
#:include DeploymentConfiguration.cs
#:include HostComposition.cs
#:include DatabaseCredentials.cs
#:project ../../src/Orchestrix.Core/Orchestrix.Core.csproj
#:project ../../src/Orchestrix.Providers.Codex/Orchestrix.Providers.Codex.csproj
#:project ../../src/Orchestrix.Providers.OpenAICompatible/Orchestrix.Providers.OpenAICompatible.csproj
#:project ../../src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj

using System.Runtime.InteropServices;
using Orchestrix.Core;
using Orchestrix.Host;

var check = args is ["check"] or ["check", _];
var infer = args is ["infer", _, _, _, "--approve-one-local-slot"];
if (!check && !infer)
{
    Console.Error.WriteLine("Usage: OrchestrixHost check [configuration-file]");
    Console.Error.WriteLine("Usage: OrchestrixHost infer <configuration-file> <provider-id> <model> --approve-one-local-slot");
    return 2;
}

try
{
    var configuration = DeploymentConfiguration.Load(args.Length > 1 ? args[1] : null);
    await using var composition = HostComposition.Create(configuration);
    if (infer)
        return await InferAsync(configuration, composition, args[2], args[3]);

    Console.WriteLine($"Profile {configuration.Profile}, {configuration.Deployment}, " +
        $"{HostPlatformDetection.Current}, {RuntimeInformation.ProcessArchitecture}");
    Console.WriteLine($"Configuration valid. {composition.RegisteredCount} registered, " +
        $"{composition.EnabledCount} enabled. Startup check is static.");
    return 0;
}
catch (ConfigurationException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

static async Task<int> InferAsync(DeploymentConfiguration config, HostComposition composition, string provider, string model)
{
    if (!config.Providers.Any(item => item.Id == provider && item.Enabled && item.Adapter == HostComposition.LoopbackChatAdapter))
        throw new ConfigurationException("Select an explicitly enabled OpenAI-compatible chat provider.");

    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler cancel = (_, signal) =>
    {
        signal.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += cancel;
    try
    {
        using var input = new StreamReader(Console.OpenStandardInput());
        var buffer = new char[65537];
        var count = await input.ReadBlockAsync(buffer.AsMemory(), cancellation.Token);
        if (count == buffer.Length)
            throw new ConfigurationException("The input exceeds 65536 characters.");

        var duration = TimeSpan.FromSeconds(config.Resources.MaximumDurationSeconds);
        var request = new CoordinatedExecutionRequest(provider, "interactive-local-inference",
            ExecutionRequest.ForPureInference(new string(buffer, 0, count), model),
            ExecutionPolicyProfiles.PureInference(),
            new() { AllowedModes = [ExecutionMode.PureInference], HumanApprovalGranted = true },
            new(), new(), new() { Duration = duration, LocalComputeSlots = 1 }, duration)
        {
            LocalComputeSlotsAvailable = 1
        };
        var result = await composition.ExecuteAsync(request, cancellation.Token);
        if (result.Outcome == CoordinatedExecutionOutcome.Succeeded)
        {
            Console.WriteLine(result.FinalResponse);
            return 0;
        }

        Console.Error.WriteLine($"Inference {result.Outcome} ({result.Reason}, provider status {result.ProviderStatus}).");
        return result.Outcome == CoordinatedExecutionOutcome.Cancelled ? 130 : 1;
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        return 130;
    }
    catch (IOException)
    {
        throw new ConfigurationException("Cannot read input or write inference output.");
    }
    finally
    {
        Console.CancelKeyPress -= cancel;
    }
}
