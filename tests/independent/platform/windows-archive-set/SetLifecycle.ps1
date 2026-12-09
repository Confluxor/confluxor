# Run from the exact candidate as the restricted native verifier in an existing private NTFS directory.
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string] $Revision,
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string] $Architecture,
    [Parameter(Mandatory)][string] $StateParent,
    [Parameter(Mandatory)][string] $OpenSsl,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string] $OpenSslSha256
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$runtime = [Runtime.InteropServices.RuntimeInformation]
$user = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$IsWindows -or $runtime::OSArchitecture.ToString() -ne $Architecture -or
    $runtime::ProcessArchitecture.ToString() -ne $Architecture -or
    $user.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Wrong native verifier.' }
if ((& git rev-parse HEAD) -ne $Revision -or $LASTEXITCODE -ne 0) { throw 'Wrong candidate.' }
$status = & git status --porcelain=v1 --untracked-files=all
if ($LASTEXITCODE -ne 0 -or $status) { throw 'Use a clean candidate.' }
function Digest($Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
if ((Digest $OpenSsl) -cne $OpenSslSha256) { throw 'Wrong OpenSSL.' }
$dotnet = (Get-Command dotnet -CommandType Application).Source
if ((& $dotnet --version) -ne '10.0.404' -or $LASTEXITCODE -ne 0) { throw 'Wrong SDK.' }
$root = (New-Item -Path (Join-Path $StateParent ('archive-set-' + [guid]::NewGuid().ToString('N'))) -ItemType Directory).FullName
try {
    $inventory = (New-Item -Path (Join-Path $root 'inventory') -ItemType Directory).FullName
    $build = Join-Path $root 'build'
    & $dotnet build src/Orchestrix.Worker/Orchestrix.Worker.csproj -c Release -m:1 --artifacts-path $build | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Worker build failed.' }
    $worker = Join-Path $build 'bin/Orchestrix.Worker/release/Orchestrix.Worker.dll'
    $set = [guid]::NewGuid()
    function Material($Name, $Epoch) {
        $key = Join-Path $root "$Name.key"
        $cert = Join-Path $root "$Name.pem"
        $spki = Join-Path $root "$Name.der"
        & $OpenSsl req -x509 -newkey rsa:3072 -nodes -days 1 -subj "/CN=$Name" -out $cert -keyout $key 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Synthetic certificate creation failed.' }
        & $OpenSsl pkey -in $key -pubout -outform DER -out $spki
        if ($LASTEXITCODE -ne 0) { throw 'Synthetic key identity failed.' }
        @{ key=$key; cert=$cert; writer=@{ epoch=$Epoch; certificate=(Digest $cert); reader=(Digest $spki) } }
    }
    function Approve($Action, $Fields) {
        $body = @{ version=1; set=$set; action=$Action } + $Fields
        $path = Join-Path $root ([guid]::NewGuid().ToString('N') + '.json')
        [IO.File]::WriteAllText($path, ($body | ConvertTo-Json -Depth 6 -Compress))
        @{ action=$Action; path=$path; pin=(Digest $path) }
    }
    function Invoke-Set($Expected, $Plan, $Settings) {
        $options = @('archive-windows', $Plan.action, '--root', $inventory, '--approval', $Plan.path,
            '--approved-sha256', $Plan.pin, '--openssl', $OpenSsl, '--openssl-sha256', $OpenSslSha256) + $Settings
        $output = & $dotnet $worker @options 2>$null
        if ($LASTEXITCODE -ne $Expected) { throw "Unexpected exit for $($Plan.action)." }
        $output
    }
    $old = Material old 1
    $next = Material replacement 2
    $null = Invoke-Set 0 (Approve set-init @{writer=$old.writer}) @('--certificate', $old.cert)
    $payload = Join-Path $root 'payload'
    [IO.File]::WriteAllBytes($payload, [byte[]](0..127))
    $ids = @([guid]::NewGuid(), [guid]::NewGuid())
    $retention = [DateTimeOffset]::UtcNow.AddHours(1).ToUnixTimeSeconds()
    foreach ($id in $ids) {
        $write = Approve set-write @{archive=$id; epoch=1; plaintext=(Digest $payload); retainUntil=$retention}
        $result = Invoke-Set 0 $write @('--certificate', $old.cert, '--source', $payload)
        if ($result -cne (Invoke-Set 0 $write @('--certificate', $old.cert, '--source', $payload))) { throw 'Write replay changed.' }
    }
    Write-Output 'PASS two exact source archives and write replay'
    $begin = Approve set-begin @{epoch=1; writer=$next.writer}
    $gate = [IO.File]::Open((Join-Path $inventory 'archive-set-v1.lock'), 'Open', 'Read', 'None')
    try { $null = Invoke-Set 1 $begin @('--certificate', $next.cert) } finally { $gate.Dispose() }
    $null = Invoke-Set 0 $begin @('--certificate', $next.cert)
    $null = Invoke-Set 1 (Approve set-begin @{epoch=1; writer=$next.writer}) @('--certificate', $next.cert)
    $blocked = Approve set-write @{archive=[guid]::NewGuid(); epoch=1; plaintext=(Digest $payload); retainUntil=$retention}
    $null = Invoke-Set 1 $blocked @('--certificate', $old.cert, '--source', $payload)
    Write-Output 'PASS exclusive rotation and old writer fencing'
    $seal = $null
    foreach ($id in $ids) {
        $stage = Approve set-stage @{archive=$id; rotation=$begin.pin}
        $first = Invoke-Set 0 $stage @('--key', $old.key, '--certificate', $next.cert)
        if ($first -cne (Invoke-Set 0 $stage @('--key', $old.key, '--certificate', $next.cert))) { throw 'Stage replay changed.' }
        $ciphertext = Digest (Join-Path $inventory ($id.ToString('N') + '.2.cms'))
        $confirm = Approve set-confirm @{archive=$id; rotation=$begin.pin; ciphertext=$ciphertext}
        $null = Invoke-Set 1 $confirm @('--key', $old.key)
        $seal = (Invoke-Set 0 $confirm @('--key', $next.key)).Split()[-1]
        if ($id -eq $ids[0]) {
            $null = Invoke-Set 1 (Approve set-activate @{rotation=$begin.pin; inventory=$seal}) @()
        }
    }
    $null = Invoke-Set 0 (Approve set-activate @{rotation=$begin.pin; inventory=$seal}) @()
    Write-Output 'PASS activation requires complete and independently confirmed inventory'
    $fresh = Approve set-write @{archive=[guid]::NewGuid(); epoch=2; plaintext=(Digest $payload); retainUntil=$retention}
    $null = Invoke-Set 0 $fresh @('--certificate', $next.cert, '--source', $payload)
    $null = Invoke-Set 0 (Approve set-withdraw @{epoch=1; reader=$old.writer.reader}) @()
    $historic = Digest (Join-Path $inventory ($ids[0].ToString('N') + '.1.cms'))
    $destination = Join-Path $root 'historical'
    $binding = @{archive=$ids[0]; epoch=1; ciphertext=$historic; destination=$destination}
    $null = Invoke-Set 1 (Approve set-recover ($binding + @{historical=$false})) @('--key', $old.key, '--destination', $destination)
    $null = Invoke-Set 0 (Approve set-recover ($binding + @{historical=$true})) @('--key', $old.key, '--destination', $destination)
    if ((Digest $destination) -cne (Digest $payload)) { throw 'Recovered data differs.' }
    $null = Invoke-Set 1 (Approve set-retire @{epoch=1; reader=$old.writer.reader}) @()
    Write-Output 'PASS new writer, old-reader withdrawal, historical recovery and retention refusal'
    Write-Output 'Windows archive set: 4 passed, 0 failed, 0 skipped.'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
