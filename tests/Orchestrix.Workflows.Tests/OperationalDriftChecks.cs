using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

internal static class OperationalDriftChecks
{
    internal static void Run()
    {
        var now=DateTimeOffset.UtcNow;
        var workspace=Guid.NewGuid();
        var task=Guid.NewGuid();
        var input=new string('A',64);
        var runtime=new string('B',64);
        var snapshot=SchedulingSnapshot.Empty;
        var effects=new List<OperationalEffect>();
        for(var i=0;i<10;i++)
        {
            var run=Guid.NewGuid();
            var job=Guid.NewGuid();
            var provider=i<7?"fixture-a":"fixture-b";
            var context=new ExecutionContextReceipt(1,"revision","policy","model",provider,"author",new(2048,2048,256,32),[],"digest")
                {ComparableAuthorInputSha256=input,QualifiedRuntimeVersion=runtime,ModelRevision="v1"};
            var mark=new ClarificationEvent(Guid.NewGuid(),job,1,ClarificationEventKind.Dispatched,now,null,
                new(null,new(new(workspace.ToString(),task.ToString(),"revision"),Guid.NewGuid(),null,[]),"step",[])
                    {ContextReceipt=context,MembershipRevision=1},[]);
            snapshot=snapshot with {Clarifications=snapshot.Clarifications.Add(mark),
                Settlements=snapshot.Settlements.Add(new(new(Guid.NewGuid(),run,true,[],i<4?"t04-candidate:fixture":"v02-verification-failed:fixture"),now))};
            var author=new OperationalEffect(task,run,job,Guid.NewGuid(),Guid.NewGuid(),"author",provider,"model","v1",
                "MeteredMonetary","Completed","None",1,1,0,.25m,.75m,false,null,128,64,null,null,null,50,1,"Succeeded",
                "PureInference",null,true,now){QualifiedRuntimeVersion=runtime};
            effects.Add(author);
            effects.Add(author with {Job=run,Role="Build",Provider="engine",Model=null,ModelRevision=null,ActualUsd=null});
        }
        var report=OperationalIntelligence.Project(SchedulingSnapshot.Empty,workspace,now.AddHours(-1),now,task) with {Effects=[..effects]};
        foreach(var (metric,expected,breach,above) in new[]{
            (OperationalMetric.VerificationPassRate,4m/7,.8m,false),(OperationalMetric.MeanCostUsd,.25m,.1m,true),
            (OperationalMetric.MeanLatencyMs,50m,10m,true),(OperationalMetric.RoutingShare,.7m,.5m,true)})
        {
            var baseline=new OperationalBaseline(1,metric+"/1",task,input,"fixture-a","model","v1",now.AddDays(-2),now.AddDays(-1),
                now.AddDays(1),20,breach,.01m,.1m,256,"MeteredMonetary",runtime);
            var rule=new OperationalRule(Guid.NewGuid(),1,metric,true,86400,5,0,above,2,60,baseline);
            var sample=OperationalMeasurements.Compare(snapshot,report,baseline,metric,now);
            Assert(sample.Value==expected && sample.Samples==(metric==OperationalMetric.RoutingShare?10:7));
            Assert(OperationalIncidentEvaluation.Evaluate(rule,sample,now,null).Next.DriftState=="ConfirmedDrift");
            Assert(OperationalMeasurements.Compare(snapshot,report,baseline with {InputDigest=new string('C',64)},metric,now).CohortState=="IncomparableCohort");
            Assert(OperationalMeasurements.Compare(snapshot,report,baseline with {ModelRevision="v2"},metric,now).CohortState=="ChangedModelIdentity");
        }
        var partial=report with {Effects=report.Effects.SetItem(0,report.Effects[0] with {DurationMs=null})};
        var limit=new OperationalBaseline(1,"MeanLatencyMs/1",task,input,"fixture-a","model","v1",now.AddDays(-2),now.AddDays(-1),now.AddDays(1),
            20,10,1,5,256,"MeteredMonetary",runtime);
        Assert(OperationalMeasurements.Compare(snapshot,partial,limit,OperationalMetric.MeanLatencyMs,now) is {Value:null,Samples:6});
        static void Assert(bool pass) { if(!pass) throw new InvalidOperationException("Matched operational drift cohort failed."); }
    }
}
