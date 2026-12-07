#Requires -Version 7.0
# Run as the supervisor on an existing disposable Windows host. Product checks use the restricted accounts.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Architecture,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Revision,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$WorkerSha256,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$BuildManifestSha256,
    [Parameter(Mandatory)][string]$NativeBuildDirectory,
    [Parameter(Mandatory)][string]$InstallDirectory,
    [Parameter(Mandatory)][string]$VerifierParent,
    [Parameter(Mandatory)][string]$ServiceParent,
    [Parameter(Mandatory)][string]$ServiceDotnet,
    [string]$VerifierUser = 'orchestrix-verifier',
    [string]$ServiceUser = 'orchestrix-service',
    [ValidateRange(1024,65535)][int]$ServicePort = 18443,
    [switch]$ValidateOnly
)
$ErrorActionPreference = 'Stop'
$runtime = [System.Runtime.InteropServices.RuntimeInformation]
if (!$IsWindows -or $runtime::OSArchitecture.ToString() -ne $Architecture -or
    $runtime::ProcessArchitecture.ToString() -ne $Architecture) {
    throw 'Native PowerShell on the selected Windows architecture is required.'
}
if (![Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Provisioning requires the disposable host supervisor.'
}

$system = [Security.Principal.SecurityIdentifier]::new('S-1-5-18')
$admins = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
$verifier = Get-LocalUser -Name $VerifierUser
$service = Get-LocalUser -Name $ServiceUser
$members = (Get-LocalGroupMember -SID $admins).SID
if (!$verifier.Enabled -or !$service.Enabled -or $verifier.SID -eq $service.SID -or
    $verifier.SID -in $members -or $service.SID -in $members) {
    throw 'Two distinct enabled nonadministrator local accounts are required.'
}

function Resolve-NativePath([string]$Path) {
    if (![IO.Path]::IsPathFullyQualified($Path) -or $Path -notmatch '^[a-zA-Z]:[\\/]' -or $Path.Substring(2).Contains(':')) {
        throw 'Use an absolute local drive path without alternate streams.'
    }
    $item = Get-Item -LiteralPath $Path -Force
    for ($node = $item; $node; $node = if ($node -is [IO.FileInfo]) { $node.Directory } else { $node.Parent }) {
        if ($node.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Provisioning paths must be free of reparse points.'
        }
    }
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($item.FullName))
    if ($drive.DriveType -ne 'Fixed' -or $drive.DriveFormat -ne 'NTFS') {
        throw 'Provisioning paths require a fixed local NTFS volume.'
    }
    $item.FullName
}

function Assert-TrustedAncestors([string]$Path, [Security.Principal.SecurityIdentifier[]]$Trusted) {
    # Match the Worker's Windows state ancestor restrictions on replacement and ownership.
    $replace = 0x50000000 -bor [int]([Security.AccessControl.FileSystemRights](
        'Delete,DeleteSubdirectoriesAndFiles,WriteAttributes,WriteExtendedAttributes,ChangePermissions,TakeOwnership'))
    for ($node = [IO.DirectoryInfo]::new($Path); $node; $node = $node.Parent) {
        $acl = [IO.FileSystemAclExtensions]::GetAccessControl($node)
        $raw = [Security.AccessControl.RawSecurityDescriptor]::new($acl.GetSecurityDescriptorBinaryForm(), 0)
        if ($raw.Owner -notin $Trusted -or $null -eq $raw.DiscretionaryAcl) {
            throw 'An ancestor has untrusted ownership or no DACL.'
        }
        foreach ($ace in $raw.DiscretionaryAcl) {
            if ($ace -isnot [Security.AccessControl.CommonAce] -or $ace.IsCallback) {
                throw 'An ancestor has an unsupported ACL entry.'
            }
            if ($ace.AceQualifier -eq 'AccessAllowed' -and $ace.SecurityIdentifier -notin $Trusted -and
                !($ace.AceFlags -band [Security.AccessControl.AceFlags]::InheritOnly) -and ($ace.AccessMask -band $replace)) {
                throw 'An ancestor can be replaced or reconfigured by an untrusted principal.'
            }
        }
    }
}

