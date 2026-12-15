# Shared updater and deployment helpers for SmokeAPI (acidicoala/smoke), XStoreUnlocker (Zephkek/XStoreUnlocker),
# and ScreamAPI (JustinCredible1369/ScreamAPI).
# Designed to be dot-sourced by deploy_helper.ps1 and import_dlcs.ps1.

[System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12

$script:ReFixStudioName = "Cor$([char]0x00F8)na's Studios"

function Get-LatestGitHubReleaseAsset {
    param(
        [Parameter(Mandatory = $true)][string]$Repo,
        [string]$AssetPattern = "*.zip"
    )
    $headers = @{ "User-Agent" = "ReFix-Updater/2.7" }
    try {
        $apiUrl = "https://api.github.com/repos/$Repo/releases/latest"
        $rel = Invoke-RestMethod -Uri $apiUrl -Headers $headers -TimeoutSec 8 -ErrorAction Stop
        if ($rel -and $rel.tag_name) {
            $asset = $rel.assets | Where-Object { $_.name -like $AssetPattern } | Select-Object -First 1
            if (-not $asset -and $AssetPattern -ne "*.zip") {
                $asset = $rel.assets | Where-Object { $_.name -like "*.zip" } | Select-Object -First 1
            }
            if (-not $asset -and $AssetPattern -ne "*.rar") {
                $asset = $rel.assets | Where-Object { $_.name -like "*.rar" } | Select-Object -First 1
            }
            if ($asset -and $asset.browser_download_url) {
                return [PSCustomObject]@{
                    Tag     = "$($rel.tag_name)".Trim()
                    ZipUrl  = "$($asset.browser_download_url)"
                    ZipName = "$($asset.name)"
                }
            }
        }
    } catch {}

    # Fallback via GitHub /releases/latest redirect (resilient if GitHub REST API is rate-limited)
    try {
        $req = [System.Net.HttpWebRequest]::Create("https://github.com/$Repo/releases/latest")
        $req.Method = "HEAD"
        $req.AllowAutoRedirect = $false
        $req.Timeout = 8000
        $req.UserAgent = "ReFix-Updater/2.7"
        $resp = $req.GetResponse()
        $loc = $resp.Headers["Location"]
        $resp.Close()
        if ($loc -match "/releases/tag/([^/?#]+)$") {
            $tag = $Matches[1].Trim()
            $zipName = if ($Repo -ieq "acidicoala/smoke") {
                "smoke-$tag.zip"
            } elseif ($Repo -ieq "JustinCredible1369/ScreamAPI") {
                "Unofficial.Hotfix.for.v4.0.0-rc01.rar"
            } else {
                "XGameRuntime.zip"
            }
            return [PSCustomObject]@{
                Tag     = $tag
                ZipUrl  = "https://github.com/$Repo/releases/download/$tag/$zipName"
                ZipName = $zipName
            }
        }
    } catch {}

    return $null
}

function Resolve-CachedSmokeInfo {
    param([Parameter(Mandatory = $true)][string]$ToolDir, [string]$Version = "")
    if (-not (Test-Path -LiteralPath $ToolDir)) { return $null }
    $d64 = Join-Path $ToolDir "smoke64.dll"
    $d32 = Join-Path $ToolDir "smoke32.dll"
    $isV5 = $true
    if (-not (Test-Path -LiteralPath $d64)) {
        $d64 = Join-Path $ToolDir "smoke_api64.dll"
        $d32 = Join-Path $ToolDir "smoke_api32.dll"
        $isV5 = $false
    }
    if (-not (Test-Path -LiteralPath $d64)) { return $null }
    return [PSCustomObject]@{
        Tool      = "smoke"
        Version   = $Version
        ToolDir   = $ToolDir
        Dll64     = $d64
        Dll32     = if (Test-Path -LiteralPath $d32) { $d32 } else { "" }
        ConfigRef = Join-Path $ToolDir "smoke.config.zon"
        IsSmokeV5 = $isV5
    }
}

function Resolve-CachedScreamInfo {
    param([Parameter(Mandatory = $true)][string]$ToolDir, [string]$Version = "")
    if (-not (Test-Path -LiteralPath $ToolDir)) { return $null }
    $d64 = Join-Path $ToolDir "EOSSDK-Win64-Shipping.dll"
    $d32 = Join-Path $ToolDir "EOSSDK-Win32-Shipping.dll"
    if ((-not (Test-Path -LiteralPath $d64)) -and (-not (Test-Path -LiteralPath $d32))) { return $null }
    return [PSCustomObject]@{
        Tool      = "scream"
        Version   = $Version
        ToolDir   = $ToolDir
        Dll64     = if (Test-Path -LiteralPath $d64) { $d64 } else { "" }
        Dll32     = if (Test-Path -LiteralPath $d32) { $d32 } else { "" }
        ConfigRef = Join-Path $ToolDir "ScreamAPI.config.json"
    }
}

function Expand-DlcArchive {
    param(
        [Parameter(Mandatory = $true)][string]$ArchivePath,
        [Parameter(Mandatory = $true)][string]$DestinationDir
    )
    if ($ArchivePath -match '\.zip$') {
        Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue
        [System.IO.Compression.ZipFile]::ExtractToDirectory($ArchivePath, $DestinationDir)
        return
    }
    if ($ArchivePath -match '\.rar$') {
        $tarCmd = Get-Command "tar.exe" -ErrorAction SilentlyContinue
        if ($tarCmd) {
            & $tarCmd.Source -xf $ArchivePath -C $DestinationDir 2>$null
            if ($LASTEXITCODE -eq 0) { return }
        }
        foreach ($exe in @("7z.exe", "unrar.exe", "UnRAR.exe")) {
            $cmd = Get-Command $exe -ErrorAction SilentlyContinue
            if ($cmd) {
                if ($exe -ieq "7z.exe") {
                    & $cmd.Source x -y "-o$DestinationDir" $ArchivePath | Out-Null
                } else {
                    & $cmd.Source x -y $ArchivePath "$DestinationDir\" | Out-Null
                }
                if ($LASTEXITCODE -eq 0) { return }
            }
        }
        throw "Could not extract RAR archive ($ArchivePath): tar.exe/7z/unrar unavailable or failed."
    }
    throw "Unsupported archive format: $ArchivePath"
}

function Ensure-DlcTool {
    param(
        [Parameter(Mandatory = $true)][ValidateSet("smoke", "xstore", "scream")][string]$Tool,
        [Parameter(Mandatory = $true)][string]$BinDir
    )

    if ($env:REFIX_SKIP_TOOL_UPDATE -eq "1") {
        if ($Tool -eq "smoke") {
            $td = Join-Path $BinDir "tools\SmokeAPI"
            $vf = Join-Path $td "version.txt"
            $cv = if (Test-Path -LiteralPath $vf) { (Get-Content -LiteralPath $vf -Raw).Trim() } else { "" }
            return (Resolve-CachedSmokeInfo -ToolDir $td -Version $cv)
        }
        if ($Tool -eq "scream") {
            $tds = Join-Path $BinDir "tools\ScreamAPI"
            $vfs = Join-Path $tds "version.txt"
            $cvs = if (Test-Path -LiteralPath $vfs) { (Get-Content -LiteralPath $vfs -Raw).Trim() } else { "" }
            return (Resolve-CachedScreamInfo -ToolDir $tds -Version $cvs)
        }
        $tdx = Join-Path $BinDir "tools\XStoreUnlocker"
        $vfx = Join-Path $tdx "version.txt"
        $cvx = if (Test-Path -LiteralPath $vfx) { (Get-Content -LiteralPath $vfx -Raw).Trim() } else { "" }
        $xdll = Join-Path $tdx "XGameRuntime.dll"
        if (Test-Path -LiteralPath $xdll) {
            return [PSCustomObject]@{ Tool = "xstore"; Version = $cvx; ToolDir = $tdx; Dll = $xdll; IniRef = (Join-Path $tdx "xstore_unlocker.ini") }
        }
        return $null
    }

    $repo = if ($Tool -eq "smoke") { "acidicoala/smoke" } elseif ($Tool -eq "scream") { "JustinCredible1369/ScreamAPI" } else { "Zephkek/XStoreUnlocker" }
    $subDir = if ($Tool -eq "smoke") { "tools\SmokeAPI" } elseif ($Tool -eq "scream") { "tools\ScreamAPI" } else { "tools\XStoreUnlocker" }
    $toolDir = Join-Path $BinDir $subDir
    $verFile = Join-Path $toolDir "version.txt"
    $cachedVer = if (Test-Path -LiteralPath $verFile) { (Get-Content -LiteralPath $verFile -Raw -ErrorAction SilentlyContinue).Trim() } else { "" }
    $label = if ($Tool -eq "smoke") { "SmokeAPI" } elseif ($Tool -eq "scream") { "ScreamAPI" } else { "XStoreUnlocker" }
    $assetPattern = if ($Tool -eq "scream") { "*.rar" } else { "*.zip" }

    $cachedOk = if ($Tool -eq "smoke") {
        $null -ne (Resolve-CachedSmokeInfo -ToolDir $toolDir -Version $cachedVer)
    } elseif ($Tool -eq "scream") {
        $null -ne (Resolve-CachedScreamInfo -ToolDir $toolDir -Version $cachedVer)
    } else {
        Test-Path -LiteralPath (Join-Path $toolDir "XGameRuntime.dll")
    }

    $latest = Get-LatestGitHubReleaseAsset -Repo $repo -AssetPattern $assetPattern
    if ($latest) {
        if ($cachedOk -and $cachedVer -eq $latest.Tag) {
            Write-Host "  [OK] $label is up to date ($cachedVer)." -ForegroundColor Green
        } else {
            $actionDesc = if ($cachedVer) { "Updating $label ($cachedVer -> $($latest.Tag))" } else { "Downloading latest $label ($($latest.Tag))" }
            Write-Host "  [INFO] $actionDesc from GitHub..." -ForegroundColor Cyan
            $tmpRoot = Join-Path $env:TEMP ("refix_dl_" + $Tool + "_" + [System.Guid]::NewGuid().ToString("N"))
            $zipPath = Join-Path $tmpRoot $latest.ZipName
            $extractDir = Join-Path $tmpRoot "extracted"
            try {
                New-Item -ItemType Directory -Force -Path $extractDir | Out-Null
                New-Item -ItemType Directory -Force -Path $toolDir | Out-Null
                Invoke-WebRequest -Uri $latest.ZipUrl -OutFile $zipPath -UseBasicParsing -TimeoutSec 30 -Headers @{ "User-Agent" = "ReFix-Updater/2.7" } -ErrorAction Stop
                Expand-DlcArchive -ArchivePath $zipPath -DestinationDir $extractDir

                if ($Tool -eq "smoke") {
                    # Replace any previous SmokeAPI binaries/configs cleanly before copying the new release files.
                    Get-ChildItem -LiteralPath $toolDir -File -ErrorAction SilentlyContinue |
                        Where-Object { $_.Name -match '^(smoke|smoke_api|libsmoke)' } |
                        Remove-Item -Force -ErrorAction SilentlyContinue
                } elseif ($Tool -eq "scream") {
                    Get-ChildItem -LiteralPath $toolDir -File -ErrorAction SilentlyContinue |
                        Where-Object { $_.Name -match '^(EOSSDK-Win|ScreamAPI)' } |
                        Remove-Item -Force -ErrorAction SilentlyContinue
                } else {
                    Get-ChildItem -LiteralPath $toolDir -File -ErrorAction SilentlyContinue |
                        Where-Object { $_.Name -in @("XGameRuntime.dll", "xstore_unlocker.ini", "SETUP.txt") } |
                        Remove-Item -Force -ErrorAction SilentlyContinue
                }

                $copied = 0
                Get-ChildItem -LiteralPath $extractDir -Recurse -File | ForEach-Object {
                    if ($_.Extension -in @(".dll", ".zon", ".ini", ".txt", ".json")) {
                        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $toolDir $_.Name) -Force
                        $copied++
                    }
                }
                if ($copied -gt 0) {
                    [System.IO.File]::WriteAllText($verFile, $latest.Tag, (New-Object System.Text.UTF8Encoding $false))
                    $cachedVer = $latest.Tag
                    Write-Host "  [OK] $label $($latest.Tag) installed into $toolDir" -ForegroundColor Green
                }
            } catch {
                Write-Host "  [WARN] Could not download/extract $label ($($latest.Tag)): $_" -ForegroundColor Yellow
            } finally {
                Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    } elseif ($cachedOk) {
        Write-Host "  [NOTICE] GitHub unreachable; using cached $label ($cachedVer)." -ForegroundColor Yellow
    } else {
        Write-Host "  [WARN] Could not fetch $label from GitHub and no local cache exists in $toolDir." -ForegroundColor Yellow
    }

    if ($Tool -eq "smoke") {
        return (Resolve-CachedSmokeInfo -ToolDir $toolDir -Version $cachedVer)
    }
    if ($Tool -eq "scream") {
        return (Resolve-CachedScreamInfo -ToolDir $toolDir -Version $cachedVer)
    }
    $xDll = Join-Path $toolDir "XGameRuntime.dll"
    if (Test-Path -LiteralPath $xDll) {
        return [PSCustomObject]@{
            Tool    = "xstore"
            Version = $cachedVer
            ToolDir = $toolDir
            Dll     = $xDll
            IniRef  = Join-Path $toolDir "xstore_unlocker.ini"
        }
    }
    return $null
}

function Test-UsesXGameRuntime {
    param([Parameter(Mandatory = $true)][string]$TargetDir)
    if (-not (Test-Path -LiteralPath $TargetDir)) { return $false }

    $markers = @("MicrosoftGame.Config", "appxmanifest.xml", "gamelaunchhelper.exe", "XGameRuntime.dll", "XGameRuntime_o.dll")
    foreach ($m in $markers) {
        $hit = Get-ChildItem -LiteralPath $TargetDir -Filter $m -Recurse -Depth 3 -File -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { return $true }
    }

    $exes = Get-ChildItem -LiteralPath $TargetDir -Filter "*.exe" -Recurse -Depth 3 -File -ErrorAction SilentlyContinue | Select-Object -First 8
    foreach ($exe in $exes) {
        try {
            if ($exe.Length -lt 150MB) {
                $bytes = [System.IO.File]::ReadAllBytes($exe.FullName)
                $ascii = [System.Text.Encoding]::ASCII.GetString($bytes)
                if ($ascii -match "XGameRuntime\.dll") { return $true }
            }
        } catch {}
    }
    return $false
}

function Install-XStoreUnlocker {
    param(
        [Parameter(Mandatory = $true)][string[]]$TargetDirs,
        [Parameter(Mandatory = $true)][string]$BinDir,
        [string]$DLCMode = "all",
        [hashtable]$DLCList = @{}
    )

    $info = Ensure-DlcTool -Tool "xstore" -BinDir $BinDir
    if (-not $info -or -not (Test-Path -LiteralPath $info.Dll)) {
        Write-Host "  [WARN] XStoreUnlocker DLL unavailable; skipping XGameRuntime deployment." -ForegroundColor Yellow
        return 0
    }

    $proxySize = (Get-Item -LiteralPath $info.Dll).Length
    $sysXGame = Join-Path $env:SystemRoot "System32\XGameRuntime.dll"
    $unlockAllNum = if ($DLCMode.ToLower() -eq "none" -or $DLCMode.ToLower() -eq "custom") { "0" } else { "1" }
    $count = 0

    foreach ($dir in ($TargetDirs | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $dir)) { continue }
        $dstDll = Join-Path $dir "XGameRuntime.dll"
        $bakDll = Join-Path $dir "XGameRuntime_o.dll"
        $sysMarker = Join-Path $dir ".refix_xstore_sys32"

        if (-not (Test-Path -LiteralPath $bakDll)) {
            if (Test-Path -LiteralPath $dstDll) {
                $curLen = (Get-Item -LiteralPath $dstDll).Length
                if ($curLen -ne $proxySize) {
                    Copy-Item -LiteralPath $dstDll -Destination $bakDll -Force
                    Write-Host "  [OK] Backed up original XGameRuntime.dll -> XGameRuntime_o.dll in $dir" -ForegroundColor Green
                }
            } elseif (Test-Path -LiteralPath $sysXGame) {
                Copy-Item -LiteralPath $sysXGame -Destination $bakDll -Force
                [System.IO.File]::WriteAllText($sysMarker, "sys32`r`n", (New-Object System.Text.UTF8Encoding $false))
                Write-Host "  [OK] Copied System32 XGameRuntime.dll -> XGameRuntime_o.dll in $dir" -ForegroundColor Green
            }
        }

        Copy-Item -LiteralPath $info.Dll -Destination $dstDll -Force
        Write-Host "  [OK] Deployed XStoreUnlocker ($($info.Version)) -> $dstDll" -ForegroundColor Green

        $iniLines = @(
            "; =============================================================================",
            "; Generated by ReFix Import DLCs ($($script:ReFixStudioName))",
            "; NOTE: Only declare DLCs that you have legally purchased and own.",
            "; DISCLAIMER: This tool is provided strictly to declare legally owned DLCs",
            "; for local/offline compatibility. $($script:ReFixStudioName) is not responsible for",
            "; misuse or unauthorized DLC declarations.",
            "; =============================================================================",
            "[Settings]",
            "unlock_all=$unlockAllNum",
            "log_enabled=0",
            "",
            "[Blacklist]",
            "",
            "[DLCs]"
        )
        if ($DLCList) {
            foreach ($k in $DLCList.Keys) {
                $iniLines += "$k=1"
            }
        }
        $iniPath = Join-Path $dir "xstore_unlocker.ini"
        [System.IO.File]::WriteAllText($iniPath, ($iniLines -join "`r`n") + "`r`n", (New-Object System.Text.UTF8Encoding $false))
        Write-Host "  [OK] Generated $iniPath (unlock_all=$unlockAllNum)" -ForegroundColor Green
        $count++
    }
    return $count
}

function Test-UsesEOS {
    param([Parameter(Mandatory = $true)][string]$TargetDir)
    if (-not (Test-Path -LiteralPath $TargetDir)) { return $false }

    if (Test-Path -LiteralPath (Join-Path $TargetDir ".egstore")) { return $true }
    $markers = @("EOSSDK-Win64-Shipping.dll", "EOSSDK-Win32-Shipping.dll", "EOSSDK-Win64-Shipping_o.dll", "EOSSDK-Win32-Shipping_o.dll", "EOSSDK_original.dll")
    foreach ($m in $markers) {
        $hit = Get-ChildItem -LiteralPath $TargetDir -Filter $m -Recurse -Depth 4 -File -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { return $true }
    }
    return $false
}

function Install-ScreamAPI {
    param(
        [Parameter(Mandatory = $true)][string[]]$TargetDirs,
        [Parameter(Mandatory = $true)][string]$BinDir,
        [string]$DLCMode = "all",
        [hashtable]$DLCList = @{}
    )

    $info = Ensure-DlcTool -Tool "scream" -BinDir $BinDir
    if (-not $info -or ((-not $info.Dll64) -and (-not $info.Dll32))) {
        Write-Host "  [WARN] ScreamAPI DLLs unavailable; skipping Epic Games / EOS DLC deployment." -ForegroundColor Yellow
        return 0
    }

    $proxy64Size = if ($info.Dll64 -and (Test-Path -LiteralPath $info.Dll64)) { (Get-Item -LiteralPath $info.Dll64).Length } else { -1 }
    $proxy32Size = if ($info.Dll32 -and (Test-Path -LiteralPath $info.Dll32)) { (Get-Item -LiteralPath $info.Dll32).Length } else { -1 }
    $effMode = $DLCMode.ToLower()
    $defaultStatus = if ($effMode -eq "none" -or $effMode -eq "custom") { "original" } else { "unlocked" }
    $count = 0

    foreach ($dir in ($TargetDirs | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $dir)) { continue }
        $deployedHere = $false

        $dst64 = Join-Path $dir "EOSSDK-Win64-Shipping.dll"
        $bak64 = Join-Path $dir "EOSSDK-Win64-Shipping_o.dll"
        if ($info.Dll64 -and ((Test-Path -LiteralPath $dst64) -or (Test-Path -LiteralPath $bak64))) {
            if (-not (Test-Path -LiteralPath $bak64) -and (Test-Path -LiteralPath $dst64)) {
                $curLen = (Get-Item -LiteralPath $dst64).Length
                if ($curLen -ne $proxy64Size) {
                    Copy-Item -LiteralPath $dst64 -Destination $bak64 -Force
                    Write-Host "  [OK] Backed up original EOSSDK-Win64-Shipping.dll -> EOSSDK-Win64-Shipping_o.dll in $dir" -ForegroundColor Green
                }
            }
            Copy-Item -LiteralPath $info.Dll64 -Destination $dst64 -Force
            Write-Host "  [OK] Deployed ScreamAPI x64 ($($info.Version)) -> $dst64" -ForegroundColor Green
            $deployedHere = $true
        }

        $dst32 = Join-Path $dir "EOSSDK-Win32-Shipping.dll"
        $bak32 = Join-Path $dir "EOSSDK-Win32-Shipping_o.dll"
        if ($info.Dll32 -and ((Test-Path -LiteralPath $dst32) -or (Test-Path -LiteralPath $bak32))) {
            if (-not (Test-Path -LiteralPath $bak32) -and (Test-Path -LiteralPath $dst32)) {
                $curLen = (Get-Item -LiteralPath $dst32).Length
                if ($curLen -ne $proxy32Size) {
                    Copy-Item -LiteralPath $dst32 -Destination $bak32 -Force
                    Write-Host "  [OK] Backed up original EOSSDK-Win32-Shipping.dll -> EOSSDK-Win32-Shipping_o.dll in $dir" -ForegroundColor Green
                }
            }
            Copy-Item -LiteralPath $info.Dll32 -Destination $dst32 -Force
            Write-Host "  [OK] Deployed ScreamAPI x86 ($($info.Version)) -> $dst32" -ForegroundColor Green
            $deployedHere = $true
        }

        if ($deployedHere) {
            $overrideDlc = [ordered]@{}
            if ($defaultStatus -eq "original" -and $DLCList) {
                foreach ($k in $DLCList.Keys) {
                    $overrideDlc["$k"] = "unlocked"
                }
            }
            $screamCfg = [ordered]@{
                '$version'           = 4
                logging              = $false
                eos_logging          = $false
                block_metrics        = $false
                default_game_status  = $defaultStatus
                override_game_status = [ordered]@{}
                override_dlc_status  = $overrideDlc
                extra_entitlements   = [ordered]@{}
                mitmproxy            = [ordered]@{}
            }
            $cfgPath = Join-Path $dir "ScreamAPI.config.json"
            $jsonStr = ConvertTo-Json $screamCfg -Depth 6
            [System.IO.File]::WriteAllText($cfgPath, $jsonStr + "`r`n", (New-Object System.Text.UTF8Encoding $false))
            Write-Host "  [OK] Generated $cfgPath (default_game_status=$defaultStatus)" -ForegroundColor Green
            $count++
        }
    }
    return $count
}
