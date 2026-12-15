namespace Confluxor.Core.Scheduling;

public sealed record SubscriptionInputCeiling(string Provider, SubscriptionInputLimits Limits);
public sealed record SubscriptionInputLimitState(long Revision, SubscriptionInputCeiling[] Ceilings);
public sealed record SubscriptionInputLimitChange(Guid Operation, long ExpectedRevision, string Provider, SubscriptionInputLimits Limits);

public interface ISubscriptionInputLimitConfiguration
{
    Task<SubscriptionInputLimitState> ReadSubscriptionInputLimitsAsync(Guid deployment, CancellationToken token, long? throughRevision = null);
    Task<SubscriptionInputLimits> ResolveSubscriptionInputLimitsAsync(Guid deployment, Guid workspace, string provider,
        SubscriptionInputLimits baseline, CancellationToken token);
    Task<int> ChangeSubscriptionInputLimitsAsync(Guid deployment, Guid actor, string grantRevision,
        SubscriptionInputLimitChange change, Func<bool> current, CancellationToken token);
}
