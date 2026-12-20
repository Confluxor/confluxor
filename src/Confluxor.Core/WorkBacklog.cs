using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

public sealed record WorkSourceKey(Guid Workspace, Guid Connection, string Container);
public sealed record WorkSourceRegistration(WorkSourceKey Key, string Binding, TimeSpan Freshness,
    ImmutableArray<Guid> Readers);
public enum IssueAvailability { Visible, Inaccessible, Deleted }
public enum TaskOwnerState { Verified, Assigned, Unassigned, Ambiguous, Unmapped, Conflict, SourceUnavailable, Stale }

/// <summary>Provider observations are data only. There are deliberately no executable fields or attachment grants.</summary>
public sealed record SourceIssue(string Id, string Key, string Url, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, string Revision, string Title, string? Description, string Status,
    ImmutableArray<string> Assignees, IssueAvailability Availability = IssueAvailability.Visible)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentRevision { get; init; }
}

public sealed record ImportedTask(Guid Id, WorkSourceKey Source, SourceIssue Issue, long Version, long Seen,
    LocalTaskAssignment? Assignment = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ConflictingRevision { get; init; }
}
public sealed record LocalTaskAssignment(Guid Owner, Guid? Delegate, string IssueRevision, long MappingVersion);
public sealed record SourceAccountMapping(string Account, Guid Principal);
public sealed record BacklogChange(Guid Actor, DateTimeOffset At, string? Account, Guid? Task,
    Guid? Principal, Guid? Delegate, string? SourceRevision = null,
    ImmutableArray<string>? SourceAssignees = null, IssueAvailability? Availability = null);
public sealed record WorkSourceCheckpoint(long Version = 0, long Cycle = 0, string? Cursor = null,
    DateTimeOffset? StartedAt = null, DateTimeOffset? FreshUntil = null, DateTimeOffset? RetryAt = null,
    IssueAvailability Availability = IssueAvailability.Inaccessible, DateTimeOffset? Watermark = null,
    DateTimeOffset? ScanSince = null);
public sealed record WorkSourceState(WorkSourceRegistration Registration, WorkSourceCheckpoint Checkpoint,
    ImmutableArray<ImportedTask> Tasks, ImmutableArray<SourceAccountMapping> Mappings,
    ImmutableArray<BacklogChange> History, long MappingVersion = 0, bool Enabled = true);
public sealed record BacklogItem(Guid Id, WorkSourceKey Source, IssueAvailability Availability,
    TaskOwnerState Ownership, Guid? Owner, Guid? Delegate, string Revision, SourceIssue? Issue);
public sealed record WorkSourcePage(ImmutableArray<SourceIssue> Issues, string? Next = null,
    DateTimeOffset? RetryAt = null, IssueAvailability Availability = IssueAvailability.Visible,
    bool Restart = false);

public sealed partial class SchedulingTransaction
{
    private readonly Dictionary<WorkSourceKey, WorkSourceState> workSources;
    private readonly Dictionary<Guid, WorkSourceKey> importedTaskSources;

    private bool IsImportedTask(string task) =>
        Guid.TryParse(task, out var id) && importedTaskSources.ContainsKey(id);

    public void ConfigureWorkSources(IEnumerable<WorkSourceRegistration> registrations)
    {
        var configured = registrations.ToDictionary(source => source.Key);
        foreach (var registration in configured.Values)
        {
            var key = registration.Key;
            if (!workspaces.Contains(key.Workspace) || key.Connection == Guid.Empty ||
                string.IsNullOrWhiteSpace(key.Container) || string.IsNullOrWhiteSpace(registration.Binding) ||
                registration.Freshness < TimeSpan.FromMinutes(1) || registration.Freshness > TimeSpan.FromHours(1) ||
                registration.Readers.IsDefault || registration.Readers.Contains(Guid.Empty))
                throw new InvalidOperationException("Invalid work source registration.");
            if (!workSources.TryGetValue(key, out var existing))
                workSources.Add(key, new(registration, new(), [], [], []));
            else if (existing.Registration.Binding != registration.Binding)
                throw new InvalidOperationException("A work source identifier cannot be rebound.");
            else if (!existing.Enabled || existing.Registration.Freshness != registration.Freshness ||
                !existing.Registration.Readers.ToHashSet().SetEquals(registration.Readers))
                workSources[key] = Invalidate(existing) with { Registration = registration, Enabled = true };
        }
        foreach (var key in workSources.Keys.Where(key => !configured.ContainsKey(key)).ToArray())
            if (workSources[key].Enabled)
                workSources[key] = Invalidate(workSources[key]) with { Enabled = false };
    }

