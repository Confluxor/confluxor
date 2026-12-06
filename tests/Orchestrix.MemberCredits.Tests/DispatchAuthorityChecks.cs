using System.Collections.Immutable;
using Orchestrix.Core.Scheduling;

internal static class DispatchAuthorityChecks
{
    public static async Task RunAsync()
    {
        var fixture = await Fixture.CreateAsync();
        var task = Guid.NewGuid();
        var work = await fixture.Enqueue(20, task: task.ToString("D"));
        var acquired = await fixture.Acquire(work.Id);
        var dispatched = (await fixture.Dispatch(acquired.Job!)).Job!;
        var snapshot = await fixture.Store.ReadAsync();
        var lease = dispatched.Lease!;
        var dispatch = dispatched.DispatchId!.Value;
        var current = snapshot.Clarifications.Single(c => c.JobId == work.Id && c.Kind == ClarificationEventKind.Dispatched);
        var registration = snapshot.Clarifications.Single(c => c.JobId == work.Id && c.Kind == ClarificationEventKind.Registered);
        var enrollment = snapshot.MemberCreditEvents.Single(c => c.Command.Change == MemberCreditChange.EnrolPilot);
        var account = snapshot.Accounts.Single(a => a.Definition.Id == enrollment.Command.Operation).Definition;
        var hold = snapshot.Reservations.Single(r => r.AccountId == account.Id);
        var member = snapshot.MembershipEvents.Last(e => e.Membership.Principal == fixture.Member).Membership;
        var facts = new DispatchAuthorityEvidence(dispatched, registration, current, null, null, [member], null, true,
            enrollment, account, hold);
        var store = new EvidenceStore(facts);
        var scoped = new DurableScheduling(store);
        var clock = new Clock(fixture.Time);
        var count = 0;

        async Task Check(bool expected, DispatchAuthorityEvidence? observed, LeaseIdentity? fence = null, Guid? invocation = null)
        {
            store.Facts = observed;
            if (await scoped.MayInvokeTeamDispatchAsync(fence ?? lease, invocation ?? dispatch, clock) != expected)
                throw new InvalidOperationException($"Unexpected scoped dispatch decision in case {count + 1}.");
            count++;
        }
        if (!await fixture.Scheduler.MayInvokeTeamDispatchAsync(lease, dispatch, clock))
            throw new InvalidOperationException("Reference ledger denied the admitted dispatch.");
        await Check(true, facts);
        await Check(false, null);
        await Check(false, facts with { Latest = current with { JobId = Guid.NewGuid() } });
        await Check(false, facts with { Registered = registration with { Kind = ClarificationEventKind.Answered } });
        await Check(false, facts, lease with { Token = Guid.NewGuid() });
        await Check(false, facts, lease with { Epoch = lease.Epoch + 1 });
        await Check(false, facts, invocation: Guid.NewGuid());
        await Check(false, facts with { Job = dispatched with { State = ScheduledState.ReconciliationRequired } });
        await Check(false, facts with { Job = dispatched with { LeaseExpiresAt = clock.GetUtcNow() } });
        await Check(false, facts with { Members = [member with { Workspace = Guid.NewGuid() }] });
        await Check(false, facts with { Members = [member with { Revision = member.Revision + 1 }] });
        await Check(false, facts with { AllowanceHold = null });
        await Check(false, facts with { AllowanceHold = hold with { Held = 0 } });
        await Check(false, facts with { Allowance = account with { ScopeId = Guid.NewGuid().ToString() } });
        await Check(false, facts with { Registered = registration with { Inputs = registration.Inputs with
            { UsageQuote = registration.Inputs.UsageQuote! with { ExpiresAt = clock.GetUtcNow() } } } });
        await Check(false, facts with { Job = dispatched with { Work = work with
            { WorkReference = $"v02-stage:{Guid.NewGuid():N}:{registration.Id:N}:review:{new string('a', 64)}" } } });

        // Imported task authority depends on the exact source, mapped owner, assignees and inventory freshness.
        var key = new WorkSourceKey(fixture.Workspace, Guid.NewGuid(), "fixture");
        var issue = new SourceIssue("issue", "key", "https://example.invalid", fixture.Time, fixture.Time, "issue-v1",
            "Fixture task", null, "open", ["owner"]);
        var source = new WorkSourceState(new(key, "fixture", TimeSpan.FromMinutes(5), [fixture.Member]),
            new(FreshUntil: fixture.Time.AddMinutes(5), Availability: IssueAvailability.Visible),
            [new(task, key, issue, 1, 1)], [new("owner", fixture.Member)], [], 2);
        var authority = current.Inputs.Authority with
        {
            Scope = current.Inputs.Authority.Scope with { Revision = "1:2" }, Owner = fixture.Member
        };
        var imported = facts with
        {
            Job = dispatched with { Work = work with { WorkVersion = "1:2" } },
            Latest = current with { Inputs = current.Inputs with { Authority = authority } },
            Registered = registration with { Inputs = registration.Inputs with { Authority = authority } }, TaskSource = source
        };
        await Check(true, imported);
        await Check(false, imported with { TaskSource = source with { Enabled = false } });
        await Check(false, imported with { TaskSource = source with { Mappings = [] } });
        await Check(false, imported with { TaskSource = source with { Checkpoint = source.Checkpoint with { FreshUntil = fixture.Time } } });
        await Check(false, imported with { TaskSource = source with { Registration = source.Registration with
            { Key = key with { Workspace = Guid.NewGuid() } } } });

        await fixture.Store.TransactAsync(tx => tx.ChangeMembership(fixture.Workspace, fixture.Admin, fixture.Member,
            member.Revision, MembershipChange.Disable));
        var disabled = (await fixture.Store.ReadAsync()).MembershipEvents.Last().Membership;
        await Check(false, facts with { Members = [disabled] });
        if (await fixture.Scheduler.MayInvokeTeamDispatchAsync(lease, dispatch, clock))
            throw new InvalidOperationException("Reference ledger authorized the revoked dispatch.");
        if (count != store.Calls) throw new InvalidOperationException("Each fence must issue a new authority read.");
        Console.WriteLine($"Scoped dispatch authority: {count} cases passed; current full-ledger decisions agreed before and after revocation.");
    }

