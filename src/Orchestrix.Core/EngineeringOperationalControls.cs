using System.Collections.Concurrent;

namespace Orchestrix.Core.Workflows;

/// <summary>
/// Trusted process-lifetime stop controls. They can only remove operational permission;
/// product authority and accounting remain independent. Restart with reviewed configuration
/// to resume. Stopping never cancels or releases an already uncertain external liability.
/// </summary>
public sealed class EngineeringOperationalControls
{
    private const int Admission = 1, Dispatch = 2, Publication = 4;
    private int stopped;
    private readonly ConcurrentDictionary<string, byte> disabledProviders = new(StringComparer.Ordinal);

    public bool AdmissionEnabled => (Volatile.Read(ref stopped) & Admission) == 0;
    public bool DispatchEnabled => (Volatile.Read(ref stopped) & Dispatch) == 0;
    public bool PublicationEnabled => (Volatile.Read(ref stopped) & Publication) == 0;
    public bool MayDispatch(string provider) => DispatchEnabled && !ProviderDisabled(provider);
    internal bool ProviderDisabled(string provider) => disabledProviders.ContainsKey(provider);
    public void StopAdmission() => Interlocked.Or(ref stopped, Admission);
    public void StopDispatch() => Interlocked.Or(ref stopped, Dispatch);
    public void StopPublication() => Interlocked.Or(ref stopped, Publication);
    public void StopAll() => Interlocked.Or(ref stopped, Admission | Dispatch | Publication);
    public void DisableProvider(string provider)
    {
        if (string.IsNullOrWhiteSpace(provider) || provider.Length > 128 ||
            !provider.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw new ArgumentException("Invalid provider identifier.", nameof(provider));
        disabledProviders.TryAdd(provider, 0);
    }
}
