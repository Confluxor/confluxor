using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

internal sealed class PresentationChecks : IAtomicSchedulingStorage, IEngineeringPresentationReader, IWorkspaceResponseDelivery
{
    private readonly Guid workspace=Guid.NewGuid(), task=Guid.NewGuid(), actor=Guid.NewGuid(), run=Guid.NewGuid();
    private readonly DateTimeOffset now=DateTimeOffset.UtcNow;
    private readonly string reference="t04-candidate:"+new string('A',64);
    private readonly StepInputAuthority assignment;
    private readonly ScheduledJob job;
    private readonly ClarificationEvent checkpoint;
    private readonly WorkspaceMembership membership;
    private Action? beforeWrite;
    private long version=4;
    private bool assigned=true;
    private readonly List<byte[]> bodies=[];

    private PresentationChecks()
    {
        assignment=new(new(workspace.ToString("D"),task.ToString("D"),"rev"),actor,actor,[]);
        var work=new ScheduledWork(run,"local",task.ToString(),null,"fixture:root","rev",ExecutionFunding.Local,[],now);
        job=new(work,ScheduledState.Completed,now,null,1,10,DispatchId:Guid.NewGuid(),TerminalConfirmed:true,Governed:true);
        var definition=new StepInputDefinition(1,"v1","build",WorkflowMode.Build,[WorkflowBoundary.PreparePublication],
            [new("input","Approved?",TimeSpan.FromMinutes(1),[new(ContextOrigin.OwnerDecision,"owner")],["yes"])]);
        var inputs=new ScheduledStepInputs(definition,assignment,"checkpoint",
            [new(assignment.Scope,"input","yes",new(ContextOrigin.OwnerDecision,"owner",now,"revision"))])
            {EngineeringPolicyDigest=new string('b',64),MembershipRevision=7};
        checkpoint=new(Guid.NewGuid(),run,3,ClarificationEventKind.Dispatched,now,actor,inputs,[]);
        membership=new(workspace,actor,7,WorkspaceRole.Engineer,MembershipStatus.Active);
    }

    internal static async Task RunAsync()
    {
        var fixture=new PresentationChecks();
        fixture.CheckBindings();
        await fixture.CheckRouteAsync();
    }

    private EngineeringPresentationBinding? Bind(EngineeringPresentationKind kind, StepInputAuthority? current=null,
        ScheduledJob? observed=null, ClarificationEvent? selected=null, WorkspaceMembership? member=null,
        string? accepted=null, DateTimeOffset? at=null) => EngineeringPresentationBinding.Authorize(workspace,task,actor,run,kind,
            version,current??assignment,observed??job,selected??checkpoint,member??membership,accepted??reference,at??now);

    private void CheckBindings()
    {
        foreach (var kind in Enum.GetValues<EngineeringPresentationKind>())
        {
            var binding=Bind(kind);
            Check(binding is { } && binding.ObservationVersion==(kind==EngineeringPresentationKind.Graph ? version : job.Version),
                $"{kind} binds the exact governed run and observed version");
            Check(Bind(kind,assignment with {Scope=assignment.Scope with {Task=Guid.NewGuid().ToString("D")}})==null &&
                Bind(kind,selected:checkpoint with {JobId=Guid.NewGuid()})==null &&
                Bind(kind,assignment with {Requester=Guid.NewGuid()})==null,$"{kind} denies foreign task, checkpoint and actor");
            if (kind==EngineeringPresentationKind.Graph) continue;
            Check(Bind(kind,member:membership with {Status=MembershipStatus.Disabled})==null &&
                Bind(kind,member:membership with {Revision=8})==null,$"{kind} denies withdrawn or subsequently rejoined membership");
            Check(Bind(kind,accepted:"unrelated:evidence")==null && Bind(kind,observed:job with {State=ScheduledState.Leased})==null,
                $"{kind} requires a terminal Build and a canonical accepted candidate");
        }
        var first=checkpoint.Inputs.Evidence.Single();
        var future=first with {Value="no",Provenance=first.Provenance with {ObservedAt=now.AddSeconds(8)}};
        var changing=checkpoint with {Inputs=checkpoint.Inputs with {Evidence=[first,future]}};
        var window=new WorkspaceProjection.EngineeringRead(Bind(EngineeringPresentationKind.PublicationManifest,selected:changing)!);
        Check(window.WithinValidity(now,TimeSpan.FromSeconds(7)) && !window.WithinValidity(now,TimeSpan.FromSeconds(8)) &&
            Bind(EngineeringPresentationKind.PublicationManifest,selected:changing,at:now.AddSeconds(9))==null,
            "a future contradictory observation caps the final grant before the later body chunk");
        var sourceWindow=EngineeringPresentationBinding.Authorize(workspace,task,actor,run,EngineeringPresentationKind.Graph,
            version,assignment,job,checkpoint,membership,null,now,now.AddSeconds(2));
        var graphWindow=new WorkspaceProjection.EngineeringRead(sourceWindow!);
        Check(graphWindow.WithinValidity(now,TimeSpan.FromSeconds(1)) && !graphWindow.WithinValidity(now,TimeSpan.FromSeconds(2)),
            "the database source freshness deadline limits graph handoff independently of scheduler writes");
        Check(Bind(EngineeringPresentationKind.PublicationManifest,at:now.AddMinutes(2))==null &&
            Bind(EngineeringPresentationKind.PublicationManifest,selected:checkpoint with {Kind=ClarificationEventKind.Answered})==null,
            "publication manifest re-evaluates prerequisite expiry and the original dispatched checkpoint");
    }

