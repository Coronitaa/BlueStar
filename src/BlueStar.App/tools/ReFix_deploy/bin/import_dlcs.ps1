param(
    [Parameter(Mandatory=$true)]
    [string]$TargetDir,

    [string]$BinDir = "",
    [string]$Action = "install",   # "install" | "uninstall" | "status"
    [string]$AppId = "",
    [string]$GameName = "",
    [string]$DLCMode = "all",       # "all" | "none" | "custom"
    [string]$DLCs = ""              # Predefined DLC list (comma-separated AppIDs or AppID=Name pairs)
)

# Enable TLS 1.2
[System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12

$target = $TargetDir.TrimEnd('\').Trim('"')
if (-not (Test-Path $target)) {
    Write-Host "[ERROR] Target directory does not exist: $target" -ForegroundColor Red
    exit 1
}

if (-not $BinDir) {
    $BinDir = Join-Path $PSScriptRoot "..\bin"
}
$ensureScript = Join-Path $PSScriptRoot "ensure_dlc_tools.ps1"
if (Test-Path -LiteralPath $ensureScript) { . $ensureScript }
$studioName = "Cor$([char]0x00F8)na's Studios"

# Prerequisite folders (_CommonRedist\DotNet\4.8) can hold a stray ReFix.ini from an older
# wrong deploy; never treat it as the game's config (BlueStar issue #4).
$script:redistSegmentPattern = '(?i)[\\/](_commonredist|commonredist|_redist|redist|redists|redistributables?|prerequisites?|prereqs?|dotnet|directx|vcredist)[\\/]'
function Find-GameReFixIni {
    param([string]$Root)
    Get-ChildItem -Path $Root -Filter "ReFix.ini" -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName.Substring($Root.Length) -notmatch $script:redistSegmentPattern } |
        Sort-Object { ($_.FullName.Substring($Root.Length) -split '[\\/]').Count }, FullName |
        Select-Object -First 1
}

# --- 1. Locate all directories with steam_api*.dll ---
$targetDlls = Get-ChildItem -Path $target -Filter "steam_api*.dll" -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notlike "*_o.dll*" -and $_.Name -notlike "*_valve.dll*" -and $_.Name -notlike "*_goldberg.dll*" -and $_.FullName.Substring($target.Length) -notmatch $script:redistSegmentPattern }

$targetDirs = @()
foreach ($dll in $targetDlls) {
    if ($targetDirs -notcontains $dll.DirectoryName) {
        $targetDirs += $dll.DirectoryName
    }
}

if ($targetDirs.Count -eq 0) {
    $targetDirs += $target
}

