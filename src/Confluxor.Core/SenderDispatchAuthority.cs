namespace Confluxor.Core.Scheduling;

/// <summary>Orders a dedicated sender's transport start against current scheduler authority.</summary>
public interface ISenderDispatchAuthority
{
    // Invoke begin at most once under the scheduler lock. Return its pending operation
    // after releasing the lock or return null without starting transport.
    Task<Task<T>?> BeginAsync<T>(ProviderDispatchBinding binding, string task,
        SubscriptionInputDispatchCheck check, DateTimeOffset deadline,
        Func<CancellationToken, Task<T>> begin, CancellationToken token);
}
