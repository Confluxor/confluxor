using System.Collections.Concurrent;

namespace Orchestrix.Core.Workflows;

/// <summary>
/// Trusted process-lifetime stop controls. They can only remove operational permission;
/// product authority and accounting remain independent. Restart with reviewed configuration
/// to resume. Stopping never cancels or releases an already uncertain external liability.
/// </summary>
public sealed class EngineeringOperationalControls
{
    private int admissionStopped;
    private int dispatchStopped;
    private int publicationStopped;
    private readonly ConcurrentDictionary<string, byte> disabledProviders = new(StringComparer.Ordinal);

    public bool AdmissionEnabled => Volatile.Read(ref admissionStopped) == 0;
    public bool DispatchEnabled => Volatile.Read(ref dispatchStopped) == 0;
    public bool PublicationEnabled => Volatile.Read(ref publicationStopped) == 0;
    public bool MayDispatch(string provider) => DispatchEnabled && !disabledProviders.ContainsKey(provider);
    public void StopAdmission() => Interlocked.Exchange(ref admissionStopped, 1);
    public void StopDispatch() => Interlocked.Exchange(ref dispatchStopped, 1);
    public void StopPublication() => Interlocked.Exchange(ref publicationStopped, 1);
    public void DisableProvider(string provider)
    {
        if (string.IsNullOrWhiteSpace(provider) || provider.Length > 128 ||
            !provider.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw new ArgumentException("Invalid provider identifier.", nameof(provider));
        disabledProviders.TryAdd(provider, 0);
    }
}