# --- Action: STATUS ---
if ($Action -eq "status") {
    Write-Host "`n=== Import DLCs Status for $target ===" -ForegroundColor Cyan
    $reFixIni = Find-GameReFixIni -Root $target
    if ($reFixIni) {
        $iniContent = Get-Content -LiteralPath $reFixIni.FullName -Raw -ErrorAction SilentlyContinue
        $bypass = ($iniContent -match "(?m)^\s*BypassLicenseCheck\s*=\s*true")
        $eosUnlock = ($iniContent -match "(?m)^\s*UnlockDLCs\s*=\s*true")
        $dlcsLine = if ($iniContent -match "(?m)^\s*DLCs\s*=\s*([^\r\n]+)") { $Matches[1].Trim() } else { "all" }
        Write-Host "ReFix.ini: $($reFixIni.FullName)" -ForegroundColor White
        Write-Host "  - Installed: True (ReFix Built-in Import DLCs)" -ForegroundColor Green
        Write-Host "  - Steam BypassLicenseCheck: $bypass | DLCs: $dlcsLine" -ForegroundColor Yellow
        Write-Host "  - EOS UnlockDLCs: $eosUnlock" -ForegroundColor Yellow
    }
    foreach ($dir in $targetDirs) {
        $has64Bak = (Test-Path (Join-Path $dir "steam_api64_o.dll")) -or (Test-Path (Join-Path $dir "steam_api64_original.dll"))
        $has32Bak = (Test-Path (Join-Path $dir "steam_api_o.dll")) -or (Test-Path (Join-Path $dir "steam_api_original.dll"))
        $hasCreamIni = Test-Path (Join-Path $dir "cream_api.ini")
        $hasSmokeJson = Test-Path (Join-Path $dir "SmokeAPI.config.json")
        $hasSmokeZon = Test-Path (Join-Path $dir "smoke.config.zon")
        $hasXStore = (Test-Path (Join-Path $dir "XGameRuntime_o.dll")) -or (Test-Path (Join-Path $dir "xstore_unlocker.ini"))
        $hasScream = (Test-Path (Join-Path $dir "EOSSDK-Win64-Shipping_o.dll")) -or (Test-Path (Join-Path $dir "EOSSDK-Win32-Shipping_o.dll")) -or (Test-Path (Join-Path $dir "ScreamAPI.config.json"))
        $isInstalled = [bool]$reFixIni -or $hasXStore -or $hasScream -or (($has64Bak -or $has32Bak) -and ($hasCreamIni -or $hasSmokeJson -or $hasSmokeZon))
        
        $unlockMode = if ($hasXStore) { "XStoreUnlocker (XGameRuntime)" } elseif ($hasScream) { "ScreamAPI (Epic Games / EOS)" } elseif ($reFixIni) { "ReFix Native (Steam / XStore / EOS)" } else { "Unknown" }
        if ($hasCreamIni) {
            $iniContent = Get-Content (Join-Path $dir "cream_api.ini") -ErrorAction SilentlyContinue
            if ($iniContent -match "unlockall\s*=\s*true") { $unlockMode = "Import All (unlock_all=true)" }
            elseif ($iniContent -match "unlockall\s*=\s*false") { $unlockMode = "Specific Import or Disabled (unlock_all=false)" }
        }

        Write-Host "Directory: $dir" -ForegroundColor White
        Write-Host "  - Installed: $isInstalled" -ForegroundColor $(if ($isInstalled) { "Green" } else { "DarkGray" })
        Write-Host "  - Configured Mode: $unlockMode" -ForegroundColor Yellow
        Write-Host "  - Backup x64: $has64Bak | Backup x86: $has32Bak | XStore: $hasXStore | ScreamAPI: $hasScream" -ForegroundColor DarkGray
        Write-Host "  - cream_api.ini: $hasCreamIni | smoke.config.zon: $hasSmokeZon | SmokeAPI.config.json: $hasSmokeJson" -ForegroundColor DarkGray
    }
    exit 0
}