    private static WorkSourceState Invalidate(WorkSourceState source) => source with
    {
        Checkpoint = new(Version: checked(source.Checkpoint.Version + 1), Cycle: source.Checkpoint.Cycle),
        Tasks = source.Tasks.Select(task => task with { Version = checked(task.Version + 1) }).ToImmutableArray()
    };

    public WorkSourceCheckpoint? ReadWorkSource(WorkSourceKey key, Guid actor) =>
        IsBacklogAdmin(key.Workspace, actor) && workSources.GetValueOrDefault(key) is { Enabled: true } source
            ? source.Checkpoint : null;

    public SchedulingStatus ApplyWorkSourcePage(WorkSourceKey key, Guid actor, long expectedVersion,
        WorkSourcePage page, DateTimeOffset requestedAt, DateTimeOffset? since)
    {
        if (ReadWorkSource(key, actor) is not { } checkpoint) return SchedulingStatus.Denied;
        if (checkpoint.Version != expectedVersion || checkpoint.RetryAt > now) return SchedulingStatus.Conflict;
        if (checkpoint.Cursor is not null && checkpoint.ScanSince != since ||
            checkpoint.Cursor is null && since is not null && (checkpoint.Watermark is null || checkpoint.FreshUntil is not { } until || until <= now))
            return SchedulingStatus.Conflict;
        var source = workSources[key];
        var next = checkpoint with { Version = checked(checkpoint.Version + 1) };
        if (page.RetryAt is { } retry)
        {
            workSources[key] = source with { Checkpoint = next with { RetryAt = retry } };
            return SchedulingStatus.Applied;
        }
        if (page.Availability != IssueAvailability.Visible || page.Restart)
        {
            workSources[key] = Invalidate(source) with
            {
                Checkpoint = new(next.Version, checkpoint.Cycle, Availability: page.Restart
                    ? IssueAvailability.Inaccessible : page.Availability)
            };
            return SchedulingStatus.Applied;
        }
        if (page.Issues.IsDefault || page.Issues.Length > 100 || page.Next is { Length: > 8192 or 0 } ||
            (page.Next is not null && page.Next == checkpoint.Cursor) || page.Issues.Any(issue => !Valid(issue)))
            return SchedulingStatus.Denied;

        var history = source.History.ToBuilder();
        var tasks = source.Tasks.ToDictionary(task => task.Issue.Id, StringComparer.Ordinal);
        var cycle = checkpoint.Cursor is null ? checked(checkpoint.Cycle + 1) : checkpoint.Cycle;
        var startedAt = checkpoint.Cursor is null
            ? (requestedAt < now ? requestedAt : now) : checkpoint.StartedAt!.Value;
        foreach (var issue in page.Issues)
        {
            if (!tasks.TryGetValue(issue.Id, out var task))
            {
                task = new(Guid.NewGuid(), key, issue, 1, cycle);
                tasks.Add(issue.Id, task);
                importedTaskSources.Add(task.Id, key);
                RecordObservation(task);
            }
            else if (issue.UpdatedAt >= task.Issue.UpdatedAt)
            {
                var sameTime = issue.UpdatedAt == task.Issue.UpdatedAt;
                // A duplicate visible delivery cannot undo an explicit tombstone at the same instant.
                if (sameTime && task.Issue.Availability == IssueAvailability.Deleted && issue.Availability == IssueAvailability.Visible)
                    continue;
                // Neither delivery order nor lexical revision hashes prove which of two equal-time
                // contents is current. Persist the conflict across pages and process restarts.
                if (sameTime && issue.Availability == IssueAvailability.Visible &&
                    (task.ConflictingRevision || !SameIssue(task.Issue with { Availability = issue.Availability }, issue)))
                {
                    tasks[issue.Id] = task with { ConflictingRevision = true, Seen = cycle,
                        Version = task.ConflictingRevision ? task.Version : checked(task.Version + 1) };
                    if (!task.ConflictingRevision)
                        history.Add(new(actor, now, null, task.Id, null, null, issue.Revision, issue.Assignees, IssueAvailability.Inaccessible));
                    continue;
                }
                var unchanged = !task.ConflictingRevision && SameIssue(task.Issue, issue);
                var updated = unchanged ? task with { Seen = cycle, Issue = task.Issue with
                    { ContentRevision = issue.ContentRevision ?? task.Issue.ContentRevision } }
                    : task with { Issue = issue, Seen = cycle, Version = checked(task.Version + 1), ConflictingRevision = false };
                tasks[issue.Id] = updated;
                if (!unchanged) RecordObservation(updated);
            }
        }

        if (page.Next is null && since is null)
            foreach (var task in tasks.Values.Where(task => task.Seen != cycle &&
                task.Issue.Availability == IssueAvailability.Visible).ToArray())
            {
                var unavailable = task with
                {
                    Issue = task.Issue with { Availability = IssueAvailability.Inaccessible },
                    Version = checked(task.Version + 1)
                };
                tasks[task.Issue.Id] = unavailable;
                RecordObservation(unavailable);
            }

        void RecordObservation(ImportedTask task) => history.Add(new(actor, now, null, task.Id, null, null,
            task.Issue.Revision, task.Issue.Assignees, task.Issue.Availability));

        workSources[key] = source with
        {
            Tasks = tasks.Values.ToImmutableArray(),
            History = history.ToImmutable(),
            Checkpoint = new(next.Version, cycle, page.Next, startedAt,
                page.Next is null && since is null ? startedAt + source.Registration.Freshness : checkpoint.FreshUntil,
                Availability: IssueAvailability.Visible,
                Watermark: page.Next is null ? startedAt : checkpoint.Watermark,
                ScanSince: page.Next is null ? null : since)
        };
        return SchedulingStatus.Applied;
    }

