# V06 Windows ARM64 native evidence

On 8 December 2026, the fresh supervisor provisioning path and the unchanged stock native management harness both passed with exit 0 at `373ef34a0834a577f9221d64a274e04d129dd032`. The focused SCM lifecycle, private HTTPS and capability refusal probes also passed on that revision. This receipt qualifies the scoped management workload. The independent x64 stock receipt remains at `e34b83fea684aefdfea7eb2fe90bc56e69d89b1a`. [Windows x64 evidence](v06-windows-x64.md)

## Environment and preparation

The owner-provisioned UTM guest ran Windows 11 Pro 10.0.26300, build 26300.9974, with 7.99 GiB of RAM and private shared networking. The native OS and processor reported ARM64 (Windows processor architecture code 12). PowerShell 7.6.10 reported native Arm64 for both OS and process. Python 3.14.10 reported native machine `0xaa64` and an un-emulated process through `IsWow64Process2`. It used OpenSSL 3.5.9. The .NET SDK 10.0.404 reported RID `win-arm64` and an arm64 10.0.15 host with .NET and ASP.NET Core 10.0.15. Git for Windows MinGit reported 2.56.1.windows.1. The .NET host, PowerShell, Python, Git and both compiled apphosts had PE machine type `0xaa64`.

| Package | Integrity check on the guest |
| --- | --- |
| Microsoft .NET SDK 10.0.404 ARM64 ZIP | Official release metadata SHA-512 `55c041098c709c898d416eaea9a56ab1d17ee884167b2093a5b3d68935a283d15ea796a880b9cf281baccdab56eae1537fae91627f480a68dec081734f535cf5` matched. |
| Microsoft PowerShell 7.6.10 ARM64 ZIP | Publisher SHA-256 `1d36ecac1d8f5ac9577cfdfc426af41f3e90cbca6c52445e7db167f532b3a7ab` matched. |
| MinGit 2.56.1 ARM64 ZIP | Publisher SHA-256 `96571e442e90523a90e5fd8661b4c4e43bc192910f3c6db938816e6955b4cc8c` matched. |
| Python 3.14.10 ARM64 installer | Valid Authenticode signature from Python Software Foundation. SHA-256 `5b9547e4edae2f6fb2fbfec5e26cf91b4ea191e3b07f7727d5a2c5c2cca93ed3` matched both hosts. Installer exit 0. |

Windows SSH retained its administrative configuration. A verifier-specific public-key path avoided profile assumptions. The verifier could forward only to the disposable service loopback port. The service account was denied SSH access. Neither restricted account belonged to Administrators. The supervisor generated separate local passwords and registered SCM under the service account. The verifier could query, enumerate dependents, start and stop only the disposable service under the delegated SCM ACE (`0x3d`). It was denied read access to the service grant and write access to the installed Worker and .NET host.

The supervisor checked the operator-designated disk serial, 8 GiB capacity, partition style and non-boot/non-system flags before GPT initialization, partitioning and NTFS formatting. The installed tree and private state were on that fixed data disk at `R:`. Administrators owned its root and the private parent ACLs isolated the verifier and service account. System disk partitioning and root ACLs were outside the operation. The bundle SHA-256 matched the source host, the guest supervisor and the verifier at `45895f090e12785da46367d452d20056ad4c1eaa45de7ba8ce8b897b46a05f4d`. The verifier cloned the bundle and checked that the exact revision was clean before compilation and after verification.

## Commands and outcomes