# --- Action: UNINSTALL ---
if ($Action -eq "uninstall") {
    Write-Host "`n=== Uninstalling Import DLCs in: $target ===" -ForegroundColor Yellow
    $restoredCount = 0
    foreach ($dir in $targetDirs) {
        $bak64 = Join-Path $dir "steam_api64_o.dll"
        $api64 = Join-Path $dir "steam_api64.dll"
        if (Test-Path $bak64) {
            if (Test-Path $api64) { Remove-Item -Path $api64 -Force }
            Move-Item -Path $bak64 -Destination $api64 -Force
            Write-Host "  [OK] Restored original steam_api64.dll in $dir" -ForegroundColor Green
            $restoredCount++
        }

        $bak32 = Join-Path $dir "steam_api_o.dll"
        $api32 = Join-Path $dir "steam_api.dll"
        if (Test-Path $bak32) {
            if (Test-Path $api32) { Remove-Item -Path $api32 -Force }
            Move-Item -Path $bak32 -Destination $api32 -Force
            Write-Host "  [OK] Restored original steam_api.dll in $dir" -ForegroundColor Green
            $restoredCount++
        }

        foreach ($cfg in @("cream_api.ini", "SmokeAPI.config.json", "SmokeAPI.json", "SmokeAPI.log", "SmokeAPI.cache.json", "smoke.config.zon", "smoke.log.jsonl", "xstore_unlocker.ini", "xstore_unlocker.log", "ScreamAPI.config.json", "ScreamAPI.log")) {
            $cfgPath = Join-Path $dir $cfg
            if (Test-Path $cfgPath) {
                Remove-Item -Path $cfgPath -Force -ErrorAction SilentlyContinue
                Write-Host "  [OK] Removed configuration file: $cfg" -ForegroundColor Green
            }
        }
    }

    # Restore EOSSDK-Win*-Shipping_o.dll across the target directory tree if ScreamAPI was installed
    foreach ($eosPair in @(@("EOSSDK-Win64-Shipping_o.dll", "EOSSDK-Win64-Shipping.dll"), @("EOSSDK-Win32-Shipping_o.dll", "EOSSDK-Win32-Shipping.dll"))) {
        $eosBaks = @(Get-ChildItem -Path $target -Filter $eosPair[0] -Recurse -File -ErrorAction SilentlyContinue)
        foreach ($eb in $eosBaks) {
            $eDir = $eb.DirectoryName
            $eDll = Join-Path $eDir $eosPair[1]
            if (Test-Path $eDll) { Remove-Item -Path $eDll -Force -ErrorAction SilentlyContinue }
            Move-Item -Path $eb.FullName -Destination $eDll -Force
            Write-Host "  [OK] Restored original $($eosPair[1]) in $eDir" -ForegroundColor Green
            foreach ($sCfg in @("ScreamAPI.config.json", "ScreamAPI.log")) {
                $sCfgPath = Join-Path $eDir $sCfg
                if (Test-Path $sCfgPath) { Remove-Item -Path $sCfgPath -Force -ErrorAction SilentlyContinue }
            }
            $restoredCount++
        }
    }

    # Restore XGameRuntime_o.dll across the target directory tree if XStoreUnlocker was installed
    $xBaks = @(Get-ChildItem -Path $target -Filter "XGameRuntime_o.dll" -Recurse -File -ErrorAction SilentlyContinue)
    foreach ($xb in $xBaks) {
        $xDir = $xb.DirectoryName
        $xDll = Join-Path $xDir "XGameRuntime.dll"
        $sysMarker = Join-Path $xDir ".refix_xstore_sys32"
        if (Test-Path $sysMarker) {
            if (Test-Path $xDll) { Remove-Item -Path $xDll -Force -ErrorAction SilentlyContinue }
            Remove-Item -Path $xb.FullName -Force -ErrorAction SilentlyContinue
            Remove-Item -Path $sysMarker -Force -ErrorAction SilentlyContinue
            Write-Host "  [OK] Removed XStoreUnlocker runtime from $xDir" -ForegroundColor Green
        } else {
            if (Test-Path $xDll) { Remove-Item -Path $xDll -Force -ErrorAction SilentlyContinue }
            Move-Item -Path $xb.FullName -Destination $xDll -Force
            Write-Host "  [OK] Restored original XGameRuntime.dll in $xDir" -ForegroundColor Green
        }
        $restoredCount++
    }

    if ($restoredCount -gt 0) {
        Write-Host "`n[SUCCESS] Import DLCs uninstalled and original Steam DLLs restored." -ForegroundColor Green
    } else {
        Write-Host "`n[NOTICE] No Import DLCs backups found to restore." -ForegroundColor Yellow
    }
    exit 0
}

# --- Action: INSTALL ---
$usesXGameRuntime = $false
if (Get-Command Test-UsesXGameRuntime -ErrorAction SilentlyContinue) {
    $usesXGameRuntime = Test-UsesXGameRuntime -TargetDir $target
}
$usesEOS = $false
if (Get-Command Test-UsesEOS -ErrorAction SilentlyContinue) {
    $usesEOS = Test-UsesEOS -TargetDir $target
}
$hasNativeSteamTop = @(Get-ChildItem -Path $target -Filter "steam_api*.dll" -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notlike "*_o.dll*" -and $_.Name -notlike "*_original.dll*" -and $_.Name -notlike "*_valve.dll*" }).Count -gt 0

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " [ReFix Import DLCs] Target: $target" -ForegroundColor Cyan
if ($usesXGameRuntime) {
    Write-Host " [ReFix Import DLCs] Engine: ReFix + XStoreUnlocker (XGameRuntime)" -ForegroundColor Cyan
} elseif ($usesEOS -and (-not $hasNativeSteamTop)) {
    Write-Host " [ReFix Import DLCs] Engine: ReFix + ScreamAPI (Epic Games / EOS)" -ForegroundColor Cyan
} else {
    Write-Host " [ReFix Import DLCs] Engine: ReFix + BLUESTAR SmokeAPI" -ForegroundColor Cyan
}
Write-Host " [NOTE] Only declare/import DLCs that you legally purchased and own." -ForegroundColor Yellow
Write-Host " [DISCLAIMER] Provided strictly to declare legally owned DLCs; $studioName" -ForegroundColor DarkGray
Write-Host "   accepts no liability for misuse or unauthorized declarations." -ForegroundColor DarkGray
Write-Host "============================================================" -ForegroundColor Cyan