    private static bool Valid(SourceIssue issue) =>
        !string.IsNullOrWhiteSpace(issue.Id) && issue.Id.Length <= 256 &&
        !string.IsNullOrWhiteSpace(issue.Revision) && issue.Revision.Length <= 256 &&
        (issue.ContentRevision is null || issue.ContentRevision is { Length: 64 } && issue.ContentRevision.All(char.IsAsciiHexDigitLower)) &&
        issue.Key.Length <= 256 && issue.Title.Length <= 2048 && (issue.Description?.Length is null or <= 65536) &&
        issue.Status.Length <= 256 && issue.Url.Length <= 2048 &&
        !issue.Title.Contains('\0') && !issue.Key.Contains('\0') && !issue.Status.Contains('\0') &&
        !issue.Id.Contains('\0') && !issue.Revision.Contains('\0') && issue.Description?.Contains('\0') != true &&
        Uri.TryCreate(issue.Url, UriKind.Absolute, out var url) && url.Scheme == "https" &&
        string.IsNullOrEmpty(url.UserInfo) && string.IsNullOrEmpty(url.Query) && string.IsNullOrEmpty(url.Fragment) &&
        issue.CreatedAt <= issue.UpdatedAt && Enum.IsDefined(issue.Availability) &&
        !issue.Assignees.IsDefault && issue.Assignees.Length <= 100 &&
        issue.Assignees.All(id => !string.IsNullOrWhiteSpace(id) && id.Length <= 256 && !id.Contains('\0'));

