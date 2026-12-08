# Native Windows management qualification

Candidate output storage now has a fixed local NTFS implementation using private ACLs, held ancestors, exclusive file creation, same-handle link checks and content verification. Run the restricted `WindowsCandidateStorageChecks` executable for both architectures before relying on this capability. Stock Git draft materialization and the full Windows engineering profile remain gated on equivalent Git, containment and recovery evidence. [Focused native commands](../verification/v06-implementation-closure.md)

Run this procedure once on native Windows x64 and once on native Windows ARM64. The scope is the management queue, service-account filesystem access and loopback TLS listener. Full engineering execution, unattended database secrets and distributed deployment require their own evidence. The stock harness passed on each architecture at its recorded revision. [Windows ARM64 evidence](../verification/v06-windows-arm64.md) · [Windows x64 evidence](../verification/v06-windows-x64.md)

## Disposable host preparation

The operator provisions a fixed local NTFS test volume and a dedicated unprivileged Windows account. Use a new state parent with no junctions, symlinks, UNC paths, alternate streams or redirected profile components. Use a dedicated data volume if the system-volume root has incompatible ownership or access. Keep system-volume protections intact. For a fresh disposable disk, recheck the operator-approved serial, capacity, partition state and non-boot/non-system flags immediately before initialization, partitioning and formatting. Give the verifier and service separate protected NTFS parents.

