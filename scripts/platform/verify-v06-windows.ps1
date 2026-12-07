# Run in native PowerShell 7 as the designated unprivileged test identity.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Revision,
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Architecture,
    [Parameter(Mandatory)][string]$StateParent,
    [Parameter(Mandatory)][string]$CaPem,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$Good,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$Expired,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$WrongSan,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ClientOnly,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$KeyDenied,
    [Parameter(Mandatory)][string]$ServiceWorker,
    [Parameter(Mandatory)][string]$ServiceDotnet,
    [Parameter(Mandatory)][string]$ServiceAccount,
    [Parameter(Mandatory)][ValidateRange(1024,65535)][int]$ServicePort
)
$ErrorActionPreference = 'Stop'
$info = [System.Runtime.InteropServices.RuntimeInformation]
if (!$IsWindows -or $info::OSArchitecture.ToString().ToLowerInvariant() -ne $Architecture -or
    $info::ProcessArchitecture.ToString().ToLowerInvariant() -ne $Architecture) {
    throw 'The requested native Windows OS and PowerShell architecture are required.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if ([Security.Principal.WindowsPrincipal]::new($identity).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run the checks as the designated unprivileged verification identity.'
}
function Invoke-Checked([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command exited $LASTEXITCODE" }
}

$StateParent = (Resolve-Path -LiteralPath $StateParent).Path
$CaPem = (Resolve-Path -LiteralPath $CaPem).Path
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    $actual = Invoke-Checked git @('rev-parse','HEAD')
    $dirty = Invoke-Checked git @('status','--porcelain=v1')
    if ($actual -cne $Revision -or $dirty) { throw 'A clean exact revision is required.' }
    $sdk = Invoke-Checked dotnet @('--version')
    if ($sdk -ne '10.0.404') { throw 'The pinned native .NET SDK is required.' }
    Write-Output "revision=$actual host=$Architecture sdk=$sdk"
    Invoke-Checked dotnet @('--info')
    Invoke-Checked python @('--version')
    $os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    Write-Output "os=$($os.ProductName) version=$([Environment]::OSVersion.Version) build=$($os.CurrentBuildNumber).$($os.UBR)"

    $fixture = 'tests/independent/platform/windows-queue'
    Invoke-Checked dotnet @('build', "$fixture/WindowsQueueChecks.csproj", '-m:1', '-c', 'Release',
        '--disable-build-servers')
    Invoke-Checked dotnet @("$fixture/bin/Release/net10.0/WindowsQueueChecks.dll", $StateParent)
    $worker = 'src/Orchestrix.Worker/bin/Release/net10.0/Orchestrix.Worker.dll'
    Get-FileHash -Algorithm SHA256 -LiteralPath $worker
    Invoke-Checked python @('-I','-B',"$fixture/windows-listener.py",'--arch',$Architecture,'--worker',$worker,
        '--parent',$StateParent,'--ca',$CaPem,'--pin',$Good,'--expired',$Expired,'--wrong-san',$WrongSan,
        '--client-only',$ClientOnly,'--key-denied',$KeyDenied)
    # The supervisor provisions this disposable service with admission, dispatch and publication disabled.
    $name = 'OrchestrixV06Verification'
    $service = Get-Service -Name $name
    $serviceWorkerPath = (Resolve-Path -LiteralPath $ServiceWorker).Path
    $serviceDotnetPath = (Resolve-Path -LiteralPath $ServiceDotnet).Path
    $binding = '"{0}" "{1}" manage' -f $serviceDotnetPath, $serviceWorkerPath
    if (!$service -or $service.BinaryPathName -ne $binding -or $service.Status -ne 'Stopped' -or
        $service.UserName -ne $ServiceAccount -or $ServiceAccount -match '^(LocalSystem|NT AUTHORITY\\)') {
        throw 'The pinned and stopped disposable service under the designated separate account is required.'
    }
    $artifactHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $worker).Hash
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $serviceWorkerPath).Hash -ne $artifactHash) {
        throw 'The installed service artifact does not match the exact native build.'
    }
    $probe = @'
import ssl, sys, time, urllib.request
url = f"https://127.0.0.1:{int(sys.argv[1])}/health/ready"
context = ssl.create_default_context(cafile=sys.argv[2])
client = urllib.request.build_opener(urllib.request.ProxyHandler({}), urllib.request.HTTPSHandler(context=context))
for _ in range(30):
    try:
        with client.open(url, timeout=2) as status:
            if status.status == 200:
                sys.exit(0)
    except OSError:
        time.sleep(1)
sys.exit(1)
'@
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        try {
            Start-Service -Name $name
            Invoke-Checked python @('-I','-B','-c',$probe,"$ServicePort",$CaPem)
        } finally {
            $current = Get-Service -Name $name
            if ($current.Status -ne 'Stopped') { Stop-Service -Name $name }
            (Get-Service -Name $name).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(25))
        }
    }
    Write-Output 'Native SCM service identity, TLS readiness, stop and restart checks passed.'
    $cli = 'tools/OrchestrixCli'
    Invoke-Checked dotnet @('build', "$cli/OrchestrixCli.csproj", '-c', 'Release', '-m:1', '--disable-build-servers')
    Get-FileHash -Algorithm SHA256 -LiteralPath "$cli/bin/Release/net10.0/OrchestrixCli.dll"
    '' | & dotnet "$cli/bin/Release/net10.0/OrchestrixCli.dll" --origin https://127.0.0.1:8443 `
        --workspace 00000000-0000-4000-8000-000000000001 --token-stdin --json candidate approve
    if ($LASTEXITCODE -ne 5) { throw 'Standalone CLI did not refuse noninteractive approval.' }
    Write-Output 'Native Windows queue, TLS, and standalone CLI checks completed.'
} finally {
    Pop-Location
}