    private static bool SameIssue(SourceIssue left, SourceIssue right) =>
        (left.ContentRevision is null || right.ContentRevision is null || left.ContentRevision == right.ContentRevision) &&
        (left with { Assignees = right.Assignees, ContentRevision = right.ContentRevision }) == right &&
        left.Assignees.SequenceEqual(right.Assignees, StringComparer.Ordinal);

    public SchedulingStatus SetSourceMapping(WorkSourceKey key, Guid actor, string account, Guid? principal,
        long expectedVersion)
    {
        if (ReadWorkSource(key, actor) is not { } checkpoint || string.IsNullOrWhiteSpace(account) ||
            account.Length > 256 || account.Contains('\0') || (principal.HasValue && !IsSourceReader(workSources[key], principal.Value)))
            return SchedulingStatus.Denied;
        if (checkpoint.Version != expectedVersion) return SchedulingStatus.Conflict;
        var source = workSources[key];
        var old = source.Mappings.SingleOrDefault(item => item.Account == account);
        if (old?.Principal == principal) return SchedulingStatus.AlreadyApplied;
        var mappings = source.Mappings.Where(item => item.Account != account).ToImmutableArray();
        if (principal is { } member) mappings = mappings.Add(new(account, member));
        workSources[key] = source with
        {
            Checkpoint = checkpoint with { Version = checked(checkpoint.Version + 1) },
            MappingVersion = checked(source.MappingVersion + 1),
            Mappings = mappings,
            History = source.History.Add(new(actor, now, account, null, principal, null))
        };
        return SchedulingStatus.Applied;
    }

    public SchedulingStatus SetTaskAssignment(Guid workspace, Guid actor, Guid taskId, string expectedRevision,
        Guid? owner, Guid? delegatePrincipal)
    {
        if (!IsBacklogAdmin(workspace, actor) || FindTask(workspace, taskId) is not { } match)
            return SchedulingStatus.Denied;
        var (source, task) = match;
        var view = Project(source, task);
        if (view.Revision != expectedRevision) return SchedulingStatus.Conflict;
        if (view.Issue is null || (!owner.HasValue && delegatePrincipal.HasValue) ||
            (owner is { } principal && !IsSourceReader(source, principal)) ||
            (delegatePrincipal is { } delegated && (!IsSourceReader(source, delegated) || delegated == owner)))
            return SchedulingStatus.Denied;
        var changed = task with
        {
            Version = checked(task.Version + 1),
            Assignment = owner is { } member ? new(member, delegatePrincipal, task.Issue.Revision, source.MappingVersion) : null
        };
        workSources[source.Registration.Key] = source with
        {
            Tasks = source.Tasks.Replace(task, changed),
            History = source.History.Add(new(actor, now, null, task.Id, owner, delegatePrincipal))
        };
        return SchedulingStatus.Applied;
    }

    public ImmutableArray<BacklogChange>? ReadBacklogHistory(WorkSourceKey key, Guid actor) =>
        IsBacklogAdmin(key.Workspace, actor) ? workSources.GetValueOrDefault(key)?.History : null;

    public ImmutableArray<BacklogItem>? ReadBacklog(Guid workspace, Guid actor, Guid after, int limit)
    {
        if (!IsActiveMember(workspace, actor)) return null;
        return workSources.Values.Where(source => source.Registration.Key.Workspace == workspace)
            .SelectMany(source => source.Tasks.Where(task => task.Id.CompareTo(after) > 0)
                .Select(task => Project(source, task)).Where(item => CanRead(source, item, actor)))
            .OrderBy(item => item.Id).Take(Math.Clamp(limit, 1, 100)).ToImmutableArray();
    }

    public BacklogItem? ReadBacklogItem(Guid workspace, Guid actor, Guid taskId) =>
        FindTask(workspace, taskId) is { } match && Project(match.Source, match.Task) is { } item &&
        CanRead(match.Source, item, actor) ? item : null;

