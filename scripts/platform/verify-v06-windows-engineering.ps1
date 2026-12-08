# Run as the restricted verifier against a clean exact revision on each native architecture.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string] $Revision,
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string] $Architecture,
    [Parameter(Mandatory)][string] $StateParent,
    [Parameter(Mandatory)][string] $GitExecutable,
    [Parameter(Mandatory)][string] $OpenSsl,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string] $OpenSslSha256
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
Push-Location $root
try {
    if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -ne $Architecture -or
        [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString() -ne $Architecture) {
        throw 'Unsupported platform or emulated verification shell.'
    }
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run as the restricted verifier.'
    }
    $dotnet = (Get-Command dotnet -CommandType Application).Source
    $version = & $dotnet --version
    if ($LASTEXITCODE -ne 0 -or $version -ne '10.0.404') { throw 'Native SDK 10.0.404 is required.' }
    $rid = & $dotnet --info | Select-String '^\s*RID:\s*(win-\S+)'
    if ($LASTEXITCODE -ne 0 -or $rid.Matches.Groups[1].Value -ne "win-$Architecture") { throw 'Native SDK architecture is required.' }
    $machine = if ($Architecture -eq 'arm64') { 0xaa64 } else { 0x8664 }
    function Assert-NativeBinary($executable) {
        $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($executable))
        try {
            if ($reader.ReadUInt16() -ne 0x5a4d) { throw 'Native PE executable is required.' }
            $reader.BaseStream.Position = 0x3c
            $reader.BaseStream.Position = $reader.ReadUInt32()
            if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $machine) {
                throw 'The Windows tool binary architecture does not match the platform.'
            }
        } finally { $reader.Dispose() }
    }
    foreach ($tool in @($dotnet, $GitExecutable, $OpenSsl)) { Assert-NativeBinary $tool }
    $head = & git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $head -ne $Revision) { throw 'Unexpected revision.' }
    $status = & git status --porcelain=v1 --untracked-files=all
    if ($LASTEXITCODE -ne 0 -or $status) { throw 'Use a clean checkout.' }
    if ((Get-FileHash -LiteralPath $OpenSsl -Algorithm SHA256).Hash -ne $OpenSslSha256) { throw 'OpenSSL digest mismatch.' }
    Write-Output "revision=$Revision architecture=$Architecture"

    $fixtures = @(
        @('windows-git', 'WindowsGitChecks', @($StateParent, $GitExecutable), 'Orchestrix.Workflows.Tests'),
        @('windows-candidate-storage', 'WindowsCandidateStorageChecks', @($StateParent), 'WindowsCandidateStorageChecks'),
        @('windows-db-credential', 'WindowsDatabaseCredentialChecks', @($StateParent), 'WindowsDatabaseCredentialChecks'),
        @('windows-credential-links', 'WindowsCredentialLinkChecks', @($StateParent), 'WindowsCredentialLinkChecks')
    )
    foreach ($fixture in $fixtures) {
        $directory, $project, $parameters, $assembly = $fixture
        $source = "tests/independent/platform/$directory"
        & $dotnet build "$source/$project.csproj" -c Release -m:1 --disable-build-servers | Out-Null
        $code = $LASTEXITCODE
        Write-Output "$directory build exit=$code"
        if ($code -ne 0) { throw 'Fixture build failed.' }
        & $dotnet "$source/bin/Release/net10.0/$assembly.dll" @parameters
        $code = $LASTEXITCODE
        Write-Output "$directory execution exit=$code"
        if ($code -ne 0) { throw 'Native fixture failed.' }
    }

    $worker = Join-Path $root 'src/Orchestrix.Worker/bin/Release/net10.0/Orchestrix.Worker.dll'
    Write-Output "workerSha256=$((Get-FileHash -LiteralPath $worker -Algorithm SHA256).Hash)"
    $scratch = Join-Path $StateParent ('cms-check-' + [guid]::NewGuid().ToString('N'))
    $null = New-Item -Path $scratch -ItemType Directory
    try {
        $certificate = Join-Path $scratch 'certificate.pem'
        $key = Join-Path $scratch 'recovery-private.pem'
        $otherCertificate = Join-Path $scratch 'rotated-certificate.pem'
        $otherKey = Join-Path $scratch 'other-private.pem'
        $dump = Join-Path $scratch 'synthetic.dump'
        $cipher = Join-Path $scratch 'synthetic.cms'
        $restored = Join-Path $scratch 'restored.dump'
        $refused = Join-Path $scratch 'refused.dump'
        [IO.File]::WriteAllBytes($dump, [byte[]](0..255))
        & $OpenSsl req -x509 -newkey rsa:3072 -nodes -days 1 -subj /CN=fixture -out $certificate -keyout $key 2>$null
        if ($LASTEXITCODE -ne 0) { throw 'Synthetic certificate prerequisite failed.' }
        & $OpenSsl req -x509 -newkey rsa:3072 -nodes -days 1 -subj /CN=rotated-fixture -out $otherCertificate -keyout $otherKey 2>$null
        if ($LASTEXITCODE -ne 0) { throw 'Synthetic second key prerequisite failed.' }
        function Invoke-Archive($action, $inputFile, $outputFile, $material, $approval, $expected) {
            $receipt = & $dotnet $worker archive-windows $action --profile cms-rsa-oaep-sha256-aes256gcm-v1 `
                --input $inputFile --output $outputFile --key-material $material --approved-sha256 $approval `
                --openssl $OpenSsl --openssl-sha256 $OpenSslSha256 2>$null
            if ($LASTEXITCODE -ne $expected) { throw "CMS operation had unexpected exit code $LASTEXITCODE." }
            if ($expected -eq 0 -and $receipt -ne (Get-FileHash -LiteralPath $outputFile -Algorithm SHA256).Hash) {
                throw 'Digest receipt does not match published bytes.'
            }
        }
        $recipient = (Get-FileHash -LiteralPath $certificate -Algorithm SHA256).Hash
        Invoke-Archive protect $dump $cipher $certificate $recipient 0
        $approved = (Get-FileHash -LiteralPath $cipher -Algorithm SHA256).Hash
        Invoke-Archive recover $cipher $restored $key $approved 0
        if ((Get-FileHash -LiteralPath $dump).Hash -ne (Get-FileHash -LiteralPath $restored).Hash) {
            throw 'Restored bytes differ.'
        }
        Invoke-Archive protect $dump $cipher $certificate $recipient 1
        if ((Get-FileHash -LiteralPath $cipher).Hash -ne $approved) { throw 'Ciphertext was replaced.' }
        Invoke-Archive recover $cipher $refused $key ('0' * 64) 1
        Invoke-Archive recover $cipher $refused $otherKey $approved 1
        $tampered = Join-Path $scratch 'tampered.cms'
        $bytes = [IO.File]::ReadAllBytes($cipher)
        $index = $bytes.Length - 10
        $bytes[$index] = $bytes[$index] -bxor 1
        [IO.File]::WriteAllBytes($tampered, $bytes)
        Invoke-Archive recover $tampered $refused $key (Get-FileHash -LiteralPath $tampered).Hash 1
        if ((Test-Path -LiteralPath $refused) -or (Get-ChildItem -LiteralPath $scratch -Filter '*.cms-stage')) {
            throw 'A refused operation left a published or staged file.'
        }
        $rotated = Join-Path $scratch 'rotated.cms'
        $rotatedDump = Join-Path $scratch 'rotated.dump'
        $history = Join-Path $scratch 'historical.dump'
        Invoke-Archive protect $dump $rotated $otherCertificate (Get-FileHash -LiteralPath $otherCertificate).Hash 0
        Invoke-Archive recover $rotated $rotatedDump $otherKey (Get-FileHash -LiteralPath $rotated).Hash 0
        Invoke-Archive recover $cipher $history $key $approved 0
        if ((Get-FileHash -LiteralPath $dump).Hash -ne (Get-FileHash -LiteralPath $rotatedDump).Hash -or
            (Get-FileHash -LiteralPath $dump).Hash -ne (Get-FileHash -LiteralPath $history).Hash) {
            throw 'Rotated or historic archive recovery differs.'
        }
        Write-Output 'Windows CMS archive: 9 passed, 0 failed, 0 skipped.'
    } finally {
        Remove-Item -LiteralPath $scratch -Force -Recurse
    }
    $status = & git status --porcelain=v1 --untracked-files=all
    if ($LASTEXITCODE -ne 0 -or $status) { throw 'Checkout integrity changed.' }
    & git diff --check
    if ($LASTEXITCODE -ne 0) { throw 'Git diff check failed.' }
} finally {
    Pop-Location
}
