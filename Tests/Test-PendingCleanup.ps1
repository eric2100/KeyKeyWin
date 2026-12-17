$ErrorActionPreference = "Stop"
$uninstall = Join-Path $PSScriptRoot "..\Packaging\Windows\Uninstall-KeyKeyWin.ps1"
$root = Join-Path ([IO.Path]::GetTempPath()) ("KeyKeyWin-PendingDelete-" + [guid]::NewGuid().ToString("N"))
$locked = Join-Path $root "locked-0-KeyKeyTSF64.dll.pending"
$free = Join-Path $root "locked-1-KeyKey.db.pending"
$other = Join-Path $root "unrelated.txt"
[void][IO.Directory]::CreateDirectory($root)
try {
    foreach ($path in $locked, $free, $other) { [IO.File]::WriteAllText($path, "test") }
    $rejected = $false
    try { & $uninstall -CleanupPendingDir $root }
    catch { $rejected = $_.Exception.Message -like "Unexpected entry*" }
    if (!$rejected -or @(Get-ChildItem -LiteralPath $root).Count -ne 3) { throw "Unsafe cleanup" }
    [IO.File]::Delete($other)
    $handle = [IO.File]::Open($locked, 'Open', 'Read', 'None')
    try {
        $failed = $false
        try { & $uninstall -CleanupPendingDir $root }
        catch { $failed = $true }
        if (!$failed -or !(Test-Path -LiteralPath $locked) -or (Test-Path -LiteralPath $free)) {
            throw "Expected only the locked file to remain"
        }
    } finally { $handle.Dispose() }
    & $uninstall -CleanupPendingDir $root
    if (Test-Path -LiteralPath $root) { throw "Quarantine still present" }
    Write-Output "Quarantine cleanup passed"
} finally {
    foreach ($path in $locked, $free, $other) { if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) } }
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $false) }
}
