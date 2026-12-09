using System.Text.Json.Serialization;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string DeliveryRead = "installation.telemetry.deliveries.read";
    internal const string DeliveryScope = "platform:telemetry:deliveries:read";
    internal const string DeliveryPath = "/api/v1/platform/observability/deliveries";
    internal const string ExceptionsRead = "installation.governance.exceptions.read";
    internal const string ExceptionsScope = "platform:governance:exceptions:read";

    internal sealed record DeliveryPage(int Version, string Scope, string Coverage, string Suppression,
        DateTimeOffset? AsOfUtc, long? ExpiredUndelivered, bool? RetainedPending);

    internal sealed record StockExceptionPage(int Version, string Scope, string Registry, int EligibleOperations);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(DeliveryPage))]
    [JsonSerializable(typeof(StockExceptionPage))]
    private sealed partial class PurposeBoundWire : JsonSerializerContext;

    private static async Task<DeliveryPage> DeliveryObservation(RuntimeTelemetry? telemetry, CancellationToken token)
    {
        if (telemetry is null) return Unavailable("unavailable");
        if (!telemetry.InstallationDeliveryPermitted) return Unavailable("not-eligible");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var observed = await telemetry.ReadInstallationDeliveryAsync(deadline.Token);
        return observed == null ? Unavailable("awaiting-consumer") :
            new(1, "installation", "durable-consumer", "none", observed.ObservedAtUtc, observed.ExpiredUndelivered, observed.RetainedPending);

        static DeliveryPage Unavailable(string coverage) => new(1, "installation", coverage, "withheld", null, null, null);
    }
}

internal sealed partial class RuntimeTelemetry
{
    internal bool InstallationDeliveryPermitted => config.Export is { } target &&
        target.Workspace == config.OperationsWorkspace && delivery is IOperationalDeliveryObservationReader;

    internal async Task<OperationalDeliveryObservation?> ReadInstallationDeliveryAsync(CancellationToken token)
    {
        if (!InstallationDeliveryPermitted || !ObservationPolicyCurrent()) return null;
        var target = config.Export!;
        return await ((IOperationalDeliveryObservationReader)delivery!).ReadDeliveryObservationAsync(
            target.Workspace, target.Destination, token);
    }
}
