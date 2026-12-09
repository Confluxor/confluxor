# V06 same-profile principal withdrawal verification

The earlier independent probe reproduced a restart gap. A running Worker
denied a linked user after a live withdrawal. When the older approved floor
was restored, a replacement validator reauthorized the user. The coordinator
refused an unchanged-artifact fence, so the operator could not make this
ordinary principal withdrawal durable without unrelated signing trust changes.

The additive fixture drives the stock Worker command and credential
coordinator, and uses real synthetic RSA tokens with the production identity
loader. It exercises same-profile activation and preimage rollback with two
independent sets of keys and tokens. Checks cover exact floor and artifact
pins, unchanged signer and issuer settings, rejection of the owner and
unlinked targets, expired-witness recovery, exclusive rotation, terminal
checkpoint replay and restart denial after restoring an older file. The
earlier protected signer/profile rotation suite remains the regression oracle.

```sh
dotnet build tests/independent/recovery/management-oidc-cutover/IdentityBoundary.csproj -c Release --disable-build-servers -m:1
python3 -I -B tests/independent/recovery/managed-principal-withdrawal/check.py \
  src/Orchestrix.Worker/bin/Release/net10.0/Orchestrix.Worker.dll \
  tests/independent/recovery/management-oidc-cutover/bin/Release/net10.0/Orchestrix.Workflows.Tests.dll
```

The additive fixture passed 30 checks with exit 0 on Darwin ARM64. The
existing signer/profile rotation fixture passed 21 checks with exit 0.

The scope is the POSIX coordinator and stock OIDC verification boundary.
Installed HTTPS, external issuer revocation, native platform acceptance and
independently controlled custody remain separate. [Deployment procedure](../deployment/management-oidc-cutover.md#withdraw-a-principal-without-changing-the-profile)
