namespace Orchestrix.Core.Scheduling;

/// <summary>Runs management membership and allowance mutations under the trusted scheduler writer.
/// The same request authority must hold while selecting the change and after staging its durable effects.
/// A false final check aborts every staged change and its success evidence before the commit begins.</summary>
public interface IWorkspaceMutationCommit
{
    Task<T> TransactWorkspaceMutationAsync<T>(Func<SchedulingTransaction, T> transition,
        Func<bool> hasCurrentRequestAuthority, T denied, CancellationToken token);
}
