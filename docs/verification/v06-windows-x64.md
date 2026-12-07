# V06 Windows x64 native evidence

The corrected stock management harness passed on `e34b83fea684aefdfea7eb2fe90bc56e69d89b1a` with exit 0 under the original restricted identities. [Final exact-candidate results](#final-stock-qualification)

## Original candidate and supplementary execution

On 7 December 2026, the clean `milestone/v06` checkout at `351b04aefcbf21fa998be2b227ce2388c7609537` ran on Windows Server 2025 Datacenter x64, build 26100.33822. The verifier used native PowerShell 7.6.10, .NET SDK 10.0.404, .NET/ASP.NET Core 10.0.15, Python 3.14.10 and Git 2.56.1. The target was the pre-provisioned private disposable host and encrypted NTFS data volume. On that revision the stock qualification remained open. The supplemented invocation exited 0 and the native management behaviors below have direct evidence on that revision.

## Provisioning and identity

The service image path bound the system x64 .NET host to the installed Worker DLL and its `manage` entry point. The service identity ran with no provider, workspace or database enabled, and admission, dispatch, publication and the portal disabled. The verifier had only the disposable SCM object's query-config, query-status, enumerate-dependents, start and stop rights (mask `0x3d`). The service identity received `SeServiceLogonRight`. Its test password and the two LF-terminated grant frames were generated on the host and stayed there. A verifier-side open of the service grant returned access denied. Administrator operations were limited to provisioning and inspection of the disposable setup.

The synthetic issuing CA and six leaves used non-exportable RSA-2048 machine keys in the Microsoft Software Key Storage Provider. The accepted leaf, the four denial fixtures and the extra rotation leaf were in `LocalMachine\My`. Key ACLs were protected. SYSTEM and Administrators retained control, and only the designated fixture principals had read access. The denied key and CA key had no restricted-identity ACE. The rotation key granted read access only to the service identity among restricted users. The client used the public CA PEM directly. The Windows trust anchors and system-volume ACLs were left intact.

| Certificate | SHA-256 of DER |
| --- | --- |
| Issuer | `95408927734575423ADF1DB46FD86754D55A83F6484B674F6DF2EA17332E715C` |
| Accepted | `E49C4C64CB98C2FD65B12B7149ACC5AF6D031266BC492E7518AE4555780F9648` |
| Expired | `C91A19D794398FAAACD8A6A065FB445D48FCAC4C91385830EC6FF90043F5A097` |
| Wrong SAN | `7DAAEC039C3D982E2C8C55D0A6596EA521F89B11A779D34B9FC70388AFB3A700` |
| Client only | `53F6F16480D069C834A00BB0C1D33E55C62E0479FE22FEF8281FFBD5639A27BF` |
| Key denied | `F25774B8635FF06B6793B3095AEFA33CCAF09D98AEA6A93FA1BE67CC2D8ADA27` |
| Rotation | `CF17F838277F007CC92ADEA12FBD9B0997CE9CC1A60DDB23D66B2A4565E15D38` |

## Commands and outcomes

| Native command or check | Outcome |
| --- | --- |
| `dotnet build tests/independent/platform/windows-queue/WindowsQueueChecks.csproj -m:1 -c Release --disable-build-servers` | Exit 0, seven projects, three warnings, zero errors on the first build. The incremental build in the supplemented invocation reported two warnings and zero errors. The clean-build warnings were two NU1510 reports and one CA1416 for the intentionally POSIX-only candidate store. The separate capability probe verified its Windows refusal. |
| `dotnet tests/independent/platform/windows-queue/bin/Release/net10.0/WindowsQueueChecks.dll R:\verifier` | Exit 0, three passed, zero failed or skipped. Covered save and restart under stopped dispatch, completion and snapshot ACL refusal. |
| Stock `scripts/platform/verify-v06-windows.ps1` with exact revision and `-Architecture x64` | First invocation exited 1 at `dotnet --info`. A file-based private copy of the same SDK fixed MSI workload discovery and the retry reached the OS WMI query, which returned access denied and exit 1. |
| Supplemented invocation of the same pinned script | Exit 0 with both fixture adapters described below. The native listener fixture exited 0 with one passed, zero failed or skipped. Covered exact TLS leaf, certificate and missing-grant denials before lock acquisition, unauthenticated and read-only grant refusals, idempotent submission, duplicate owner refusal and forced termination recovery. Two installed SCM start/readiness/stop cycles passed. |
| `dotnet build tools/OrchestrixCli/OrchestrixCli.csproj -c Release -m:1 --disable-build-servers` and pinned noninteractive `candidate approve` invocation | Build exit 0, one project, zero warnings or errors. CLI returned the expected exit 5 and interactive-approval-required status. CLI SHA-256 `9ABB00CFB6CEE9A10867DA851B3D82C3F39D5F3C1591A7C8A751B53CAA388AA7`. |
| Focused installed SCM lifecycle and ACL cases | Two seeded restarts and two starts after certificate and grant replacement passed HTTPS readiness. All four stops completed in 254–298 ms. The seed digest survived the runs and inspection reopened the queue lock exclusively after stop. Missing grants, a wrong SAN, a denied private key and an overbroad synthetic grant ACL failed before lock creation. A malformed synthetic snapshot failed after the queue reached its read boundary. Revoking the accepted certificate's key access for the service account also prevented startup. All six refusals returned SCM exit 1053, stayed stopped and refused the listener connection. The grouping runner exited 0. |
| Private remote HTTPS and strict TLS | The authenticated verifier SSH forward reached loopback readiness with TLS 1.3 and the exact leaf, received HTTP 401 without a grant and rejected the untrusted CA. A separate SCM run with a TLS 1.3 floor passed TLS 1.3 and rejected a TLS 1.2-only client. The service socket was loopback-only. Both probes exited 0. |
| Windows capability exclusions | A diagnostic against the installed assemblies confirmed that the PostgreSQL mounted-secret reader and POSIX engineering candidate store refuse Windows. The diagnostic exited 0. The actual CMS archive CLI rejected both protect and recover with exit 1 and produced no output file. |

The queue fixture initially failed on the system volume because the volume root is owned by TrustedInstaller. The dedicated NTFS volume resolved it. The first SCM start returned 1069 until the service identity was granted its scoped logon right. `Stop-Service` initially refused to enumerate dependents with a `0x35` ACE. The narrower direct stop command returned the service to stopped, and adding the required dependent-query bit fixed the PowerShell invocation. A diagnostic probe initially used an unsupported Python context-manager form and was rerun with explicit connection cleanup.

The verifier's SSH token had Network membership without Interactive membership. Both stock WMI classes returned access denied. A verifier-owned S4U task registration probe was denied as well. The supplemented invocation supplied live OS metadata from the registry and live service configuration and state from SCM using the same verifier token. It checked the actual installed path, service identity and stopped state. [Win32 OpenSSH WMI behavior](https://github.com/PowerShell/Win32-OpenSSH/issues/2077)

Both Python 3.14.10 and the signed diagnostic copy of Python 3.12.10 created a protected temporary directory with the special `OWNER RIGHTS` SID, which the Worker denied before taking the lock. Direct calls using a fixture with an explicit verifier SID passed grant loading and certificate validation. The supplementary wrapper set a protected DACL on the Python-created directory before any grants were written and verified the three expected principals, retaining SYSTEM and Administrators. The first supplementary attempt used PowerShell `Set-Acl`, which required unavailable `SeSecurityPrivilege` on that fixture. Applying just the DACL through the .NET filesystem API resolved it under the same token. Source, protected fixtures and product controls remained unchanged. [CPython Windows private temporary directory change](https://github.com/python/cpython/issues/118486)

## Original requirement scope

The results cover the Windows x64 management subset of R-PLT-006, R-SEC-036/040/044/047, R-DEP-003/004/006 and R-T06-004. At that revision the stock harness still required an authorized metadata and fixture setup correction. The record also supplies Windows fail-closed evidence for the POSIX-only capability boundaries.

Unattended PostgreSQL credentials (R-SEC-043/044), encrypted PostgreSQL recovery and upgrade/rollback (R-SEC-048 and R-DEP-005), authenticated remote engineer workspace journeys (R-DEP-004 and R-T06-004), and engineering drain and effect recovery (R-SEC-047 and R-DEP-006) remain outside the proven management subset. V05 rejects Windows at the legacy queue and listener, so the seeded restart is a V06 saved-state recovery check. It provides no prior native Windows management deployment to upgrade. The private service ended stopped with the original fixture pin and grant configuration restored. No live inference, model spending, additional infrastructure, database ingress, public release, cumulative regression or integration occurred.

## Installed native artifacts

The installed Worker tree matched all 21 hashes from the candidate's post-build output. The CRLF manifest SHA-256 is `B90F6191840F8D3560007A867797939CDFAB2859F78ED9666152FFC5C3353937`. The relative paths below are rooted in the installed Worker directory.

```text
0AD4406E0547AD1458F62942C998F6BB039F3613D675BE1829D5FABB04B49D90  Orchestrix.Core.dll
1B24E3F8156B027D8EA4141A22D0E33C3A38BE9197688526EF100E45532234A6  Orchestrix.Providers.Codex.dll
34A93727388400F37A74EAF8ABD1CFD213A79225A2D9BFADF372D2492B0374C7  Orchestrix.Providers.OpenAICompatible.pdb
3AD907E6F30D1B7AE19DF55EF6C784AAD94B61140C21AB49887DC28D491E8E41  Orchestrix.Worker.deps.json
6B16A41B660208F80B5D41812B8B6FEEE2FF0F2E9AEA2B7149A4B0FEDC792069  Orchestrix.Providers.OpenAICompatible.dll
726969E0259AE3DD845DEFD29F592A6780ADDB363B554416A017FFEEA0BCDD91  Orchestrix.Context.LocalFiles.pdb
746761FB7F564C097737184E88C187C67B0F8B750613CE83F5D5D57BCECA3CFC  Orchestrix.Persistence.PostgreSql.dll
7BF93249F3EBAE0A0C4F764749B17A9A194929B41B3E3AC2019CD3FF72D23A82  Orchestrix.Worker.pdb
8E8E3AB73FBB8A424BE58647427F82172D7894A75B7EA12E374CDE5C38D71BEB  Npgsql.dll
93AD1E10CEA3E4CEB9D81081B69CD69E54EEEA86FC6120F6DFB6377814FCEAE0  appsettings.Development.json
93AD1E10CEA3E4CEB9D81081B69CD69E54EEEA86FC6120F6DFB6377814FCEAE0  appsettings.json
A3B4258145CEAB490A7FF991CBBCA0EDA96F08E5A11035CF9EF35514086FFE7C  runtimes/win/lib/net10.0/System.ServiceProcess.ServiceController.dll
B34EA1F5B39A30E122F12E8A7C4FA01A7B007A38DFD6846FC50CA61368782150  Orchestrix.Context.LocalFiles.dll
B4AAD84277C120C025A443649C4E09CA20B08725ACC12EF60940786BFB8C024F  Orchestrix.Worker.runtimeconfig.json
BD650FA145E8EFEBA919CD6F7D80272CAADF19C9383DABDF8CB9F45E8F52C2DE  Orchestrix.Providers.Codex.pdb
DD362D1392FF6F55CC30F61BA189B6FC1C001788143F78C6A45E8A7A089A9F07  Orchestrix.Core.pdb
DF00F3FC43387827AD30B9751DFBB9001CE857FD4CE68DB8CD3E0079FD4B9092  Orchestrix.Worker.dll
E23269825BC9E6A1B6F93C8D89701B4D0B6D1F6EC023DAB257BBEC4D5E7240DE  Orchestrix.Persistence.PostgreSql.pdb
F1D15F304575972C2DC4A62134128F9FE52791D74A1402E4E80459CA60C0F51A  Microsoft.Extensions.Hosting.WindowsServices.dll
F8A8240BCAFAFA5540BE056FDE67DF629019A07B4BC6DD305A28FD6E650A9B78  System.ServiceProcess.ServiceController.dll
FFF7CE79218148960D7CC9212F40501FFCE87BBE1C5E74DE8F90DF5CF290AFB6  Orchestrix.Worker.exe
```

## Final stock qualification

The corrected candidate `e34b83fea684aefdfea7eb2fe90bc56e69d89b1a` was committed in an isolated local checkout, transferred as a Git bundle and fast-forwarded into the existing clean Windows checkout. The same independent verifier and service accounts, restricted service ACL, encrypted NTFS roots and certificate pins were reused. The stock harness used the existing file-based SDK and Python 3.14.10. It ran directly from the checkout under the verifier with no supplemental metadata or Python adapter.

The authorized PowerShell change preserves the exact quoted SCM image path, configured account, stopped state, exact Worker hash, two readiness and stop cycles, and CLI refusal. The registry supplies the OS metadata and PowerShell 7 queries the fixed SCM service without WMI. The protected Python change only prepares the synthetic directory with the verifier's own explicit inheritable DACL, retaining SYSTEM and Administrators. Ownership, link flags and the resulting DACL are verified before any credentials or Worker launch. Existing listener scenarios and assertions were preserved.

| Final candidate check | Outcome |
| --- | --- |
| First stock invocation | Exit 1. Queue and listener passed. The installed Worker belonged to the previous candidate and the hash comparison prevented any SCM cycle. Both artifacts embedded their respective full Git revisions. The installed tree was refreshed while the service was stopped, retaining the predecessor artifacts and manifest. An initial optional PowerShell reflection probe lacked an ASP.NET dependency. A read-only binary metadata probe directly confirmed both revisions. |
| Corrected stock invocation after artifact refresh | Exit 0. NTFS queue 3 passed, 0 failed, 0 skipped. Native listener 1 passed, 0 failed, 0 skipped. Two installed SCM start/readiness/stop cycles passed. The standalone CLI returned expected exit 5. The queue/Worker build covered seven projects with three warnings and zero errors on the first invocation, and two warnings and zero errors on the incremental rerun. The CLI build covered one project with zero warnings or errors. |
| Focused services and transport | Runner exit 0. Two seeded restarts and two starts with the replacement grant and machine leaf passed, with stop times from 255 to 304 ms. The same six negative cases were refused with SCM exit 1053. The TLS 1.3 floor refused a TLS 1.2-only client, the TLS socket was loopback-only, and the private SSH forward confirmed the exact peer, readiness, grant denial and untrusted CA failure. |
| Platform capability exclusions | Probe exit 0 for mounted PostgreSQL secret and POSIX candidate-store refusals. CMS protect and recover each returned exit 1 and produced no output. |
| Consolidated preparation tool | Native x64 `-ValidateOnly` exited 0, checked the stopped service binding and all 21 artifacts, and rejected an incorrect manifest. A disposable ACL probe verified supervisor-only staging, read-only inheritance after publication, and exact private file access. Fresh provisioning with this consolidated tool and ARM64 execution remain unverified. |
| Exact artifacts | The freshly rebuilt and installed Worker trees matched all 21 hashes. The service ended stopped, the original fixture settings and key access were restored and the checkout remained clean. |

The scoped Windows x64 management batch is closed. The requirement dispositions retain independent implementation and release obligations:

| Remaining obligation | Windows x64 disposition |
| --- | --- |
| R-SEC-043/044, R-DEP-003 | The private NTFS management grant is verified. The mounted PostgreSQL credential adapter deliberately refuses Windows. A supported unattended database credential delivery profile and evidence of purpose isolation are still required for that deployment claim. |
| R-SEC-048 and R-DEP-005 | The V06 queue snapshot survived restart. V05 rejects native Windows management, and the CMS archive adapter requires POSIX descriptor passing. Native Windows encrypted PostgreSQL recovery, upgrade/rollback and external custody were not exercised. |
| R-DEP-004, R-T06-004 | The private HTTPS tunnel and the unattended approval guard are verified. The authenticated workspace engineer CLI journey, deployed issuer and callback route remain target qualification work. |
| R-PLT-006, R-SEC-047 and R-DEP-006 | The standalone management service is verified in scope. Windows engineering artifact storage still refuses the POSIX-only path. Drain, interrupted external effects and full unattended workspace operation require separate support and evidence. |
| R-SEC-036/040 | Scoped TLS and certificate/grant replacement are verified. Windows PostgreSQL/provider transport, enforced hybrid transport and interrupted format or key migration remain separate obligations. |

No product runtime files, provider dependencies, deployed defaults or ADR decisions changed in the harness correction. The test changes remain Windows-specific. Native SCM, certificate and ACL controls stay in the existing Windows boundaries. The scoped management profile used no live inference, external model spending or database. ARM64 execution, cumulative regression, integration and release retain separate gates.

### Final artifact hashes

Worker SHA-256 `4485FB26FF75863182A25A0C49B6C9C6093E25DD95312D4BE7874A32CBA2BF17`. Standalone CLI SHA-256 `33BEAF6B6167A86CC5C653BB273B0AE4F652DB370DB94EDC9954A5AE0155380E`. CRLF Worker manifest SHA-256 `24B2F2FDE6C913CEBAD88D8A6397DFB4C9E328AB05CCD3355E43E89F2E3CA864`.

```text
2E9122C162263D78EB083CB8B0A4E4933AADBE83072CF33118633FE2FF63C555  Orchestrix.Providers.Codex.pdb
35CCD46722BB8D365670AD54C847BBFDD36EA6D5F76C89FCD16ADF0E40C6C69A  Orchestrix.Providers.Codex.dll
3AD907E6F30D1B7AE19DF55EF6C784AAD94B61140C21AB49887DC28D491E8E41  Orchestrix.Worker.deps.json
3F2FBA634B47A668B8BB1CF6EF6A83A5BF2C7B6F3CA95592718A404C6C16D22F  Orchestrix.Persistence.PostgreSql.dll
4485FB26FF75863182A25A0C49B6C9C6093E25DD95312D4BE7874A32CBA2BF17  Orchestrix.Worker.dll
55B6E526AD6F4C3404E253E91C7A555AAAE078389637953AC178E02ADA97AC30  Orchestrix.Persistence.PostgreSql.pdb
710EC7CA84B613BB6EEEA07CF7C68618C002C37225122DFF7A8034409C4A15F6  Orchestrix.Worker.exe
762E2101CB6DB713E09CEFBE90F193745E9B42AF61618F5233DC7D3B5065C7AD  Orchestrix.Worker.pdb
78C6E89D06DA33A39BE79063B1C7CFD37057350DA0AC42756AB00EF64B178FC7  Orchestrix.Providers.OpenAICompatible.pdb
8E8E3AB73FBB8A424BE58647427F82172D7894A75B7EA12E374CDE5C38D71BEB  Npgsql.dll
93AD1E10CEA3E4CEB9D81081B69CD69E54EEEA86FC6120F6DFB6377814FCEAE0  appsettings.Development.json
93AD1E10CEA3E4CEB9D81081B69CD69E54EEEA86FC6120F6DFB6377814FCEAE0  appsettings.json
A3B4258145CEAB490A7FF991CBBCA0EDA96F08E5A11035CF9EF35514086FFE7C  runtimes/win/lib/net10.0/System.ServiceProcess.ServiceController.dll
B4AAD84277C120C025A443649C4E09CA20B08725ACC12EF60940786BFB8C024F  Orchestrix.Worker.runtimeconfig.json
B6793D284D1DB7DB079F61AB0B05DB1D39B60416FA4232D0F5DF2551E2124309  Orchestrix.Context.LocalFiles.pdb
C57B7D8E531901E67F97DACD2F0F7070B4716AB7C7687D88961E522E957DD8A9  Orchestrix.Core.dll
C655C93FC220281A354F6737DB7E7D0827A362B64932550A6140B5091CAF5990  Orchestrix.Context.LocalFiles.dll
DE6A9F81BE041A09A3F685C68CD1350C16F5FCC7816A37153A70F037A933CBB9  Orchestrix.Core.pdb
E9EA2FD32E62D05301962E206464225DB48BDCE929558A2C086FB986ABDD24EE  Orchestrix.Providers.OpenAICompatible.dll
F1D15F304575972C2DC4A62134128F9FE52791D74A1402E4E80459CA60C0F51A  Microsoft.Extensions.Hosting.WindowsServices.dll
F8A8240BCAFAFA5540BE056FDE67DF629019A07B4BC6DD305A28FD6E650A9B78  System.ServiceProcess.ServiceController.dll
```
