# V06 managed TLS listener verification

The focused fixture uses two temporary CAs and matching listener keys, the
production epoch coordinator and listener lease, and actual loopback TLS
verification at the approved port. The .NET lease fixture owns a real TCP
listener while holding the production lease. The Python operator probe
performs certificate chain, loopback IP, leaf and former-root verification.
The supervisor, Kestrel and real client platform combinations retain their
native gates.

```sh
dotnet build tests/independent/recovery/management-tls-cutover/Lease.csproj -c Release --disable-build-servers -m:1
python3 -I -B tests/independent/recovery/management-tls-cutover/check.py \
  tests/independent/recovery/management-tls-cutover/bin/Release/net10.0/Orchestrix.Workflows.Tests.dll
python3 -I -B tests/independent/recovery/credential-epoch/check.py
```

The focused fixture passed all 18 synthetic checks on the managed macOS
host with exit 0. The credential coordinator passed 10 checks with exit 0.
The focused checks cover pending drain, competing endpoint occupancy,
interruption before probe acknowledgement and marker publication, exact
retry, invalid receipt denial, overlapping trust rejection, fresh activation,
and durable rollback supersession. On a qualified native host, run
`python3 -I -B tests/independent/recovery/management-tls-cutover/run.py --full-worker`
to build the current checkout and exercise the stock Worker HTTPS endpoints. The macOS managed
sandbox rejected .NET temporary Keychain creation while attaching the PEM
private key. Installed Worker HTTPS cutover remains unverified on that host.

No external credential change, provider sign-in, live inference, paid work
or database connection was required. The implementation adds an optional
POSIX operator adapter and leaves provider registration and configurable
subscription-first routing independent.
[Deployment procedure](../deployment/management-tls-cutover.md)

The diagnostic queue shares the enrolled listener’s rotation gate when it
publishes an admission, completes a check or hands a receipt to Kestrel.
The focused diagnostic fixture exercises the real gate and an HTTP response
on loopback. It compares persisted bytes before and after withdrawal.
Run `dotnet run -c Release --project tests/independent/governance/diagnostic-queue-epoch/DiagnosticQueueEpoch.csproj`
on POSIX. Marker-only profiles reread the active digest at publication and
handoff. The native Worker and Windows coverage remain separate.

The related task telemetry and process telemetry routes are exercised by
`tests/independent/governance/diagnostic-telemetry-epoch/TelemetryEpoch.csproj`.
For each actual route the test verifies anonymous denial, the original
authorized wire schema and zero payload bytes on epoch withdrawal at
response start.