# Check if ReFix is already deployed in this game (Steam, Epic, or MS Store).
$existingReFixIni = Find-GameReFixIni -Root $target
if ($existingReFixIni) {
    $iniText = Get-Content -LiteralPath $existingReFixIni.FullName -Raw -ErrorAction SilentlyContinue
    $effMode = $DLCMode.ToLower()
    $unlockVal = if ($effMode -eq "none" -or $DLCs -eq "none") { "false" } else { "true" }
    $dlcsVal = if ($unlockVal -eq "false") { "none" } elseif ($DLCs -and $DLCs -ne "all" -and $DLCs -ne "none") { $DLCs } else { "all" }

    $setIniKey = {
        param([string]$text, [string]$sec, [string]$key, [string]$val)
        if ($text -match "(?ms)^\[$sec\].*?(?=^\[|\z)") {
            $block = $Matches[0]
            if ($block -match "(?m)^\s*$key\s*=.*$") {
                $newBlock = [regex]::Replace($block, "(?m)^\s*$key\s*=.*$", "$key = $val")
            } else {
                $newBlock = $block.TrimEnd() + "`r`n$key = $val`r`n"
            }
            return $text.Replace($block, $newBlock)
        }
        return $text.TrimEnd() + "`r`n`r`n[$sec]`r`n$key = $val`r`n"
    }

    $iniText = & $setIniKey $iniText "Steam" "BypassLicenseCheck" $unlockVal
    $iniText = & $setIniKey $iniText "Steam" "DLCs" $dlcsVal
    $iniText = & $setIniKey $iniText "EOS" "UnlockDLCs" $unlockVal
    [System.IO.File]::WriteAllText($existingReFixIni.FullName, $iniText, (New-Object System.Text.UTF8Encoding $false))

    Write-Host "  [OK] Updated ReFix.ini ($($existingReFixIni.FullName)) -> BypassLicenseCheck=$unlockVal, DLCs=$dlcsVal, EOS.UnlockDLCs=$unlockVal" -ForegroundColor Green
    if ($usesXGameRuntime -and (Get-Command Install-XStoreUnlocker -ErrorAction SilentlyContinue)) {
        $xDirs = @($existingReFixIni.DirectoryName)
        if ($xDirs -notcontains $target -and (Test-Path (Join-Path $target "XGameRuntime.dll"))) { $xDirs += $target }
        Install-XStoreUnlocker -TargetDirs $xDirs -BinDir $BinDir -DLCMode $effMode | Out-Null
    } elseif ($usesEOS -and (-not $hasNativeSteamTop) -and (Get-Command Ensure-DlcTool -ErrorAction SilentlyContinue)) {
        Ensure-DlcTool -Tool "scream" -BinDir $BinDir | Out-Null
    } elseif (Get-Command Ensure-DlcTool -ErrorAction SilentlyContinue) {
        Ensure-DlcTool -Tool "smoke" -BinDir $BinDir | Out-Null
    }
    Write-Host "`n[SUCCESS] ReFix Import DLCs configured without overwriting ReFix emulator DLLs." -ForegroundColor Green
    exit 0
}

# Microsoft Store / XGameRuntime game (uses XStoreUnlocker instead of SmokeAPI)
if ($usesXGameRuntime -and (Get-Command Install-XStoreUnlocker -ErrorAction SilentlyContinue)) {
    $effMode = if ($DLCs -eq "none") { "none" } else { $DLCMode.ToLower() }
    $xDirs = @()
    foreach ($f in (Get-ChildItem -Path $target -Filter "XGameRuntime*.dll" -Recurse -Depth 3 -File -ErrorAction SilentlyContinue)) {
        if ($xDirs -notcontains $f.DirectoryName) { $xDirs += $f.DirectoryName }
    }
    if ($xDirs.Count -eq 0) {
        foreach ($exe in (Get-ChildItem -Path $target -Filter "*.exe" -Recurse -Depth 2 -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -notmatch 'Crash|Unity|Unins|Setup|gamelaunchhelper' })) {
            if ($xDirs -notcontains $exe.DirectoryName) { $xDirs += $exe.DirectoryName }
        }
    }
    if ($xDirs.Count -eq 0) { $xDirs = @($target) }
    $xDeployed = Install-XStoreUnlocker -TargetDirs $xDirs -BinDir $BinDir -DLCMode $effMode
    if ($xDeployed -gt 0) {
        Write-Host "`n[SUCCESS] XStoreUnlocker (XGameRuntime) configured for Microsoft Store game." -ForegroundColor Green
        exit 0
    }
}

