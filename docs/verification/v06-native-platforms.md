# V06 native verification matrix

Use a clean, revision-pinned checkout. A build establishes compilation only. Keep each native result, its original host and its tested revision together. The two Ubuntu hosts remain disposable engineering environments. Their existing baseline receipts belong to c4088d8.

| Environment | Assigned V06 requirements | Current development evidence and next native checks |
| --- | --- | --- |
| macOS ARM64, 24 GB | R-PLT-001, R-ARC-001, R-GOV-001–006, R-SEC-036/040/043/044/047/048/050/051, R-SCL-010, R-T06/T07, R-DEP-001–006 | Candidate `51b665acd3dcfb776a2c11fba78b32173e019d1f`: native interactive GUI-domain launchd lifecycle passed (1 passed, 0 failed, 0 skipped); build succeeded with two warnings and zero errors. Three independent minimal launchd probes passed. Broader installed service, database, browser, growth and cumulative qualification remain open. |
| Ubuntu 24.04 ARM64 | R-PLT-003/007, R-DEP-001–007, R-ARC-001, R-GOV-002/004/005/006, R-SEC-036/040/043/044/047/048, R-T07-001–003 | Fresh migration/retention, encrypted database recovery, funding profiles and rootless launcher interruption, systemd and private management Compose. Reuse this host for service, container and cross-host checks. |
| Ubuntu 26.04 x64 | R-PLT-004/008, R-DEP-001–007, R-T06-001–004, R-T07-001–003, R-SEC-036/040/043/044, R-SCL-010 | Installed portal/API/CLI journey, database TLS/rotation, pinned browser and four-size membership growth probe and private management Compose. Reuse for x64 containers and cross-host CLI. |
| Two existing Linux hosts | R-DEP-003/004/006/007, R-SEC-036/040/043/044, R-T06-001/004 | Keep ingress private and authenticate both SSH hosts. The cross-host harness uses protected tunnels; report the tunnel and application transport separately. |
| Intel macOS | R-PLT-002, R-SEC-036/040/043/044/047/048, R-DEP-001–006, R-T06-001/004 | Native tools, private mounts, launchd, PostgreSQL, certificate, recovery and client fixtures still require execution. |
| Windows x64 | R-PLT-006, R-SEC-036/040/043/044/047/048, R-DEP-003–006, R-T06-004 | At `351b04aefcbf21fa998be2b227ce2388c7609537`, native queue, SCM, listener, key and grant denials, private forwarded HTTPS, process restart and standalone CLI refusal have scoped evidence. The corrected stock harness passed on `e34b83fea684aefdfea7eb2fe90bc56e69d89b1a`. Full remote workspace CLI and Windows database/engineering capabilities retain separate gates. [Windows x64 evidence](v06-windows-x64.md) |
| Windows ARM64, local UTM | R-PLT-005 and the same lifecycle/security cases as Windows x64 | At `373ef34a0834a577f9221d64a274e04d129dd032`, fresh provisioning, stock native SCM/NTFS/TLS/CLI, focused recovery, key and grant denials and private forwarded HTTPS passed. Windows unattended database credentials, encrypted database recovery and upgrade, authenticated workspace journeys and engineering drain remain open. [Windows ARM64 evidence](v06-windows-arm64.md) |

R-T07-004 and the R-SEC-051 provenance review require documentary evidence alongside executed tests. Each startup involving funds, credentials or effect authority must also satisfy the corresponding financial, isolation and journal gates. The private reference machine supplies controlled performance qualification; burstable EC2 throughput is descriptive.

## Original additional environment planning

The ARM64 management qualification used the designated local UTM guest. The following planning estimates describe alternative environments and unexercised workloads.

The outstanding service and credential implementations and exact candidate must be ready before reserving a paid verification window. The following are planning inputs for a single owner-provisioned batch. No allocation or purchase is requested.