| Command or check | Outcome |
| --- | --- |
| `dotnet build tests/independent/platform/windows-queue/WindowsQueueChecks.csproj -m:1 -c Release --disable-build-servers` | Restricted clean build exit 0. Seven projects including Worker, three warnings and zero errors. Two NU1510 reports and one CA1416 report for the POSIX candidate store. |
| `scripts/platform/prepare-v06-windows.ps1 -Architecture arm64 -Revision <exact tested SHA> ...` | Fresh path exit 0 using the restricted native build, exact Worker and complete manifest digests, fresh fixture paths, distinct principals and the protected native .NET host. It generated all seven non-exportable CNG machine keys, wrote the private grant frames, applied the scoped service logon right and registered the stopped SCM service. |
| Same provisioning invocation with `-ValidateOnly` | Exit 0 before and after the focused checks. Verified service binding and all 21 installed artifacts. A deliberately incorrect manifest digest exited 1 with the expected refusal. |
| `scripts/platform/verify-v06-windows.ps1 -Architecture arm64 -Revision <exact tested SHA> ...` | Stock exit 0. Queue/Worker incremental build exit 0 across seven projects with two NU1510 warnings and zero errors. NTFS queue fixture 3 passed, 0 failed, 0 skipped. Native TLS listener fixture 1 passed, 0 failed, 0 skipped. Two installed SCM start/readiness/stop cycles passed. Standalone CLI build exit 0, one project, zero warnings or errors, followed by expected exit 5 for noninteractive approval. |
| Stock queue and listener behavior | Verified admission and authorization, stopped dispatch, idempotent submission, exclusive ownership, queue persistence and restart, and rejection of a world-readable snapshot. Verified exact peer pin and refusals for invalid, missing or ambiguous certificate selection, expired validity, wrong SAN, client-only EKU, inaccessible key and missing grants. |
| Focused installed service lifecycle | Runner exit 0. Two seeded and two rotated starts returned HTTPS 200 under the designated service identity. Stops took 262–265 ms. The seed snapshot preserved SHA-256 `D1178E81428D15ADCB59F241A9E043299E93B39AE8C32B7A2171B728A75FBA41`. The lock reopened exclusively after stop. |
| Focused startup refusal | Missing grant, invalid grant, overbroad grant ACL, wrong SAN, denied key and revoked service access to the accepted key all refused before lock creation. A malformed queue snapshot reached the read boundary and refused startup. All seven reached stopped with SCM exit 1053 and refused listener connections. |
| Private HTTPS and transport floor | Runner exit 0. The restricted verifier’s authenticated SSH forward negotiated TLS 1.3, verified the exact leaf, received readiness HTTP 200 and rejected missing and invalid grants with HTTP 401. A client without the fixture CA rejected the peer. The service listener was loopback-only. The TLS 1.3 floor accepted TLS 1.3 and refused a TLS 1.2-only client. |
| Unsupported capabilities | Probe exit 0 for explicit Windows refusals by the POSIX mounted PostgreSQL credential reader and POSIX engineering candidate store. CMS protect and recover each exited 1 and created no output. |

The initial disk preflight exited 1 before any changes because a string role lookup used the wrong overload. The built-in Administrator role enum verified the token before disk setup. The first account-launch command exceeded the Windows command line limit, a subsequent launcher had a path-escaping error, and the default Windows PowerShell execution policy then refused local script-file invocation. Transferring the supervisor scripts and selecting process-local `RemoteSigned` resolved those prerequisites. The SSH configuration syntax check passed. A separate `sshd -T -C` probe could not resolve the new verifier before first login. Administrative effective settings were compared before restart, then both strict-host-key logins passed and the verifier’s scoped forward worked. The first independent SCM ACL receipt used the binary security descriptor overload for an SDDL string and exited 1. The diagnostic retry used the string overload and passed. The stock harness and fresh fixture provisioning passed on their first invocation and required no repository changes or supplemental adapters. The SDK emitted a workload-verification advisory alongside the successful build. Windows’ registry compatibility product label reported “Windows 10 Pro” in stock output, while native CIM identified Windows 11 Pro with the same kernel build.

## Certificates and installed artifacts

The issuing CA and six leaves were created in the local machine store with RSA-2048 CNG machine keys, non-exportable key policy and protected key ACLs. The verifier and service could read the four shared fixture keys. The denied key and the CA had no restricted reader. Only the service had restricted read access to the rotation key. The CA was trusted by the probe through its public PEM. The original pin, key access and private grant configuration were restored, and the service ended stopped with no listening socket. The VM and dedicated disk were retained.

| Certificate | SHA-256 of DER |
| --- | --- |
| Issuer | `F71144168671698EC149950CDA0DB45183B79EE3823DE1D1CA20494F779B25D7` |
| Accepted | `C3F9050CFF60FA3908D16561C008139893ECC151448A5E4561859A122C7276CF` |
| Expired | `3E70D6362D1A26E73178FBB1FE65883AE6AE651DD04EA4385BCAA06E446C3DCF` |
| Wrong SAN | `DCC85751C139CECC3FCD13A2BF8A262D34C3809CC2C7AB7B8DC5C256B413F175` |
| Client only | `711DE6DED80503F008E45A9DC5C7B5CB6AB3AF19C220A96FC94655E95278E13C` |
| Key denied | `AEF87B2393555B5D79048CB9A0D03E65194A6EE0BA0D8D3FFA40BA753075AC8D` |
| Rotation | `F40028E15F8C60EA48318FD82065356B2B81829448386023ECA316D13E5C6B57` |

Worker DLL SHA-256 `BC7859933AC19AD8845B00595C389455297FD1EC8A46000A99AF944AFCC9E615`. Standalone CLI DLL SHA-256 `C1AA4067EE6B99592F26C280B79E5471805E3884ECBDB4C7374402DAE654EB7D`. Worker apphost SHA-256 `0B6AF2833C42524E262E4F21A4C4E5EF6F6FF7C6ACC45653EE8A8394B71DCFCD`. CLI apphost SHA-256 `3E2705707DC2E34AC7FB633AD485A0E2091AD98FD99F388B2A2D609777A0C2D8`. The installed CRLF manifest SHA-256 was `F324883F7CB650F36E42CAA871DFF6B4912363F7199A83C0DE44046715A88BB5`.

