using System.Collections.Immutable;
using System.Data;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    public Task<ImmutableArray<EngineeringCodeProfile>?> ListEngineeringCodeProfilesAsync(Guid workspace, Guid project,
        Guid actor, Guid after, int limit, Func<bool> currentAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(currentAuthority);
        if (workspace == Guid.Empty || project == Guid.Empty || actor == Guid.Empty || limit is < 1 or > 101)
            throw new ArgumentException("Invalid engineering code profile page.");

        return UseAsync<ImmutableArray<EngineeringCodeProfile>?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            if (await db.ScalarAsync("SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR KEY SHARE", ct)
                is not short version || version != SchedulingTransaction.FormatVersion)
                throw new InvalidOperationException("Unsupported scheduling storage format.");
            if (!currentAuthority()) return null;
            var profiles = await ReadEngineeringCodeProfilePageAsync(db, workspace, project, actor, after, limit, ct);
            return currentAuthority() ? profiles : null;
        }, token);
    }

    private static async Task<ImmutableArray<EngineeringCodeProfile>?> ReadEngineeringCodeProfilePageAsync(Session db,
        Guid workspace, Guid project, Guid actor, Guid after, int limit, CancellationToken ct)
    {
        if (await ReadEngineeringProjectAsync(db, workspace, actor, project, ct) is null)
            return null;
        using var command = db.Command("""
            WITH RECURSIVE profiles(profile_id, row_number) AS (
                (SELECT profile_id, 1 FROM orchestration.engineering_code_profiles
                 WHERE workspace_id=$1 AND project_id=$2 AND profile_id>$3 ORDER BY profile_id LIMIT 1)
                UNION ALL
                SELECT next_profile.profile_id, profiles.row_number+1 FROM profiles
                CROSS JOIN LATERAL (
                    SELECT profile_id FROM orchestration.engineering_code_profiles
                    WHERE workspace_id=$1 AND project_id=$2 AND profile_id>profiles.profile_id
                    ORDER BY profile_id LIMIT 1
                ) next_profile WHERE profiles.row_number<$4
            )
            SELECT p.profile_id, latest.revision, latest.display_name, latest.policy_id, latest.policy_digest
            FROM profiles p CROSS JOIN LATERAL (
                SELECT revision, display_name, policy_id, policy_digest FROM orchestration.engineering_code_profiles
                WHERE workspace_id=$1 AND project_id=$2 AND profile_id=p.profile_id ORDER BY revision DESC LIMIT 1
            ) latest ORDER BY p.profile_id
            """, Uuid(workspace), Uuid(project), Uuid(after), Int(limit));
        var profiles = ImmutableArray.CreateBuilder<EngineeringCodeProfile>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            profiles.Add(ReadCodeProfile(reader));
        return profiles.ToImmutable();
    }

    public Task<EngineeringCodeProfileChange> SaveEngineeringCodeProfileAsync(Guid workspace, Guid project, Guid actor,
        Guid? profile, Guid operation, long expectedRevision, string name, EngineeringProfileBinding binding,
        bool canAdministerShared, Func<bool> currentAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(currentAuthority);
        if (workspace == Guid.Empty || project == Guid.Empty || actor == Guid.Empty || operation == Guid.Empty ||
            profile == Guid.Empty || expectedRevision is < 0 or long.MaxValue || (profile is null) != (expectedRevision == 0) ||
            !EngineeringProject.ValidName(name) || binding is not { Valid: true })
            return Task.FromResult(new EngineeringCodeProfileChange(SchedulingStatus.Denied));

        return UseAsync<EngineeringCodeProfileChange>(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var result = new EngineeringCodeProfileChange(SchedulingStatus.Denied);
            if (currentAuthority() && await CanSaveEngineeringCodeProfileAsync(db, workspace, project, actor, ct, canAdministerShared))
                result = await SaveCodeProfileAsync(db, workspace, project, actor, profile, operation, expectedRevision,
                    name, binding, now, ct);

            var seal = HashPersonal(FormattableString.Invariant(
                $"engineering-code-profile/v1/{workspace:N}/{project:N}/{actor:N}/{profile:N}/{operation:N}/{expectedRevision}/{binding.Policy:N}/{binding.Revision}/{name}"));
            await AppendProjectSettingDecisionAsync(db, actor, operation, seal, result.Status, now, ct);
            if (result.Status != SchedulingStatus.Denied && !currentAuthority())
            {
                await transaction.RollbackAsync(ct);
                await using var denial = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                result = new(SchedulingStatus.Denied);
                await AppendProjectSettingDecisionAsync(new(connection, denial), actor, operation, seal, result.Status, now, ct);
                committing();
                await denial.CommitAsync(ct);
                return result;
            }

            committing();
            await transaction.CommitAsync(ct);
            return result;
        }, token);
    }

    private static async Task<bool> CanSaveEngineeringCodeProfileAsync(Session db, Guid workspace, Guid project,
        Guid actor, CancellationToken ct, bool canAdministerShared = true)
    {
        var visible = await ReadEngineeringProjectAsync(db, workspace, actor, project, ct);
        return visible is { Visibility: EngineeringProjectVisibility.Personal } && visible.Owner == actor ||
            canAdministerShared && visible is { Visibility: EngineeringProjectVisibility.Shared } &&
            await CurrentMembershipAsync(db, workspace, actor, ct) is { Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active };
    }

    private static async Task<EngineeringCodeProfileChange> SaveCodeProfileAsync(Session db, Guid workspace, Guid project,
        Guid actor, Guid? profile, Guid operation, long expectedRevision, string name, EngineeringProfileBinding binding,
        DateTimeOffset now, CancellationToken ct)
    {
        var previous = await ReadSingleCodeProfileAsync(db.Command("""
            SELECT profile_id, revision, display_name, policy_id, policy_digest FROM orchestration.engineering_code_profiles
            WHERE workspace_id=$1 AND project_id=$2 AND actor_id=$3 AND operation_id=$4
            """, Uuid(workspace), Uuid(project), Uuid(actor), Uuid(operation)), ct);
        if (previous is not null)
        {
            var latest = await ReadLatestCodeProfileAsync(db, workspace, project, previous.Id, ct);
            return latest == previous && previous.Revision == expectedRevision + 1 &&
                (profile is null || previous.Id == profile) && previous.Name == name && previous.Binding == binding
                ? new(SchedulingStatus.AlreadyApplied, previous)
                : new(SchedulingStatus.Conflict);
        }

        if (profile is { } existing)
        {
            var latest = await ReadLatestCodeProfileAsync(db, workspace, project, existing, ct);
            if (latest?.Revision != expectedRevision)
                return new(SchedulingStatus.Conflict);
        }

        var saved = new EngineeringCodeProfile(profile ?? Guid.NewGuid(), expectedRevision + 1, name, binding);
        await RequireOneAsync(db, """
            INSERT INTO orchestration.engineering_code_profiles
                (workspace_id, project_id, profile_id, revision, actor_id, operation_id, display_name, policy_id, policy_digest)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            """, ct, Uuid(workspace), Uuid(project), Uuid(saved.Id), Big(saved.Revision), Uuid(actor), Uuid(operation),
            Text(saved.Name), Uuid(binding.Policy), Text(binding.Revision));
        await AdvanceSchedulingVersionAsync(db, now, ct);
        return new(SchedulingStatus.Applied, saved);
    }

    private static Task<EngineeringCodeProfile?> ReadLatestCodeProfileAsync(Session db, Guid workspace, Guid project,
        Guid profile, CancellationToken ct) =>
        ReadSingleCodeProfileAsync(db.Command("""
            SELECT profile_id, revision, display_name, policy_id, policy_digest FROM orchestration.engineering_code_profiles
            WHERE workspace_id=$1 AND project_id=$2 AND profile_id=$3 ORDER BY revision DESC LIMIT 1
            """, Uuid(workspace), Uuid(project), Uuid(profile)), ct);

    private static async Task<EngineeringCodeProfile?> ReadSingleCodeProfileAsync(System.Data.Common.DbCommand command,
        CancellationToken ct)
    {
        using (command)
        await using (var reader = await command.ExecuteReaderAsync(ct))
            return await reader.ReadAsync(ct) ? ReadCodeProfile(reader) : null;
    }

    private static EngineeringCodeProfile ReadCodeProfile(System.Data.Common.DbDataReader reader) =>
        new(reader.GetGuid(0), reader.GetInt64(1), reader.GetString(2), new(reader.GetGuid(3), reader.GetString(4)));
}
