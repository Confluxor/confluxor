# Run as the restricted native verifier with an existing private NTFS parent.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string] $Revision,
    [Parameter(Mandatory)][string] $Worker,
    [Parameter(Mandatory)][string] $StateParent,
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string] $Architecture
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -ne $Architecture -or
    [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString() -ne $Architecture) {
    throw 'Use the designated native Windows verifier.'
}
$dotnet = (Get-Command dotnet -CommandType Application).Source
$sdk = & $dotnet --version
if ($LASTEXITCODE -ne 0 -or $sdk -ne '10.0.404') { throw 'SDK 10.0.404 is required.' }
$revision = & git rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $revision -ne $Revision) { throw 'Unexpected revision.' }
$root = Join-Path $StateParent ('cutoff-fixture-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -Path $root -ItemType Directory
try {
    function Digest($path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
    function Cutoff($expected, [string[]] $arguments) {
        $output = & $dotnet $Worker cutoff-windows @arguments 2>$null
        if ($LASTEXITCODE -ne $expected) { throw 'Unexpected cutoff exit.' }
        if ($expected -eq 0 -and (@($output).Count -ne 1 -or $output -notmatch '^[0-9a-f]{64}$')) { throw 'Invalid receipt.' }
        return $output
    }
    $queue = (New-Item -Path (Join-Path $root 'original-queue') -ItemType Directory).FullName
    $candidates = (New-Item -Path (Join-Path $root 'original-candidates') -ItemType Directory).FullName
    $restored = (New-Item -Path (Join-Path $root 'restored') -ItemType Directory).FullName
    $pack = (New-Item -Path (Join-Path $root 'cutoff') -ItemType Directory).FullName
    $lock = Join-Path $queue 'management.lock'
    $snapshot = Join-Path $queue 'tasks-v1.json'
    $artifact = ('a' * 64) + '.json'
    [IO.File]::WriteAllBytes($lock, [byte[]] @())
    [IO.File]::WriteAllText($snapshot, '{"fixture":"durable-queue"}')
    [IO.File]::WriteAllText((Join-Path $candidates $artifact), '{"fixture":"candidate"}')
    $tar = Join-Path $root 'runtime-state.tar'
    $capture = @('capture-state','--queue-directory',$queue,'--candidate-directory',$candidates,'--output',$tar)
    $locked = [IO.File]::Open($lock, 'Open', 'ReadWrite', 'None')
    try { $null = Cutoff 1 $capture } finally { $locked.Dispose() }
    if (Test-Path -LiteralPath $tar) { throw 'A live queue left an archive.' }
    $plain = Cutoff 0 $capture
    if ($plain -ne (Digest $tar)) { throw 'Captured bytes differ.' }
    $restore = @('restore-state','--input',$tar,'--approved-sha256',$plain,'--destination',$restored)
    $bad = $restore.Clone()
    $bad[4] = '0' * 64
    $null = Cutoff 1 $bad
    if ((Get-ChildItem -LiteralPath $restored -Force)) { throw 'Digest rejection modified the staging root.' }
    if ((Cutoff 0 $restore) -ne $plain -or
        (Digest (Join-Path $restored 'queue/tasks-v1.json')) -ne (Digest $snapshot) -or
        (Digest (Join-Path $restored "candidates/$artifact")) -ne (Digest (Join-Path $candidates $artifact))) {
        throw 'Restored state differs.'
    }
    $null = Cutoff 1 $restore
    [IO.File]::WriteAllText((Join-Path $pack 'database.cms'), 'synthetic database ciphertext placeholder')
    [IO.File]::WriteAllText((Join-Path $pack 'runtime-state.cms'), 'synthetic state ciphertext placeholder')
    $release = Join-Path $pack 'release.zip'
    [IO.File]::WriteAllText($release, 'synthetic release placeholder')
    $description = Join-Path $root 'description.json'
    $migration = 'src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/portable.1035__authority_allowed_evidence.sql'
    @{
        version = 1
        revision = $revision
        cutoffUtc = [DateTimeOffset]::UtcNow.ToString('o')
        lineage = 'portableV1'
        latestMigration = 1035
        migrationSha256 = (Digest $migration)
        releaseSha256 = (Digest $release)
    } | ConvertTo-Json -Compress | Set-Content -LiteralPath $description -Encoding utf8NoBOM
    $seal = @('seal','--directory',$pack,'--descriptor',$description)
    $manifest = Cutoff 0 $seal
    $null = Cutoff 1 $seal
    $null = Cutoff 1 @('verify','--directory',$pack,'--approved-sha256',('0' * 64))
    $verify = @('verify','--directory',$pack,'--approved-sha256',$manifest)
    if ((Cutoff 0 $verify) -ne $manifest) { throw 'Wrong cutoff identity.' }
    [IO.File]::AppendAllText((Join-Path $pack 'database.cms'), 'tampered')
    $null = Cutoff 1 $verify
    Write-Output 'Windows cutoff: 10 passed, 0 failed, 0 skipped.'
} finally {
    Remove-Item -LiteralPath $root -Force -Recurse
}
