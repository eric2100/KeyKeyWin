<#
.SYNOPSIS
    Unregisters and removes KeyKey for Windows 11 (TSF).
.PARAMETER CleanupPendingDir
    Retry one quarantine after applications release the files, without uninstalling again.
#>
[CmdletBinding()]
param(
    [string]$InstallDir = "$env:ProgramFiles\KeyKeyWin",
    [switch]$NoElevate,
    [string]$TargetUserSid = "",
    [string]$TargetUserAppData = "",
    [switch]$SkipLanguageListUpdate,
    [switch]$RemoveUserData,
    [string]$QuietSelfExe = "",
    [string]$QuarantineRoot = "",
    [ValidateNotNullOrEmpty()][string]$CleanupPendingDir
)

$ErrorActionPreference = "Stop"

if ($PSBoundParameters.ContainsKey('CleanupPendingDir')) {
    if ($PSBoundParameters.Count -ne 1) { throw 'Use -CleanupPendingDir on its own.' }
    $dir = Get-Item -LiteralPath $CleanupPendingDir -Force
    if ($dir -isnot [IO.DirectoryInfo] -or $dir.Name -notmatch '^KeyKeyWin-PendingDelete-[0-9a-f]{32}$') {
        throw 'Expected a KeyKey quarantine directory.'
    }
    for ($ancestor = $dir; $ancestor; $ancestor = $ancestor.Parent) {
        if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing a reparse point.' }
    }
    $items = @(Get-ChildItem -LiteralPath $dir.FullName -Force)
    foreach ($item in $items) {
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $item.Name -notmatch '^locked-[0-9]+-.+\.pending$') {
            throw 'Unexpected entry in quarantine. No files removed.'
        }
    }
    foreach ($item in $items) {
        try { [IO.File]::Delete($item.FullName) }
        catch { Write-Warning "Could not remove $($item.FullName): $_" }
    }
    # Fail if a file remains or a new entry appeared.
    [IO.Directory]::Delete($dir.FullName, $false)
    return
}

$tipClsid = "{B87C6A12-3D49-4B7E-9A51-7F2B4E91C101}"
$tipProfileGuid = "{B87C6A12-3D49-4B7E-9A51-7F2B4E91C102}"
$tipIdHk = "0C04:$tipClsid$tipProfileGuid"
$tipIdTw = "0404:$tipClsid$tipProfileGuid"
$msQuickHkTip = "0404:{531FDEBF-9B4C-4A43-A2AA-960E8FCDC732}{6024B45F-5C54-11D4-B921-0080C882687E}"
$msBopomofoTip = "0404:{B115690A-EA02-48D5-A231-E3578D2FDF80}{B2F9C502-1742-11D4-9790-0080C882687E}"

