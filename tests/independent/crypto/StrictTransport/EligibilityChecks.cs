using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Worker.Management;

internal static class EligibilityChecks
{
    internal static void Run(Action<bool, string> check)
    {
        using var scratch = new PrivateInput();
        var entry = new EligibleOperation("synthetic-boundary", 1, "check-fixture", ExceptionResourceKind.Task,
            ExceptionExposure.Internal, 0, 1, "Synthetic scope only.", 30, ExceptionRestoration.ExpiryOrOwnerWithdrawal);
        var effect = new SyntheticEffect(entry.Rule, entry.Operation);
        var policy = new ExceptionEligibility(1, 1, [entry]);
        var pin = scratch.Set(policy);
        var registry = new OperationExceptionRegistry(scratch.Path, pin, [effect]);
        check(registry.Resolve(entry.Rule, entry.Operation)?.Effect == effect, "independently provisioned exact effect");
        check(registry.Resolve(entry.Rule, "another-operation") is null, "undeclared operation refused");

        var workspace = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var request = new ExceptionOperationRequest("preview", workspace, Guid.NewGuid(), Guid.Empty, entry.Operation,
            [new(ExceptionResourceKind.Task, Guid.NewGuid(), "v1")], ExceptionExposure.Internal, 0,
            "Synthetic proof.", DateTimeOffset.UtcNow.AddSeconds(20), null);
        var binding = registry.Binding(entry, actor, request);
        check(binding != registry.Binding(entry, Guid.NewGuid(), request) &&
            binding != registry.Binding(entry, actor, request with { Workspace = Guid.NewGuid() }) &&
            binding != registry.Binding(entry, actor, request with { MaximumUsd = 1 }), "exception actor workspace and exposure are bound");
        check(binding != registry.Binding(entry, actor, request with { Resources = [request.Resources[0] with { Revision = "v2" }] }) &&
            binding != registry.Binding(entry, actor, request with { ExpiresAt = request.ExpiresAt.AddSeconds(1) }) &&
            binding != registry.Binding(entry with { WarningVersion = 2 }, actor, request), "exception resource expiry and warning are bound");

        _ = scratch.Set(policy with { Epoch = 2 });
        check(registry.Resolve(entry.Rule, entry.Operation) is null, "exception eligibility withdrawal");
        var forbidden = entry with { Rule = "tenant-isolation" };
        var forbiddenPin = scratch.Set(policy with { Operations = [forbidden] });
        try
        {
            _ = new OperationExceptionRegistry(scratch.Path, forbiddenPin, [new SyntheticEffect(forbidden.Rule, forbidden.Operation)]);
            check(false, "foundational guardrail refused");
        }
        catch (InvalidOperationException) { check(true, "foundational guardrail refused"); }

        var emptyPin = scratch.Set(policy with { Operations = ImmutableArray<EligibleOperation>.Empty });
        check(new OperationExceptionRegistry(scratch.Path, emptyPin, []).Resolve(entry.Rule, entry.Operation) is null,
            "empty production registry refuses the synthetic operation");
    }

    private sealed class PrivateInput : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("ox-exception-registry-");
        internal string Path => System.IO.Path.Combine(directory.FullName, "registry.json");

        internal string Set(ExceptionEligibility policy)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(policy, OperationExceptionJson.Default.ExceptionEligibility);
            File.WriteAllBytes(Path, bytes);
            return Convert.ToHexStringLower(SHA256.HashData(bytes));
        }

        public void Dispose() => directory.Delete(recursive: true);
    }

    private sealed record SyntheticEffect(string Rule, string Operation) : IExceptionOperation
    {
        public string Scope => "fixture";
        public Task<bool> HasOrdinaryAuthorityAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token) =>
            Task.FromResult(false);
        public Task InvokeAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token) =>
            throw new InvalidOperationException("The offline fixture never invokes an effect.");
        public Task<bool> MayDiscloseAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token) =>
            Task.FromResult(false);
        public Task<ExceptionEffectObservation> ObserveAsync(ApiActor actor, ExceptionOperationRequest request, CancellationToken token) =>
            Task.FromResult(ExceptionEffectObservation.Unconfirmed);
    }
}