function Assert-PrivateParent([string]$Path, [Security.Principal.SecurityIdentifier]$User) {
    $trusted = @($system,$admins,$User)
    Assert-TrustedAncestors $Path $trusted
    $acl = Get-Acl -LiteralPath $Path
    $rules = $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])
    $inheritance = [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'
    if (!$acl.AreAccessRulesProtected -or $rules.Count -ne 3 -or
        @($rules.IdentityReference.Value | Sort-Object -Unique).Count -ne 3 -or
        @($rules | Where-Object {
            $_.IdentityReference -notin $trusted -or $_.AccessControlType -ne 'Allow' -or
            $_.FileSystemRights -ne 'FullControl' -or $_.InheritanceFlags -ne $inheritance -or
            $_.PropagationFlags -ne 'None'
        }).Count) {
        throw 'Each private parent must have only inheritable full control for its own user, SYSTEM and Administrators.'
    }
}

function Set-PrivateAccess([string]$Path, [Security.Principal.SecurityIdentifier[]]$Readers, [switch]$Directory) {
    if ($Directory) {
        $acl = [Security.AccessControl.DirectorySecurity]::new()
    } else {
        $acl = [Security.AccessControl.FileSecurity]::new()
    }
    $acl.SetOwner($admins)
    $acl.SetAccessRuleProtection($true,$false)
    foreach ($principal in @($system,$admins) + $Readers) {
        $rights = if ($principal -in @($system,$admins)) { 'FullControl' } elseif ($Directory) { 'ReadAndExecute' } else { 'Read' }
        if ($Directory) {
            $rule = [Security.AccessControl.FileSystemAccessRule]::new(
                $principal,$rights,'ContainerInherit,ObjectInherit','None','Allow')
        } else {
            $rule = [Security.AccessControl.FileSystemAccessRule]::new($principal,$rights,'Allow')
        }
        $acl.AddAccessRule($rule)
    }
    if ($Directory) {
        [IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]::new($Path),$acl)
    } else {
        [IO.FileSystemAclExtensions]::SetAccessControl([IO.FileInfo]::new($Path),$acl)
    }
    $actual = Get-Acl -LiteralPath $Path
    $savedRules = $actual.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])
    $expectedRules = $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])
    if (!$actual.AreAccessRulesProtected -or
        $actual.GetOwner([Security.Principal.SecurityIdentifier]) -ne $admins -or
        (Compare-Object $expectedRules $savedRules -Property IdentityReference,FileSystemRights,
            AccessControlType,InheritanceFlags,PropagationFlags,IsInherited)) {
        throw 'The private ACL was not applied as requested.'
    }
}

$nativeBuild = Resolve-NativePath $NativeBuildDirectory
$VerifierParent = Resolve-NativePath $VerifierParent
$ServiceParent = Resolve-NativePath $ServiceParent
$ServiceDotnet = Resolve-NativePath $ServiceDotnet
$installer = [Security.Principal.NTAccount]::new('NT SERVICE','TrustedInstaller').Translate(
    [Security.Principal.SecurityIdentifier])