    public static async Task CheckEligibleAsync()
    {
        var fixture = await Fixture.CreateAsync();
        var jobs = new[] { await fixture.Enqueue(1), await fixture.Enqueue(1, requester: fixture.Other) };
        var snapshot = await fixture.Store.ReadAsync();
        var candidates = new List<JobAuthorityEvidence>();
        foreach (var work in jobs)
        {
            var job = snapshot.Jobs.Single(j => j.Work.Id == work.Id);
            var latest = snapshot.Clarifications.Single(c => c.JobId == work.Id);
            var member = snapshot.MembershipEvents.Last(m => m.Membership.Principal == latest.Inputs.Authority.Requester);
            candidates.Add(new(job, latest, null, null, true, [member.Membership], null));
        }

        async Task Compare()
        {
            var expected = await fixture.Scheduler.EligibleAsync(2);
            var actual = candidates.Where(c => SchedulingTransaction.IsDueAndAuthorized(c, fixture.Time))
                .Select(c => c.Job).OrderByDescending(j => j.Work.Priority).ThenBy(j => j.EnqueuedAt).ThenBy(j => j.Work.Id);
            if (!actual.Select(j => j.Work.Id).SequenceEqual(expected.Select(j => j.Work.Id)))
                throw new InvalidOperationException("Scoped queue membership differs from the reference domain.");
        }
        await Compare();
        var first = candidates[0];
        await fixture.Store.TransactAsync(tx => tx.ChangeMembership(fixture.Workspace, fixture.Admin, fixture.Member,
            first.Members[0].Revision, MembershipChange.Disable));
        var disabled = (await fixture.Store.ReadAsync()).MembershipEvents.Last().Membership;
        candidates[0] = first with { Members = [disabled] };
        await Compare();

        var legacy = first with { Job = first.Job with { Governed = false }, Latest = null, Members = [], WorkspaceExists = false };
        if (!SchedulingTransaction.IsDueAndAuthorized(legacy, fixture.Time) ||
            SchedulingTransaction.IsDueAndAuthorized(legacy with { Job = legacy.Job with { EligibleAt = fixture.Time.AddSeconds(1) } }, fixture.Time) ||
            SchedulingTransaction.IsDueAndAuthorized(first with { Latest = null }, fixture.Time))
            throw new InvalidOperationException("Queue due-time, legacy or missing-checkpoint contract changed.");
        Console.WriteLine("PASS scoped discovery compared with the reference ledger before and after member revocation.");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class EvidenceStore(DispatchAuthorityEvidence facts) : IAtomicSchedulingStorage, IDispatchAuthorityReader
    {
        public DispatchAuthorityEvidence? Facts { get; set; } = facts;
        public int Calls { get; private set; }
        public Task<DispatchAuthorityEvidence?> ReadDispatchAuthorityAsync(LeaseIdentity lease, Guid dispatch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(Facts);
        }
        public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The scoped fence read the full ledger.");
        public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The scoped fence opened a write transaction.");
    }
}