    private async Task CheckRouteAsync()
    {
        var principal=new Principal(actor);
        var identity=new ManagementIdentity(new ScopedApiIdentity(principal,
            new(TimeSpan.FromMinutes(5),CryptoRequirement.Classical,CryptoRequirement.Classical),TimeProvider.System),[principal],"fixture-api");
        var service=new EngineeringWorkflowService(this,null!,null!,null!,null!,TimeProvider.System);
        var builder=WebApplication.CreateEmptyBuilder(new(){Args=[]});
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Services.AddRouting();
        await using var app=builder.Build();
        EngineeringWorkflowApi.Map(app,service,identity,_=>CryptoEvidence.VerifiedClassical);
        await app.StartAsync();
        using var client=new HttpClient {BaseAddress=new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer","synthetic");
        var path=$"/api/v1/workspaces/{workspace:D}/backlog/{task:D}/runs/{run:D}/graph";
        using var success=await client.GetAsync(path);
        var bytes=await success.Content.ReadAsByteArrayAsync();
        using var result=JsonDocument.Parse(bytes);
        Check(success.IsSuccessStatusCode && result.RootElement.GetProperty("run").GetGuid()==run && bodies.Single().SequenceEqual(bytes),
            "real HTTP graph body matches the exact bytes admitted for the assigned run");
        beforeWrite=()=>version++;
        using var conflict=await client.GetAsync(path);
        Check(conflict.StatusCode==HttpStatusCode.Conflict && (await conflict.Content.ReadAsByteArrayAsync()).Length==0,
            "graph changes between staging and final admission suppress the obsolete snapshot");
        beforeWrite=()=>assigned=false;
        using var revoked=await client.GetAsync(path);
        Check(revoked.StatusCode==HttpStatusCode.NotFound && (await revoked.Content.ReadAsByteArrayAsync()).Length==0 && bodies.Count==1,
            "assignment withdrawal before actual write prevents graph disclosure");
        await app.StopAsync();
    }

    public Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid w,Guid t,Guid who,Guid r,EngineeringPresentationKind kind,CancellationToken token)
    {
        if (!assigned || (w,t,who,r)!=(workspace,task,actor,run) || kind!=EngineeringPresentationKind.Graph)
            return Task.FromResult<EngineeringPresentationRows?>(null);
        var item=checkpoint with {Inputs=checkpoint.Inputs with {Definition=checkpoint.Inputs.Definition! with {Mode=WorkflowMode.Analyze}}};
        var snapshot=SchedulingSnapshot.Empty with {Jobs=[job],Clarifications=[item]};
        return Task.FromResult<EngineeringPresentationRows?>(new(Bind(kind,selected:item)!,assignment,snapshot));
    }

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid who,WorkspaceProjection target,ReadOnlyMemory<byte> bytes,
        Func<bool> current,Func<CancellationToken,Task> send,CancellationToken token)
    {
        if (target is not WorkspaceProjection.EngineeringRead scope) throw new Exception("Missing exact presentation scope.");
        beforeWrite?.Invoke();
        var observed=await ReadPresentationRowsAsync(workspace,task,who,run,scope.Binding.Kind,token);
        if (!current() || observed==null) return SchedulingStatus.Denied;
        if (observed.Binding!=scope.Binding) return SchedulingStatus.Conflict;
        await send(token);
        bodies.Add(bytes.ToArray());
        return SchedulingStatus.Applied;
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token=default)=>throw new Exception("Unscoped snapshot");
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> action,CancellationToken token=default)=>throw new Exception("Unscoped transition");
    private static void Check(bool value,string name)
    {
        if (!value) throw new Exception(name);
        Console.WriteLine("PASS "+name);
    }
}