# Pure Epic Games Store game (EOSSDK-Win64/32-Shipping.dll without ReFix or native steam_api*.dll)
$eosDlls = @(Get-ChildItem -Path $target -Filter "EOSSDK-Win*-Shipping.dll" -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notlike "*_o.dll*" -and $_.Name -notlike "*_original.dll*" })
$hasNativeSteam = $hasNativeSteamTop
if ($eosDlls.Count -gt 0 -and (-not $hasNativeSteam)) {
    $effMode = if ($DLCs -eq "none") { "none" } else { $DLCMode.ToLower() }
    $eosDirs = @()
    foreach ($ed in $eosDlls) {
        if ($eosDirs -notcontains $ed.DirectoryName) { $eosDirs += $ed.DirectoryName }
    }
    $screamDlcMap = @{}
    if ($DLCs -and $DLCs -ne "all" -and $DLCs -ne "none" -and $DLCs -ne "custom") {
        foreach ($it in ($DLCs -split '[,;]')) {
            $t = $it.Trim()
            if (-not $t) { continue }
            if ($t -match "^([^=]+)=(.+)$") { $screamDlcMap[$Matches[1].Trim()] = $Matches[2].Trim() }
            else { $screamDlcMap[$t] = $t }
        }
    }
    if (Get-Command Install-ScreamAPI -ErrorAction SilentlyContinue) {
        $sDeployed = Install-ScreamAPI -TargetDirs $eosDirs -BinDir $BinDir -DLCMode $effMode -DLCList $screamDlcMap
        if ($sDeployed -gt 0) {
            Write-Host "`n[SUCCESS] ScreamAPI (Epic Games / EOS) configured for Epic Games Store game." -ForegroundColor Green
            exit 0
        }
    }
    $refixEos = Join-Path $BinDir "lan\EOSSDK-Win64-Shipping.dll"
    if (-not (Test-Path $refixEos)) { $refixEos = Join-Path $BinDir "EOSSDK-Win64-Shipping.dll" }
    if (Test-Path $refixEos) {
        $unlockVal = if ($DLCMode.ToLower() -eq "none" -or $DLCs -eq "none") { "false" } else { "true" }
        foreach ($ed in $eosDlls) {
            if ($ed.Name -ine "EOSSDK-Win64-Shipping.dll") { continue }
            $bak = Join-Path $ed.DirectoryName "EOSSDK_original.dll"
            if (-not (Test-Path $bak)) {
                Copy-Item -LiteralPath $ed.FullName -Destination $bak -Force
                Write-Host "  [OK] Backed up original EOSSDK -> EOSSDK_original.dll in $($ed.DirectoryName)" -ForegroundColor Green
            }
            Copy-Item -LiteralPath $refixEos -Destination $ed.FullName -Force
            Write-Host "  [OK] Deployed ReFix EOS Import DLCs -> $($ed.FullName)" -ForegroundColor Green
        }
        $iniOut = Join-Path $target "ReFix.ini"
        $eosIni = "[Online]`r`nMode = goldberg`r`n`r`n[EOS]`r`nMode = emulated`r`nUnlockDLCs = $unlockVal`r`n"
        [System.IO.File]::WriteAllText($iniOut, $eosIni, (New-Object System.Text.UTF8Encoding $false))
        Write-Host "  [OK] Written $iniOut (UnlockDLCs = $unlockVal)" -ForegroundColor Green
        exit 0
    }
}

# 1. Resolve AppId if missing
$finalAppId = $AppId
if (-not $finalAppId -or $finalAppId -eq "0" -or $finalAppId -eq "480") {
    $appIdFile = Get-ChildItem -Path $target -Filter "steam_appid.txt" -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($appIdFile) {
        $content = Get-Content $appIdFile.FullName -Raw -ErrorAction SilentlyContinue
        if ($content -match "([0-9]{3,9})") { $finalAppId = $Matches[1].Trim() }
    }
}
if (-not $finalAppId -or $finalAppId -eq "0") {
    $finalAppId = "480"
}

$dlcList = @{}
$unlockAll = $true
$effectiveMode = $DLCMode.ToLower()

