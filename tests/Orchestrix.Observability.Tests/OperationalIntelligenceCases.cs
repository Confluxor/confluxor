using System.Collections.Immutable;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

internal static class OperationalIntelligenceCases
{
    private static readonly DateTimeOffset Now = new(2026,12,5,12,0,0,TimeSpan.Zero);

    internal static void Funding()
    {
        var workspace=Guid.NewGuid();
        var member=Guid.NewGuid();
        var task=Guid.NewGuid();
        var run=Guid.NewGuid();
        var author=Guid.NewGuid();
        var review=Guid.NewGuid();
        var usd=new ResourceKey(ResourceKind.MonetarySpend,"USD");
        var accounts=new[]
        {
            new CapacityDefinition(Guid.NewGuid(),CapacityScope.Global,null,usd,30),
            new CapacityDefinition(Guid.NewGuid(),CapacityScope.Provider,"fixture",usd,20),
            CapacityDefinition.WorkspaceFunding(Guid.NewGuid(),workspace,usd,10),
            new CapacityDefinition(Guid.NewGuid(),CapacityScope.Project,"member",new(ResourceKind.MemberAllowanceUsd),5)
        };
        var evidence=new[]
        {
            new RecordedSettlement(new(Guid.NewGuid(),review,true,[new(usd,.25m)],"execution"),Now),
            // Reconciliation can add an output observation without repeating previously settled money.
            new RecordedSettlement(new(Guid.NewGuid(),review,true,[new(new(ResourceKind.OutputTokens),19)],"execution"),Now.AddSeconds(1)),
            new RecordedSettlement(new(Guid.NewGuid(),run,true,[],"t04-candidate:"+new string('A',64)),Now)
        };
        var jobs=new[]{Job(run,"Build",ExecutionFunding.Local),Job(author,"author",ExecutionFunding.Subscription),
            Job(review,"review",ExecutionFunding.MeteredMonetary)};
        var question=jobs.Select(j=>Bound(j)).ToImmutableArray();
        var snapshot=new SchedulingSnapshot(accounts.Select(a=>new CapacityAccount(a,.25m,0)).ToImmutableArray(),
            jobs.ToImmutableArray(),accounts.Select(a=>new ResourceReservation(review,1,a.Id,1,0,.25m)).ToImmutableArray(),evidence.ToImmutableArray())
            {Clarifications=question};
        var reviewEvidence=new OperationalReviewEvidence(workspace,task,run,jobs[2].DispatchId!.Value,new string('B',64),"accept",1,2,0);
        var result=Read(snapshot);
        Assert(result.Finance is {KnownSettledUsd:.25m, ReservedUsd:1, HeldUsd:0, ReleasedUsd:.75m,UnknownCharges:0,Discrepancies:0});
        Assert(result.Effects.Single(e=>e.Job==review) is {OutputTokens:19,InputTokens:null,ActualUsd:.25m});
        Assert(result.Effects.Single(e=>e.Job==author) is {ActualUsd:null,Funding:"Subscription"});
        Assert(result.Effects.All(e=>!e.Role.EndsWith("-revision",StringComparison.Ordinal)));
        Assert(result.Quality.WarningFindings==2 && result.Quality.Metrics.Single(m=>m.Metric=="review-acceptance").Value==1);
        Assert(result.Finance.Efficiency.Single(m=>m.Metric=="usd-per-approved-draft").Value is null);
        var report=OperationalIntelligence.Project(snapshot,workspace,Now.AddDays(-1),Now.AddDays(1));
        Assert(report.Finance.Limits.Single().Available==9.75m && report.Quality.Suppressed && report.Effects.IsEmpty);
        Assert(OperationalIntelligence.Project(snapshot,Guid.NewGuid(),Now.AddDays(-1),Now.AddDays(1)).Finance.KnownSettledUsd==0);
        Assert(OperationalIntelligence.Project(snapshot,workspace,Now.AddDays(-1),Now.AddDays(1),task,Guid.NewGuid()).Effects.IsEmpty);
        Assert(Read(snapshot with {Clarifications=question.Select(q=>q with{Inputs=q.Inputs with {MembershipRevision=null}}).ToImmutableArray()}).Effects.IsEmpty);
        var unresolved=Read(snapshot with {Settlements=[],Jobs=jobs.Select(j=>j.Work.Id!=review?j:j with{State=ScheduledState.ReconciliationRequired}).ToImmutableArray(),
            Reservations=snapshot.Reservations.Select(r=>r with{Held=1,Actual=null}).ToImmutableArray()});
        Assert(unresolved.Finance is {KnownSettledUsd:0,UnknownCharges:1,UnknownExposureUsd:1,ReconciliationBacklog:1});
        Assert(unresolved.Finance.Efficiency.All(m=>m.Value is null));
        var foreign=Read(snapshot with {Settlements=[new(new(Guid.NewGuid(),review,true,[new(new(ResourceKind.MonetarySpend,"EUR"),95)],"execution"),Now)]});
        Assert(foreign.Finance.KnownSettledUsd==0 && foreign.Finance.UnknownCharges==1);
        Assert(!JsonSerializer.Serialize(result).Contains("private-fixture",StringComparison.Ordinal));

        ScheduledJob Job(Guid id,string role,ExecutionFunding funding) =>
            new(new(id,"fixture",task.ToString("D"),workspace.ToString("D"),
                id==run?"v02:private-fixture":$"v02-stage:{run:N}:{Guid.NewGuid():N}:{role}:{new string('C',64)}","revision",funding,[new(usd,1)],Now,0),
                ScheduledState.Completed,Now,null,1,3,DispatchId:Guid.NewGuid(),TerminalConfirmed:true,Governed:true);
        ClarificationEvent Bound(ScheduledJob job)
        {
            var mode=job.Work.Id==run?WorkflowMode.Build:WorkflowMode.Analyze;
            var inputs=new ScheduledStepInputs(new(1,"revision","step",mode,[],[]),
                new(new(workspace.ToString("D"),task.ToString("D"),"revision"),member,member,[]),"private-fixture",[])
                {EngineeringPolicyDigest="private-fixture",MembershipRevision=1};
            return new(Guid.NewGuid(),job.Work.Id,1,ClarificationEventKind.Registered,Now,member,inputs,[]);
        }
        OperationalIntelligenceReport Read(SchedulingSnapshot state)=>OperationalIntelligence.Project(state,workspace,
            Now.AddDays(-1),Now.AddDays(1),task,member,null,[reviewEvidence]);
    }

