# V06 installation read credential epoch

The Worker passes the running `CredentialEpochFence.Current` predicate into
the shared installation API. For governed responses, the API validates the
configured epoch with current grant and bearer authority after the journal
acknowledges the pending exact response and immediately before the bounded
handoff advances the response body. A TLS-only epoch can withdraw an already
admitted connection's authority even when the bearer and installation grant
are still valid. A pre-write refusal records a denied outcome. A handoff
interrupted after response start retains its pending outcome.

Standalone session capabilities retain their existing wire contract. When
the standalone profile configures an epoch, its capabilities response also
uses the existing bounded handoff and passes current authority checks before
the response body advances. No new settings, provider or platform
dependencies, storage schemas or inference defaults apply.
[Installation authority](../frontend/v06.1/integrated-management.md#installation-reads)

## Verification

The additive loopback fixture exercises the actual installation routes with
synthetic TLS handshake metadata and a synthetic journal. It uses the
production `CredentialEpochFence` and atomically replaces a private TLS-only
marker while the configured trust or configuration read awaits a receipt.
Both reads allow an active epoch and bind the exact response to attributed
journal outcomes. Both deny the withdrawn epoch with an empty body while the
same bearer still passes validation independently. The standalone fixture
checks the existing wire fields and uses a raw loopback socket to verify
zero body bytes after withdrawal at response start.

```sh
dotnet build tests/independent/installation-read-epoch/InstallationReadEpochChecks.csproj \
  --disable-build-servers -m:1 --artifacts-path /tmp/orchestrix-installation-read-epoch -p:NuGetAudit=false
TMPDIR=/private/tmp dotnet /tmp/orchestrix-installation-read-epoch/bin/InstallationReadEpochChecks/debug/Orchestrix.Workflows.Tests.dll
```

The focused build exited 0 with seven project outputs, two existing NU1510
warnings and zero compiler warnings or errors. The fixture exited 0 with
five checks passed, zero failed and zero skipped.

The macOS ARM64 runner uses a physical temporary path for private POSIX grant
storage. The first run with the default temporary path refused the
noncanonical macOS alias before any checks entered. The focused evidence
does not qualify native certificate custody, physical PostgreSQL or the
integrated candidate. No live inference or external spending occurred.
