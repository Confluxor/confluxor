using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeWorkspaceNames
{
    internal static async Task Run(string chain, int port, Action<bool, string> check)
    {
        if (port is < 1024 or > 65535 || !Console.IsInputRedirected) throw new ArgumentException("Isolated test fixture port and synthetic password required.");
        var lineage = chain switch { "legacy" => PostgreSqlMigrationLineage.Legacy, "portable" => PostgreSqlMigrationLineage.PortableV1, _ => throw new ArgumentException("Unknown test lineage.") };
        var identity = lineage == PostgreSqlMigrationLineage.Legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
        var password = Console.ReadLine() ?? throw new InvalidDataException();
        PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new PostgreSqlConnectionOptions(purpose,
            PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
        {
            Host = "127.0.0.1",
            Port = port,
            Database = identity.Test.Database,
            Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime
        }, password);
        await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
        {
            var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage)).RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            check(result.Error == MigrationError.None, "isolated test schema migrated");
        }
        await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var deployment = Guid.NewGuid(); var admin = Guid.NewGuid(); var member = Guid.NewGuid(); var outsider = Guid.NewGuid();
        var team = Guid.NewGuid(); var external = Guid.NewGuid(); var pin = new string('a', 64);
        int held=0;
        bool unavailable=false;
        IDisposable? Hold()
        {
            if(unavailable) return null;
            Interlocked.Increment(ref held);
            return new CallbackLease(()=>Interlocked.Decrement(ref held));
        }
        var policy = new WorkspaceNamePolicy(deployment, pin, true, [new(team, "managed", "Team"), new(external, "declarative", "External")], () => true, Hold);
        var store = new PostgreSqlOrchestrationPersistence(connection, policy);
        var fence = Guid.NewGuid();
        check(await store.AdvanceOwnerFenceAsync(new(admin, fence, null, pin, new string('b',64)), default), "synthetic initial operator authority");
        var creation = new PersonalWorkspaceCommand(Guid.NewGuid(),0,"Personal");
        var claimed = await store.ClaimPersonalWorkspaceAsync(admin,fence,creation,()=>true,default);
        var personal = claimed.Claim ?? throw new InvalidOperationException("Fresh disposable bootstrap failed.");
        check(claimed.Status == SchedulingStatus.Applied && await Read(admin,personal.Workspace) is
            {Revision:1, Ownership:"managed", DisplayName:"Personal"}, "first personal label follows authenticated bootstrap");
        check((await Rename(personal.Workspace,admin,Guid.NewGuid(),1,"Personal engineering")).Status == 201 &&
            await Read(admin,personal.Workspace) is {Revision:2,DisplayName:"Personal engineering"}, "bootstrap owner can rename personal workspace");
        check((await store.ClaimPersonalWorkspaceAsync(admin,fence,creation,()=>true,default)).Claim==personal,
            "renaming preserves original exact bootstrap claim and replay");
        foreach (var id in new[] { team, external })
            check(await store.TransactAsync(t => t.BootstrapWorkspace(id, admin)) == SchedulingStatus.Applied, "durable workspace created");
        Task<WorkspaceNameOutcome> Rename(Guid id, Guid by, Guid op, long version, string name, Func<bool>? current = null) =>
            store.RenameWorkspaceAsync(id, by, new(op, version, pin, name), current ?? (() => true), default);
        Task<WorkspaceSettingsView?> Read(Guid by, Guid id) => store.DiscloseSettingsAsync(by, id, () => true, default);
        var operation = Guid.NewGuid();
        check(await Read(admin, team) is { Ownership: "managed", DisplayName: "Team", Revision: 0 }, "original managed team declaration");
        var first = await Rename(team, admin, operation, 0, "Design");
        check(first.Status == 201 && first.Receipt == new WorkspaceNameReceipt(operation, team, 1), "first CAS update");
        check((await Rename(team, admin, operation, 0, "Design")).Status == 200 &&
            (await Rename(team, admin, operation, 0, "Other")).Status == 409, "exact replay and conflicting reuse");
        check((await Rename(external, admin, Guid.NewGuid(), 0, "Override")).Status == 409 &&
            await Read(admin, external) is { Ownership: "declarative", DisplayName: "External" }, "external ownership retained");
        var edits = await Task.WhenAll(Rename(team, admin, Guid.NewGuid(), 1, "First"), Rename(team, admin, Guid.NewGuid(), 1, "Second"));
        check(edits.Select(x => x.Status).Order().SequenceEqual([201, 409]), "concurrent CAS admits one administrator operation");
        var accepted = await Read(admin, team);
        check(accepted is { Revision: 2 } && accepted.DisplayName is "First" or "Second", "post-race settings read");
        var calls = 0;
        check((await Rename(team, admin, Guid.NewGuid(), 2, "Withdrawn", () => ++calls == 1)).Status == 404 &&
            await Read(admin, team) == accepted, "late identity withdrawal rolls back proposed mutation");
        check(await Read(outsider, team) == null && (await Rename(team, outsider, Guid.NewGuid(), 2, "Hidden")).Status == 404, "outsider denied");
        await store.TransactAsync(t => t.ChangeMembership(team, admin, member, 0, MembershipChange.Invite));
        var invited = await store.DiscloseDirectoryAsync(member, Guid.Empty, 51, () => true, default);
        check(invited.Entries.Single().DisplayName == null && await Read(member, team) == null, "invitation conceals team name");
        await store.TransactAsync(t => t.ChangeMembership(team, member, member, 1, MembershipChange.Accept));
        check(await Read(member, team) == accepted && (await Rename(team, member, Guid.NewGuid(), 2, "Denied")).Status == 404, "active engineer can read and cannot rename");
        var directory = await store.DiscloseDirectoryAsync(member, Guid.Empty, 51, () => true, default);
        check(directory.Entries.Single().DisplayName == accepted!.DisplayName, "directory and settings agree");
        await store.TransactAsync(t => t.ChangeMembership(team, admin, member, 2, MembershipChange.Disable));
        var started = false;
        var handoff = await store.DeliverWorkspaceResponseAsync(member, new WorkspaceProjection.Directory(Guid.Empty, 51, directory),
            new byte[] { 1 }, () => true, _ => { started = true; return Task.CompletedTask; }, default);
        check(handoff != SchedulingStatus.Applied && !started, "disabled member cannot receive previously gathered names");
        var duringMutation=false;
        var rename=await Rename(team,admin,Guid.NewGuid(),2,"Current lease",()=>{
            duringMutation=Volatile.Read(ref held)>0;
            return duringMutation;
        });
        check(rename.Status==201 && duringMutation && Volatile.Read(ref held)==0,"effect-time naming authority holds across the store operation");
        var disclosed=false;
        var status=await store.DeliverWorkspaceResponseAsync(admin,new WorkspaceProjection.NameChange(rename.Receipt!,pin),
            new byte[]{42},()=>true,_=>{disclosed=Volatile.Read(ref held)>0;return Task.CompletedTask;},default);
        check(status==SchedulingStatus.Applied && disclosed && held==0,"separate receipt transfer holds naming authority across actual handoff");
        unavailable=true;
        check((await Rename(team,admin,Guid.NewGuid(),3,"Unadmitted")).Status==503,"a contended policy lease refuses admission");
        var leaked=false;
        status=await store.DeliverWorkspaceResponseAsync(admin,new WorkspaceProjection.NameChange(rename.Receipt!,pin),
            new byte[]{42},()=>true,_=>{leaked=true;return Task.CompletedTask;},default);
        check(status==SchedulingStatus.Deferred && !leaked,"a contended authority suppresses delivery before any bytes");
        unavailable=false;
        accepted=await Read(admin,team);
        var fresh = new PostgreSqlOrchestrationPersistence(connection, policy);
        check(await fresh.DiscloseSettingsAsync(admin, team, () => true, default) == accepted, "fresh store retains accepted name and policy");
    }
    private sealed class CallbackLease(Action release) : IDisposable
    {
        public void Dispose() => release();
    }
}