    internal static void IncidentLifecycle()
    {
        var rule=new OperationalRule(Guid.NewGuid(),1,OperationalMetric.QueueAgeSeconds,true,60,2,5,true,1,10);
        var opened=Eval(rule,7,2,0,null);
        Assert(opened is {Transition:"Opened",Next.State:"Open",Next.Revision:1});
        var repeated=Eval(rule,8,2,1,opened.Next);
        Assert(repeated.Transition is null && repeated.Next.Revision==1);
        var escalated=Eval(rule,8,2,10,repeated.Next);
        Assert(escalated is {Transition:"Escalated",Next.Severity:2});
        var ack=OperationalIncidentEvaluation.Acknowledge(escalated.Next,2,Now.AddSeconds(11));
        Assert(ack is {Transition:"Acknowledged",Next.State:"Acknowledged"});
        Assert(OperationalIncidentEvaluation.Acknowledge(ack!.Next,2,Now.AddSeconds(12)) is null);
        var stale=OperationalIncidentEvaluation.Evaluate(rule,new(0,2,Now.AddMinutes(-3)),Now.AddSeconds(12),ack.Next);
        Assert(stale is {Transition:null,Next.State:"Acknowledged",Next.DriftState:"InsufficientEvidence"});
        var restored=JsonSerializer.Deserialize<OperationalIncident>(JsonSerializer.Serialize(stale.Next));
        var recovery=Eval(rule,2,3,14,restored);
        Assert(recovery is {Transition:"Recovered",Next.State:"Recovered"});
        Assert(Eval(rule,8,4,12,recovery.Next).Next==recovery.Next);
        Assert(Eval(rule,8,4,15,recovery.Next) is {Transition:"Opened",Next.Revision:5});
        var severity=Eval(rule with {Version=2,Severity=3},8,2,2,opened.Next);
        Assert(severity is {Transition:"SeverityChanged",Next.Severity:3});
        Assert(Eval(rule,8,1,3,severity.Next).Next==severity.Next);

        static IncidentDecision Eval(OperationalRule rule,decimal value,int n,int second,OperationalIncident? before) =>
            OperationalIncidentEvaluation.Evaluate(rule,new(value,n,Now.AddSeconds(second)),Now.AddSeconds(second),before);
    }

    internal static void Drift()
    {
        foreach(var metric in new[]{OperationalMetric.VerificationPassRate,OperationalMetric.MeanCostUsd,
                    OperationalMetric.MeanLatencyMs,OperationalMetric.RoutingShare})
        {
            var baseline=new OperationalBaseline(1,metric+"/1",Guid.NewGuid(),new string('A',64),"p","m",
                new string('B',64),Now.AddDays(-2),Now.AddDays(-1),Now.AddDays(1),20,.5m,.02m,.1m,256,"Local",new string('F',64));
            var rule=new OperationalRule(Guid.NewGuid(),1,metric,true,3600,10,0,true,2,60,baseline);
            Assert(Status(.55m,20)=="PossibleDrift" && Status(.60m,20)=="ConfirmedDrift" && Status(.5m,20)=="NormalVariation");
            Assert(Status(.7m,1)=="InsufficientEvidence" && Status(null,20)=="InsufficientEvidence");
            Assert(Status(.7m,20,"ChangedModelIdentity")=="ChangedModelIdentity" && Status(.7m,20,"IncomparableCohort")=="IncomparableCohort");
            Assert(OperationalIncidentEvaluation.Evaluate(rule,new(1,20,Now.AddDays(2)),Now.AddDays(2),null).Next.DriftState=="StaleBaseline");
            Assert(!(rule with {Version=2}).Valid(Now));
            string Status(decimal? value,int count,string cohort="Comparable")=>OperationalIncidentEvaluation.Evaluate(rule,new(value,count,Now,cohort),Now,null).Next.DriftState;
        }
    }

    private static void Assert(bool valid)
    {
        if(!valid) throw new InvalidOperationException("Operational intelligence contract failed.");
    }
}
