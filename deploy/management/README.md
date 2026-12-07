# Private management container

This opt-in Compose profile runs the same published Worker as a native deployment. It serves loopback HTTPS inside its own network namespace and probes `/health/ready` with certificate validation. No host port, provider, database credentials or publication destination are configured. The service accepts a private persistent state volume and a read-only credential volume. The existing configuration-check image and Compose file have separate entry points.

## Build and run

Use a new private staging directory. Publish for the native architecture under test and copy the four project attribution files into that directory. Supply a separately verified, architecture-specific ASP.NET 10 base image manifest digest. Every file the image accepts is named by the build context allowlist. Runtime and OS package notices from the selected base must be reviewed for each distribution candidate.

```sh
umask 077
stage=$(mktemp -d)
dotnet publish src/Orchestrix.Worker/Orchestrix.Worker.csproj \
  -c Release --no-self-contained -o "$stage"
cp LICENSE NOTICE COPYRIGHT THIRD-PARTY-NOTICES.md "$stage/"
docker build --network=none --build-arg "ASPNET_BASE=$approved_base_digest" \
  -f deploy/management/Containerfile -t "$private_image_tag" "$stage"
```

Record the resulting image ID and verify the local tag against it before service startup. The volume names must identify existing service-owned volumes. An authorized supervisor stages the two grant lines in `management.frames`, the certificate in `management.pem`, its private key in `management-key.pem`, and the public readiness trust anchor in `ca.pem`. Use mode 0600 files and mode 0700 volume roots owned by the configured non-root image UID. The readiness check uses the loopback IP identity in the certificate SAN. The trust anchor and certificate chain must be correct for that IP. Secret values belong only in the protected delivery channel.

```sh
export ORCHESTRIX_MANAGEMENT_IMAGE="$private_image_tag"
export ORCHESTRIX_MANAGEMENT_STATE_VOLUME="$private_state_volume"
export ORCHESTRIX_MANAGEMENT_CREDENTIAL_VOLUME="$private_credential_volume"
docker compose -f deploy/management/compose.yaml --profile management config --quiet
docker compose -f deploy/management/compose.yaml --profile management up -d --wait
```

The default profile disables admission, dispatch and publication. Connectivity to a private ingress, database or issuer requires a separately qualified network policy and service identity. A qualified ingress can share the service's network namespace and verify its loopback TLS identity. Before enabling workspace workflows, compose the appropriate identity provider, catalog, purpose-bound database roles and artifact store. Removing the Compose service preserves both externally owned volumes. Rotate secrets through the supervisor and restart the service after applying the applicable stop and drain procedure. [EC2 topology](../pilot/README.md#remote-engineer-and-recovery-topology) · [Recovery](../../docs/deployment/recovery.md)