# 2. Process DLC selection mode
if ($effectiveMode -eq "none" -or $DLCs -eq "none") {
    Write-Host "[1/3] Selected Mode: NONE (Lock all DLCs)..." -ForegroundColor Yellow
    $unlockAll = $false
    $dlcList = @{}
} elseif ($effectiveMode -eq "custom" -or ($DLCs -and $DLCs -ne "all" -and $DLCs -ne "none")) {
    $unlockAll = $false
    
    # If DLCs parameter is already passed
    if ($DLCs -and $DLCs -ne "custom" -and $DLCs -ne "all") {
        Write-Host "[1/3] Processing provided custom DLC list..." -ForegroundColor Cyan
        $items = $DLCs -split '[,;]'
        foreach ($it in $items) {
            $trimIt = $it.Trim()
            if (-not $trimIt) { continue }
            if ($trimIt -match "^(\d+)=(.+)$") {
                $dlcList[$Matches[1].Trim()] = $Matches[2].Trim()
            } elseif ($trimIt -match "^\d+$") {
                $dlcList[$trimIt] = "DLC $trimIt"
            }
        }
    } else {
        # Interactive selection
        $selectScript = Join-Path $BinDir "select_dlcs.ps1"
        if (-not (Test-Path $selectScript)) {
            $selectScript = Join-Path $PSScriptRoot "select_dlcs.ps1"
        }

        if (Test-Path $selectScript) {
            $tmpOut = Join-Path $env:TEMP ("refix_dlc_sel_" + (Get-Random) + ".txt")
            & powershell -NoProfile -ExecutionPolicy Bypass -File $selectScript -AppId $finalAppId -GameName $GameName -OutputFile $tmpOut
            
            if (Test-Path $tmpOut) {
                $lines = Get-Content $tmpOut -ErrorAction SilentlyContinue
                if ($lines.Count -gt 0) {
                    $resMode = $lines[0].Trim().ToLower()
                    if ($resMode -eq "none") {
                        $unlockAll = $false
                        $dlcList = @{}
                    } elseif ($resMode -eq "all") {
                        $unlockAll = $true
                        if ($lines.Count -gt 2) {
                            for ($i = 2; $i -lt $lines.Count; $i++) {
                                if ($lines[$i] -match "^(\d+)=(.+)$") {
                                    $dlcList[$Matches[1].Trim()] = $Matches[2].Trim()
                                }
                            }
                        }
                    } else {
                        $unlockAll = $false
                        if ($lines.Count -gt 2) {
                            for ($i = 2; $i -lt $lines.Count; $i++) {
                                if ($lines[$i] -match "^(\d+)=(.+)$") {
                                    $dlcList[$Matches[1].Trim()] = $Matches[2].Trim()
                                }
                            }
                        } elseif ($lines.Count -gt 1 -and $lines[1].Trim()) {
                            foreach ($id in ($lines[1] -split ',')) {
                                if ($id.Trim()) { $dlcList[$id.Trim()] = "DLC $($id.Trim())" }
                            }
                        }
                    }
                }
                Remove-Item $tmpOut -Force -ErrorAction SilentlyContinue
            }
        }
    }
} else {
    # Mode "all" (Default)
    Write-Host "[1/3] Selected Mode: ALL (Import All DLCs)..." -ForegroundColor Cyan
    $unlockAll = $true

    if ($finalAppId -and $finalAppId -ne "480") {
        Write-Host "  [INFO] Querying official catalog on Steam Store API (AppID: $finalAppId)..." -ForegroundColor DarkGray
        try {
            Add-Type -AssemblyName System.Net.Http -ErrorAction SilentlyContinue
            $client = [System.Net.Http.HttpClient]::new()
            $client.Timeout = [TimeSpan]::FromSeconds(5)
            $apiUrl = "https://store.steampowered.com/api/appdetails?appids=$finalAppId"
            $response = $client.GetStringAsync($apiUrl).GetAwaiter().GetResult()
            $json = ConvertFrom-Json $response
            $appData = $json.$finalAppId.data
            if ($appData -and $appData.dlc) {
                $dlcIds = $appData.dlc
                Write-Host "  [OK] Found $($dlcIds.Count) official DLC(s) for AppID $finalAppId." -ForegroundColor Green
                foreach ($dId in $dlcIds) {
                    $dlcList["$dId"] = "DLC $dId"
                }
            }
        } catch {
            Write-Host "  [NOTICE] Could not query Steam Store API (Offline mode or connection error). Universal unlock_all will be applied." -ForegroundColor Yellow
        }
    }
}