- **Intel Mac.** Plan one eu-west-2 `mac1.metal` Dedicated Host, 12 logical CPUs, 32 GiB RAM, 100 GiB encrypted EBS. Resolve and record the region-specific official Intel macOS 15 Sequoia image ID and build at reservation. Run all Intel fixtures in one allocation. AWS imposes a 24-hour minimum. The owner must release the Dedicated Host after instance termination and the minimum period. [EC2 Mac terms](https://docs.aws.amazon.com/AWSEC2/latest/UserGuide/ec2-mac-instances.html) · [Public macOS image parameters](https://docs.aws.amazon.com/AWSEC2/latest/UserGuide/macos-ami-ids-parameter-store.html)
- **Windows x64.** Plan eu-west-2 `m7i.large`, two vCPUs, 8 GiB RAM, 100 GiB encrypted gp3. Resolve the official `Windows_Server-2025-English-Full-Base` AMI through the regional public parameter and record its immutable ID. An operator provisions a private NTFS test directory, synthetic TLS certificates and a restricted service identity. Reuse the instance for local service, remote CLI, upgrade and revoked-key cases. [AWS Windows images](https://docs.aws.amazon.com/AWSEC2/latest/UserGuide/finding-an-ami-parameter-store.html)
- **Windows ARM64.** Microsoft documents Windows 11 Pro ARM64 on an Azure ARM64 VM and recommends D2ps_v5 as an initial size. Plan two native ARM64 vCPUs, 8 GiB RAM and a 128 GiB encrypted OS disk, or the selected image’s higher minimum. Confirm region, exact image, licensing and applicable host security controls before approval. A designated physical Windows ARM64 workstation is also suitable. [Windows on Arm VM procedure](https://learn.microsoft.com/en-us/windows/arm/create-arm-vm) · [Size specification](https://learn.microsoft.com/en-us/azure/virtual-machines/sizes/general-purpose/dpsv5-series)

Use a private access path with pinned host identity. Permit SSH or equivalent management only from the designated verifier, and keep worker and PostgreSQL listeners on loopback or a specifically authorized private subnet. No public database, RDP or worker ingress is required. Prepare .NET SDK 10.0.404, .NET/ASP.NET runtime 10.0.15, Git, Python and platform-native test tools; where applicable use PostgreSQL 17.12, Node 24.23.0 and integrity-pinned Chromium 159.0.8154.6 revision 1255. Validate browser pins for each new platform before running a browser suite. Administrator work is limited to authorized account, tool, certificate and service setup; run product tests as the service/test identity. Transfer source bundles, verify the revision and artifact hashes, and retrieve redacted results before destroying owned synthetic keys, disks and instances. Confirm final image IDs, regional capacity, duration and a dated all-in cost quote when the complete workloads are ready.

Planning windows are 4–6 hours of active Intel Mac work within the 24-hour minimum host allocation, and 3–5 hours per Windows target after prerequisites are installed. Allow more time for the first native build, image verification or a targeted recovery rerun. A public London estimate for `mac1.metal` was USD 1.253 per host-hour, or USD 30.07 for the minimum duration, before storage, network and tax. Obtain the current Dedicated Host quote and the license-inclusive Windows quotes before allocation. Azure Windows client license eligibility and the specific ARM64 image must be confirmed against the owner's tenant. [London Mac price snapshot](https://go.runs-on.com/instances/ec2/mac1#prices-by-region) · [AWS pricing calculator](https://calculator.aws/) · [Azure pricing calculator](https://azure.microsoft.com/en-us/pricing/calculator/)

For budgeting, the London Windows x64 rate snapshot was USD 0.2086 per instance-hour, approximately USD 0.63–1.04 for a 3–5 hour test window before disk, network and tax. The UK South D2ps_v5 compute reference was USD 0.0888 per hour before Windows client entitlement and disk. Until the tenant confirms the exact ARM64 image and license, it supplies a compute floor only. Record an immutable AMI ID or Azure image version and a current quote at allocation. The native Windows and Intel workloads remain in the same batch. [London Windows price snapshot](https://instances.usage.ai/aws/ec2/m7i.large/windows) · [UK South D2ps_v5 compute snapshot](https://cld2day.com/tools/azure-vm/standard_d2ps_v5)

## Consolidated owner provisioning request

One disposable batch can exercise the currently implemented native service, listener, credentials and client boundaries. The product's unresolved workspace and audit requirements remain separate. Confirm regional inventory, immutable image IDs, licensing and the total quote before allocation.

| Target | Image and capacity | Access and workloads | Compute estimate |
| --- | --- | --- | --- |
| Intel macOS, eu-west-2 | Official macOS 15 Sequoia x86_64 via `/aws/service/ec2-macos/sequoia/x86_64_mac/latest/image_id`, one `mac1.metal`, 12 logical CPUs, 32 GiB RAM, 100 GiB encrypted gp3 | Pinned private SSH access for an unprivileged verifier. Exercise R-PLT-002, R-SEC-036/040/043/044/047/048, R-DEP-001–006 and R-T06-004 with the portable binaries, launchd under the test account, listener checks, native PostgreSQL and recovery. | 4–6 test hours inside the 24-hour minimum. About USD 30.07 before disk, network and taxes at the recorded London rate. |
| Windows x64, eu-west-2 | Official Windows Server 2025 English Full Base via `/aws/service/ami-windows-latest/Windows_Server-2025-English-Full-Base`, `m7i.large`, 2 vCPUs, 8 GiB RAM, 100 GiB encrypted gp3 | Private SSH or equivalent operator-approved session. Exercise R-PLT-006, R-SEC-036/040/043/044/047, R-DEP-003/004/006 and R-T06-004 on native PowerShell and .NET. Use the queue, certificate store, SCM and standalone CLI workloads. | 3–5 hours, about USD 0.63–1.04 compute before other charges. |
| Windows ARM64, UK South where available | Windows 11 Pro ARM64 Azure Marketplace image, `Standard_D2ps_v5`, 2 ARM64 vCPUs, 8 GiB RAM, 128 GiB encrypted OS disk or the image minimum, or designated physical ARM64 Windows | Reuse the native Windows workload for R-PLT-005. Confirm ARM64 OS, process and SDK. Select the exact ARM64 image version and qualified Windows client entitlement first. | 3–5 hours. Budget at least USD 0.27–0.44 for compute, plus the confirmed client license and disk. |

Pin host SSH keys out of band. Use private access from the designated verification network, with no public RDP, management listener or database ingress. Allow only scoped package endpoints during preparation. Preinstall .NET SDK 10.0.404 and .NET/ASP.NET 10.0.15 for each architecture, Git and native Python. Intel also needs native PostgreSQL 17.12, OpenSSL 3 and Node 24.23.0 where browser checks are included. Independently pin the Intel browser artifacts before running them. On Windows, allow scoped provisioning of an unprivileged service identity, private NTFS roots, synthetic machine-store certificates and the test SCM service. Use the documented service account for execution. Export only revision metadata, hashes and redacted evidence before removing the synthetic service and disks. Terminate the instance and release the Intel host when its minimum period ends. [Windows runbook](../deployment/windows-native-qualification.md)

At a London standard gp3 planning rate of USD 0.0928 per GiB-month, a 100 GiB disk adds about USD 0.31 for 24 hours or USD 0.04–0.06 for 3–5 hours. Reserve approximately USD 30.38 for the Intel Mac allocation or USD 0.67–1.10 for Windows x64 including that disk allocation, before taxes, any chargeable network path or retained snapshots. Use the current AWS quote at allocation. [gp3 regional rates](https://cloudkeep-io.github.io/ebs-pricing/)

### Exact-revision invocation

On Intel macOS, set a private disk-backed `TMPDIR`, select the native pinned tools and run `scripts/platform/verify-v06-intel-macos.sh <full-revision>`. The command checks the checkout, SDK and native architecture, exercises listener-key permissions and a disposable launchd service, runs the new archive and isolated restore fixtures, and checks the standalone CLI. Prepare a usable unprivileged launchd user domain before starting.

On Windows, use the same [revision-pinned PowerShell script](../deployment/windows-native-qualification.md#revision-pinned-invocation) with `-Architecture x64` and `-Architecture arm64` on their respective hosts. Supply the synthetic certificate and predesignated service inputs from that runbook. Preserve command output, exact revision and exit code from each designated host.

### Targeted launchd diagnostics

Earlier bootstrap attempts returned exit 5 in both local macOS user and GUI domains. A separate minimal property list for `/usr/bin/true` passed `plutil -lint`, returned the same bootstrap error in both domains, and left neither job loaded. The system log command refused execution under the restricted environment. Preserve these failures as historical evidence. On candidate `51b665acd3dcfb776a2c11fba78b32173e019d1f`, the owner ran the unchanged fixture from a normal interactive terminal with `ORCHESTRIX_VERIFY_LAUNCHD_DOMAIN=gui`; it passed 1, failed 0, skipped 0. All three independent minimal launchd probes also passed. The interactive verification environment therefore selects the GUI domain. This result does not establish unattended user-domain execution.

From the candidate checkout on the designated Mac, run the unchanged launchd fixture and automatically collect its exact-label log if bootstrap fails. The wrapper preserves the fixture exit and runs under the authorized unprivileged terminal user.

```bash
python3 -I -B - <<'PYTHON'
from pathlib import Path
import re, runpy, subprocess

try:
    runpy.run_path("tests/independent/deployment/launchd-lifecycle.py", run_name="__main__")
except subprocess.CalledProcessError as error:
    command = error.cmd
    if len(command) == 4 and command[:2] == ["launchctl", "bootstrap"]:
        label = Path(command[3]).stem
        if re.fullmatch(r"org\.orchestrix\.fixture\.[0-9a-f]{32}", label):
            print(f"bootstrap exit {error.returncode} for {label}", flush=True)
            subprocess.run(["/usr/bin/log", "show", "--last", "5m", "--style", "compact",
                            "--predicate", f'(process == "launchd" OR process == "sandboxd") AND eventMessage CONTAINS "{label}"'])
            raise SystemExit(error.returncode)
    raise
PYTHON
```
