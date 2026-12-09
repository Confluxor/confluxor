# V06 managed OIDC verification

The focused fixture drives the actual credential coordinator and Worker
OIDC observation command with synthetic, separately signed access tokens.
It starts the production identity loader in a small process to verify
continuous epoch withdrawal and behavior after restart. It performs no
network, external identity-provider administration, database action or
TLS listener startup.

```sh
dotnet build tests/independent/recovery/management-oidc-cutover/IdentityBoundary.csproj -c Release --disable-build-servers -m:1
python3 -I -B tests/independent/recovery/management-oidc-cutover/check.py \
  src/Orchestrix.Worker/bin/Release/net10.0/Orchestrix.Worker.dll \
  tests/independent/recovery/management-oidc-cutover/bin/Release/net10.0/Orchestrix.Workflows.Tests.dll
python3 -I -B tests/independent/recovery/credential-epoch/check.py
```

Run `python3 -I -B tests/independent/recovery/management-oidc-cutover/run.py` from the checkout to build both exact inputs and execute the signed witnesses.

The focused fixture passed all 21 checks on Darwin ARM64 with exit 0.
Coverage includes same-issuer key replacement, cross-issuer observation
and rollback, revoked-principal refusal, old process fencing, exact
receipt replay, expired witness recovery with additive floor capture, rollback floor retention and
loss after the active checkpoint commits. A synthetic re-labeling of the
same RSA key fails the withdrawal proof even when the old token and key
identifier are refused. Additive live withdrawal is visible without
restart and a rollback of that live state fails closed in the same process.

The real issuer's key, account and session withdrawal mechanisms, installed
TLS and ingress, independent credential custody, and supported native
target combinations retain their separate verification.
[Deployment procedure](../deployment/management-oidc-cutover.md)