On the private state parent grant the test service account full control for this folder, subfolders and files. SYSTEM and local Administrators may also have full control. Remove inherited access for other identities on this **new test parent only**. The validator accepts the service account, SYSTEM or local Administrators as owner at each component through the volume root. Outside the private parent, other identities may traverse and read ancestors. They must lack the ability to delete or replace a state ancestor, set its attributes, change its DACL or take ownership. Inherit-only entries on ancestors are evaluated at their targets. Effective ACLs on the lock, snapshot and freshly created replacement file are also checked. Test as the real service account with its normal token. Running as a local administrator gives different evidence. [Windows file security](https://learn.microsoft.com/en-us/windows/win32/fileio/file-security-and-access-rights)

Supply .NET SDK 10.0.404, the matching native .NET and ASP.NET Core 10.0.15 runtimes, native PowerShell 7 and native Python 3.11+. Windows PowerShell is also used for the listener fixture’s machine certificate lookup. Verify publisher hashes or installer signatures before installing dependencies. The listener fixture uses the SDK RID and Windows `IsWow64Process2` to reject emulation. Mount the exact source revision or verify the Git bundle SHA-256 on both hosts before cloning under the restricted verifier. Check the full revision and working tree before building. Keep build outputs and evidence on the private disk.

Provision one synthetic issuing CA and five distinct short-lived test certificates in `LocalMachine\My`. Provide only the CA's public PEM and the SHA-256 digest of each leaf's DER. PowerShell's ordinary certificate `Thumbprint` property generally represents SHA-1. For the leaf already selected by the operator, compute `$cert.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)` under PowerShell 7, or `[BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($cert.RawData)).Replace('-','')` in Windows PowerShell. Keep private keys non-exportable. No trust-store changes are required for the Python client.

| Test leaf | Required properties |
| --- | --- |
| Accepted | Currently valid, IP SAN 127.0.0.1, server-authentication EKU, digitalSignature if key usage is present. The designated service can sign with the machine private key. Use a CNG RSA key supporting SHA-256/PSS, or ECDSA P-256. |
| Expired | Same as accepted with an elapsed validity window. |
| Wrong SAN | Valid and accessible server certificate whose SAN excludes 127.0.0.1. |
| Client only | A valid certificate with the listener IP SAN and only client-authentication EKU. |
| Key denied | Valid, correct SAN and server EKU. The key exists but its provider's private-key ACL denies use to the service account. |

The worker selects an exact machine-store pin, checks validity, IP SAN and server EKU, and exercises the selected key before queue admission. A real client must still validate the certificate chain, hostname and negotiated TLS connection. RSA providers that support only PKCS#1 v1.5 signatures will fail the current PSS probe. Rotate the key and pin via controlled service replacement. Record which certificate and TLS provider were qualified. [Microsoft certificate key association](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509certificate2.hasprivatekey?view=net-10.0)

## Run the foreground checks as the verifier

Set `$Arch` to `x64` or `arm64`, `$StateParent` to the pre-provisioned directory and `$CaPem` to the public CA file. Assign the five verified leaf hashes to the variables used below. Start from a clean checkout of the exact candidate. The scripts generate synthetic permissions and job data and start the Worker in the foreground with admission enabled, dispatch stopped, publication stopped and the portal disabled.

```powershell
$ErrorActionPreference = 'Stop'
git rev-parse HEAD
if ($LASTEXITCODE -ne 0) {throw 'Missing revision'}
git status --porcelain
if ($LASTEXITCODE -ne 0) {throw 'Cannot inspect checkout'}
dotnet --info
python --version
Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,BuildNumber
(Get-Acl -LiteralPath $StateParent).AreAccessRulesProtected
$fixture = 'tests/independent/platform/windows-queue'
dotnet build "$fixture/WindowsQueueChecks.csproj" -m:1 -c Release
if ($LASTEXITCODE -ne 0) {throw 'Native build failed'}
dotnet "$fixture/bin/Release/net10.0/WindowsQueueChecks.dll" $StateParent
if ($LASTEXITCODE -ne 0) {throw 'Native NTFS queue checks failed'}
$worker = 'src/Orchestrix.Worker/bin/Release/net10.0/Orchestrix.Worker.dll'
Get-FileHash -Algorithm SHA256 $worker
python -I -B "$fixture/windows-listener.py" --arch $Arch --worker $worker --parent $StateParent --ca $CaPem --pin $Good --expired $Expired --wrong-san $WrongSan --client-only $ClientOnly --key-denied $KeyDenied
if ($LASTEXITCODE -ne 0) {throw 'Native listener checks failed'}
```

The queue fixture exercises submission, stop, restart, completion and rejection of a world-readable snapshot. The listener fixture requires the positive and four negative certificates to exist in the machine store. It expects startup rejection before queue ownership for expired, wrong-name, client-only, inaccessible, malformed, missing and ambiguous-source selections. It checks the actual TLS leaf on each connection, unauthorized access, read-only authorization, duplicate submissions, exclusion of a second worker on a different port and restart after forced termination. The restored synthetic item must remain queued under the dispatch stop. Store the command, exact revision, architecture, runtime versions, artifact hashes, counts and exit codes in the existing evidence directory. Preserve failures. A non-Windows execution exits with a prerequisite error.

The fixtures remove only their own generated queue directories and stop only their child processes. Retain the designated test certificates, associated keys and disposable disk for follow-up when required. Remove them only as authorized after evidence collection. Avoid actions against pre-existing certificates, service identities or system ACLs.


## Windows Service Control Manager

The installed Worker detects Service Control Manager (SCM) startup and uses the .NET Windows service lifetime. The operator registers the service as `OrchestrixManagement` under the dedicated unprivileged account. Use fully qualified paths for the Worker executable or .NET host and Worker DLL, with the `manage` command. Use service-specific environment configuration. The service needs its qualified NTFS state directory, the selected machine certificate and `ORCHESTRIX_MANAGEMENT_CREDENTIAL_BACKEND=windows-file`. Set `ORCHESTRIX_MANAGEMENT_WINDOWS_GRANT_FILE` to the absolute private grant file path. Provision exactly two 64-character hexadecimal ASCII tokens followed individually by LF. Grant the account read access and verify the containing directory and file ACLs. Rotate the file under supervisor control and restart. The positive listener fixture exercises this input through an ordinary native process.

On each designated Windows host, exercise SCM start with disabled admission and dispatch, verify the HTTPS readiness probe, confirm SCM stop releases the queue lock within the shutdown timeout, restart and verify the saved state. Repeat the missing-file and wrong-certificate cases under the service identity. SCM, unattended database secrets and full engineering are independent verification items. [Microsoft Windows service hosting](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/windows-service?view=aspnetcore-10.0)


Both framework-dependent Worker RID cross-publishes (`win-x64` and `win-arm64`) exited 0 after the Windows service lifetime change at `e717904243ce206d05d174a13cad4c12d740bd7e`. The commands used the macOS ARM64 SDK with `dotnet publish -r RID --self-contained false -p:UseAppHost=false`. SHA-256 manifests for the Worker and service lifetime assemblies are preserved in local V06 diagnostics. Both subsequent native batches built and compared the installed hashes on their respective architectures.

## Revision-pinned invocation

Use `scripts/platform/verify-v06-windows.ps1` in native PowerShell 7 on each architecture. Supply the full bundle revision and `-Architecture x64` or `-Architecture arm64`, the private state parent, public test CA, and five synthetic certificate SHA-256 pins from the procedure above. Provide `-ServiceWorker`, `-ServiceDotnet`, `-ServiceAccount` and `-ServicePort` for the designated disposable SCM service.

Register the separate service as `OrchestrixV06Verification` with the exact ImagePath `"<native-dotnet.exe>" "<native-worker.dll>" manage`, the unprivileged account and disabled admission, dispatch and publication. Use the native build from the same clean checkout and retain its hashes. Give the service account its scoped `SeServiceLogonRight`. Give the verifier only start, stop, query-config, query-status and enumerate-dependents rights on the disposable service. PowerShell `Stop-Service` uses the dependent-service query. Keep the private grant file under the service identity's control, and keep the public CA readable by the verifier. The script requires the service to begin stopped, verifies the worker hash, checks TLS readiness across two starts, and returns the service to stopped. It also checks rejection of noninteractive publication approval with the standalone CLI. No certificate or SCM configuration is created by the script.

The corrected stock script reads OS metadata from the registry and gets the configured image path, account and state from SCM through PowerShell 7 under the verifier’s existing rights. Use the file-based native SDK of the pinned version for restricted SSH sessions where the installer-based SDK’s `dotnet --info` probes the Windows Update service. The x64 batch used a private copy of the installed SDK and runtime without the MSI workload marker. The SCM service retained its separately installed system .NET host.

Supported Python versions can assign an implicit `OWNER RIGHTS` ACE to temporary directories. The maintained listener fixture verifies ownership and applies a protected DACL granting inheritable access only to the verifier, SYSTEM and Administrators before it writes grants or launches the Worker. The fixture uses native PowerShell 7 for the DACL and Windows PowerShell for the existing certificate lookup. [Recorded x64 setup and failures](../verification/v06-windows-x64.md)

## Reusable supervisor provisioning

Use `scripts/platform/prepare-v06-windows.ps1` on an existing disposable native host. It supports `-Architecture x64` and `-Architecture arm64`. Supply two distinct enabled restricted local accounts, their existing protected NTFS parents, a fresh supervisor-owned install destination on the private volume, a protected native .NET host, and the already-built, clean revision-pinned Worker output. The script validates the Worker hash and full build manifest before creating fixtures. The manifest is UTF-8 without a BOM, with CRLF and a trailing CRLF. Sort its lines ordinally. Each line contains the uppercase SHA-256, two spaces and the relative artifact path with forward slashes. Compute the manifest and digest from the known native build before handing the build to the supervisor.

```powershell
.\scripts\platform\prepare-v06-windows.ps1 -Architecture $Arch -Revision $Revision `
    -WorkerSha256 $WorkerSha256 -BuildManifestSha256 $BuildManifestSha256 `
    -NativeBuildDirectory $BuildOutput -InstallDirectory $InstallDirectory `
    -VerifierParent $VerifierParent -ServiceParent $ServiceParent -ServiceDotnet $NativeDotnet
```

For private SSH access, inspect existing access rules and use a verifier-specific absolute public-key path when profile registration is unavailable. Check the staged configuration before restarting SSH, confirm administrator access and require pinned host identity. Keep the SCM account off SSH and limit verifier forwarding to the disposable service listener.

The fresh setup selects non-exportable CNG machine keys, writes two private grant frames, generates a new local password for the dedicated service account, grants that account service logon, and leaves the installed SCM service stopped. The procedure refuses existing fixture destinations and a reused service name. The public CA, leaf pins, SCM inputs and artifact manifest go under `v06-public` in the verifier parent. Use `-ValidateOnly` against a pre-provisioned environment for a read-only layout, binding and artifact comparison. Run the restricted stock harness separately. The ARM64 batch exercised the complete fresh path, the stopped-service validation and incorrect-manifest refusal. The x64 batch previously exercised read-only validation and isolated ACL staging. [Windows ARM64 evidence](../verification/v06-windows-arm64.md) · [Windows x64 evidence](../verification/v06-windows-x64.md)

For a candidate change on an already qualified host, rebuild from the new clean revision and refresh the installed directory while SCM is stopped. The .NET build embeds the Git revision, so verification requires the new artifact even when production source has identical content. Retain the prior manifest and verify the complete replacement inventory before starting the service.

## Database-backed SCM follow-up

Reuse the retained x64 and ARM64 environments only within the owner's operating authority. Preserve the stock management receipts and consolidate each architecture's new qualification. Stage the exact Worker and native SDK from the approved source bundle. As the restricted verifier, run the additive credential fixture with its pre-provisioned private NTFS root.

```powershell
$fixture = 'tests/independent/platform/windows-db-credential'
dotnet build "$fixture/WindowsDatabaseCredentialChecks.csproj" -c Release -m:1 --disable-build-servers
dotnet "$fixture/bin/Release/net10.0/WindowsDatabaseCredentialChecks.dll" $StateParent
```

A complete unattended database receipt also requires an installed SCM run with a synthetic trusted issuer, a separate disposable PostgreSQL 17.12 target, native restricted SCM identity, and verified TLS/SCRAM for the portable production-shaped profile on that disposable database. Keep the existing independent migration and runtime roles. Set `ORCHESTRIX_MANAGEMENT_WINDOWS_DB_SECRET_DIRECTORY` to the dedicated normalized local NTFS path. Provision only the selected realm's credential in that directory. Give the Worker account read access and reserve write authority for the authorized supervisor. Configure no password environment value or POSIX mount alongside it. Use separate paths, SCM identities and database grants for test and production. Apply the credential change by atomic file replacement, revoke the old PostgreSQL access and restart the service to terminate its old physical connections. Check startup and actual connection as the SCM account, along with rejection of a missing realm leaf, exposed files or ancestors, file/ancestor reparse points, hard links, conflicting sources and revoked login. Keep the listener and test database privately reachable.

The component fixture exercises purpose selection, missing leaf, rotation, UTF-8/size controls and private file permission. The installed database run, authenticated workspaces, encrypted upgrade/restore and engineering effect recovery retain separate gates. Keep both Windows architectures stopped after capturing redacted exit status, revision, artifact digest and permission outcomes.


Candidate credential reads additionally pin verified NTFS directory handles without delete sharing while opening the leaf. The leaf opens without reparse traversal and must be regular with one link. Its ACL is checked and the bytes are read from the same handle. Run the independent hard-link fixture as the same unprivileged verifier after preparing the private NTFS parent.

```powershell
$links = 'tests/independent/platform/windows-credential-links'
dotnet build "$links/WindowsCredentialLinkChecks.csproj" -c Release -m:1 --disable-build-servers
dotnet "$links/bin/Release/net10.0/WindowsCredentialLinkChecks.dll" $StateParent
```

The stricter open path applies to the Windows grant file and database secret. It compiles on the maintenance Mac. Restricted-account execution, SCM behavior and compatibility with Windows system-volume ownership rules require native x64 and ARM64 verification.

## Batch 2 engineering and CMS checks

Use the restricted verifier on the separately authorized native x64 and ARM64 targets. Provide native Git for Windows and OpenSSL with the default provider and the existing CMS profile. Place their verified installations in protected local NTFS directories and retain the vendor provenance and hashes for executable, DLLs and modules. The adapter pins the OpenSSL executable selected by the operator. Provision the fixture parent with inheritable grants restricted to the verifier, SYSTEM and Administrators. Keep the service identity and its separate parent as in the stock SCM procedure.

```powershell
.\scripts\platform\verify-v06-windows-engineering.ps1 -Architecture $Arch -Revision $Revision `
    -StateParent $VerifierParent -GitExecutable $ApprovedGitExecutable `
    -OpenSsl $ApprovedOpenSsl -OpenSslSha256 $ApprovedOpenSslSha256
```

Run the component script first. It checks the architecture and revision, exercises Git scratch/object behavior, invokes the existing NTFS candidate and credential fixtures, builds the same Worker and checks positive CMS round-trip plus refusal cases. Record its counts and hashes. Reuse the existing Windows management supervisor harness under its own authority. Ensure the SCM identity can read and supervise the approved installation. Use separate purpose-bound PostgreSQL credentials and a separate NTFS directory to which the Worker can write its content-addressed output. Supply canonical local NTFS names for the trusted catalog, bare Git source, Git executable and candidate output. Use an independently approved pinned bare source. Artifact and Git roots may not overlap. Exercise an authenticated standalone engineer CLI and portal/API parity over the pinned listener. Use the stock bounded declarative Build checker for the first installed synthetic run. The optional [isolated executable check](#isolated-executable-build) adds a separately qualified scope.

In the installed database journey, save a pending question and a candidate across stop/restart. With new submissions fenced, interrupt after durable intent and verify there is no replacement invocation or publication on an unknown effect. Compare original identities and financial reservations securely in the fixture and retain only bounded results. Reproduce a failed pre/post-migration upgrade on isolated data, revoke the previous credential, recover under the new identity and check the prior binary against its compatible isolated cutoff. Follow the [encrypted restore and reconciliation procedure](recovery.md#windows-native-archive-adapter). Record RTO and RPO measurements and treat component and cross-publish receipts separately from installed acceptance.

## Isolated executable Build

The optional `windowsExecutableBuild` catalog setting adds an executable check to the existing declarative check and independent review. The native Windows SCM Worker sends the candidate tree to a local, dedicated Hyper-V Linux guest. The command runs in a rootless Docker container. A successful result is required before the exact candidate can be accepted or offered for publication. The existing Windows grant, database secret and listener paths remain in force. [Architecture decision](../adr/0045-windows-executable-build-isolation.md)

### Provisioned prerequisites

- On each designated x64 and ARM64 target, use a supported Windows edition and processor with Hyper-V and a natively supported Linux guest. Verify the actual hypervisor, guest OS and architecture pairing. Do not assume nested virtualization in the historical UTM Windows guest. Keep the isolated check profile disabled when that pairing is unavailable.
- The operator provisions a dedicated guest, single internal Hyper-V switch, and fixed private IPv4 addresses in a private /24 through /30 subnet. Use no default/external switch, NAT, routed egress, Internet gateway, shared host folders, drive or enhanced-session redirection, guest file copy, or host credentials. Restrict the host-side connection to the pinned SSH listener and the guest-side listener to the designated Worker host using separately reviewed policy. Place no unrelated workloads or secrets in this VM. The Worker can read the supplied source NIC address and subnet and checks the pinned SSH endpoint. Independent review of the hypervisor/switch is required.
- Use native Windows .NET 10 and an approved, supported native OpenSSH distribution. Put the full verified SSH installation and DLLs in a private NTFS directory. Supply its executable digest and one purpose-bound service-readable private identity key. Supply an owner-reviewed one-line `known_hosts` file in the form `GUEST_IP ssh-ed25519 PUBLIC_KEY_BASE64` or `[GUEST_IP]:PORT ssh-ed25519 PUBLIC_KEY_BASE64`. Pin its SHA-256. Get the host key from the guest operator over a separate trusted channel. The Windows service account has no Hyper-V administrative access. Existing NTFS ancestry and single-link checks apply to all three inputs. [Microsoft OpenSSH](https://learn.microsoft.com/en-us/windows-server/administration/openssh/openssh-overview)
- In the guest use an unprivileged dedicated service identity, qualified OpenSSH server, Python 3.11+ and rootless Docker with cgroup v2 and systemd delegation for CPU, memory, swap and PIDs. The broker pins the daemon ID, Linux mode, rootless mode, builtin seccomp and those effective capabilities. The stock socket is `/run/user/<uid>/docker.sock`. Configure rootless services to start under the separately authorized guest supervisor without an interactive login. The Docker API socket stays in the guest. [Rootless Docker](https://docs.docker.com/engine/security/rootless/)
- Install `deploy/engineering/windows-check-guest.py` and its interpreter outside the workload's authority. Configure a dedicated SSH principal restricted to the broker. Use the reviewed equivalent of `restrict,command="/usr/bin/python3 -I -B /opt/orchestrix/windows-check-guest.py /var/lib/orchestrix/check-policy.json"` on the sole purpose-bound key. Disable password and alternate key paths for that principal, TCP/agent/X11 forwarding, PTY and shell users. Use one 0700 state directory on durable local Linux storage, owned by that account, and one 0600 policy. Keep parent directories outside workload write authority. The guest policy SHA-256, image provenance, and mechanism must be independently verified before production use. [OpenSSH server manual](https://man.openbsd.org/sshd.8)
- Pin a locally staged Linux image with a supported `/usr/bin/timeout`, `/bin/sh`, `/bin/tar` and the reviewed check command. Reject images declaring volumes. The check gets a network-disabled, read-only container with no host mounts, no capabilities, no privilege escalation, one CPU, 512 MiB memory/swap combined, 64 PIDs, a 64 MiB tmpfs and bounded lifetime. Staging the image or installing guest prerequisites requires separate operator authority.

Guest policy example. Substitute the exact approved values before hashing the policy bytes.

```json
{
  "version": 1,
  "stateDirectory": "/var/lib/orchestrix/check-state",
  "engineId": "APPROVED_ENGINE_ID",
  "image": "orchestrix-check@sha256:APPROVED_IMAGE_DIGEST",
  "command": ["/usr/local/bin/python3", "/opt/fixture/guest_boundary.py", "--guest-address", "192.168.42.2", "--host-address", "192.168.42.1", "--port", "2288"]
}
```

Add this object to the stock Windows engineering catalog. SHA-256 strings use lowercase hex. The executable check is optional and the default profile is unchanged. The adapter requires explicit `classical` transport approval. It does not supply connection-bound hybrid evidence and refuses a hybrid-required policy. One guest runs one check at a time. Use one engineering Worker initially.

```json
{
  "windowsExecutableBuild": {
    "host": "192.168.42.2",
    "localAddress": "192.168.42.1",
    "port": 22,
    "user": "orchestrix-check",
    "openSshExecutable": "D:\\orchestrix\\ssh\\ssh.exe",
    "openSshSha256": "OPENSSH_EXECUTABLE_SHA256",
    "identityFile": "D:\\orchestrix\\executor-keys\\check-identity",
    "knownHostsFile": "D:\\orchestrix\\executor-keys\\known_hosts",
    "knownHostsSha256": "KNOWN_HOSTS_SHA256",
    "approvedGuestPolicySha256": "GUEST_POLICY_SHA256",
    "transportPolicy": "classical"
  }
}
```

### Installed native checks

Use the consolidated [owner-native procedure](../verification/v06-batch2-continuation.md#owner-native-procedure) on both architectures. For the executable check, publish the synthetic boundary script from `tests/independent/platform/windows-isolated-build/guest_boundary.py` into the pinned image. Configure only disposable direct-link listeners, a source sentinel at `src/fixture.txt` and inert guest credential and other-workspace sentinels. Confirm the two listeners respond from the management peer before the negative check. Run the installed offline provider profile through authenticated admission, clarification, exact candidate and isolated verification. Check the final report carries `isolated-execution` and that the guest emitted no raw workload data. A deliberate failed check must block candidate success. Capture the Worker, browser/client, guest policy, image, OpenSSH, migration and repository hashes with the bounded results.

With all effects synthetic, verify positive TLS/SCM startup, bad pin and mismatched policy denial, control of admission/dispatch/publication on SCM stop, and a retained queued request. Run a held guest check and repeat with abrupt Worker termination and, separately, abrupt interruption of the guest supervisor/VM under the authorized operation. Restart the same service and daemon, compare ownership receipts and confirm the harmless unrelated container and inert sentinel files are unchanged. Clean up by the exact acknowledged ID only after validating the engine and ownership record. Verify idempotent restart, retained uncertain financial/remote draft state and no duplicate external attempt. Keep provider and publication egress disabled for the recovery rehearsal. A held request can remain blocked while the qualified guest finishes or the interrupted container is confirmed absent. [Recovery runbook](recovery.md#windows-cutoff-upgrade-and-rollback)

## Batch 3 capability reconciliation

The native Windows SCM Worker, private NTFS state, purpose-bound certificates and trusted Job Object helpers implement the management boundary. Windows-hosted executable Build uses Linux workloads in the isolated Hyper-V guest. Arbitrary native Windows workloads remain unavailable. ADR 0045 specifies the fail-closed deployment profile and existing classical-only SSH guard. Neither native SCM nor a successful isolated Linux executable can exercise general Windows-native workload containment. Keep R-PLT-005 and R-PLT-006 partial pending the required independent profile decision and topology, containment, lifecycle and recovery qualification on each architecture. Apply the [cutoff-bound workspace recovery procedure](recovery.md#reconcile-authority-before-restored-access) with fresh replacement credentials.
