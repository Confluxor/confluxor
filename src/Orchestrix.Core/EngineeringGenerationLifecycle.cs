namespace Orchestrix.Core.Workflows;

public sealed record EngineeringGeneration(Guid Id, string Revision);
public sealed record EngineeringGenerationCommand(Guid Operation, long ExpectedVersion, string ExpectedInventory,
    InstallationControlAction Action, long SourceVersion, Guid? Generation);
public sealed record EngineeringGenerationEvent(long Version, Guid Operation, Guid Actor, InstallationControlAction Action,
    long SourceVersion, string Inventory, EngineeringGeneration Generation);
public sealed record EngineeringGenerationState(long Version, EngineeringGenerationEvent? Selected, EngineeringGenerationEvent? Latest,
    EngineeringGenerationEvent[] PriorSelections);

public interface IEngineeringGenerationStore
{
    Task<EngineeringGenerationState> ReadEngineeringGenerationsAsync(Guid deployment, CancellationToken token);
    Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringGenerationAsync(Guid deployment, Guid actor, string grantRevision,
        EngineeringGenerationInventory inventory, EngineeringGenerationCommand command, Func<bool> current, CancellationToken token);
}

public sealed record ProviderRegistrationEvidence(string RequestDigest, string? DeclarationDigest);

public interface IProviderRegistrationChangeStore : IEngineeringGenerationStore
{
    Task<(int Status, EngineeringGenerationEvent? Event)> ChangeProviderRegistrationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        ProviderRegistrationEvidence evidence, Func<bool> current, CancellationToken token);
}

public sealed record EngineeringRoutingConsent(string RequestDigest, string? DeclarationDigest);

public interface IEngineeringRoutingChangeStore : IEngineeringGenerationStore
{
    Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringRoutingAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        EngineeringRoutingConsent consent, Func<bool> current, CancellationToken token);
}

public sealed record EngineeringExecutionConsent(string RequestDigest, string? DeclarationDigest);

public interface IEngineeringExecutionChangeStore : IEngineeringGenerationStore
{
    Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringExecutionAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        EngineeringExecutionConsent consent, Func<bool> current, CancellationToken token);
}

public sealed class EngineeringGenerationInventory
{
    private readonly IReadOnlyDictionary<Guid, EngineeringGeneration> generations;
    private readonly Func<EngineeringGeneration, bool>? selectionCheck;
    private readonly Func<EngineeringGenerationState, EngineeringGenerationEvent?, EngineeringGeneration, bool>? transitionCheck;
    public string Revision { get; }
    public EngineeringGeneration Default { get; }
    public string? PreviousRevision { get; }

    public EngineeringGenerationInventory(string revision, Guid defaultGeneration, IEnumerable<EngineeringGeneration> approved, string? previousRevision = null)
    {
        if (!Digest(revision) || previousRevision != null && (!Digest(previousRevision) || previousRevision == revision)) throw new InvalidDataException("An approved engineering inventory revision is required.");
        Revision = revision;
        PreviousRevision = previousRevision;
        generations = approved.ToDictionary(item => item.Id);
        if (generations.Count is < 1 or > 16 || generations.Values.Any(v => v.Id == Guid.Empty || !Digest(v.Revision)) ||
            !generations.TryGetValue(defaultGeneration, out var selected))
            throw new InvalidDataException("Invalid engineering generation inventory.");
        Default = selected;
    }

    private EngineeringGenerationInventory(EngineeringGenerationInventory enrolled, Func<EngineeringGeneration, bool>? selectionCheck,
        Func<EngineeringGenerationState, EngineeringGenerationEvent?, EngineeringGeneration, bool>? transitionCheck)
        => (generations, Revision, PreviousRevision, Default, this.selectionCheck, this.transitionCheck) =
            (enrolled.generations, enrolled.Revision, enrolled.PreviousRevision, enrolled.Default, selectionCheck, transitionCheck);

    public EngineeringGenerationInventory WithSelectionCheck(Func<EngineeringGeneration, bool> check) =>
        new(this, check, transitionCheck);

    public EngineeringGenerationInventory WithTransitionCheck(
        Func<EngineeringGenerationState, EngineeringGenerationEvent?, EngineeringGeneration, bool> check) =>
        new(this, selectionCheck, check);

    public bool SelectionCurrent(EngineeringGeneration value) => Approved(value) && (selectionCheck?.Invoke(value) ?? true);

    public static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    public bool CanFollow(string? latest) => latest == null || latest == Revision || latest == PreviousRevision;
    public bool Approved(EngineeringGeneration value) => generations.GetValueOrDefault(value.Id) == value;

    public (int Status, EngineeringGenerationEvent? Event) Decide(EngineeringGenerationState state, EngineeringGenerationEvent? prior,
        EngineeringGenerationEvent? source, Guid actor, EngineeringGenerationCommand cmd)
    {
        if (actor == Guid.Empty || cmd.Operation == Guid.Empty || cmd.ExpectedVersion < 0 || cmd.SourceVersion < 0 ||
            !Digest(cmd.ExpectedInventory) || !Enum.IsDefined(cmd.Action) ||
            (cmd.Action == InstallationControlAction.Stage ? cmd.Generation is null || cmd.Generation == Guid.Empty || cmd.SourceVersion != 0 : cmd.Generation != null))
            return (400, null);
        if (cmd.ExpectedInventory != Revision || !CanFollow(state.Latest?.Inventory)) return (409, null);
        if (prior != null)
        {
            var same = prior.Operation == cmd.Operation && prior.Actor == actor && prior.Action == cmd.Action && prior.Inventory == Revision &&
                prior.Version - 1 == cmd.ExpectedVersion && prior.SourceVersion == cmd.SourceVersion && Approved(prior.Generation) &&
                (cmd.Generation == null || prior.Generation.Id == cmd.Generation);
            return same ? (200, prior) : (409, null);
        }
        if (cmd.ExpectedVersion != state.Version || state.Version == long.MaxValue) return (409, null);
        EngineeringGeneration? next = cmd.Action switch
        {
            InstallationControlAction.Stage => generations.GetValueOrDefault(cmd.Generation!.Value),
            InstallationControlAction.Activate when source is { Action: InstallationControlAction.Stage } &&
                source.Version == cmd.SourceVersion && source.Inventory == Revision => source.Generation,
            InstallationControlAction.Rollback when state.Selected != null && cmd.SourceVersion == 0 => Default,
            InstallationControlAction.Rollback when state.Selected != null && source != null && source.Action != InstallationControlAction.Stage &&
                source.Version < state.Selected.Version && source.Version == cmd.SourceVersion => source.Generation,
            _ => null
        };
        if (next == null || !Approved(next)) return (cmd.Action == InstallationControlAction.Stage ? 422 : 409, null);
        if (transitionCheck != null && !transitionCheck(state, source, next)) return (409, null);
        if (!SelectionCurrent(next)) return (422, null);
        return (201, new(state.Version + 1, cmd.Operation, actor, cmd.Action, cmd.SourceVersion, Revision, next));
    }
}

/// <summary>An independently enrolled installation telemetry profile sequence.</summary>
public interface ITelemetryProfileStore
{
    Task<EngineeringGenerationState> ReadTelemetryProfilesAsync(Guid deployment, CancellationToken token);
    Task<(int Status, EngineeringGenerationEvent? Event)> ChangeTelemetryProfileAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        string requestDigest, Func<bool> current, CancellationToken token);
}