if (-not ("KeyKeyWinNative.InputTipInterop" -as [type])) {
    Add-Type -Namespace "KeyKeyWinNative" -Name "InputTipInterop" -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("input.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
public static extern bool InstallLayoutOrTip(string psz, uint dwFlags);

[System.Runtime.InteropServices.DllImport("input.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
public static extern bool InstallLayoutOrTipUserReg(
    string pszUserReg,
    string pszSystemReg,
    string pszSoftwareReg,
    string psz,
    uint dwFlags);
"@
}

$tsfInteropCs = Join-Path $PSScriptRoot "TsfHotSwapInterop.cs"
if (-not (Test-Path -LiteralPath $tsfInteropCs)) {
    $repoInteropCand = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot "..\..\WindowsModern\Installer\TsfHotSwapInterop.cs"))
    if (Test-Path -LiteralPath $repoInteropCand) {
        $tsfInteropCs = $repoInteropCand
    }
}
if (-not (Test-Path -LiteralPath $tsfInteropCs)) {
    throw "Missing required TsfHotSwapInterop.cs alongside Uninstall-KeyKeyWin.ps1 ('$PSScriptRoot')."
}
if (-not ("KeyKeyWinNative.TsfHotSwapInterop" -as [type])) {
    Add-Type -Path $tsfInteropCs
}

function Resolve-RoamingAppDataForSid {
    param(
        [string]$Sid
    )
    if ([string]::IsNullOrWhiteSpace($Sid)) {
        return $null
    }

    $callerTokenSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $isSameSid = [string]::Equals($Sid, $callerTokenSid, [StringComparison]::OrdinalIgnoreCase)
    $userScopedVars = if ($isSameSid) {
        @('USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'HOME', 'TEMP', 'TMP')
    } else {
        @('USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'HOME', 'HOMEDRIVE', 'HOMEPATH', 'USERNAME', 'TEMP', 'TMP')
    }
    $rawProfilePath = $null
    $hklm64 = $null
    $profRegKey = $null
    try {
        $hklm64 = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64)
        $profRegKey = $hklm64.OpenSubKey("SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$Sid", $false)
        if ($profRegKey) {
            $rawProfilePath = [string]$profRegKey.GetValue(
                "ProfileImagePath", $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        }
    } finally {
        if ($profRegKey) { $profRegKey.Dispose() }
        if ($hklm64) { $hklm64.Dispose() }
    }
    if ([string]::IsNullOrWhiteSpace($rawProfilePath)) {
        return $null
    }

    $expandedProfile = [regex]::Replace(
        $rawProfilePath,
        '%([^%]+)%',
        [System.Text.RegularExpressions.MatchEvaluator]{
            param($m)
            $varName = $m.Groups[1].Value
            if ($userScopedVars -contains $varName.ToUpperInvariant()) {
                return $m.Value
            }
            $val = [Environment]::GetEnvironmentVariable($varName)
            if ($null -ne $val) { return $val }
            return $m.Value
        }
    )
    if ([string]::IsNullOrWhiteSpace($expandedProfile) -or
        ($expandedProfile -match '%') -or
        ($expandedProfile -notmatch '^([A-Za-z]:[\\/]|\\\\[^\\/])')) {
        return $null
    }

    $candidateAppData = $null
    $usfRegKey = [Microsoft.Win32.Registry]::Users.OpenSubKey(
        "$Sid\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", $false)
    if ($null -eq $usfRegKey -and $isSameSid) {
        $usfRegKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey(
            "Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", $false)
    }
    try {
        if ($usfRegKey) {
            $rawAppData = [string]$usfRegKey.GetValue(
                "AppData", $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            if (-not [string]::IsNullOrWhiteSpace($rawAppData)) {
                $expandedAppData = [regex]::Replace(
                    $rawAppData,
                    '%([^%]+)%',
                    [System.Text.RegularExpressions.MatchEvaluator]{
                        param($m)
                        $varName = $m.Groups[1].Value
                        if ([string]::Equals($varName, 'USERPROFILE', [StringComparison]::OrdinalIgnoreCase)) {
                            return $expandedProfile
                        }
                        if ($userScopedVars -contains $varName.ToUpperInvariant()) {
                            return $m.Value
                        }
                        $val = [Environment]::GetEnvironmentVariable($varName)
                        if ($null -ne $val) { return $val }
                        return $m.Value
                    }
                )
                if (-not [string]::IsNullOrWhiteSpace($expandedAppData) -and
                    ($expandedAppData -notmatch '%') -and
                    ($expandedAppData -match '^([A-Za-z]:[\\/]|\\\\[^\\/])') -and
                    (Test-Path -LiteralPath $expandedAppData)) {
                    $candidateAppData = $expandedAppData
                }
            }
        }
    } finally {
        if ($usfRegKey) { $usfRegKey.Dispose() }
    }

    if ([string]::IsNullOrWhiteSpace($candidateAppData)) {
        $fallbackAppData = Join-Path $expandedProfile "AppData\Roaming"
        if (Test-Path -LiteralPath $fallbackAppData) {
            $candidateAppData = $fallbackAppData
        }
    }
    return $candidateAppData
}

function Resolve-TargetUserContext {
    param(
        [string]$RequestedSid,
        [string]$RequestedAppData
    )
    $currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value

    if (-not [string]::IsNullOrWhiteSpace($RequestedSid)) {
        if (-not [string]::IsNullOrWhiteSpace($RequestedAppData)) {
            return [pscustomobject]@{
                CurrentSid = $currentSid
                Sid        = $RequestedSid
                AppData    = $RequestedAppData
            }
        }
        if ([string]::Equals($RequestedSid, $currentSid, [StringComparison]::OrdinalIgnoreCase)) {
            $canonicalCurrentAppData = Resolve-RoamingAppDataForSid -Sid $currentSid
            return [pscustomobject]@{
                CurrentSid = $currentSid
                Sid        = $currentSid
                AppData    = $(if (-not [string]::IsNullOrWhiteSpace($canonicalCurrentAppData)) { $canonicalCurrentAppData } else { $env:APPDATA })
            }
        }
        $resolvedForeignAppData = Resolve-RoamingAppDataForSid -Sid $RequestedSid
        if ([string]::IsNullOrWhiteSpace($resolvedForeignAppData)) {
            throw "Cannot resolve Roaming AppData directory for TargetUserSid '$RequestedSid'. Supply -TargetUserAppData explicitly."
        }
        return [pscustomobject]@{
            CurrentSid = $currentSid
            Sid        = $RequestedSid
            AppData    = $resolvedForeignAppData
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($RequestedAppData)) {
        return [pscustomobject]@{
            CurrentSid = $currentSid
            Sid        = $currentSid
            AppData    = $RequestedAppData
        }
    }

    $resolvedSid = $currentSid
    $canonicalCurrentAppData = Resolve-RoamingAppDataForSid -Sid $currentSid
    $resolvedAppData = if (-not [string]::IsNullOrWhiteSpace($canonicalCurrentAppData)) { $canonicalCurrentAppData } else { $env:APPDATA }

    try {
        $mySessionId = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
        $explorer = Get-CimInstance Win32_Process -Filter "Name='explorer.exe' AND SessionId=$mySessionId" -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($explorer) {
            $owner = Invoke-CimMethod -InputObject $explorer -MethodName GetOwnerSid -ErrorAction SilentlyContinue
            if ($owner -and -not [string]::IsNullOrWhiteSpace($owner.Sid) -and $owner.Sid -ne $currentSid) {
                $candidateAppData = Resolve-RoamingAppDataForSid -Sid $owner.Sid
                if (-not [string]::IsNullOrWhiteSpace($candidateAppData)) {
                    $resolvedSid = $owner.Sid
                    $resolvedAppData = $candidateAppData
                }
            }
        }
    } catch {
        # Fall back to the current process token when desktop shell probing is unavailable.
    }

    return [pscustomobject]@{
        CurrentSid = $currentSid
        Sid        = $resolvedSid
        AppData    = $resolvedAppData
    }
}

function Get-KeyKeyOwnedUserProfileLangSubKeys {
    param(
        [Parameter(Mandatory = $true)]
        [Microsoft.Win32.RegistryKey]$UserHiveRoot,
        [string]$TipClsid = ""
    )
    $kkClsidPattern = '\{B87C6A12-3D49-(?:4B7E-9A51-7F2B4E91C101|4F52-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}'
    $owned = New-Object System.Collections.Generic.List[string]
    $upKey = $UserHiveRoot.OpenSubKey("Control Panel\International\User Profile", $false)
    if (-not $upKey) {
        return @()
    }
    try {
        foreach ($subName in @($upKey.GetSubKeyNames())) {
            $isHk = ($subName -match '^zh-(Hant-)?(HK|MO)$') -or [string]::Equals($subName, 'zh-Hant', [StringComparison]::OrdinalIgnoreCase)
            $isTw = ($subName -match '^zh-(Hant-)?TW$')
            if (-not $isHk -and -not $isTw) {
                continue
            }
            $langSub = $upKey.OpenSubKey($subName, $false)
            if ($langSub) {
                try {
                    foreach ($valName in @($langSub.GetValueNames())) {
                        $matchesExplicit = (-not [string]::IsNullOrWhiteSpace($TipClsid)) -and ($valName.IndexOf($TipClsid, [StringComparison]::OrdinalIgnoreCase) -ge 0)
                        if ($matchesExplicit -or ($valName -match $kkClsidPattern)) {
                            $owned.Add($subName)
                            break
                        }
                    }
                } finally {
                    $langSub.Dispose()
                }
            }
        }
    } finally {
        $upKey.Dispose()
    }
    return @($owned.ToArray())
}

function Repair-KeyKeyUserHiveLanguageState {
    param(
        [Parameter(Mandatory = $true)]
        [Microsoft.Win32.RegistryKey]$UserHiveRoot,
        [string]$TipClsid = "",
        [int]$AddedZhHk = 0,
        [int]$AddedZhTw = 0,
        [string]$FallbackHkTip = "",
        [string]$FallbackTwTip = "",
        [string]$ForeignUserSid = "",
        [string[]]$PreRemovedLangSubKeys = @(),
        [string[]]$PendingFallbackSubKeys = @()
    )

    $kkClsidPattern = '\{B87C6A12-3D49-(?:4B7E-9A51-7F2B4E91C101|4F52-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}'

    # Clear per-user CTF\TIP\{CLSID} and CTF\Assemblies\...\<CLSID> activation state across all legacy and rotated KeyKey CLSIDs.
    if (-not [string]::IsNullOrWhiteSpace($TipClsid)) {
        try {
            $UserHiveRoot.DeleteSubKeyTree("Software\Microsoft\CTF\TIP\$TipClsid", $false)
        } catch { }
    }
    foreach ($ctfParentPath in @(
        "Software\Microsoft\CTF\TIP",
        "Software\Microsoft\CTF\Assemblies\0x00000404\{34745C63-B2F0-4784-8B67-5E12C8701A31}",
        "Software\Microsoft\CTF\Assemblies\0x00000c04\{34745C63-B2F0-4784-8B67-5E12C8701A31}"
    )) {
        $ctfParent = $null
        try {
            $ctfParent = $UserHiveRoot.OpenSubKey($ctfParentPath, $true)
            if ($ctfParent) {
                foreach ($childName in @($ctfParent.GetSubKeyNames())) {
                    $matchesExplicit = (-not [string]::IsNullOrWhiteSpace($TipClsid)) -and [string]::Equals($childName, $TipClsid, [StringComparison]::OrdinalIgnoreCase)
                    if ($matchesExplicit -or ($childName -match "^$kkClsidPattern`$")) {
                        try { $ctfParent.DeleteSubKeyTree($childName, $false) } catch { }
                    }
                }
            }
        } catch { } finally {
            if ($ctfParent) { $ctfParent.Dispose() }
        }
    }

    $upKey = $UserHiveRoot.OpenSubKey("Control Panel\International\User Profile", $true)
    if (-not $upKey) {
        return
    }
    try {
        $imo = [string]$upKey.GetValue("InputMethodOverride", "")
        $imoMatchesExplicit = (-not [string]::IsNullOrWhiteSpace($TipClsid)) -and ($imo.IndexOf($TipClsid, [StringComparison]::OrdinalIgnoreCase) -ge 0)
        if (-not [string]::IsNullOrWhiteSpace($imo) -and
            ($imoMatchesExplicit -or ($imo -match $kkClsidPattern))) {
            $upKey.DeleteValue("InputMethodOverride", $false)
        }

        $rawLangs = $upKey.GetValue("Languages", $null)
        $langList = @()
        if ($rawLangs -is [string[]]) {
            $langList = @($rawLangs)
        } elseif ($rawLangs -is [string] -and -not [string]::IsNullOrWhiteSpace($rawLangs)) {
            $langList = @($rawLangs)
        }

        # Detect legacy IMM32 0404 IMEs (e.g., modded XP Quick E0200404) in Keyboard Layout\Preload.
        # Standard Windows IMM32 IME HKLs always have high nibble 0xE (ImmIsIME), unlike base layout 00000404.
        $hasPreloadImm320404 = $false
        $preloadKey = $UserHiveRoot.OpenSubKey("Keyboard Layout\Preload", $false)
        if ($preloadKey) {
            try {
                foreach ($pName in @($preloadKey.GetValueNames())) {
                    $pVal = [string]$preloadKey.GetValue($pName, "")
                    if ($pVal -match '^[Ee][0-9A-Fa-f]{3}0404$') {
                        $hasPreloadImm320404 = $true
                        break
                    }
                }
            } finally {
                $preloadKey.Dispose()
            }
        }

        $allSubNames = @($upKey.GetSubKeyNames())
        $hasHkFamilyProfile = $false
        foreach ($candSub in $allSubNames) {
            if (($candSub -match '^zh-(Hant-)?(HK|MO)$') -or [string]::Equals($candSub, 'zh-Hant', [StringComparison]::OrdinalIgnoreCase)) {
                $hasHkFamilyProfile = $true
                break
            }
        }

        $removedLangs = New-Object System.Collections.Generic.List[string]
        $fallbackTargets = New-Object System.Collections.Generic.List[pscustomobject]
        foreach ($subName in $allSubNames) {
            $isHk = ($subName -match '^zh-(Hant-)?(HK|MO)$') -or [string]::Equals($subName, 'zh-Hant', [StringComparison]::OrdinalIgnoreCase)
            $isTw = ($subName -match '^zh-(Hant-)?TW$')
            if (-not $isHk -and -not $isTw) {
                continue
            }
            $fbTip = if ($isHk) { $FallbackHkTip } else { $FallbackTwTip }
            $langSub = $upKey.OpenSubKey($subName, $true)
            $remainingTips = 0
            $removedKeyKeyTip = $false
            $isPendingFallback = $false
            if ($PreRemovedLangSubKeys) {
                foreach ($preSub in $PreRemovedLangSubKeys) {
                    if ([string]::Equals($preSub, $subName, [StringComparison]::OrdinalIgnoreCase)) {
                        $removedKeyKeyTip = $true
                        break
                    }
                }
            }
            if ($PendingFallbackSubKeys) {
                foreach ($pendSub in $PendingFallbackSubKeys) {
                    if ([string]::Equals($pendSub, $subName, [StringComparison]::OrdinalIgnoreCase)) {
                        $isPendingFallback = $true
                        break
                    }
                }
            }
            if ($langSub) {
                try {
                    foreach ($valName in @($langSub.GetValueNames())) {
                        $valMatchesExplicit = (-not [string]::IsNullOrWhiteSpace($TipClsid)) -and ($valName.IndexOf($TipClsid, [StringComparison]::OrdinalIgnoreCase) -ge 0)
                        if ($valMatchesExplicit -or ($valName -match $kkClsidPattern)) {
                            $langSub.DeleteValue($valName, $false)
                            $removedKeyKeyTip = $true
                        }
                    }
                    foreach ($valName in @($langSub.GetValueNames())) {
                        if ($valName -match '^[0-9A-Fa-f]{4}:') {
                            # Do not count a previously written fallback value from an incomplete retry as a
                            # confirmed working TIP, so native InstallLayoutOrTip is retried unless another TIP exists.
                            if ($isPendingFallback -and (-not [string]::IsNullOrWhiteSpace($fbTip)) -and
                                [string]::Equals($valName, $fbTip, [StringComparison]::OrdinalIgnoreCase)) {
                                continue
                            }
                            $remainingTips++
                        }
                    }
                } finally {
                    $langSub.Dispose()
                }
            }
            $mirrorSub = $null
            try {
                $mirrorSub = $UserHiveRoot.OpenSubKey("Software\Microsoft\Windows\CurrentVersion\Control Panel\International\User Profile\$subName", $true)
                if ($mirrorSub) {
                    foreach ($mValName in @($mirrorSub.GetValueNames())) {
                        $mExplicit = (-not [string]::IsNullOrWhiteSpace($TipClsid)) -and ($mValName.IndexOf($TipClsid, [StringComparison]::OrdinalIgnoreCase) -ge 0)
                        if ($mExplicit -or ($mValName -match $kkClsidPattern)) {
                            $mirrorSub.DeleteValue($mValName, $false)
                        }
                    }
                }
            } catch { } finally {
                if ($mirrorSub) { $mirrorSub.Dispose() }
            }
            # Associate legacy IMM32 0404 Preload entries (e.g., modded XP Quick E0200404) only with the
            # profile they serve (HK-family when present, or TW-family only when no HK-family profile exists),
            # so XP Quick under zh-Hant-HK never suppresses Bopomofo fallback for an empty zh-Hant-TW profile.
            if ($hasPreloadImm320404 -and ($isHk -or (-not $hasHkFamilyProfile))) {
                $remainingTips++
            }

            $canPrune = ($langList.Count -gt 1) -and (($isHk -and $AddedZhHk -eq 1) -or ($isTw -and $AddedZhTw -eq 1))
            if ($remainingTips -eq 0) {
                if ($canPrune -and (-not $isPendingFallback)) {
                    $removedLangs.Add($subName)
                } elseif ($removedKeyKeyTip -or $isPendingFallback) {
                    if (-not [string]::IsNullOrWhiteSpace($fbTip)) {
                        $fallbackTargets.Add([pscustomobject]@{ SubName = $subName; Tip = $fbTip; IsHk = $isHk })
                    }
                }
            }
        }

        if ($removedLangs.Count -gt 0 -and $langList.Count -gt 1) {
            $filtered = New-Object System.Collections.Generic.List[string]
            foreach ($l in $langList) {
                $drop = $false
                foreach ($rem in $removedLangs) {
                    if ([string]::Equals($l, $rem, [StringComparison]::OrdinalIgnoreCase)) {
                        $drop = $true
                        break
                    }
                }
                if (-not $drop) {
                    $filtered.Add($l)
                }
            }
            if ($filtered.Count -ge 1 -and $filtered.Count -lt $langList.Count) {
                $upKey.SetValue("Languages", $filtered.ToArray(), [Microsoft.Win32.RegistryValueKind]::MultiString)
                foreach ($rem in $removedLangs) {
                    try { $upKey.DeleteSubKeyTree($rem, $false) } catch { }
                    try {
                        $UserHiveRoot.DeleteSubKeyTree(
                            "Software\Microsoft\Windows\CurrentVersion\Control Panel\International\User Profile\$rem",
                            $false)
                    } catch { }
                }
            }
        }

        $failedFallbackSubKeys = New-Object System.Collections.Generic.List[string]
        foreach ($fb in $fallbackTargets) {
            $langSub = $upKey.OpenSubKey($fb.SubName, $true)
            if ($langSub) {
                try {
                    if ($fb.IsHk) {
                        $langSub.SetValue("TransientLangId", 0x0404, [Microsoft.Win32.RegistryValueKind]::DWord)
                    }
                    $langSub.SetValue($fb.Tip, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
                } finally {
                    $langSub.Dispose()
                }
            }
            if ("KeyKeyWinNative.InputTipInterop" -as [type]) {
                if (-not [string]::IsNullOrWhiteSpace($ForeignUserSid)) {
                    $fbOk = [KeyKeyWinNative.InputTipInterop]::InstallLayoutOrTipUserReg(
                        $ForeignUserSid, "SYSTEM", "SOFTWARE", $fb.Tip, 0x00000020)
                    if (-not $fbOk) {
                        $failedFallbackSubKeys.Add($fb.SubName)
                    }
                } elseif ([string]::Equals($UserHiveRoot.Name, "HKEY_CURRENT_USER", [StringComparison]::OrdinalIgnoreCase)) {
                    $fbOk = [KeyKeyWinNative.InputTipInterop]::InstallLayoutOrTip($fb.Tip, 0)
                    if (-not $fbOk) {
                        $failedFallbackSubKeys.Add($fb.SubName)
                    }
                }
            }
        }
        if ($failedFallbackSubKeys.Count -gt 0) {
            $retryKey = $UserHiveRoot.CreateSubKey("Software\KeyKeyWin")
            if ($retryKey) {
                try {
                    $retryKey.SetValue("PendingFallbackSubKeys", $failedFallbackSubKeys.ToArray(), [Microsoft.Win32.RegistryValueKind]::MultiString)
                } finally {
                    $retryKey.Dispose()
                }
            }
            throw "[Uninstall-KeyKeyWin] Native fallback TIP installation failed for language(s): $($failedFallbackSubKeys -join ', '). Retaining recovery markers so uninstall can be retried."
        }
    } finally {
        $upKey.Dispose()
    }
}

function Reset-KeyKeyUserDataPermissions {
    param(
        [Parameter(Mandatory = $true)]
        [string]$UserDataDir
    )
    if (-not (Test-Path -LiteralPath $UserDataDir)) {
        return
    }
    & icacls.exe $UserDataDir /remove "*S-1-15-2-1" /T /Q | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "[Uninstall-KeyKeyWin] icacls failed removing AppContainer ACEs from '$UserDataDir' (exit code $LASTEXITCODE). Retaining uninstall entry so cleanup can be retried."
    }
    & icacls.exe $UserDataDir /setintegritylevel "(OI)(CI)M" /T /Q | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "[Uninstall-KeyKeyWin] icacls failed resetting directory integrity level on '$UserDataDir' (exit code $LASTEXITCODE). Retaining uninstall entry so cleanup can be retried."
    }
    # Windows icacls /setintegritylevel "(OI)(CI)M" /T silently skips files that carry an explicit
    # Low Mandatory Level:(NW) label; explicitly reset every preserved file to Medium Mandatory Level.
    $preservedFiles = @(Get-ChildItem -LiteralPath $UserDataDir -Recurse -File -Force -ErrorAction Stop)
    foreach ($f in $preservedFiles) {
        & icacls.exe $f.FullName /setintegritylevel M /Q | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "[Uninstall-KeyKeyWin] icacls failed resetting Medium integrity level on preserved file '$($f.FullName)' (exit code $LASTEXITCODE). Retaining uninstall entry so cleanup can be retried."
        }
    }
}

function Restore-KeyKeyCinAssociation {
    param(
        [Parameter(Mandatory = $true)]
        [Microsoft.Win32.RegistryKey]$ClassesRoot,
        [hashtable]$Snapshot = @{}
    )

    try {
        $ClassesRoot.DeleteSubKeyTree("KeyKeyWin.CinFile", $false)
    } catch { }

    $captured = ($Snapshot -and $Snapshot.ContainsKey("Captured") -and ([int]$Snapshot["Captured"] -eq 1))
    $prevProgId = if ($Snapshot -and $Snapshot.ContainsKey("ProgId")) { [string]$Snapshot["ProgId"] } else { "" }
    $prevKeyExisted = if ($captured -and $Snapshot.ContainsKey("KeyExisted")) { [int]$Snapshot["KeyExisted"] } elseif (-not [string]::IsNullOrWhiteSpace($prevProgId)) { 1 } else { 0 }
    $prevOpenWithExisted = if ($captured -and $Snapshot.ContainsKey("OpenWithExisted")) { [int]$Snapshot["OpenWithExisted"] } else { 0 }
    $prevHadContentType = if ($captured -and $Snapshot.ContainsKey("HadContentType")) { [int]$Snapshot["HadContentType"] } else { -1 }
    $prevContentType = if ($Snapshot -and $Snapshot.ContainsKey("ContentType")) { [string]$Snapshot["ContentType"] } else { "" }
    $prevContentTypeKind = if ($Snapshot -and $Snapshot.ContainsKey("ContentTypeKind")) { [Microsoft.Win32.RegistryValueKind]([int]$Snapshot["ContentTypeKind"]) } else { [Microsoft.Win32.RegistryValueKind]::String }
    $prevHadPerceivedType = if ($captured -and $Snapshot.ContainsKey("HadPerceivedType")) { [int]$Snapshot["HadPerceivedType"] } else { 0 }
    $prevPerceivedType = if ($Snapshot -and $Snapshot.ContainsKey("PerceivedType")) { [string]$Snapshot["PerceivedType"] } else { "" }
    $prevPerceivedTypeKind = if ($Snapshot -and $Snapshot.ContainsKey("PerceivedTypeKind")) { [Microsoft.Win32.RegistryValueKind]([int]$Snapshot["PerceivedTypeKind"]) } else { [Microsoft.Win32.RegistryValueKind]::String }

    $cinExtReg = $ClassesRoot.OpenSubKey(".cin", $true)
    if (-not $cinExtReg) {
        return
    }

    $noExpand = [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames
    $deleteCinRoot = $false
    try {
        $owEmpty = $false
        $cinOpenWithKey = $cinExtReg.OpenSubKey("OpenWithProgids", $true)
        if ($cinOpenWithKey) {
            try {
                $cinOpenWithKey.DeleteValue("KeyKeyWin.CinFile", $false)
                if ($cinOpenWithKey.ValueCount -eq 0 -and $cinOpenWithKey.SubKeyCount -eq 0 -and $prevOpenWithExisted -ne 1) {
                    $owEmpty = $true
                }
            } finally {
                $cinOpenWithKey.Dispose()
            }
            if ($owEmpty) {
                try { $cinExtReg.DeleteSubKeyTree("OpenWithProgids", $false) } catch { }
            }
        }

        $currentDefault = [string]$cinExtReg.GetValue("", "", $noExpand)
        $ownedByKeyKeyOrEmpty = [string]::IsNullOrWhiteSpace($currentDefault) -or
            [string]::Equals($currentDefault, "KeyKeyWin.CinFile", [StringComparison]::OrdinalIgnoreCase)

        if ($ownedByKeyKeyOrEmpty) {
            if (-not [string]::IsNullOrWhiteSpace($prevProgId)) {
                $cinExtReg.SetValue("", $prevProgId)
            } else {
                $cinExtReg.DeleteValue("", $false)
            }

            # Restore PerceivedType only if it still holds the value KeyKey wrote (preserve newer third-party edits).
            $curPt = $cinExtReg.GetValue("PerceivedType", $null, $noExpand)
            if ($null -ne $curPt -and [string]::Equals([string]$curPt, "text", [StringComparison]::OrdinalIgnoreCase)) {
                if ($prevHadPerceivedType -eq 1) {
                    $cinExtReg.SetValue("PerceivedType", $prevPerceivedType, $prevPerceivedTypeKind)
                } else {
                    $cinExtReg.DeleteValue("PerceivedType", $false)
                }
            }

            # Restore or remove Content Type only if it still holds KeyKey's text/plain (preserve newer third-party edits);
            # distinguish captured explicit absence (0) from legacy uncaptured installs (-1).
            $curCt = $cinExtReg.GetValue("Content Type", $null, $noExpand)
            if ($null -ne $curCt -and [string]::Equals([string]$curCt, "text/plain", [StringComparison]::OrdinalIgnoreCase)) {
                if ($prevHadContentType -eq 1) {
                    $cinExtReg.SetValue("Content Type", $prevContentType, $prevContentTypeKind)
                } elseif ($prevHadContentType -eq 0 -or ($prevHadContentType -eq -1 -and $prevKeyExisted -eq 0)) {
                    $cinExtReg.DeleteValue("Content Type", $false)
                }
            }
        }

        if ($prevKeyExisted -eq 0 -and $cinExtReg.SubKeyCount -eq 0 -and $cinExtReg.ValueCount -eq 0) {
            $deleteCinRoot = $true
        }
    } finally {
        $cinExtReg.Dispose()
    }

    if ($deleteCinRoot) {
        try { $ClassesRoot.DeleteSubKeyTree(".cin", $false) } catch { }
    }
}

function Clear-UserExplorerCinCache {
    param(
        [Parameter(Mandatory = $true)]
        [Microsoft.Win32.RegistryKey]$UserHiveRoot
    )

    $feKey = $UserHiveRoot.OpenSubKey("Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.cin", $true)
    if (-not $feKey) {
        return
    }
    try {
        $owKey = $feKey.OpenSubKey("OpenWithProgids", $true)
        if ($owKey) {
            try { $owKey.DeleteValue("KeyKeyWin.CinFile", $false) } finally { $owKey.Dispose() }
        }
        $owlKey = $feKey.OpenSubKey("OpenWithList", $true)
        if ($owlKey) {
            try {
                $mru = [string]$owlKey.GetValue("MRUList", "")
                $mruChanged = $false
                foreach ($vName in @($owlKey.GetValueNames())) {
                    if ([string]::Equals($vName, "MRUList", [StringComparison]::OrdinalIgnoreCase)) { continue }
                    $vVal = [string]$owlKey.GetValue($vName, "")
                    if ($vVal.IndexOf("KeyKeyPreferences.exe", [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                        $owlKey.DeleteValue($vName, $false)
                        if ($vName.Length -eq 1 -and $mru.IndexOf($vName, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                            $mru = ($mru.ToCharArray() | Where-Object { -not [string]::Equals([string]$_, $vName, [StringComparison]::OrdinalIgnoreCase) }) -join ""
                            $mruChanged = $true
                        }
                    }
                }
                if ($mruChanged) {
                    $owlKey.SetValue("MRUList", $mru)
                }
            } finally {
                $owlKey.Dispose()
            }
        }
        $ucKey = $feKey.OpenSubKey("UserChoice", $false)
        $deleteUc = $false
        if ($ucKey) {
            try {
                $ucProg = [string]$ucKey.GetValue("ProgId", "")
                if ([string]::Equals($ucProg, "KeyKeyWin.CinFile", [StringComparison]::OrdinalIgnoreCase)) {
                    $deleteUc = $true
                }
            } finally {
                $ucKey.Dispose()
            }
        }
        if ($deleteUc) {
            try { $feKey.DeleteSubKeyTree("UserChoice", $false) } catch { }
        }
    } finally {
        $feKey.Dispose()
    }
}

function Sweep-KeyKeyMachineComAndCtfRegistry {
    param(
        [Parameter(Mandatory = $true)]
        [string]$TipClsid
    )
    $expPattern = '^\{B87C6A12-3D49-4F52-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$'
    $failures = New-Object System.Collections.Generic.List[string]
    foreach ($view in @([Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32)) {
        $hklm = $null
        try {
            $hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
            foreach ($parentPath in @("SOFTWARE\Classes\CLSID", "SOFTWARE\Microsoft\CTF\TIP")) {
                $targets = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
                [void]$targets.Add($TipClsid)
                $parent = $null
                try {
                    $parent = $hklm.OpenSubKey($parentPath, $false)
                    if ($parent) {
                        foreach ($child in @($parent.GetSubKeyNames())) {
                            if ($child -match $expPattern) {
                                [void]$targets.Add($child)
                            }
                        }
                    }
                } catch { } finally {
                    if ($parent) { $parent.Dispose() }
                }
                foreach ($clsidItem in $targets) {
                    $subPath = "$parentPath\$clsidItem"
                    $probe = $null
                    $exists = $false
                    try {
                        $probe = $hklm.OpenSubKey($subPath, $false)
                        $exists = ($null -ne $probe)
                    } finally {
                        if ($probe) { $probe.Dispose() }
                    }
                    if ($exists) {
                        try {
                            $hklm.DeleteSubKeyTree($subPath, $false)
                        } catch {
                            $failures.Add("HKLM($view)\$subPath`: $($_.Exception.Message)")
                        }
                    }
                }
            }
        } catch {
            $failures.Add("HKLM($view): $($_.Exception.Message)")
        } finally {
            if ($hklm) { $hklm.Dispose() }
        }
    }
    if ($failures.Count -gt 0) {
        throw "[Uninstall-KeyKeyWin] Failed to remove residual COM/CTF registry key(s): $($failures -join '; '). Retaining uninstall entry so cleanup can be retried."
    }
}

function Disable-KeyKeyUserTip {
    param(
        [string]$ResolvedSid,
        [string]$UserKeyKeyDir = ""
    )
    $currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if ([string]::Equals($currentSid, $ResolvedSid, [StringComparison]::OrdinalIgnoreCase)) {
        $stateKey = "HKCU:\Software\KeyKeyWin"
        $addedZhHk = 0
        $addedZhTw = 0
        $pendingFallbackCurrent = @()
        if (Test-Path $stateKey) {
            $props = Get-ItemProperty -Path $stateKey -ErrorAction SilentlyContinue
            if ($props -and $null -ne $props.AddedZhHkLanguageEntry) {
                $addedZhHk = [int]$props.AddedZhHkLanguageEntry
            }
            if ($props -and $null -ne $props.AddedZhTwLanguageEntry) {
                $addedZhTw = [int]$props.AddedZhTwLanguageEntry
            }
            if ($props -and $null -ne $props.PendingFallbackSubKeys) {
                $pendingFallbackCurrent = @($props.PendingFallbackSubKeys | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            }
        }

        $preOwnedCurrent = @(Get-KeyKeyOwnedUserProfileLangSubKeys -UserHiveRoot ([Microsoft.Win32.Registry]::CurrentUser) -TipClsid $tipClsid)
        try {
            [void][KeyKeyWinNative.TsfHotSwapInterop]::ReleaseActiveKeyKeyTip($tipIdHk, $tipIdTw, $UserKeyKeyDir)
        } catch {
            [void][KeyKeyWinNative.InputTipInterop]::InstallLayoutOrTip($tipIdHk, 1)
            [void][KeyKeyWinNative.InputTipInterop]::InstallLayoutOrTip($tipIdTw, 1)
        }

        # Never call Set-WinUserLanguageList -Force here (it runs RemoveInputsForAllLanguagesInternal +
        # ILOT_CLEANINSTALL, wiping modded XP Quick 0404:E0xx0404 and unrelated layouts). Repair User Profile directly.
        Repair-KeyKeyUserHiveLanguageState `
            -UserHiveRoot ([Microsoft.Win32.Registry]::CurrentUser) `
            -TipClsid $tipClsid `
            -AddedZhHk $addedZhHk `
            -AddedZhTw $addedZhTw `
            -FallbackHkTip $msQuickHkTip `
            -FallbackTwTip $msBopomofoTip `
            -PreRemovedLangSubKeys $preOwnedCurrent `
            -PendingFallbackSubKeys $pendingFallbackCurrent
        # Remove the added-language marker only after language repair succeeds so retries preserve it.
        if (Test-Path $stateKey) {
            Remove-Item -Path $stateKey -Recurse -Force -ErrorAction SilentlyContinue
        }
    } elseif (-not [string]::IsNullOrWhiteSpace($ResolvedSid) -and (Test-Path "Registry::HKEY_USERS\$ResolvedSid")) {
        $stateKey = "Registry::HKEY_USERS\$ResolvedSid\Software\KeyKeyWin"
        $addedZhHk = 0
        $addedZhTw = 0
        $pendingFallbackForeign = @()
        if (Test-Path $stateKey) {
            $props = Get-ItemProperty -Path $stateKey -ErrorAction SilentlyContinue
            if ($props -and $null -ne $props.AddedZhHkLanguageEntry) {
                $addedZhHk = [int]$props.AddedZhHkLanguageEntry
            }
            if ($props -and $null -ne $props.AddedZhTwLanguageEntry) {
                $addedZhTw = [int]$props.AddedZhTwLanguageEntry
            }
            if ($props -and $null -ne $props.PendingFallbackSubKeys) {
                $pendingFallbackForeign = @($props.PendingFallbackSubKeys | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            }
        }
        # Snapshot KeyKey-owned language subkeys BEFORE InstallLayoutOrTipUserReg deletes KeyKey's TIP values,
        # so sole/kept zh-HK or zh-TW languages still receive a fallback TIP without touching unrelated empty entries.
        $userHiveKey = [Microsoft.Win32.Registry]::Users.OpenSubKey($ResolvedSid, $true)
        if ($userHiveKey) {
            try {
                $preOwned = @(Get-KeyKeyOwnedUserProfileLangSubKeys -UserHiveRoot $userHiveKey -TipClsid $tipClsid)
                # Set-WinUserLanguageList only mutates the calling token; InstallLayoutOrTipUserReg disables the TIP directly in HKEY_USERS\<SID>
                # using bare hive-relative subkeys and ILOT_UNINSTALL | ILOT_NOAPPLYTOCURRENTSESSION (0x21).
                [void][KeyKeyWinNative.InputTipInterop]::InstallLayoutOrTipUserReg($ResolvedSid, "SYSTEM", "SOFTWARE", $tipIdHk, 0x00000021)
                [void][KeyKeyWinNative.InputTipInterop]::InstallLayoutOrTipUserReg($ResolvedSid, "SYSTEM", "SOFTWARE", $tipIdTw, 0x00000021)
                Repair-KeyKeyUserHiveLanguageState `
                    -UserHiveRoot $userHiveKey `
                    -TipClsid $tipClsid `
                    -AddedZhHk $addedZhHk `
                    -AddedZhTw $addedZhTw `
                    -FallbackHkTip $msQuickHkTip `
                    -FallbackTwTip $msBopomofoTip `
                    -ForeignUserSid $ResolvedSid `
                    -PreRemovedLangSubKeys $preOwned `
                    -PendingFallbackSubKeys $pendingFallbackForeign
            } finally {
                $userHiveKey.Dispose()
            }
        } else {
            [void][KeyKeyWinNative.InputTipInterop]::InstallLayoutOrTipUserReg($ResolvedSid, "SYSTEM", "SOFTWARE", $tipIdHk, 0x00000021)
            [void][KeyKeyWinNative.InputTipInterop]::InstallLayoutOrTipUserReg($ResolvedSid, "SYSTEM", "SOFTWARE", $tipIdTw, 0x00000021)
        }
        if (Test-Path $stateKey) {
            Remove-Item -Path $stateKey -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

$explicitInstallDir = $PSBoundParameters.ContainsKey('InstallDir')
if ($explicitInstallDir -and -not [string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
    if ($InstallDir.Length -gt 3) {
        $InstallDir = $InstallDir.TrimEnd('\', '/')
    }
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    if ($NoElevate) {
        throw "Administrator privileges are required to unregister Windows 11 TSF DLLs."
    }
    $callerSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $hasExplicitSid = -not [string]::IsNullOrWhiteSpace($TargetUserSid)
    $hasExplicitAppData = -not [string]::IsNullOrWhiteSpace($TargetUserAppData)
    $effectiveSid = if ($hasExplicitSid) { $TargetUserSid } else { $callerSid }
    $parentOwnsTarget = [string]::Equals($effectiveSid, $callerSid, [StringComparison]::OrdinalIgnoreCase)

    $callerKeyKeyDir = ""
    $argList = "-NoProfile -ExecutionPolicy Bypass -File " +
        [KeyKeyWinNative.TsfHotSwapInterop]::QuoteCommandLineArg($PSCommandPath) +
        " -TargetUserSid " + [KeyKeyWinNative.TsfHotSwapInterop]::QuoteCommandLineArg($effectiveSid)
    if ($hasExplicitAppData) {
        $argList += " -TargetUserAppData " + [KeyKeyWinNative.TsfHotSwapInterop]::QuoteCommandLineArg($TargetUserAppData)
        if ($parentOwnsTarget) {
            $callerKeyKeyDir = Join-Path $TargetUserAppData "KeyKey"
        }
    } elseif ($parentOwnsTarget) {
        $callerCanonicalAppData = Resolve-RoamingAppDataForSid -Sid $callerSid
        $effectiveCallerAppData = if (-not [string]::IsNullOrWhiteSpace($callerCanonicalAppData)) { $callerCanonicalAppData } else { $env:APPDATA }
        $argList += " -TargetUserAppData " + [KeyKeyWinNative.TsfHotSwapInterop]::QuoteCommandLineArg($effectiveCallerAppData)
        $callerKeyKeyDir = Join-Path $effectiveCallerAppData "KeyKey"
    }
    # Wave 2B C-M7 / C-M8: Forward -SkipLanguageListUpdate ONLY if explicitly requested by caller so
    # the elevated worker always disables the user TIP BEFORE regsvr32 /u removes HKLM TSF metadata.
    if ($SkipLanguageListUpdate) {
        $argList += " -SkipLanguageListUpdate"
    }
    if ($explicitInstallDir) {
        $argList += " -InstallDir " + [KeyKeyWinNative.TsfHotSwapInterop]::QuoteCommandLineArg($InstallDir)
    }
    if (-not [string]::IsNullOrWhiteSpace($QuarantineRoot)) {
        $argList += " -QuarantineRoot " + [KeyKeyWinNative.TsfHotSwapInterop]::QuoteCommandLineArg($QuarantineRoot)
    }
    if ($RemoveUserData) {
        $argList += " -RemoveUserData"
    }

    # Pre-evict loaded DLLs in the interactive user's live session before UAC elevation (without ILOT_UNINSTALL)
    # so UAC cancel restores cleanly while approved uninstall unlocks mapped DLLs immediately.
    $preSnap = $null
    if ((-not $SkipLanguageListUpdate) -and $parentOwnsTarget) {
        try {
            $preSnap = [KeyKeyWinNative.TsfHotSwapInterop]::PreEvictLoadedKeyKeyRuntime($callerKeyKeyDir)
        } catch { }
    }

    try {
        $elevated = Start-Process -FilePath "powershell.exe" -Verb RunAs -ArgumentList $argList -Wait -PassThru
    } catch {
        if ($preSnap) {
            try { [KeyKeyWinNative.TsfHotSwapInterop]::RestorePreEvictedSession($preSnap) } catch { }
        }
        throw
    }
    if ($elevated.ExitCode -ne 0) {
        if ($preSnap) {
            try { [KeyKeyWinNative.TsfHotSwapInterop]::RestorePreEvictedSession($preSnap) } catch { }
        }
        exit $elevated.ExitCode
    }
    # Flush uninstalled TIP from the interactive desktop user's live Win+Space session (essential for OTS UAC).
    if ((-not $SkipLanguageListUpdate) -and $parentOwnsTarget) {
        try {
            [KeyKeyWinNative.TsfHotSwapInterop]::FlushUninstalledTipFromLiveSession($tipIdHk, $tipIdTw, $callerKeyKeyDir)
            [void][KeyKeyWinNative.TsfHotSwapInterop]::DismissAllKeyKeyPopupWindows(0)
        } catch { }
    }
    exit 0
}

$uninstKey = "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\KeyKeyWin"
$runtimeDir = $null
$regInstallLocation = $null
$cinSnapshot = @{}
$hklm64ReadUninst = $null
$uninstRegRead = $null
try {
    $hklm64ReadUninst = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine,
        [Microsoft.Win32.RegistryView]::Registry64)
    $uninstRegRead = $hklm64ReadUninst.OpenSubKey("Software\Microsoft\Windows\CurrentVersion\Uninstall\KeyKeyWin", $false)
    if ($uninstRegRead) {
        $noExpand = [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames
        $rtVal = [string]$uninstRegRead.GetValue("ActiveRuntimeDir", "")
        if (-not [string]::IsNullOrWhiteSpace($rtVal)) { $runtimeDir = $rtVal }
        $locVal = [string]$uninstRegRead.GetValue("InstallLocation", "")
        if (-not [string]::IsNullOrWhiteSpace($locVal)) { $regInstallLocation = $locVal }
        foreach ($pair in @(
            @("PreviousCinSnapshotCaptured", "Captured", $true),
            @("PreviousCinKeyExisted", "KeyExisted", $true),
            @("PreviousCinProgId", "ProgId", $false),
            @("PreviousCinHadContentType", "HadContentType", $true),
            @("PreviousCinContentType", "ContentType", $false),
            @("PreviousCinContentTypeKind", "ContentTypeKind", $true),
            @("PreviousCinHadPerceivedType", "HadPerceivedType", $true),
            @("PreviousCinPerceivedType", "PerceivedType", $false),
            @("PreviousCinPerceivedTypeKind", "PerceivedTypeKind", $true),
            @("PreviousCinOpenWithExisted", "OpenWithExisted", $true)
        )) {
            $rawVal = $uninstRegRead.GetValue($pair[0], $null, $noExpand)
            if ($null -ne $rawVal) {
                $cinSnapshot[$pair[1]] = if ($pair[2]) { [int]$rawVal } else { [string]$rawVal }
            }
        }
    }
} finally {
    if ($uninstRegRead) { $uninstRegRead.Dispose() }
    if ($hklm64ReadUninst) { $hklm64ReadUninst.Dispose() }
}

if (-not $explicitInstallDir -and -not [string]::IsNullOrWhiteSpace($regInstallLocation)) {
    $InstallDir = $regInstallLocation
}
if (-not [string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
    if ($InstallDir.Length -gt 3) {
        $InstallDir = $InstallDir.TrimEnd('\', '/')
    }
}

$regsvr64 = Join-Path $env:SystemRoot "System32\regsvr32.exe"
$regsvr32 = Join-Path $env:SystemRoot "SysWOW64\regsvr32.exe"

function Resolve-ActiveRegisteredTsfDlls {
    param(
        [string]$ActiveRuntimeDir,
        [string]$RootInstallDir,
        [string]$DllName,
        [Microsoft.Win32.RegistryView]$RegView,
        [string]$ClsidStr
    )
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $resolved = New-Object 'System.Collections.Generic.List[string]'
    $tryAdd = {
        param([string]$Candidate)
        if ([string]::IsNullOrWhiteSpace($Candidate)) { return }
        try {
            $full = [System.IO.Path]::GetFullPath($Candidate)
            if ((Test-Path -LiteralPath $full) -and $seen.Add($full)) {
                [void]$resolved.Add($full)
            }
        } catch { }
    }

    # 1. Prefer currently registered HKLM\SOFTWARE\Classes\CLSID\{CLSID}\InprocServer32 target
    $hklm = $null
    $sub = $null
    try {
        $hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $RegView)
        $sub = $hklm.OpenSubKey("SOFTWARE\Classes\CLSID\$ClsidStr\InprocServer32", $false)
        if ($sub) {
            & $tryAdd ([string]$sub.GetValue("", ""))
        }
    } catch { } finally {
        if ($sub) { $sub.Dispose() }
        if ($hklm) { $hklm.Dispose() }
    }

    # 2. Prefer ActiveRuntimeDir DLL if distinct from registry target
    if (-not [string]::IsNullOrWhiteSpace($ActiveRuntimeDir) -and (Test-Path -LiteralPath $ActiveRuntimeDir)) {
        & $tryAdd (Join-Path $ActiveRuntimeDir $DllName)
    }

    # 3. Fallback: if neither registry nor ActiveRuntimeDir yielded an existing DLL, pick ONLY the newest
    #    single matching DLL under $InstallDir (avoiding redundant regsvr32 /u spawns across retired runtime-* folders).
    if ($resolved.Count -eq 0 -and -not [string]::IsNullOrWhiteSpace($RootInstallDir) -and (Test-Path -LiteralPath $RootInstallDir)) {
        $newest = Get-ChildItem -LiteralPath $RootInstallDir -Recurse -Filter $DllName -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTimeUtc -Descending |
            Select-Object -First 1
        if ($newest) {
            & $tryAdd $newest.FullName
        }
    }
    return $resolved.ToArray()
}

$dll64List = @(Resolve-ActiveRegisteredTsfDlls -ActiveRuntimeDir $runtimeDir -RootInstallDir $InstallDir -DllName "KeyKeyTSF64.dll" -RegView ([Microsoft.Win32.RegistryView]::Registry64) -ClsidStr $tipClsid)
$dll32List = @(Resolve-ActiveRegisteredTsfDlls -ActiveRuntimeDir $runtimeDir -RootInstallDir $InstallDir -DllName "KeyKeyTSF32.dll" -RegView ([Microsoft.Win32.RegistryView]::Registry32) -ClsidStr $tipClsid)

# Resolve target user and disable the user TIP before regsvr32 /u removes HKLM TSF profile metadata (reverse of install order).
$targetCtx = Resolve-TargetUserContext -RequestedSid $TargetUserSid -RequestedAppData $TargetUserAppData
$userDataDir = Join-Path $targetCtx.AppData "KeyKey"
if (-not $SkipLanguageListUpdate) {
    Disable-KeyKeyUserTip -ResolvedSid $targetCtx.Sid -UserKeyKeyDir $userDataDir
}

foreach ($d in $dll64List) {
    if (Test-Path -LiteralPath $d) {
        $proc = Start-Process -FilePath $regsvr64 -ArgumentList ("/s /u " + [KeyKeyWinNative.TsfHotSwapInterop]::QuoteCommandLineArg($d)) -Wait -PassThru
        if ($proc.ExitCode -ne 0) {
            throw "[Uninstall-KeyKeyWin] Failed to unregister 64-bit TSF DLL '$d' (regsvr32 exit code $($proc.ExitCode)). Aborting before deleting files or uninstall metadata."
        }
    }
}
foreach ($d in $dll32List) {
    if (Test-Path -LiteralPath $d) {
        if (-not (Test-Path -LiteralPath $regsvr32)) {
            throw "[Uninstall-KeyKeyWin] Cannot unregister 32-bit TSF DLL '$d' because '$regsvr32' was not found."
        }
        $proc = Start-Process -FilePath $regsvr32 -ArgumentList ("/s /u " + [KeyKeyWinNative.TsfHotSwapInterop]::QuoteCommandLineArg($d)) -Wait -PassThru
        if ($proc.ExitCode -ne 0) {
            throw "[Uninstall-KeyKeyWin] Failed to unregister 32-bit TSF DLL '$d' (regsvr32 exit code $($proc.ExitCode)). Aborting before deleting files or uninstall metadata."
        }
    }
}

# Remove any residual CLSID or CTF\TIP\{CLSID} skeleton keys on both 64-bit and 32-bit views
# (also cleans any leftover experimental {B87C6A12-3D49-4F52-*} keys).
Sweep-KeyKeyMachineComAndCtfRegistry -TipClsid $tipClsid

function Stop-InstalledKeyKeyPreferences {
    param([string]$RootInstallDir)
    if ([string]::IsNullOrWhiteSpace($RootInstallDir)) {
        return
    }
    $prefix = $RootInstallDir.TrimEnd('\', '/') + "\"
    Get-Process -Name "KeyKeyPreferences" -ErrorAction SilentlyContinue | ForEach-Object {
        $pPath = $null
        try { $pPath = $_.MainModule.FileName } catch { }
        if (-not [string]::IsNullOrWhiteSpace($pPath) -and
            $pPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            try {
                if ($_.CloseMainWindow()) {
                    [void]$_.WaitForExit(1500)
                }
                if (-not $_.HasExited) {
                    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
                    [void]$_.WaitForExit(1000)
                }
            } catch { }
        }
    }
}

function Stop-InstalledKeyKeyUiHost {
    param([string]$RootInstallDir)
    if ([string]::IsNullOrWhiteSpace($RootInstallDir)) {
        return
    }
    $prefix = $RootInstallDir.TrimEnd('\', '/') + "\"
    Get-Process -Name "KeyKeyUIHost" -ErrorAction SilentlyContinue | ForEach-Object {
        $pPath = $null
        try { $pPath = $_.MainModule.FileName } catch { }
        if (-not [string]::IsNullOrWhiteSpace($pPath) -and
            $pPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            try {
                Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
                [void]$_.WaitForExit(1000)
            } catch { }
        }
    }
}

function Remove-KeyKeyUiHostAutorun {
    param(
        [Parameter(Mandatory = $true)]
        [Microsoft.Win32.RegistryKey[]]$BaseRoots
    )
    foreach ($root in $BaseRoots) {
        if ($null -eq $root) { continue }
        $runKey = $null
        try {
            $runKey = $root.OpenSubKey("SOFTWARE\Microsoft\Windows\CurrentVersion\Run", $true)
            if ($runKey) {
                $runKey.DeleteValue("KeyKeyUIHost", $false)
            }
        } catch { } finally {
            if ($runKey) { $runKey.Dispose() }
        }
    }
}

Stop-InstalledKeyKeyPreferences -RootInstallDir $InstallDir
Stop-InstalledKeyKeyUiHost -RootInstallDir $InstallDir

# Revoke KeyKey-added ALL APPLICATION PACKAGES (S-1-15-2-1) ACEs and reset Mandatory Integrity Level
# to Medium (including per-file Medium-IL) on %APPDATA%\KeyKey. Preserve user .plist, .db, and .cin files unless -RemoveUserData is explicitly set.
$userDataExisted = Test-Path -LiteralPath $userDataDir
$userDataRemoved = $false
if ($userDataExisted) {
    if ($RemoveUserData) {
        & icacls.exe $userDataDir /remove "*S-1-15-2-1" /T /Q | Out-Null
        if (-not [string]::Equals((Split-Path -Leaf $userDataDir), "KeyKey", [StringComparison]::OrdinalIgnoreCase)) {
            throw "[Uninstall-KeyKeyWin] Refusing to remove unexpected user data path '$userDataDir'. Retaining uninstall entry so cleanup can be retried."
        }
        try {
            Remove-Item -LiteralPath $userDataDir -Recurse -Force -ErrorAction Stop
        } catch {
            throw "[Uninstall-KeyKeyWin] Failed to remove user data directory '$userDataDir': $($_.Exception.Message). Close applications holding KeyKey user databases and retry uninstall; retaining uninstall entry so cleanup can be retried."
        }
        if (Test-Path -LiteralPath $userDataDir) {
            throw "[Uninstall-KeyKeyWin] User data directory '$userDataDir' still exists after removal attempt. Retaining uninstall entry so cleanup can be retried."
        }
        $userDataRemoved = $true
    } else {
        foreach ($markerName in @(".keykey_evict_active", ".keykey_reload_gen")) {
            $markerFile = Join-Path $userDataDir $markerName
            if (Test-Path -LiteralPath $markerFile) {
                Remove-Item -LiteralPath $markerFile -Force -ErrorAction SilentlyContinue
            }
        }
        Reset-KeyKeyUserDataPermissions -UserDataDir $userDataDir
    }
}
if ($RemoveUserData -and -not [string]::IsNullOrWhiteSpace($targetCtx.AppData)) {
    try {
        $appDataParent = Split-Path -Parent $targetCtx.AppData
        if (-not [string]::IsNullOrWhiteSpace($appDataParent)) {
            $localTempFallback = Join-Path $appDataParent "Local\Temp\KeyKeyAppContainer"
            if (Test-Path -LiteralPath $localTempFallback) {
                Remove-Item -LiteralPath $localTempFallback -Recurse -Force -ErrorAction SilentlyContinue
            }
            $localKeyKeyWinDir = Join-Path $appDataParent "Local\KeyKeyWin"
            $localUpdatesDir = Join-Path $localKeyKeyWinDir "Updates"
            if ((Test-Path -LiteralPath $localUpdatesDir) -and
                (([System.IO.File]::GetAttributes($localUpdatesDir) -band [System.IO.FileAttributes]::ReparsePoint) -eq 0)) {
                Remove-Item -LiteralPath $localUpdatesDir -Recurse -Force -ErrorAction SilentlyContinue
            }
            if ((Test-Path -LiteralPath $localKeyKeyWinDir) -and
                (([System.IO.File]::GetAttributes($localKeyKeyWinDir) -band [System.IO.FileAttributes]::ReparsePoint) -eq 0)) {
                if (@(Get-ChildItem -LiteralPath $localKeyKeyWinDir -Force -ErrorAction SilentlyContinue).Count -eq 0) {
                    Remove-Item -LiteralPath $localKeyKeyWinDir -Force -ErrorAction SilentlyContinue
                }
            }
            $pkgRoot = Join-Path $appDataParent "Local\Packages"
            if (Test-Path -LiteralPath $pkgRoot) {
                Get-ChildItem -LiteralPath $pkgRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object {
                    $acFallback = Join-Path $_.FullName "AC\Temp\KeyKeyAppContainer"
                    if (Test-Path -LiteralPath $acFallback) {
                        Remove-Item -LiteralPath $acFallback -Recurse -Force -ErrorAction SilentlyContinue
                    }
                }
            }
        }
    } catch { }
}

$startMenuDir = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs\KeyKey"
if (Test-Path $startMenuDir) {
    Remove-Item -Path $startMenuDir -Recurse -Force -ErrorAction SilentlyContinue
}

# Clean up Windows Explorer .cin association (64-bit HKLM) and user-scoped FileExts\.cin cache.
$hklm64Cin = $null
$classesSub = $null
try {
    $hklm64Cin = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine,
        [Microsoft.Win32.RegistryView]::Registry64)
    $classesSub = $hklm64Cin.OpenSubKey("Software\Classes", $true)
    if ($classesSub) {
        Restore-KeyKeyCinAssociation -ClassesRoot $classesSub -Snapshot $cinSnapshot
    }
} finally {
    if ($classesSub) { $classesSub.Dispose() }
    if ($hklm64Cin) { $hklm64Cin.Dispose() }
}
# Remove KeyKeyUIHost auto-start Run entry across 64-bit HKLM, 32-bit HKLM, and target user hive.
$hklm64RunDel = $null
$hklm32RunDel = $null
try {
    $hklm64RunDel = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine,
        [Microsoft.Win32.RegistryView]::Registry64)
    $hklm32RunDel = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine,
        [Microsoft.Win32.RegistryView]::Registry32)
    Remove-KeyKeyUiHostAutorun -BaseRoots @($hklm64RunDel, $hklm32RunDel)
} finally {
    if ($hklm64RunDel) { $hklm64RunDel.Dispose() }
    if ($hklm32RunDel) { $hklm32RunDel.Dispose() }
}
if (-not [string]::IsNullOrWhiteSpace($targetCtx.Sid)) {
    $userHiveForCin = $null
    try {
        $userHiveForCin = if ([string]::Equals($targetCtx.Sid, $targetCtx.CurrentSid, [StringComparison]::OrdinalIgnoreCase)) {
            [Microsoft.Win32.Registry]::CurrentUser
        } else {
            [Microsoft.Win32.Registry]::Users.OpenSubKey($targetCtx.Sid, $true)
        }
        if ($userHiveForCin) {
            Clear-UserExplorerCinCache -UserHiveRoot $userHiveForCin
            Remove-KeyKeyUiHostAutorun -BaseRoots @($userHiveForCin)
        }
    } finally {
        if ($userHiveForCin -and -not [string]::Equals($targetCtx.Sid, $targetCtx.CurrentSid, [StringComparison]::OrdinalIgnoreCase)) {
            $userHiveForCin.Dispose()
        }
    }
}
if (-not ("KeyKeyWinNative.ShellAssocInterop" -as [type])) {
    Add-Type -Namespace "KeyKeyWinNative" -Name "ShellAssocInterop" -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("shell32.dll")]
public static extern void SHChangeNotify(int wEventId, uint uFlags, System.IntPtr dwItem1, System.IntPtr dwItem2);
"@
}
[KeyKeyWinNative.ShellAssocInterop]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)

# Sweep only stale (>10 min old) unlocked ProgramData\KeyKeyWin-Uninst-* folders not owned by any running uninstaller.
try {
    $selfScriptDir = [System.IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\', '/')
    $staleCutoff = (Get-Date).ToUniversalTime().AddMinutes(-10)
    $activeUninstDirs = New-Object System.Collections.Generic.List[string]
    Get-Process -Name "KeyKeyUninstall" -ErrorAction SilentlyContinue | ForEach-Object {
        try {
            $mPath = $_.MainModule.FileName
            if (-not [string]::IsNullOrWhiteSpace($mPath)) {
                $activeUninstDirs.Add([System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($mPath)).TrimEnd('\', '/'))
            }
        } catch { }
    }
    Get-ChildItem -LiteralPath $env:ProgramData -Directory -Filter "KeyKeyWin-Uninst-*" -ErrorAction SilentlyContinue | ForEach-Object {
        $candFull = [System.IO.Path]::GetFullPath($_.FullName).TrimEnd('\', '/')
        if ([string]::Equals($candFull, $selfScriptDir, [StringComparison]::OrdinalIgnoreCase)) { return }
        if ($_.LastWriteTimeUtc -gt $staleCutoff) { return }
        $isActive = $false
        foreach ($ad in $activeUninstDirs) {
            if ([string]::Equals($candFull, $ad, [StringComparison]::OrdinalIgnoreCase)) {
                $isActive = $true
                break
            }
        }
        if (-not $isActive) {
            Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
} catch { }

function Initialize-KeyKeyPendingFileOps {
    if (-not ("KeyKeyWinNative.PendingFileOps" -as [type])) {
        Add-Type -Namespace "KeyKeyWinNative" -Name "PendingFileOps" -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
public static extern bool MoveFileExRename(string lpExistingFileName, string lpNewFileName, int dwFlags);

[System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
public static extern bool MoveFileExDeleteOnReboot(string lpExistingFileName, System.IntPtr lpNewFileName, int dwFlags);
"@
    }
}

function New-KeyKeyProtectedQuarantineDir {
    param(
        [Parameter(Mandatory = $true)]
        [string]$BaseDir,
        [bool]$ApplyAdminOnlyAcl = $true
    )
    if (-not (Test-Path -LiteralPath $BaseDir)) {
        New-Item -ItemType Directory -Path $BaseDir -Force | Out-Null
    }
    $qDir = Join-Path $BaseDir ("KeyKeyWin-PendingDelete-" + [Guid]::NewGuid().ToString("N"))
    if ($ApplyAdminOnlyAcl) {
        $sec = New-Object System.Security.AccessControl.DirectorySecurity
        $sec.SetAccessRuleProtection($true, $false)
        $admins = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)
        $system = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::LocalSystemSid, $null)
        $inherit = [System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [System.Security.AccessControl.InheritanceFlags]::ObjectInherit
        $prop = [System.Security.AccessControl.PropagationFlags]::None
        $allow = [System.Security.AccessControl.AccessControlType]::Allow
        $sec.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($admins, [System.Security.AccessControl.FileSystemRights]::FullControl, $inherit, $prop, $allow)))
        $sec.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($system, [System.Security.AccessControl.FileSystemRights]::FullControl, $inherit, $prop, $allow)))
        [void][System.IO.Directory]::CreateDirectory($qDir, $sec)
    } else {
        [void][System.IO.Directory]::CreateDirectory($qDir)
    }
    return $qDir
}

function Clear-StaleKeyKeyPendingDeleteDirs {
    param(
        [string]$BaseDir = "",
        [string]$ExcludeDir = ""
    )
    if ([string]::IsNullOrWhiteSpace($BaseDir)) {
        $BaseDir = Join-Path $env:SystemRoot "Temp"
    }
    if (-not (Test-Path -LiteralPath $BaseDir)) {
        return
    }
    $normExclude = if (-not [string]::IsNullOrWhiteSpace($ExcludeDir)) {
        [System.IO.Path]::GetFullPath($ExcludeDir).TrimEnd('\', '/')
    } else {
        ""
    }
    Get-ChildItem -LiteralPath $BaseDir -Directory -Filter "KeyKeyWin-PendingDelete-*" -ErrorAction SilentlyContinue | ForEach-Object {
        $candFull = [System.IO.Path]::GetFullPath($_.FullName).TrimEnd('\', '/')
        if (-not [string]::IsNullOrWhiteSpace($normExclude) -and
            [string]::Equals($candFull, $normExclude, [StringComparison]::OrdinalIgnoreCase)) {
            return
        }
        $files = @(Get-ChildItem -LiteralPath $_.FullName -Recurse -File -Force -ErrorAction SilentlyContinue)
        foreach ($f in $files) {
            try { [System.IO.File]::SetAttributes($f.FullName, [System.IO.FileAttributes]::Normal) } catch { }
            Remove-Item -LiteralPath $f.FullName -Force -ErrorAction SilentlyContinue
        }
        $remaining = @(Get-ChildItem -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue)
        if ($remaining.Count -eq 0) {
            Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
        }
    }
}

function Remove-KeyKeyInstallTree {
    param(
        [Parameter(Mandatory = $true)]
        [string]$TargetInstallDir,
        [string]$QuarantineBaseDir = "",
        [string]$DeferredCallerExe = "",
        [bool]$ApplyAdminAcl = $true,
        [switch]$SkipRebootScheduleForTest
    )

    $result = [pscustomobject]@{
        RebootScheduledCount = 0
        QuarantineDir        = ""
        InstallDirRemoved    = $true
    }

    if ([string]::IsNullOrWhiteSpace($TargetInstallDir) -or -not (Test-Path -LiteralPath $TargetInstallDir)) {
        return $result
    }

    $fullInstall = [System.IO.Path]::GetFullPath($TargetInstallDir)
    if ($fullInstall.Length -gt 3) {
        $fullInstall = $fullInstall.TrimEnd('\', '/')
    }

    $normalizedDeferredExe = if (-not [string]::IsNullOrWhiteSpace($DeferredCallerExe)) {
        [System.IO.Path]::GetFullPath($DeferredCallerExe)
    } else {
        ""
    }

    # Pass 1: delete all unlocked files and subdirectories (deepest first).
    $children = @(Get-ChildItem -LiteralPath $fullInstall -Recurse -Force -ErrorAction SilentlyContinue |
        Sort-Object { $_.FullName.Length } -Descending)
    foreach ($item in $children) {
        if (Test-Path -LiteralPath $item.FullName) {
            if (-not $item.PSIsContainer) {
                try { [System.IO.File]::SetAttributes($item.FullName, [System.IO.FileAttributes]::Normal) } catch { }
            }
            Remove-Item -LiteralPath $item.FullName -Force -Recurse -ErrorAction SilentlyContinue
        }
    }
    if (Test-Path -LiteralPath $fullInstall) {
        Remove-Item -LiteralPath $fullInstall -Force -Recurse -ErrorAction SilentlyContinue
    }
    if (-not (Test-Path -LiteralPath $fullInstall)) {
        return $result
    }

    Initialize-KeyKeyPendingFileOps

    # Pass 2: quarantine still-mapped DLLs / running caller EXEs onto the same NTFS volume so
    # $TargetInstallDir (e.g. C:\Program Files\KeyKeyWin) can be deleted immediately without waiting for reboot.
    $effectiveQBase = if (-not [string]::IsNullOrWhiteSpace($QuarantineBaseDir)) {
        [System.IO.Path]::GetFullPath($QuarantineBaseDir)
    } else {
        Join-Path $env:SystemRoot "Temp"
    }

    $installRoot = [System.IO.Path]::GetPathRoot($fullInstall)
    $qBaseRoot = [System.IO.Path]::GetPathRoot($effectiveQBase)
    $sameVolume = (-not [string]::IsNullOrWhiteSpace($installRoot)) -and
                  [string]::Equals($installRoot, $qBaseRoot, [StringComparison]::OrdinalIgnoreCase)

    $quarantineDir = ""
    $quarantinedFiles = New-Object System.Collections.Generic.List[string]
    if ($sameVolume) {
        $lockedFiles = @(Get-ChildItem -LiteralPath $fullInstall -Recurse -File -Force -ErrorAction SilentlyContinue)
        if ($lockedFiles.Count -gt 0) {
            try {
                $quarantineDir = New-KeyKeyProtectedQuarantineDir -BaseDir $effectiveQBase -ApplyAdminOnlyAcl $ApplyAdminAcl
            } catch {
                Write-Warning "Cannot create quarantine under '$effectiveQBase'. Falling back to reboot cleanup: $_"
                $lockedFiles = @()
            }
            $fileIdx = 0
            foreach ($lf in $lockedFiles) {
                if (-not (Test-Path -LiteralPath $lf.FullName)) { continue }
                try { [System.IO.File]::SetAttributes($lf.FullName, [System.IO.FileAttributes]::Normal) } catch { }
                $destName = "locked-" + $fileIdx.ToString([System.Globalization.CultureInfo]::InvariantCulture) + "-" + $lf.Name + ".pending"
                $destPath = Join-Path $quarantineDir $destName
                if ([KeyKeyWinNative.PendingFileOps]::MoveFileExRename($lf.FullName, $destPath, 0x1)) {
                    $quarantinedFiles.Add($destPath)
                    $fileIdx++
                }
            }
            if ($quarantinedFiles.Count -eq 0) {
                if ($quarantineDir) { Remove-Item -LiteralPath $quarantineDir -Force -ErrorAction SilentlyContinue }
                $quarantineDir = ""
            } else {
                # Now that mapped binaries have been moved out of $fullInstall, sweep empty subfolders and root.
                $emptyDirs = @(Get-ChildItem -LiteralPath $fullInstall -Recurse -Force -ErrorAction SilentlyContinue |
                    Sort-Object { $_.FullName.Length } -Descending)
                foreach ($ed in $emptyDirs) {
                    if (Test-Path -LiteralPath $ed.FullName) {
                        Remove-Item -LiteralPath $ed.FullName -Force -Recurse -ErrorAction SilentlyContinue
                    }
                }
                if (Test-Path -LiteralPath $fullInstall) {
                    Remove-Item -LiteralPath $fullInstall -Force -Recurse -ErrorAction SilentlyContinue
                }

                $result.QuarantineDir = $quarantineDir
                if (-not $SkipRebootScheduleForTest) {
                    # Schedule FIFO child-first, parent-dir-last reboot removal using true C NULL (IntPtr.Zero).
                    $qTargets = @($quarantinedFiles.ToArray()) + @($quarantineDir)
                    foreach ($qt in $qTargets) {
                        if (Test-Path -LiteralPath $qt) {
                            if ([KeyKeyWinNative.PendingFileOps]::MoveFileExDeleteOnReboot($qt, [System.IntPtr]::Zero, 0x4)) {
                                $result.RebootScheduledCount++
                            } else {
                                $qErr = [System.Runtime.InteropServices.Marshal]::GetLastWin32Error()
                                if ((Test-Path -LiteralPath $qt) -and ($qErr -ne 2)) {
                                    Write-Warning "[Uninstall-KeyKeyWin] Could not schedule reboot removal for quarantined item '$qt' (Win32 error $qErr); temporary file remains under '$quarantineDir'."
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    # Pass 3: Cross-volume fallback (or directory still held by an external process CWD).
    if (Test-Path -LiteralPath $fullInstall) {
        $remainingItems = @(Get-ChildItem -LiteralPath $fullInstall -Recurse -Force -ErrorAction SilentlyContinue |
            Sort-Object @{ Expression = { -not $_.PSIsContainer }; Descending = $true }, @{ Expression = { $_.FullName.Length }; Descending = $true })

        $nonSelfRemaining = @($remainingItems | Where-Object {
            [string]::IsNullOrWhiteSpace($normalizedDeferredExe) -or
            -not [string]::Equals([System.IO.Path]::GetFullPath($_.FullName), $normalizedDeferredExe, [StringComparison]::OrdinalIgnoreCase)
        })

        if ($nonSelfRemaining.Count -gt 0 -or [string]::IsNullOrWhiteSpace($normalizedDeferredExe)) {
            if (-not $SkipRebootScheduleForTest) {
                $targets = @($remainingItems | Select-Object -ExpandProperty FullName) + @($fullInstall)
                $failedTargets = @()
                foreach ($targetPath in $targets) {
                    if (Test-Path -LiteralPath $targetPath) {
                        if ([KeyKeyWinNative.PendingFileOps]::MoveFileExDeleteOnReboot($targetPath, [System.IntPtr]::Zero, 0x4)) {
                            $result.RebootScheduledCount++
                        } else {
                            $win32Err = [System.Runtime.InteropServices.Marshal]::GetLastWin32Error()
                            if ((Test-Path -LiteralPath $targetPath) -and ($win32Err -ne 2)) {
                                $failedTargets += "$targetPath (Win32 error $win32Err)"
                            }
                        }
                    }
                }
                if ($failedTargets.Count -gt 0) {
                    throw "[Uninstall-KeyKeyWin] Could neither delete nor schedule reboot removal for in-use files: $($failedTargets -join '; '). Retaining uninstall entry so removal can be retried."
                }
            }
        }
    }

    $result.InstallDirRemoved = -not (Test-Path -LiteralPath $fullInstall)
    return $result
}

# Ensure our own shell working directory does not hold a handle on $InstallDir during removal.
Set-Location $env:SystemRoot

$effectiveQuarantineRoot = if (-not [string]::IsNullOrWhiteSpace($QuarantineRoot)) {
    $QuarantineRoot
} else {
    Join-Path $env:SystemRoot "Temp"
}
Clear-StaleKeyKeyPendingDeleteDirs -BaseDir $effectiveQuarantineRoot

# A mapped DLL can only be renamed within its volume. Keep the stale-directory
# sweep above scoped to the configured root, never the installation parent.
if ([string]::IsNullOrWhiteSpace($QuarantineRoot)) {
    $parent = [IO.Directory]::GetParent([IO.Path]::GetFullPath($InstallDir).TrimEnd('\'))
    if ($parent -and $parent.Root.Name -match '^[A-Za-z]:' -and
        $parent.Root.Name -ne [IO.Path]::GetPathRoot($effectiveQuarantineRoot)) {
        $drive = [IO.DriveInfo]::new($parent.Root.Name)
        if ($drive.DriveType -eq [IO.DriveType]::Fixed -and $drive.DriveFormat -eq 'NTFS') {
            $effectiveQuarantineRoot = $parent.FullName
        }
    }
}

$treeResult = Remove-KeyKeyInstallTree `
    -TargetInstallDir $InstallDir `
    -QuarantineBaseDir $effectiveQuarantineRoot `
    -DeferredCallerExe $QuietSelfExe `
    -ApplyAdminAcl $true

$rebootScheduledCount = $treeResult.RebootScheduledCount
if (-not [string]::IsNullOrWhiteSpace($treeResult.QuarantineDir)) {
    Write-Output "[KEYKEY_QUARANTINE_DIR]$($treeResult.QuarantineDir)"
}

if (Test-Path $uninstKey) {
    Remove-Item -Path $uninstKey -Force
}

if ($rebootScheduledCount -gt 0) {
    if ($treeResult.InstallDirRemoved) {
        Write-Warning "[Uninstall-KeyKeyWin] '$InstallDir' was removed immediately. $rebootScheduledCount in-use runtime file(s)/folder(s) mapped in open applications were moved to a temporary quarantine folder and scheduled for deletion on the next Windows reboot."
    } else {
        Write-Warning "[Uninstall-KeyKeyWin] $rebootScheduledCount in-use runtime file(s)/folder(s) under '$InstallDir' remain mapped in open applications and have been scheduled for deletion on the next Windows reboot."
    }
}
if ($RemoveUserData) {
    if ($userDataRemoved) {
        Write-Host "[Uninstall-KeyKeyWin] Unregistered KeyKey for Windows 11 and removed user data under '$userDataDir'."
    } else {
        Write-Host "[Uninstall-KeyKeyWin] Unregistered KeyKey for Windows 11. No user data directory existed under '$userDataDir'."
    }
} else {
    Write-Host "[Uninstall-KeyKeyWin] Unregistered KeyKey for Windows 11. User data in %APPDATA%\KeyKey was preserved."
}