```text
0A706393657C67D2F6199C5E721828F0C9234C3A49886FC50C643673BC6628AA  Orchestrix.Worker.pdb
0B6AF2833C42524E262E4F21A4C4E5EF6F6FF7C6ACC45653EE8A8394B71DCFCD  Orchestrix.Worker.exe
100156E58FA749BD19CAFC4E65BB5A23AEB9E755C301F575DCA36BF425DBA19F  Orchestrix.Providers.OpenAICompatible.pdb
16BF61538A7136A1F0E54B6945304F8BFC9B27FE2EE4825B8BF864B56C09BDE9  Orchestrix.Context.LocalFiles.pdb
3AD907E6F30D1B7AE19DF55EF6C784AAD94B61140C21AB49887DC28D491E8E41  Orchestrix.Worker.deps.json
3DE746C8655BC92E0AA69056235F19686B7EEF78BB590CF3FE6FABFB0478BACD  Orchestrix.Persistence.PostgreSql.dll
409086EB082B145F823903D87E051BA0313006FFADB6EFE5BEE5AFE4AFFF2776  Orchestrix.Providers.OpenAICompatible.dll
52161E432142C2927A6EE5A8B95BE89948F00140B6BDC99B045500A5E49AAADD  Orchestrix.Persistence.PostgreSql.pdb
577A896B467ABF8BC39465FF59C0CBBC6E68CD5A42906D7647693FF5A722F973  Orchestrix.Core.dll
8E8E3AB73FBB8A424BE58647427F82172D7894A75B7EA12E374CDE5C38D71BEB  Npgsql.dll
93AD1E10CEA3E4CEB9D81081B69CD69E54EEEA86FC6120F6DFB6377814FCEAE0  appsettings.Development.json
93AD1E10CEA3E4CEB9D81081B69CD69E54EEEA86FC6120F6DFB6377814FCEAE0  appsettings.json
957B320852CCF3839D4433AF19A0F337D142B98B1FF8E7E80C5D30259F283867  Orchestrix.Core.pdb
A3B4258145CEAB490A7FF991CBBCA0EDA96F08E5A11035CF9EF35514086FFE7C  runtimes/win/lib/net10.0/System.ServiceProcess.ServiceController.dll
AA53458ED305561B18CFB748EBAB39D3165ED7B9DC2953104960447536FC8A75  Orchestrix.Context.LocalFiles.dll
B4AAD84277C120C025A443649C4E09CA20B08725ACC12EF60940786BFB8C024F  Orchestrix.Worker.runtimeconfig.json
BC7859933AC19AD8845B00595C389455297FD1EC8A46000A99AF944AFCC9E615  Orchestrix.Worker.dll
BF1E4E9A5E2D1C94FABD784FB03EEB28D7820D6D199E04EA52001D4E81471296  Orchestrix.Providers.Codex.pdb
F1D15F304575972C2DC4A62134128F9FE52791D74A1402E4E80459CA60C0F51A  Microsoft.Extensions.Hosting.WindowsServices.dll
F8A8240BCAFAFA5540BE056FDE67DF629019A07B4BC6DD305A28FD6E650A9B78  System.ServiceProcess.ServiceController.dll
FB5FE7732E7C53ADC9C4D8F77EDFEBB70902DDA8E8A7C7035F6F8229B7106009  Orchestrix.Providers.Codex.dll
```

## Remaining acceptance

| Requirement | Disposition |
| --- | --- |
| R-PLT-005 | Scoped ARM64 management installation, service identity, startup, shutdown and saved-state recovery are verified. Full unattended platform acceptance remains partial. |
| R-SEC-036/040 | TLS floor, leaf trust, grant and certificate replacement, and revoked key denial are verified within Windows management. Database/provider transport, hybrid transport enforcement and interrupted key migration remain separately gated. |
| R-SEC-043/044 and R-DEP-003 | Private NTFS management grants passed. Unattended Windows PostgreSQL credential delivery requires a supported backend and purpose-isolation evidence. |
| R-SEC-048 and R-DEP-005 | V06 management restart passed. Native Windows encrypted PostgreSQL recovery and upgrade/rollback remain open. The existing CMS backend requires POSIX descriptor passing, and V05 denies native Windows management. |
| R-DEP-004 and R-T06-004 | Private management HTTPS ingress and CLI noninteractive refusal passed. Full authenticated workspace CLI, issuer, callback and deployment journey qualification remain open. |
| R-SEC-047 and R-DEP-006 | Stopped dispatch, queue recovery and lock release passed within management. The POSIX engineering candidate store refuses Windows. Full drain and interrupted-effect recovery remain open. |

These gaps retain their existing V06 acceptance and release gates. The private-integration exception applies only to the two custody obligations under R-GOV-006. Cumulative exact-candidate verification, private integration and release qualification are separate. This documentation receipt adds no runtime or platform dependency and preserves the configurable reference profile. The batch used no live inference, model spending, cloud infrastructure or database. [V06 requirement dispositions](../audit/v06-requirement-dispositions.md)