$runtimeTrust = @($system,$admins,$installer)
Assert-TrustedAncestors (Split-Path -Parent $ServiceDotnet) $runtimeTrust
$runtimeAcl = Get-Acl -LiteralPath $ServiceDotnet
if ($runtimeAcl.GetOwner([Security.Principal.SecurityIdentifier]) -notin $runtimeTrust -or
    @($runtimeAcl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) | Where-Object {
        $_.IdentityReference -notin $runtimeTrust -and $_.AccessControlType -eq 'Allow' -and
        ($_.FileSystemRights -band ('Write,Delete,ChangePermissions,TakeOwnership'))
    }).Count) {
    throw 'The SCM .NET executable must come from a protected supervisor-managed installation.'
}
if ($VerifierParent -eq $ServiceParent -or
    $VerifierParent.StartsWith("$ServiceParent\",[StringComparison]::OrdinalIgnoreCase) -or
    $ServiceParent.StartsWith("$VerifierParent\",[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Service and verifier require separate private roots.'
}
Assert-PrivateParent $VerifierParent $verifier.SID
Assert-PrivateParent $ServiceParent $service.SID
if ($InstallDirectory -notmatch '^[a-zA-Z]:[\\/]' -or $InstallDirectory.Substring(2).Contains(':')) {
    throw 'The install directory must be absolute and local without alternate streams.'
}
$InstallDirectory = [IO.Path]::GetFullPath($InstallDirectory)
$installParent = Resolve-NativePath (Split-Path -Parent $InstallDirectory)
$InstallDirectory = Join-Path $installParent (Split-Path -Leaf $InstallDirectory)
Assert-TrustedAncestors $installParent @($system,$admins)
$serviceName = 'OrchestrixV06Verification'
$worker = Join-Path $InstallDirectory 'Orchestrix.Worker.dll'
$binding = '"{0}" "{1}" manage' -f $ServiceDotnet,$worker
$account = ".\$ServiceUser"
$public = Join-Path $VerifierParent 'v06-public'
$state = Join-Path $ServiceParent 'state'
$grants = Join-Path $ServiceParent 'grants'
$grant = Join-Path $grants 'management.frames'
$expectedBuild = Join-Path $nativeBuild 'Orchestrix.Worker.dll'
if ((Get-FileHash -LiteralPath $expectedBuild).Hash -ne $WorkerSha256) {
    throw 'The source Worker does not match the supplied native build digest.'
}
if (@(Get-ChildItem -LiteralPath $nativeBuild -Recurse -Force -Attributes ReparsePoint).Count) {
    throw 'The native build tree must be free of reparse points.'
}
$files = @(Get-ChildItem -LiteralPath $nativeBuild -Recurse -File)
$manifest = @($files | ForEach-Object {
    $relative = [IO.Path]::GetRelativePath($nativeBuild,$_.FullName).Replace('\','/')
    '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName).Hash,$relative
})
[Array]::Sort($manifest,[StringComparer]::Ordinal)
$manifestBytes = [Text.Encoding]::UTF8.GetBytes(($manifest -join "`r`n") + "`r`n")
$manifestDigest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($manifestBytes))
if ($manifestDigest -ne $BuildManifestSha256) {
    throw 'The complete source artifact inventory does not match the trusted build manifest.'
}

function Assert-InstalledArtifacts {
    $null = Resolve-NativePath $InstallDirectory
    if (@(Get-ChildItem -LiteralPath $InstallDirectory -Recurse -File).Count -ne $manifest.Count -or
        @(Get-ChildItem -LiteralPath $InstallDirectory -Recurse -Force -Attributes ReparsePoint).Count) {
        throw 'The installed artifact inventory differs from the native build.'
    }
    foreach ($entry in $manifest) {
        $digest,$relative = $entry -split '  ',2
        if ((Get-FileHash -LiteralPath (Join-Path $InstallDirectory $relative)).Hash -ne $digest) {
            throw 'An installed file differs from the native build.'
        }
    }
}

if ($ValidateOnly) {
    $installedService = Get-Service -Name $serviceName
    if ($installedService.Status -ne 'Stopped' -or $installedService.BinaryPathName -ne $binding -or
        $installedService.UserName -ne $account -or (Get-Item -LiteralPath $grant).Length -ne 130) {
        throw 'The stopped service binding or fixture grant length differs from the expected layout.'
    }
    Assert-InstalledArtifacts
    Write-Output "revision=$Revision architecture=$Architecture installedArtifacts=$($manifest.Count) workerSha256=$WorkerSha256 manifestSha256=$manifestDigest"
    return
}

if ((Get-Service -Name $serviceName -ErrorAction SilentlyContinue) -or
    @($InstallDirectory,$public,$state,$grants | Where-Object { Test-Path -LiteralPath $_ }).Count) {
    throw 'Fresh fixture paths and an unused disposable service name are required. Use -ValidateOnly for an existing setup.'
}

$tag = "Orchestrix V06 $Architecture $($Revision.Substring(0,10))"
$store = 'Cert:\LocalMachine\My'
if (Get-ChildItem $store | Where-Object { $_.FriendlyName.StartsWith("$tag ",[StringComparison]::Ordinal) }) {
    throw 'Certificate fixtures already exist for the selected candidate.'
}
$now = Get-Date
$certificateOptions = @{
    Type='Custom'; CertStoreLocation=$store; KeyAlgorithm='RSA'; KeyLength=2048
    Provider='Microsoft Software Key Storage Provider'; KeyExportPolicy='NonExportable'
    HashAlgorithm='SHA256'; KeyUsageProperty='Sign'
}
$issuer = New-SelfSignedCertificate @certificateOptions -Subject "CN=$tag CA" -FriendlyName "$tag CA" `
    -NotBefore $now.AddDays(-10) -NotAfter $now.AddDays(14) -KeyUsage CertSign,CRLSign `
    -TextExtension '2.5.29.19={critical}{text}CA=1&pathlength=0'

function Protect-MachineKey($Certificate, [Security.Principal.SecurityIdentifier[]]$Readers) {
    $rsa = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
    try {
        if ($rsa -isnot [Security.Cryptography.RSACng] -or !$rsa.Key.IsMachineKey -or
            $rsa.Key.ExportPolicy -ne [Security.Cryptography.CngExportPolicies]::None) {
            throw 'A non-exportable RSA CNG machine key is required for this fixture.'
        }
        $keyPath = Join-Path "$env:ProgramData\Microsoft\Crypto\Keys" $rsa.Key.UniqueName
        Set-PrivateAccess $keyPath $Readers
    } finally {
        if ($rsa) { $rsa.Dispose() }
    }
}

$pins = [ordered]@{}
foreach ($name in 'Good','Expired','WrongSan','ClientOnly','KeyDenied','Rotation') {
    $ip = if ($name -eq 'WrongSan') { '127.0.0.2' } else { '127.0.0.1' }
    $usage = if ($name -eq 'ClientOnly') { '1.3.6.1.5.5.7.3.2' } else { '1.3.6.1.5.5.7.3.1' }
    $start = if ($name -eq 'Expired') { $now.AddDays(-4) } else { $now.AddHours(-1) }
    $end = if ($name -eq 'Expired') { $now.AddDays(-2) } else { $now.AddDays(7) }
    $leaf = New-SelfSignedCertificate @certificateOptions -Subject "CN=$tag $name" -FriendlyName "$tag $name" `
        -Signer $issuer -NotBefore $start -NotAfter $end -KeyUsage DigitalSignature `
        -TextExtension @("2.5.29.17={text}IPAddress=$ip","2.5.29.37={text}$usage")
    $readers = switch ($name) {
        'KeyDenied' { @() }
        'Rotation' { @($service.SID) }
        default { @($verifier.SID,$service.SID) }
    }
    Protect-MachineKey $leaf @($readers | Where-Object { $_ })
    $pins[$name] = $leaf.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
    $leaf.Dispose()
}
Protect-MachineKey $issuer @()

New-Item -ItemType Directory -Path $InstallDirectory,$public,$state,$grants | Out-Null
# Source output can be written by the verifier. Publish read access only after
# the complete installed inventory matches the independently supplied digest.
Set-PrivateAccess $InstallDirectory @() -Directory
foreach ($file in $files) {
    $destination = Join-Path $InstallDirectory ([IO.Path]::GetRelativePath($nativeBuild,$file.FullName))
    $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $destination))
    Copy-Item -LiteralPath $file.FullName -Destination $destination
}
Assert-InstalledArtifacts
Set-PrivateAccess $InstallDirectory @($verifier.SID,$service.SID) -Directory

