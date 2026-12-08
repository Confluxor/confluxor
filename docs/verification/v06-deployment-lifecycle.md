# V06 deployment lifecycle evidence

| Revision and target | Actual command or scenario | Outcome and scope |
| --- | --- | --- |
| `eed03e522e1b1bc1e933d6ee9b2397e932e075b6`, Ubuntu 24.04 ARM64, OpenSSL 3.0.13 | `python3 -I -B -m unittest discover -v -s tests/independent/pilot -p test_v06_archive.py` | Exit 0, three CLI cases passed. Correct recipient, integrity tag, independent digest, private files, no overwrite, wrong key and redirected key were exercised. |
| Same Linux ARM64 revision, native PostgreSQL 17.12, SDK 10.0.404 | `python3 -I -B scripts/run-postgres-tests.py discover -v -s tests/independent/pilot -p test_v06_archive_postgresql.py` | Exit 0, one fixture passed. The synthetic T07 journey completed 9 initial, 15 resumed and 11 restored assertions through actual storage. Both encrypted archives recovered with a separately held key. A fresh cluster rejected previous runtime and migration passwords. Candidate artifacts, settlement, outstanding publication claim and deduplication survived. |
| `bc2c9baee7b6ec2ec2bd35027d51bacb18cb9491`, Linux ARM64, Docker 29.9.3 rootless | `python3 -I -B tests/independent/containers/launcher-interruption.py` with designated private socket, private config and digest-pinned native image | Exit 0, one real Docker case passed. The active launcher retained its container through a competing cleanup attempt. SIGKILL terminated its process group. Exact-ID reconciliation and replay cleared the resource. Missing acknowledgement held; zero Docker objects remained. Seven projects built, 2 CA1416 and 2 NU1510 diagnostics, zero errors. |
| Same Linux ARM64 revision | `python3 -I -B scripts/verify-v02.py --only sdk-Workflows` | Exit 0, one registered executable scenario suite passed. Protected Build interruption cases exercise expired lease recovery, fresh policy checks and exact stage ID reuse in a synthetic scheduler. This run used no live provider. |

The real user-systemd lifecycle failed at `658f70f305fd7dee9ea6cfc3bccf4e7905e1e38e` when the management queue consumed an item with dispatch disabled. After the legacy queue API and pump applied the same configured admission and dispatch stops as the engineering workflow, `python3 -I -B tests/independent/deployment/systemd-lifecycle.py` passed on Ubuntu ARM64 at `535f353963a1f6d93c61d5954299f1f5edf9402a`. The single native case exercised HTTPS readiness, forced termination of the actual service, new grant frames, denial of the revoked token, admission suspension, drain of existing work and graceful restart with deduplication. Six projects built with one compiler warning, two NuGet diagnostics and zero errors. The fixture registered transient units under the disposable host's existing unprivileged test identity.

The isolated cluster creation, archive recovery, credential checks and restored journey took 3.890 seconds for this small synthetic database. The complete fixture took 93.808 seconds including build and setup. RPO, deployment-scale restore time and encrypted storage retention remain owner acceptance items. The original Mac ARM64 archive test identified an OpenSSL empty-passphrase-source error. The correction passed all three cases on the Mac and later on Linux. The Mac sandbox denied PostgreSQL fixture setup before any case ran. Linux cleanup confirmed cluster stop and fixture directory removal. The Linux IPC counter was unavailable.

The host's container profile was rootlesskit/unconfined with builtin seccomp; a per-container AppArmor policy was absent. No host protection was disabled. Host, service and database administrators remain in the trusted computing base. The archive tests use separately located synthetic keys under the test user and do not prove separate people or service principals have custody in a real deployment. The publication collaborator was synthetic. Native Intel macOS and Windows, deployed secret distribution, actual remote publication and hosted acceptance remain open.

The subsequent Windows x64 run verified installed SCM management lifecycle and private grants on a separate exact candidate. The corrected stock management harness passed on the recorded x64 candidate. Native Windows database recovery retains its own gate. [Windows x64 lifecycle evidence](v06-windows-x64.md)

[Recovery procedures](../deployment/recovery.md) · [Platform and launcher requirements](../deployment/portable-hosting.md) · [EC2 pilot topology](../../deploy/pilot/README.md)

## Management service in native Linux containers

The first private Compose run on both architectures failed at `0d31ddb1132d403e1514e2483174bc3f0b9f44b4`. The container exited 147 because the private publish staging permissions also restricted root-owned DLLs and runtime configuration in the image. Revision `8809e3a8170facf06534a2735f8bd9ca780748ef` sets the public release files to 0444 and verifies that the image's non-root user can read them. Per-service secrets remained separately mounted with mode 0600.

