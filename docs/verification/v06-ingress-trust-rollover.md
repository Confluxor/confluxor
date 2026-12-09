# Installed Envoy ingress trust rollover

The operator already selects and restores the Worker trust set through
`deploy/recovery/credential-epoch.py` and the immutable ingress versions
mount. The Worker checks the approved descriptor against the exact parsed
trust root and Envoy client leaf. TLS client validation and request admission
both require the selected process epoch. Envoy uses the approved static
template and separately controlled certificate paths. Its public certificate
and its verification of the Worker TLS certificate have their own trust
inputs. [Deployment procedure](../deployment/v06-approved-mechanisms.md#https-and-the-management-hop)

The additive Linux verifier uses the production coordinator, version selector
and admission code, the actual Kestrel private hop and the exact qualified
Envoy executable. It creates two disposable compositions and verifies:

- A former authenticated socket accepts a request before fencing and discloses
  no private response after fencing. The old socket closes, both old processes
  exit, and both listeners drain.
- While the controlled epoch remains fenced, an isolated observation process
  can check the candidate or the restored trust. The selected public issuer
  and exact mTLS forwarding client are accepted. The other issuer and client
  are refused. The Worker receives the selected hybrid group and newly bound
  request evidence from Envoy.
- Approved rollback resumes service with the former composition. An interrupted
  replacement after its durable terminal checkpoint keeps the active marker
  fenced. Exact replay starts the selected composition and leaves the former
  peer denied.

```sh
python3 -I -B tests/independent/crypto/installed-envoy/verify.py \
  --envoy "$ENVOY_1396" --rollover
```

Run on supported Linux ARM64 or x64 with the independently approved Envoy
1.39.6 release executable and an OpenSSL client supporting X25519MLKEM768.
The command uses loopback and temporary certificates. It does not alter an
installed deployment. The receiver build and the four existing binary and
OpenSSL constituent checks passed on the managed Mac. The composed Linux
rollover has been authored and remains unexecuted. Installed target acceptance
and custody of the actual release executable remain separate.
