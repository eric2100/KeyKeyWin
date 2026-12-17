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

# Load only the tree helper. Never run the uninstaller or schedule real deletions.
$ast = [Management.Automation.Language.Parser]::ParseFile($uninstall, [ref]$null, [ref]$null)
$helper = $ast.Find({ param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq "Remove-KeyKeyInstallTree"
}, $true)
. ([scriptblock]::Create($helper.Extent.Text))
function Initialize-KeyKeyPendingFileOps {}
function New-KeyKeyProtectedQuarantineDir {
    throw [UnauthorizedAccessException]::new("Simulated denied sibling creation")
}
[void][IO.Directory]::CreateDirectory($root)
$handle = [IO.File]::Open($locked, 'CreateNew', 'Write', 'None')
try {
    $result = Remove-KeyKeyInstallTree -TargetInstallDir $root -QuarantineBaseDir $env:TEMP -SkipRebootScheduleForTest
    if ($result.InstallDirRemoved -or $result.QuarantineDir -or !(Test-Path -LiteralPath $locked)) {
        throw "Expected the locked file to reach the reboot fallback"
    }
} finally {
    $handle.Dispose()
    [IO.File]::Delete($locked)
    [IO.Directory]::Delete($root, $false)
}
Write-Output "Quarantine creation fallback passed"