    public BacklogItem? ResolveTriggeredBacklogItem(WorkSourceKey key, Guid principal, string account, SourceIssue exact)
    {
        if (!workSources.TryGetValue(key, out var source) || !IsSourceReader(source, principal) ||
            !source.Mappings.Any(mapping => mapping.Account == account && mapping.Principal == principal) ||
            source.Tasks.SingleOrDefault(task => task.Issue.Id == exact.Id) is not { } imported ||
            !SameIssue(imported.Issue, exact))
            return null;
        var item = Project(source, imported);
        return item.Issue is not null && ResolveBacklogAuthority(key.Workspace, item.Id, principal)?.Scope.Revision == item.Revision
            ? item : null;
    }

    private (WorkSourceState Source, ImportedTask Task)? FindTask(Guid workspace, Guid taskId) =>
        importedTaskSources.TryGetValue(taskId, out var key) && key.Workspace == workspace &&
        workSources[key] is { } source && source.Tasks.FirstOrDefault(task => task.Id == taskId) is { } task
            ? (source, task) : null;

    private bool IsBacklogAdmin(Guid workspace, Guid actor) =>
        FindMembership(workspace, actor) is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator };

    private bool IsSourceReader(WorkSourceState source, Guid principal) =>
        source.Enabled && source.Registration.Readers.Contains(principal) &&
        IsActiveMember(source.Registration.Key.Workspace, principal);

    private bool CanRead(WorkSourceState source, BacklogItem item, Guid actor) =>
        CanRead(item, actor, IsBacklogAdmin(item.Source.Workspace, actor), IsSourceReader(source, actor));

    private static bool CanRead(BacklogItem item, Guid actor, bool administrator, bool reader) =>
        administrator || item.Issue is not null && (item.Owner == actor || item.Delegate == actor) && reader;

    public static BacklogItem? ReadScopedBacklogItem(Guid workspace, Guid taskId, Guid actor, WorkSourceState source,
        ImmutableArray<WorkspaceMembership> members, DateTimeOffset now)
    {
        if (source.Registration.Key.Workspace != workspace || source.Tasks is not [var task] ||
            task.Id != taskId || task.Source != source.Registration.Key) return null;
        WorkspaceMembership? Active(Guid id) => members.SingleOrDefault(m => m.Workspace == workspace &&
            m.Principal == id && m.Status == MembershipStatus.Active);
        bool Reader(Guid id) => source.Enabled && source.Registration.Readers.Contains(id) && Active(id) is not null;
        var item = Project(source, task, now, Reader);
        return CanRead(item, actor, Active(actor)?.Role == WorkspaceRole.Administrator, Reader(actor)) ? item : null;
    }

    private BacklogItem Project(WorkSourceState source, ImportedTask task) =>
        Project(source, task, now, id => IsSourceReader(source, id));

    private static BacklogItem Project(WorkSourceState source, ImportedTask task, DateTimeOffset now, Func<Guid, bool> isReader,
        bool requireFresh = true)
    {
        var checkpoint = source.Checkpoint;
        var availability = !source.Enabled ? IssueAvailability.Inaccessible :
            task.Issue.Availability == IssueAvailability.Deleted ? IssueAvailability.Deleted :
            checkpoint.Availability != IssueAvailability.Visible ? checkpoint.Availability : task.Issue.Availability;
        var revision = FormattableString.Invariant($"{task.Version}:{source.MappingVersion}");
        if (availability != IssueAvailability.Visible)
            return new(task.Id, task.Source, availability, TaskOwnerState.SourceUnavailable, null, null, revision, null);
        if (requireFresh && (checkpoint.Cursor is not null || checkpoint.FreshUntil is not { } until || until <= now))
            return new(task.Id, task.Source, availability, TaskOwnerState.Stale, null, null, revision, null);

        if (task.ConflictingRevision)
            return new(task.Id, task.Source, IssueAvailability.Inaccessible, TaskOwnerState.Conflict, null, null, revision, null);

        var accounts = task.Issue.Assignees.Distinct(StringComparer.Ordinal).ToArray();
        var mapped = accounts.Length == 1
            ? source.Mappings.SingleOrDefault(mapping => mapping.Account == accounts[0])?.Principal : null;
        var owner = mapped is { } candidate && isReader(candidate) ? mapped : null;
        TaskOwnerState state = owner.HasValue ? TaskOwnerState.Verified : accounts.Length switch
        {
            0 => TaskOwnerState.Unassigned,
            1 => TaskOwnerState.Unmapped,
            _ => TaskOwnerState.Ambiguous
        };
        Guid? delegatePrincipal = null;
        if (task.Assignment is { } local)
        {
            if (local.IssueRevision != task.Issue.Revision || local.MappingVersion != source.MappingVersion ||
                (owner.HasValue && owner != local.Owner) || !isReader(local.Owner) ||
                (local.Delegate is { } delegated && !isReader(delegated)))
            {
                owner = null;
                state = TaskOwnerState.Conflict;
            }
            else
            {
                owner = local.Owner;
                delegatePrincipal = local.Delegate;
                state = TaskOwnerState.Assigned;
            }
        }
        return new(task.Id, task.Source, availability, state, owner, delegatePrincipal, revision, task.Issue);
    }

    public DateTimeOffset? BacklogSourceFreshUntil(Guid workspace, Guid taskId) =>
        importedTaskSources.TryGetValue(taskId, out var source) && source.Workspace == workspace
            ? workSources[source].Checkpoint.FreshUntil : null;

    public StepInputAuthority? ResolveBacklogAuthority(Guid workspace, Guid taskId, Guid requester,
        EngineeringRunIntent? intent = null) =>
        ResolveProjectedBacklogAuthority(workspace, taskId, requester, ReadBacklogItem(workspace, requester, taskId), intent);

    private StepInputAuthority? ResolveAdmittedBuildAuthority(EngineeringRunIntent intent) =>
        intent is { Imported: true, Policy.BuildPolicy: not null, TaskContentRevision: not null } &&
        FindTask(intent.Workspace, intent.Task) is { } match && IsSourceReader(match.Source, intent.Principal)
            ? ResolveProjectedBacklogAuthority(intent.Workspace, intent.Task, intent.Principal,
                Project(match.Source, match.Task, now, id => IsSourceReader(match.Source, id), requireFresh: false), intent)
            : null;

    private bool AdmittedBuildBacklogAllows(StepInputAuthority recorded, EngineeringRunIntent intent) =>
        ResolveAdmittedBuildAuthority(intent) is { } current && current.Scope == recorded.Scope && current.Owner == recorded.Owner &&
        !recorded.Delegates.IsDefault && current.Delegates.SequenceEqual(recorded.Delegates);

    private bool BacklogAllows(StepInputAuthority authority, EngineeringRunIntent? intent = null)
    {
        if (!Guid.TryParse(authority.Scope.Task, out var taskId)) return true;
        if (!importedTaskSources.ContainsKey(taskId)) return true;
        return TryWorkspace(authority.Scope.Workspace, out var workspace) &&
            ReadBacklogItem(workspace, authority.Requester, taskId) is { } item && MatchesImportedAuthority(authority, item, intent);
    }

    public static bool MatchesImportedAuthority(StepInputAuthority authority, BacklogItem item,
        EngineeringRunIntent? intent = null)
    {
        if (!Guid.TryParse(authority.Scope.Workspace, out var workspace) ||
            !Guid.TryParse(authority.Scope.Task, out var task) || task != item.Id || item.Source.Workspace != workspace ||
            ResolveProjectedBacklogAuthority(workspace, task, authority.Requester, item, intent) is not { } current)
            return false;
        return current.Scope == authority.Scope && current.Owner == authority.Owner && !authority.Delegates.IsDefault &&
            current.Delegates.SequenceEqual(authority.Delegates);
    }
}
