# Use the restricted native verifier and existing private NTFS and OpenSSL prerequisites.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string] $Revision,
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string] $Architecture,
    [Parameter(Mandatory)][string] $StateParent,
    [Parameter(Mandatory)][string] $OpenSsl,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string] $OpenSslSha256
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -ne $Architecture -or
    [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString() -ne $Architecture) {
    throw 'Use the designated native Windows verifier.'
}
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run as the restricted verifier.'
}
$head = & git rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -ne $Revision) { throw 'Unexpected revision.' }
$status = & git status --porcelain=v1 --untracked-files=all
if ($LASTEXITCODE -ne 0 -or $status) { throw 'Use a clean checkout.' }
$dotnet = (Get-Command dotnet -CommandType Application).Source
$sdk = & $dotnet --version
if ($LASTEXITCODE -ne 0 -or $sdk -ne '10.0.404') { throw 'SDK 10.0.404 is required.' }
function Digest($path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
if ((Digest $OpenSsl) -ne $OpenSslSha256) { throw 'OpenSSL digest mismatch.' }

$root = (New-Item -Path (Join-Path $StateParent ('cms-rotation-' + [guid]::NewGuid().ToString('N'))) -ItemType Directory).FullName
try {
    $stage = (New-Item -Path (Join-Path $root 'stage') -ItemType Directory).FullName
    $output = Join-Path $root 'build'
    & $dotnet build src/Orchestrix.Worker/Orchestrix.Worker.csproj -c Release -m:1 --artifacts-path $output -p:NuGetAudit=true -p:NuGetAuditMode=all | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Worker build failed.' }
    $worker = Join-Path $output 'bin/Orchestrix.Worker/release/Orchestrix.Worker.dll'
    $oldKey = Join-Path $root 'old-key.pem'
    $oldCert = Join-Path $root 'old-cert.pem'
    $newKey = Join-Path $root 'new-key.pem'
    $newCert = Join-Path $root 'new-cert.pem'
    & $OpenSsl req -x509 -newkey rsa:3072 -nodes -days 1 -subj /CN=fixture-old -out $oldCert -keyout $oldKey 2>$null
    if ($LASTEXITCODE -ne 0) { throw 'Old synthetic recipient creation failed.' }
    & $OpenSsl req -x509 -newkey rsa:3072 -nodes -days 1 -subj /CN=fixture-new -out $newCert -keyout $newKey 2>$null
    if ($LASTEXITCODE -ne 0) { throw 'New synthetic recipient creation failed.' }
    $oldDer = Join-Path $root 'old.der'
    & $OpenSsl pkey -in $oldKey -pubout -outform DER -out $oldDer
    if ($LASTEXITCODE -ne 0) { throw 'Old public identity derivation failed.' }

    $plain = Join-Path $root 'payload'
    [IO.File]::WriteAllBytes($plain, [byte[]](0..255))
    $archive = Join-Path $root 'historic.cms'
    $plan = Join-Path $root 'plan.json'
    $profile = 'cms-rsa-oaep-sha256-aes256gcm-v1'
    $native = @('--openssl', $OpenSsl, '--openssl-sha256', $OpenSslSha256)
    function Archive($expected, $action, $inputPath, $outputPath, $material, $pin) {
        $arguments = @('archive-windows', $action, '--profile', $profile, '--input', $inputPath, '--output', $outputPath,
            '--key-material', $material, '--approved-sha256', $pin) + $native
        $value = & $dotnet $worker @arguments 2>$null
        if ($LASTEXITCODE -ne $expected) { throw 'Unexpected archive exit.' }
        return $value
    }
    $null = Archive 0 protect $plain $archive $oldCert (Digest $oldCert)
    $historical = Digest $archive
    $planFields = @{
        version = 1; profile = $profile; purpose = 'runtime-state'
        sourceCiphertextSha256 = $historical; sourcePlaintextSha256 = (Digest $plain)
        previousKeySpkiSha256 = (Digest $oldDer); replacementCertificateSha256 = (Digest $newCert)
    }
    [IO.File]::WriteAllText($plan, ($planFields | ConvertTo-Json -Compress))
    $planPin = Digest $plan
    function Rotate($expected, $mode, $key, $replacement = $null) {
        $arguments = @('archive-windows', $mode, '--scratch', $stage, '--plan', $plan, '--source', $archive,
            '--replacement-certificate', $newCert, '--recovery-key', $key, '--approved-plan-sha256', $planPin) + $native
        if ($null -ne $replacement) { $arguments += @('--approved-replacement-sha256', $replacement) }
        $value = & $dotnet $worker @arguments 2>$null
        if ($LASTEXITCODE -ne $expected) { throw 'Unexpected rotation exit.' }
        return $value
    }
    $candidate = Join-Path $stage 'replacement.cms'
    $stagedReceipt = Join-Path $stage 'staged.json'
    $verifiedReceipt = Join-Path $stage 'verified.json'
    $null = Rotate 1 rotate-stage $newKey
    if (Test-Path -LiteralPath $candidate) { throw 'Wrong old key created ciphertext.' }
    Write-Output 'PASS unrelated old key refused.'

    $stageOutput = Rotate 0 rotate-stage $oldKey
    $replacement = Digest $candidate
    if ($stageOutput -cne "staged $replacement" -or (Rotate 0 rotate-stage $oldKey) -cne $stageOutput -or
        !(Test-Path -LiteralPath $stagedReceipt) -or (Test-Path -LiteralPath $verifiedReceipt)) { throw 'Incorrect stage replay.' }
    Write-Output 'PASS stage and restart preserve exact ciphertext.'

    $locked = [IO.File]::Open((Join-Path $stage 'rotation.lock'), 'Open', 'Read', 'None')
    try { $null = Rotate 1 rotate-stage $oldKey } finally { $locked.Dispose() }
    if ((Digest $candidate) -ne $replacement) { throw 'Concurrent rotation replaced bytes.' }
    Write-Output 'PASS concurrent rotation refused.'

    Move-Item -LiteralPath $stagedReceipt -Destination (Join-Path $root 'original-stage-receipt')
    $null = Rotate 1 rotate-stage $oldKey
    $null = Rotate 1 rotate-confirm $oldKey $replacement
    $null = Rotate 1 rotate-confirm $newKey ('0' * 64)
    if (Test-Path -LiteralPath $verifiedReceipt) { throw 'Unauthorized confirmation recorded authority.' }
    Write-Output 'PASS interruption refuses unconfirmed progress and wrong replacement identity.'

    $confirm = Rotate 0 rotate-confirm $newKey $replacement
    if ($confirm -cne "verified $replacement" -or (Rotate 0 rotate-confirm $newKey $replacement) -cne $confirm -or
        (Digest $candidate) -ne $replacement -or !(Test-Path -LiteralPath $stagedReceipt) -or
        @(Get-ChildItem -LiteralPath $stage -Filter '*.private').Count -ne 0) { throw 'Confirmation replay differs.' }
    Write-Output 'PASS exact independently pinned confirmation and replay.'

    [IO.File]::AppendAllText($verifiedReceipt, 'invalid')
    $null = Rotate 1 rotate-confirm $newKey $replacement
    if ((Digest $candidate) -ne $replacement) { throw 'Corrupt progress changed ciphertext.' }
    Write-Output 'PASS corrupt progress refused.'

    $history = Join-Path $root 'history'
    $recovered = Join-Path $root 'recovered'
    $null = Archive 0 recover $archive $history $oldKey $historical
    $null = Archive 0 recover $candidate $recovered $newKey $replacement
    $null = Archive 1 recover $candidate (Join-Path $root 'refused') $oldKey $replacement
    if ((Digest $history) -ne (Digest $plain) -or (Digest $recovered) -ne (Digest $plain) -or
        (Digest $archive) -ne $historical -or (Test-Path -LiteralPath (Join-Path $root 'refused'))) { throw 'Custody history mismatch.' }
    Write-Output 'PASS replacement and historical recovery remain distinct.'
    Write-Output 'Windows CMS rotation: 7 passed, 0 failed, 0 skipped.'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