# 3. Ensure latest SmokeAPI from GitHub and deploy in all relevant directories
Write-Host "[2/3] Checking/updating SmokeAPI release and deploying binaries..." -ForegroundColor Cyan
$smoke64 = ""
$smoke32 = ""
$isSmokeV5 = $true
if (Get-Command Ensure-DlcTool -ErrorAction SilentlyContinue) {
    $smokeInfo = Ensure-DlcTool -Tool "smoke" -BinDir $BinDir
    if ($smokeInfo) {
        $smoke64 = $smokeInfo.Dll64
        $smoke32 = $smokeInfo.Dll32
        $isSmokeV5 = [bool]$smokeInfo.IsSmokeV5
    }
}
if (-not $smoke64) {
    Write-Host "  [WARN] SmokeAPI binaries unavailable; check Internet connection." -ForegroundColor Yellow
}
$deployedCount = 0

foreach ($dir in $targetDirs) {
    $api64 = Join-Path $dir "steam_api64.dll"
    $bak64 = Join-Path $dir "steam_api64_o.dll"

    if (Test-Path $api64) {
        if (-not (Test-Path $bak64)) {
            Copy-Item -Path $api64 -Destination $bak64 -Force
            Write-Host "  [OK] Created backup: steam_api64.dll -> steam_api64_o.dll in $dir" -ForegroundColor Green
        }
    }
    if ($smoke64 -and (Test-Path $smoke64)) {
        Copy-Item -Path $smoke64 -Destination $api64 -Force
        Write-Host "  [OK] Deployed SmokeAPI 64-bit ($(Split-Path -Leaf $smoke64)) -> $api64" -ForegroundColor Green
        $deployedCount++
    }

    $api32 = Join-Path $dir "steam_api.dll"
    $bak32 = Join-Path $dir "steam_api_o.dll"
    if (Test-Path $api32) {
        if (-not (Test-Path $bak32)) {
            Copy-Item -Path $api32 -Destination $bak32 -Force
            Write-Host "  [OK] Created backup: steam_api.dll -> steam_api_o.dll in $dir" -ForegroundColor Green
        }
        if ($smoke32 -and (Test-Path $smoke32)) {
            Copy-Item -Path $smoke32 -Destination $api32 -Force
            Write-Host "  [OK] Deployed SmokeAPI 32-bit ($(Split-Path -Leaf $smoke32)) -> $api32" -ForegroundColor Green
            $deployedCount++
        }
    }

    # 4. Generate cream_api.ini + SmokeAPI configs (smoke.config.zon for v5+, SmokeAPI.config.json for legacy v4)
    Write-Host "[3/3] Generating DLC configuration files..." -ForegroundColor Cyan
    $unlockAllStr = if ($unlockAll) { "true" } else { "false" }
    
    $creamIniLines = @(
        "; =============================================================================",
        "; Generated by ReFix Import DLCs ($studioName)",
        "; NOTE: Only declare DLCs that you have legally purchased and own.",
        "; DISCLAIMER: $studioName is not responsible for misuse or unauthorized declarations.",
        "; =============================================================================",
        "[steam]",
        "appid = $finalAppId",
        "unlockall = $unlockAllStr",
        "orgapi = steam_api_o.dll",
        "orgapi64 = steam_api64_o.dll",
        "extraprotection = false",
        "forceoffline = false",
        "",
        "[steam_misc]",
        "disableuserinterface = false",
        "",
        "[dlc]"
    )
    foreach ($k in $dlcList.Keys) {
        $creamIniLines += "$k = $($dlcList[$k])"
    }
    $creamIniPath = Join-Path $dir "cream_api.ini"
    [System.IO.File]::WriteAllText($creamIniPath, ($creamIniLines -join "`r`n") + "`r`n", [System.Text.Encoding]::UTF8)
    Write-Host "  [OK] Generated $creamIniPath (unlockall = $unlockAllStr)" -ForegroundColor Green

    # Smoke v5 configuration (smoke.config.zon)
    $defaultStatusZon = if ($unlockAll) { ".unlocked" } else { ".original" }
    $overrideLines = @()
    $extraLines = @()
    foreach ($id in ($dlcList.Keys | Sort-Object { [long]$_ })) {
        $safeName = ("$($dlcList[$id])" -replace '"', '\"')
        $extraLines += "            .{ .id = $id, .name = `"$safeName`" },"
        if (-not $unlockAll) {
            $overrideLines += "        .{ .id = $id, .status = .unlocked },"
        }
    }
    $zonLines = @(
        "// Generated by ReFix Import DLCs ($studioName)",
        ".{",
        "    .version = 4,",
        "    .logging = false,",
        "    .default_app_status = $defaultStatusZon,",
        "    .auto_inject_inventory = true,",
        "    .override_app_status = .{},",
        "    .override_dlc_status = .{"
    ) + $overrideLines + @(
        "    },"
    )
    if ($extraLines.Count -gt 0 -and $finalAppId -ne "480") {
        $zonLines += @(
            "    .extra_dlcs = .{",
            "        .{ .app_id = $finalAppId, .dlcs = .{"
        ) + $extraLines + @(
            "        } },",
            "    },"
        )
    } else {
        $zonLines += "    .extra_dlcs = .{},"
    }
    $zonLines += @(
        "    .extra_inventory_items = .{},",
        "}"
    )
    $zonPath = Join-Path $dir "smoke.config.zon"
    [System.IO.File]::WriteAllText($zonPath, ($zonLines -join "`r`n") + "`r`n", (New-Object System.Text.UTF8Encoding $false))
    Write-Host "  [OK] Generated $zonPath (default_app_status = $defaultStatusZon)" -ForegroundColor Green

    # Legacy SmokeAPI v4 JSON config (SmokeAPI.config.json)
    $smokeJsonPath = Join-Path $dir "SmokeAPI.config.json"
    # SmokeAPI 4 config: "all" unlocks every DLC; a list unlocks only those; "none" leaves ownership as it is.
    # The known DLC list also goes to extra_dlcs, for games whose DLC list Steam does not return in full (Arma 3).
    $dlcStatus = [ordered]@{}
    $knownDlcs = [ordered]@{}
    foreach ($id in ($dlcList.Keys | Sort-Object { [long]$_ })) {
        $knownDlcs["$id"] = "$($dlcList[$id])"
        if (-not $unlockAll) { $dlcStatus["$id"] = "unlocked" }
    }
    $extraDlcs = [ordered]@{}
    if ($knownDlcs.Count -gt 0 -and $finalAppId -ne "480") { $extraDlcs["$finalAppId"] = [ordered]@{ dlcs = $knownDlcs } }
    $smokeConfig = [ordered]@{
        '$version' = 4
        logging = $false
        log_steam_http = $false
        default_app_status = if ($unlockAll) { "unlocked" } else { "original" }
        override_app_status = [ordered]@{}
        override_dlc_status = $dlcStatus
        auto_inject_inventory = $true
        extra_inventory_items = @()
        extra_dlcs = $extraDlcs
    }
    $jsonStr = ConvertTo-Json $smokeConfig -Depth 6
    [System.IO.File]::WriteAllText($smokeJsonPath, $jsonStr + "`r`n", (New-Object System.Text.UTF8Encoding $false))
    Write-Host "  [OK] Generated $smokeJsonPath (default_app_status = $($smokeConfig.default_app_status), $($dlcStatus.Count) DLC override(s))" -ForegroundColor Green
}

Write-Host "`n============================================================" -ForegroundColor Green
Write-Host " IMPORT DLCs COMPLETED SUCCESSFULLY" -ForegroundColor Green
Write-Host " Game: $GameName  |  AppID: $finalAppId" -ForegroundColor Green
if ($unlockAll) {
    Write-Host " Mode: Import ALL DLCs (unlock_all = true)" -ForegroundColor Green
} elseif ($dlcList.Count -gt 0) {
    Write-Host " Mode: Specific Import of $($dlcList.Count) DLC(s) (unlock_all = false)" -ForegroundColor Green
    foreach ($k in $dlcList.Keys) {
        Write-Host "   - ${k}: $($dlcList[$k])" -ForegroundColor White
    }
} else {
    Write-Host " Mode: NO DLCs Imported (unlock_all = false, empty list)" -ForegroundColor Yellow
}
Write-Host "============================================================" -ForegroundColor Green