`python3 -I -B tests/independent/deployment/management-compose.py --base mcr.microsoft.com/dotnet/aspnet@sha256:<platform-manifest>` passed one native case per host, exit 0 and no skips. Both used actual Docker Engine 29.9.3 rootless, Compose 5.8.1 and separate externally provisioned fixture volumes. Each service became healthy through server-authenticated loopback TLS, denied a missing trust anchor, shut down, restarted and became ready again. No services were exposed publicly. Cleanup removed the fixture containers, temporary image tag and synthetic volumes.

| Native host | ASP.NET 10.0.15 base manifest SHA-256 | Locally built service image SHA-256 |
| --- | --- | --- |
| Ubuntu 24.04 ARM64 | `d0497b535a3f200b4f7673236004c18efc2fd5288ce018cc88faa9721e5ef30d` | `dd43c47660e1f722c911e168cdfdb5713a98604f111e2ef6adda3ab40951d010` |
| Ubuntu 26.04 x64 | `081617753619f9111e62790524909f9126e2a0fe3846dd0a25a4abd53be8b35f` | `648967534fbcc42dbafd8ef8ec51caeec1ac5083146260a06319d5046700d98f` |

The service ran with the management profile's disabled admission, dispatch and publication switches. The fixture had no external ingress, identity provider or database. The native PostgreSQL and process supervisor cases above supply separate evidence. [Compose profile](../../deploy/management/README.md)

At the original `8809e3a` container revision the Unix management listener checked the server PEM key's leaf type and mode before the TLS library reopened it by path. That revision did not bound the read or independently establish each ancestor's ownership and immutability. Keep the mount and its complete ancestry under the service supervisor's authority. The [continuation evidence](v06-continuation.md) records the replacement descriptor-based reader and its native checks.

The stock T07 restored journey disables a member in the restored system and then checks denial. Database credential rotation is tested with independent logins. Restoring an old application membership snapshot still requires reconciliation with authoritative revocations issued after the backup cutoff before enabling access. The fixture does not qualify that independent revocation source.

## Encrypted upgrade and isolated rollback

The Windows portable cutoff implements native private candidate and queue capture/restore and seals the independently approved CMS payloads and rollback artifact as one verified package. The original Windows V05 binary refused management. The Windows procedure uses a supported prior V06 artifact and fresh isolated database. [Windows cutoff procedure](../deployment/recovery.md#windows-cutoff-upgrade-and-rollback)

On native Ubuntu ARM64, PostgreSQL 17.12 and .NET SDK 10.0.404, revision `ed337853d7d28f048719a9cd3981d6b1a1603a39` passed the encrypted database fixture command above. It built the integrated V05 source at `c4088d84b8ce9f28846b138abba3ae5d2a51d727`, then used that binary to create and resume the workload on its actual 1014 catalog. V05 passed 9 initial and 15 resumed assertions. After restoring encrypted archives into an isolated cluster under rotated credentials, the current database CLI applied 1015. The current journey passed all 11 restored assertions. A second restore of the original cutoff into another isolated cluster passed all 11 assertions under V05. This rollback returns to the backup cutoff. Compatibility with writes made after upgrade requires separate evidence.

The overall result was one passed, zero failed, zero skipped, exit 0 in 611.449 seconds. Isolated creation, upgrade, restore and current-version verification took 10.202 seconds on this small fixture. Earlier ARM64 attempts at `b4c421b0` and `2f351364` timed out during clean build preparation, exit 5 with zero cases run. The revised build-only timeout allowed the current journey, V05 journey and database CLI to prepare in 230.9, 222.7 and 122.1 seconds respectively. The current protected T07 clean-initialization expectation remains an independent open obligation.

At `dd71ad56` all four standalone archive CLI cases passed independently on macOS ARM64 and Ubuntu x64. These include denial of a mutable credential ancestor. The Linux x64 case used OpenSSL 3.5.5.

## Unix management listener path

At `b667f4d5b18fc10c3129fe83ec4dbfed8af95bff`, the Worker loads the PEM key through the checked POSIX descriptor used by the mounted-secret adapter. It verifies each ancestor and the opened leaf, rejects links and broad permissions, limits the private input to 64 KiB, and clears temporary key buffers. A root-owned sticky ancestor is allowed for listener keys when each child is independently verified. The PostgreSQL mounted credential retains its original stricter ancestry rules. Use a canonical absolute key path, including `/private/tmp` for a macOS fixture using that hierarchy.

The descriptor fixture passed six checks on the Mac and both Linux hosts. Actual rootless ARM64 management Compose passed TLS readiness and restart. Rootless x64 passed launcher interruption and orphan recovery. Both native hosts finished with zero leftover fixture containers.
