using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

sealed class FixtureIdentity(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "execution-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer && subject == "user" ? new(actor, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return bearer switch
        {
            "operator" => new(Issuer, "user", "management", [InstallationManagementApi.ExecutionReadScope, InstallationManagementApi.ExecutionManageScope],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            "read-only" => new(Issuer, "user", "management", [InstallationManagementApi.ExecutionReadScope],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            "provider-only" => new(Issuer, "user", "management", ["platform:providers:registration:manage"],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            _ => null
        };
    }
}

sealed class FixtureStore : IGovernanceDecisionJournal, IEngineeringExecutionChangeStore
{
    private readonly List<EngineeringGenerationEvent> events = [];
    private readonly Dictionary<Guid, string> seals = [];
    private readonly object gate = new();

    private EngineeringGenerationState State() => new(events.Count,
        events.LastOrDefault(item => item.Action == InstallationControlAction.Activate), events.LastOrDefault(), []);
    public Task<EngineeringGenerationState> ReadEngineeringGenerationsAsync(Guid deployment, CancellationToken token)
    {
        lock (gate) return Task.FromResult(State());
    }
    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringGenerationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command, Func<bool> current,
        CancellationToken token) => throw new InvalidOperationException("Expected dedicated execution consent.");
    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringExecutionAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        EngineeringExecutionConsent consent, Func<bool> current, CancellationToken token)
    {
        lock (gate)
        {
            if (!current()) return Task.FromResult<(int, EngineeringGenerationEvent?)>((403, null));
            var prior = events.SingleOrDefault(e => e.Operation == command.Operation);
            var source = events.SingleOrDefault(e => e.Version == command.SourceVersion);
            if (prior != null && seals.GetValueOrDefault(prior.Operation) != consent.RequestDigest ||
                prior == null && consent.DeclarationDigest != null &&
                (source == null || seals.GetValueOrDefault(source.Operation) != consent.DeclarationDigest))
                return Task.FromResult<(int, EngineeringGenerationEvent?)>((409, null));
            var result = inventory.Decide(State(), prior, source, actor, command);
            if (result is { Status: 201, Event: { } accepted })
            {
                events.Add(accepted);
                seals.Add(accepted.Operation, consent.RequestDigest);
            }
            return Task.FromResult(result);
        }
    }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        Task.CompletedTask;
}