$stream = [IO.File]::Open($grant,'CreateNew','Write','None')
$stream.Dispose()
Set-PrivateAccess $grant @($service.SID)
$frames = foreach ($index in 1..2) {
    [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
}
[IO.File]::WriteAllText($grant,($frames -join "`n") + "`n",[Text.Encoding]::ASCII)
Remove-Variable frames

# Grant only the disposable account the SCM logon right, preserving the other policy entries.
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class OrchestrixV06ServiceLogon {
    [StructLayout(LayoutKind.Sequential)]
    struct ObjectAttributes {
        public int Length;
        public IntPtr RootDirectory, ObjectName;
        public int Attributes;
        public IntPtr SecurityDescriptor, SecurityQualityOfService;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct LsaString {
        public ushort Length, MaximumLength;
        public IntPtr Buffer;
    }
    [DllImport("advapi32.dll")] static extern uint LsaOpenPolicy(IntPtr system, ref ObjectAttributes attrs, uint access, out IntPtr handle);
    [DllImport("advapi32.dll")] static extern uint LsaAddAccountRights(IntPtr handle, byte[] sid, ref LsaString rights, uint count);
    [DllImport("advapi32.dll")] static extern uint LsaClose(IntPtr handle);
    [DllImport("advapi32.dll")] static extern int LsaNtStatusToWinError(uint status);
    static void Check(uint status) {
        if (status != 0) throw new Win32Exception(LsaNtStatusToWinError(status));
    }
    public static void Grant(byte[] sid) {
        var attributes = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>() };
        // POLICY_LOOKUP_NAMES | POLICY_CREATE_ACCOUNT.
        Check(LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x810, out var handle));
        const string name = "SeServiceLogonRight";
        var buffer = Marshal.StringToHGlobalUni(name);
        try {
            var right = new LsaString {
                Buffer = buffer,
                Length = (ushort)(name.Length * 2),
                MaximumLength = (ushort)((name.Length + 1) * 2)
            };
            Check(LsaAddAccountRights(handle, sid, ref right, 1));
        } finally {
            Marshal.FreeHGlobal(buffer);
            LsaClose(handle);
        }
    }
}
'@
$serviceSid = [byte[]]::new($service.SID.BinaryLength)
$service.SID.GetBinaryForm($serviceSid,0)
[OrchestrixV06ServiceLogon]::Grant($serviceSid)
$password = [Security.SecureString]::new()
try {
    foreach ($character in ('Orx!9a' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))).ToCharArray()) {
        $password.AppendChar($character)
    }
    $password.MakeReadOnly()
    Set-LocalUser -InputObject $service -Password $password
    $descriptor = 'D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x3d;;;' + $verifier.SID.Value + ')'
    New-Service -Name $serviceName -BinaryPathName $binding -StartupType Manual `
        -Credential ([PSCredential]::new($account,$password)) -SecurityDescriptorSddl $descriptor | Out-Null
} finally {
    $password.Dispose()
}
$settings = @(
    "ORCHESTRIX_MANAGEMENT_PORT=$ServicePort"
    "ORCHESTRIX_MANAGEMENT_WINDOWS_CERT_SHA256=$($pins.Good)"
    "ORCHESTRIX_MANAGEMENT_STATE_DIR=$state"
    'ORCHESTRIX_MANAGEMENT_PORTAL=disabled'
    'ORCHESTRIX_MANAGEMENT_CREDENTIAL_BACKEND=windows-file'
    "ORCHESTRIX_MANAGEMENT_WINDOWS_GRANT_FILE=$grant"
    'ORCHESTRIX_MANAGEMENT_ADMISSION=disabled'
    'ORCHESTRIX_MANAGEMENT_DISPATCH=disabled'
    'ORCHESTRIX_MANAGEMENT_PUBLICATION=disabled'
)
New-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$serviceName" `
    -Name Environment -PropertyType MultiString -Value $settings | Out-Null
[IO.File]::WriteAllText((Join-Path $public 'ca.pem'),$issuer.ExportCertificatePem() + "`n")
$issuer.Dispose()
$pins | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $public 'pins.json') -Encoding ascii
[ordered]@{revision=$Revision; architecture=$Architecture; worker=$worker; dotnet=$ServiceDotnet; port=$ServicePort; account=$account} |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $public 'service.json') -Encoding ascii
[IO.File]::WriteAllBytes((Join-Path $public 'installed-sha256.txt'),$manifestBytes)
Write-Output "revision=$Revision architecture=$Architecture installedArtifacts=$($manifest.Count) workerSha256=$WorkerSha256 manifestSha256=$manifestDigest"
