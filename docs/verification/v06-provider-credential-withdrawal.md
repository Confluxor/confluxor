# POSIX provider credential withdrawal

The optional withdrawal fences one enrolled provider credential UUID with the
existing exclusive rotation lease. It verifies the prior and replacement
inventories, the route binding and both private envelope commitments. It
writes the local retirement marker after the epoch fence and carries the old
UUID forward in the approved active process epoch. A process using that floor
refuses the retired UUID even if its original envelope is later restored.
The operation preserves private envelope bytes and archive-reader authority.
[Operator procedure](../deployment/v06-approved-mechanisms.md#retire-one-posix-provider-version)

Local retirement and upstream authentication provide separate evidence. The
coordinator requires an independently pinned upstream observation for
activation. The generic signed gateway has no upstream withdrawal operation or
shared non-billable validation endpoint. Operators need the selected
provider's supported control plane and separate authorization to use it.

The disposable issuer switches the token it accepts, returns 401 for the
withdrawn bearer and accepts the replacement with 204. Stock local inference
receives valid synthetic computation receipts over that peer's TLS before and
after withdrawal. The gateway uses the existing pinned libcurl 8.23.0 and
OpenSSL 4.1.1 bridge to negotiate X25519MLKEM768 before sending a request. A
separate HTTPS observer verifies the peer chain, IP and exact leaf before
checking authentication. The test uses disposable data and no paid quota.

```sh
dotnet build --disable-build-servers -m:1 \
  tests/independent/recovery/provider-runtime-withdrawal/ProviderRuntime.csproj
python3 -I -B tests/independent/recovery/provider-runtime-withdrawal/check.py \
  tests/independent/recovery/provider-runtime-withdrawal/bin/Debug/net10.0/Orchestrix.Workflows.Tests.dll \
  src/Orchestrix.Worker/bin/Debug/net10.0/Orchestrix.Worker.dll
```

Set `ORCHESTRIX_HYBRID_CURL_LIBRARY` and `ORCHESTRIX_HYBRID_CURL_SHA256` to
the approved local bridge for the strict fixture. Darwin ARM64 execution
produced 21 passes, zero failures or skips. The credential coordinator and
custody regressions passed 10 and 16. The affected seven-project build exited
0 with two existing NU1510 package notices and zero errors. Neither managed
classical attempt delivered application bytes to this synthetic chain in the
managed Apple environment. The classical attempts are outside the passing
strict evidence.

Exact fence replay recovered an interruption after publishing the fence and
before writing local retirement. Exact activation recovered an interruption
after committing the terminal checkpoint and before replacing the active
marker. The exclusive fence refuses while the stock gateway has an actual
request in flight. The fixture covers a mismatched UUID, unrelated custody,
missing local retirement, false upstream evidence, and attempted restoration
of the retired version. It also verifies a second retirement refuses retired
versions on both changed and unchanged routes before publishing a fence. The
existing active replacement remains usable. Ordinary rotations keep their existing contract. Windows provider
custody, third-party issuer administration and composed Envoy rollover remain
open. [Credential epoch decision](../adr/0047-archive-and-credential-epochs.md)
