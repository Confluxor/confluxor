using System.Collections.Immutable;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Core.Scheduling;

public abstract record ClarificationChange
{
    private ClarificationChange() { }
    public sealed record Answer(IReadOnlyDictionary<string,string> Values) : ClarificationChange;
    public sealed record Assignment(Guid Owner, ImmutableArray<Guid> Delegates) : ClarificationChange;
    public sealed record Supersession(string ReplacementRevision) : ClarificationChange;
}

public sealed record ClarificationDecision(Guid Request,Guid Job,Guid Actor,long Version,StepInputScope Scope,
    string CommandDigest,bool RequireMembership,ClarificationChange Change)
{
    public bool Current(Func<bool> currentIdentity,Func<Guid,bool> linked) => currentIdentity() &&
        (Change is not ClarificationChange.Assignment assignment || !assignment.Delegates.IsDefault &&
        linked(assignment.Owner) && assignment.Delegates.All(linked));

    public SchedulingResult Apply(SchedulingTransaction tx,Func<bool> currentIdentity,Func<Guid,bool> linked)
    {
        bool Member(Guid id) => !RequireMembership || Guid.TryParse(Scope.Workspace,out var workspace) && tx.IsActiveMember(workspace,id);
        if (!Current(currentIdentity,linked) || !Member(Actor)) return new(SchedulingStatus.Denied,SchedulingReason.PolicyDenied);
        return Change switch
        {
            ClarificationChange.Answer a => tx.AnswerQuestion(Job,Version,Scope,Actor,a.Values),
            ClarificationChange.Assignment a when Member(a.Owner) && a.Delegates.All(Member) =>
                tx.AssignQuestion(Job,Version,Scope,Actor,a.Owner,a.Delegates),
            ClarificationChange.Supersession s => tx.Supersede(Job,Version,Scope,Actor,s.ReplacementRevision),
            _ => new(SchedulingStatus.Denied,SchedulingReason.PolicyDenied)
        };
    }

    public OperationalEvent Intent()
    {
        var initial=Evidence(new(SchedulingStatus.Denied),default);
        return initial with {State=(int)SecurityDecision.AuthorityAllowed,Reason=null,
            Governance=initial.Governance! with {Outcome=GovernanceOutcome.Unconfirmed,Before=null,After=null}};
    }

    public OperationalEvent Evidence(SchedulingResult result,DateTimeOffset observed)
    {
        var allowed=result.Status is SchedulingStatus.Applied or SchedulingStatus.Deferred;
        var outcome=allowed ? GovernanceOutcome.Allowed : result.Status==SchedulingStatus.Conflict ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied;
        var policy=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"clarification-authority/v1/{Change.GetType().Name}/{RequireMembership}")));
        var workspace=allowed && Guid.TryParse(Scope.Workspace,out var w) ? w : (Guid?)null;
        var task=allowed && Guid.TryParse(Scope.Task,out var t) ? t : (Guid?)null;
        // The security event carries the version through typed attribution and the exact command seal.
        return new OperationalEvent(0,1,"security-decision",workspace,task,null,allowed ? Job : null,null,null,null,
            null,(int)(allowed ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorityDenied),
            (int)result.Reason,observed,default,null,null)
            {Governance=new(GovernanceRule.ClarificationAuthority,outcome,Request,Actor,
                ArtifactDigest:CommandDigest,PolicyDigest:policy,
                Before:allowed && Version is >0 and <=int.MaxValue ? (int)Version : null,After:(int)result.Status)};
    }
}

public interface IClarificationDecisionStore
{
    Task<SchedulingResult> DecideClarificationAsync(ClarificationDecision decision,Func<bool> currentIdentity,
        Func<Guid,bool> verifiedUser,CancellationToken token);
}
