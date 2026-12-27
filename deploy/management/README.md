# Private management container

This opt-in Compose profile runs the same published Worker as a native deployment. It serves loopback HTTPS inside its own network namespace and probes `/health/ready` with certificate validation. No host port, provider, database credentials or publication destination are configured. The service accepts a private persistent state volume and a read-only credential volume. The existing configuration-check image and Compose file have separate entry points.

## Build and run

Use a new private staging directory. Publish for the native architecture under test and copy the four project attribution files into that directory. Supply a separately verified, architecture-specific ASP.NET 10 base image manifest digest. Every file the image accepts is named by the build context allowlist. Runtime and OS package notices from the selected base must be reviewed for each distribution candidate.

```sh
umask 077
stage=$(mktemp -d)
dotnet publish src/Confluxor.Worker/Confluxor.Worker.csproj \
  -c Release --no-self-contained -o "$stage"
cp LICENSE NOTICE docs/legal/LICENSE-BASE.txt docs/legal/COPYRIGHT THIRD-PARTY-NOTICES.md "$stage/"
docker build --network=none --build-arg "ASPNET_BASE=$approved_base_digest" \
  -f deploy/management/Containerfile -t "$private_image_tag" "$stage"
```

Record the resulting image ID and verify the local tag against it before service startup. The volume names must identify existing service-owned volumes. An authorized supervisor stages the two grant lines in `management.frames`, the certificate in `management.pem`, its private key in `management-key.pem`, and the public readiness trust anchor in `ca.pem`. Use mode 0600 files and mode 0700 volume roots owned by the configured non-root image UID. The readiness check uses the loopback IP identity in the certificate SAN. The trust anchor and certificate chain must be correct for that IP. Secret values belong only in the protected delivery channel.

```sh
export CONFLUXOR_MANAGEMENT_IMAGE="$private_image_tag"
export CONFLUXOR_MANAGEMENT_STATE_VOLUME="$private_state_volume"
export CONFLUXOR_MANAGEMENT_CREDENTIAL_VOLUME="$private_credential_volume"
docker compose -f deploy/management/compose.yaml --profile management config --quiet
docker compose -f deploy/management/compose.yaml --profile management up -d --wait
```

The default profile disables admission, dispatch and publication. Connectivity to a private ingress, database or issuer requires a separately qualified network policy and service identity. A qualified ingress can share the service's network namespace and verify its loopback TLS identity. Before enabling workspace workflows, compose the appropriate identity provider, catalog, purpose-bound database roles and artifact store. Removing the Compose service preserves both externally owned volumes. Rotate secrets through the supervisor and restart the service after applying the applicable stop and drain procedure. [EC2 topology](../pilot/README.md#remote-engineer-and-recovery-topology) · [Recovery](../../docs/deployment/recovery.md)

## Pre-provisioned workspace services

The optional [workspace overlay](compose.private-workspace.yaml) binds the service to an existing private network, read-only issuer policy and a separate read-only PostgreSQL runtime secret. Qualify the engineering catalog, artifact store and worker tooling separately before enabling engineering admission. Select a database hostname present in the server certificate and a supported transport policy. Stage the purpose-bound `production-runtime` secret only on a separately authorized deployment. Migrations run under the migrator principal outside this service. The three operational stops remain in effect when the overlay is selected.

The deployment owner independently verifies the existing network is internal, restricts egress to authorized service addresses and qualifies the PostgreSQL 17 server's SCRAM, TLS, lineage, role separation and retention migration. A private engineer ingress can share the management network namespace, connect to IPv4 loopback on 8443, verify the backend's configured certificate identity and set the expected backend Host header. It must discard caller-controlled identity/forwarding headers. No host port is declared by either Compose file. Real issuer callbacks, proxy policy and cutover still require target acceptance.

To render the merged configuration, set the required public references and run `docker compose -f deploy/management/compose.yaml -f deploy/management/compose.private-workspace.yaml --profile management config --quiet`. A successful render only verifies configuration shape.

### Private HTTPS ingress

Add `-f deploy/management/compose.private-ingress.yaml` after the base and private workspace overlays. Supply an approved digest-pinned unprivileged NGINX image and an existing read-only certificate volume. Mount the ingress leaf and private key as `listener.pem` and `listener-key.pem`, and its separately trusted Worker CA as `backend-ca.pem`. The Worker certificate must cover both the native loopback IP `127.0.0.1` and the backend TLS identity `service.orchestrix.internal`. The private routable ingress identity is `management.workspace.internal:9443`. The Worker still sees its exact loopback HTTPS Host, and continues validating the original API credential. The overlay disables direct-local engineering in the Worker because proxy traffic shares the listener network namespace. It preserves authorized remote-source engineering and refuses startup with a local source policy. This overlay publishes no host ports and leaves the portal disabled. Access is restricted by the attached private network and deployment policy.

Stage [private-ingress.conf](private-ingress.conf) as `nginx.conf` in the operator-owned ingress volume with owner UID 101 and mode 0600.

```mermaid
flowchart LR
  CLI[Authorized workspace client]
  subgraph Private[Private network with no published host ports]
    subgraph Namespace[Management service network namespace]
      Ingress[NGINX on TCP 9443]
      Worker[Worker on loopback TCP 8443]
    end
    DB[(PostgreSQL 17)]
    CLI -->|Private HTTPS and bearer token| Ingress
    Ingress -->|Verified HTTPS with original bearer token| Worker
    Worker -->|VerifyFull and SCRAM as runtime identity| DB
  end
```

The optional Envoy hybrid ingress uses a separate authenticated Worker
listener and requires per-request transport evidence and a durable replay
fence. [Listener and deployment configuration](../../docs/deployment/v06-approved-mechanisms.md#https-and-the-management-hop)
