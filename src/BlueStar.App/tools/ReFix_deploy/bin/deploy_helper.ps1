param(
    [string]$TargetDir = "",
    [string]$BinDir = "",
    [string]$ExeDir = "",
    [string]$EngineType = "",
    [string]$OnlineMode = "goldberg",
    [string]$PhotonAppId = "",
    [string]$PhotonRegion = "",
    [string]$GameName = "",
    [string]$UserName = "",
    [string]$SteamId = "",
    [string]$RealAppId = "480",
    [string]$MaskAppId = "480",
    [string]$Language = "english",
    [string]$DLCs = "",
    [string]$DLCMode = "none",
    [string]$ListenPort = "47584",
    [string]$CustomBroadcasts = "",
    [string]$AppIdRealtime = "",
    [string]$AppIdFusion = "",
    [string]$AppIdVoice = "",
    [string]$ArbitrationMode = "auto",
    [string]$DefaultRegion = "sa",
    [string]$OverlayMode = "",
    [string]$PortableRuntime = ""
)

# Fallback to environment variables if parameters were omitted or empty
if (-not $TargetDir -and $env:REFIX_TARGET_DIR) { $TargetDir = $env:REFIX_TARGET_DIR }
if (-not $BinDir    -and $env:REFIX_BIN_DIR)    { $BinDir    = $env:REFIX_BIN_DIR }
if (-not $ExeDir    -and $env:REFIX_EXE_DIR)    { $ExeDir    = $env:REFIX_EXE_DIR }
if (-not $EngineType -and $env:REFIX_ENGINE_TYPE) { $EngineType = $env:REFIX_ENGINE_TYPE }
if (-not $OnlineMode -and $env:REFIX_ONLINE_MODE) { $OnlineMode = $env:REFIX_ONLINE_MODE }
if (-not $GameName  -and $env:REFIX_GAME_NAME)  { $GameName  = $env:REFIX_GAME_NAME }
if (-not $UserName  -and $env:REFIX_USERNAME)   { $UserName  = $env:REFIX_USERNAME }
if (-not $SteamId   -and $env:REFIX_STEAM_ID)   { $SteamId   = $env:REFIX_STEAM_ID }
if (-not $SteamId   -and $env:REFIX_STEAMID)    { $SteamId   = $env:REFIX_STEAMID }
if ((-not $RealAppId -or $RealAppId -eq "480") -and $env:REFIX_REAL_APPID) { $RealAppId = $env:REFIX_REAL_APPID }
if ((-not $MaskAppId -or $MaskAppId -eq "480") -and $env:REFIX_MASK_APPID) { $MaskAppId = $env:REFIX_MASK_APPID }
if ((-not $ListenPort -or $ListenPort -eq "47584") -and $env:REFIX_LAN_PORT) { $ListenPort = $env:REFIX_LAN_PORT }
if (-not $DLCMode   -and $env:REFIX_DLC_MODE)   { $DLCMode   = $env:REFIX_DLC_MODE }
if (-not $DLCs      -and $env:REFIX_DLCS)       { $DLCs      = $env:REFIX_DLCS }
if (-not $CustomBroadcasts -and $env:REFIX_CUSTOM_BROADCASTS) { $CustomBroadcasts = $env:REFIX_CUSTOM_BROADCASTS }
if (-not $PhotonAppId -and $env:REFIX_PHOTON_APPID) { $PhotonAppId = $env:REFIX_PHOTON_APPID }
if (-not $PhotonRegion -and $env:REFIX_PHOTON_REGION) { $PhotonRegion = $env:REFIX_PHOTON_REGION }
if (-not $OverlayMode -and $env:REFIX_OVERLAY_MODE) { $OverlayMode = $env:REFIX_OVERLAY_MODE }
if (-not $PortableRuntime -and $env:REFIX_PORTABLE_RUNTIME) { $PortableRuntime = $env:REFIX_PORTABLE_RUNTIME }

# Normalize all directory parameters to robust absolute paths
if ($BinDir -and (Test-Path -LiteralPath $BinDir)) { $BinDir = (Resolve-Path -LiteralPath $BinDir).Path }
if ($TargetDir -and (Test-Path -LiteralPath $TargetDir)) { $TargetDir = (Resolve-Path -LiteralPath $TargetDir).Path }
if ($ExeDir -and (Test-Path -LiteralPath $ExeDir)) { $ExeDir = (Resolve-Path -LiteralPath $ExeDir).Path }

$ensureDlcToolsScript = Join-Path $PSScriptRoot "ensure_dlc_tools.ps1"
if (Test-Path -LiteralPath $ensureDlcToolsScript) { . $ensureDlcToolsScript }

# Smart game detection fallback: if EngineType, RealAppId, ExeDir or GameName were omitted or default, detect them dynamically
if ($TargetDir -and (Test-Path -LiteralPath $TargetDir)) {
    $detectorScript = Join-Path $BinDir "detect_game.ps1"
    if (-not (Test-Path -LiteralPath $detectorScript)) {
        $detectorScript = Join-Path $PSScriptRoot "detect_game.ps1"
    }
    if (Test-Path -LiteralPath $detectorScript) {
        $detectionOutput = & powershell -NoProfile -ExecutionPolicy Bypass -File $detectorScript -TargetDir $TargetDir
        $detectedProps = @{}
        foreach ($dLine in $detectionOutput) {
            if ($dLine -match "^([^=]+)=(.*)$") {
                $detectedProps[$Matches[1].Trim()] = $Matches[2].Trim()
            }
        }
        $script:storeType = if ($detectedProps.ContainsKey("STORE_TYPE")) { $detectedProps["STORE_TYPE"] } else { "steam" }
        if (-not $EngineType -and $detectedProps["ENGINE_TYPE"]) {
            $EngineType = $detectedProps["ENGINE_TYPE"]
            Write-Host "[AutoDetect] Engine Type: $EngineType"
        }
        if ((-not $ExeDir -or $ExeDir -eq $TargetDir) -and $detectedProps["EXE_DIR"]) {
            $ExeDir = $detectedProps["EXE_DIR"]
            Write-Host "[AutoDetect] Exe Directory: $ExeDir"
        }
        if ((-not $GameName) -and $detectedProps["GAME_NAME"]) {
            $GameName = $detectedProps["GAME_NAME"]
            Write-Host "[AutoDetect] Game Name: $GameName"
        }
        if ((-not $RealAppId -or $RealAppId -eq "480") -and $detectedProps["DETECTED_APPID"] -and $detectedProps["DETECTED_APPID"] -ne "0" -and $detectedProps["DETECTED_APPID"] -ne "480") {
            $RealAppId = $detectedProps["DETECTED_APPID"]
            Write-Host "[AutoDetect] Real AppID: $RealAppId"
        }
    }
}
if (-not $EngineType) { $EngineType = "Native" }

# Free-to-play games (Brawlhalla) are in every Steam library and their own backend checks a Steam ticket for the
# real AppID, so ReFix Online keeps the real AppID instead of masking it as 480. Offline lookup keeps 480.
if ($OnlineMode -eq "valve" -and $MaskAppId -eq "480" -and $RealAppId -match '^\d+$' -and $RealAppId -ne "480") {
    try {
        $details = Invoke-RestMethod -TimeoutSec 10 -Uri "https://store.steampowered.com/api/appdetails?appids=$RealAppId&filters=basic"
        if ($details."$RealAppId".data.is_free -eq $true) {
            $MaskAppId = $RealAppId
            Write-Host "[INFO] AppID $RealAppId is free to play on Steam: ReFix Online will use it without masking."
        }
    } catch {
        Write-Host "[INFO] Could not ask the Steam store whether AppID $RealAppId is free to play; masking it as 480."
    }
}
# In-game overlay of ReFix LAN: refix (default) | steam | none (also 1 / 2 / 3)
switch -Regex ("$OverlayMode".Trim().ToLower()) {
    '^(2|steam)$' { $OverlayMode = "steam" }
    '^(3|none|off)$' { $OverlayMode = "none" }
    default { $OverlayMode = "refix" }
}

# Clean paths by trimming whitespace and trailing quotes/slashes
if ($TargetDir) { $TargetDir = $TargetDir.Trim().Trim('"').TrimEnd('\').TrimEnd('/') }
if ($BinDir)    { $BinDir    = $BinDir.Trim().Trim('"').TrimEnd('\').TrimEnd('/') }
if ($ExeDir)    { $ExeDir    = $ExeDir.Trim().Trim('"').TrimEnd('\').TrimEnd('/') }
if (-not $ExeDir) { $ExeDir  = $TargetDir }

# ReFix products, each with its own binaries:
#   bin\lan\          ReFix Mixed (LAN + Online): the LAN emulator (no Steam client needed) with optional Steam online services
#   bin\lan_offline\  ReFix Offline LAN: the LAN build of the previous release, LAN only (OnlineMode "lanoffline")
#   bin\online\       ReFix Online Legacy: steam_api64.dll / winmm.dll / EOSSDK / x86\steam_api.dll via the Steam client
# No fallback to bin\ itself: deploying one product's DLL for the other would silently break the game.
# Offline LAN deploys exactly like ReFix LAN from here on (same files, same ReFix.ini), only from its own folder.
$lanProduct = "lan"
if ($OnlineMode -eq "lanoffline") { $lanProduct = "lan_offline"; $OnlineMode = "goldberg" }
$productName = if ($OnlineMode -in @("goldberg", "offline", "lan", "mixed")) { $lanProduct } else { "online" }
$ProductBinDir = Join-Path $BinDir $productName
if (-not (Test-Path -LiteralPath (Join-Path $ProductBinDir "steam_api64.dll"))) {
    $buildHint = if ($productName -eq "lan") { "build.bat" } elseif ($productName -eq "lan_offline") { "copy bin\lan from the previous release" } else { "build_online.bat" }
    Write-Host "[ERROR] ReFix $productName binaries not found in $ProductBinDir (run $buildHint)" -ForegroundColor Red
    exit 1
}
Write-Host "[*] ReFix product: $productName (binaries from $ProductBinDir)" -ForegroundColor Cyan

if (-not (Test-Path -LiteralPath $TargetDir)) {
    Write-Host "[ERROR] Target directory does not exist: $TargetDir" -ForegroundColor Red
    exit 1
}
if (-not (Test-Path -LiteralPath $BinDir)) {
    Write-Host "[ERROR] Binary directory does not exist: $BinDir" -ForegroundColor Red
    exit 1
}

Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host " [ReFix Deploy Engine] Target: $TargetDir" -ForegroundColor Cyan
Write-Host " [ReFix Deploy Engine] ExeDir: $ExeDir" -ForegroundColor Cyan
Write-Host " [ReFix Deploy Engine] Mode:   $OnlineMode ($EngineType)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

# ------------------------------------------------------------
# Helper: Persistent Identity Generator & Synchronizer
# ------------------------------------------------------------
function Get-Or-Generate-Identity {
    param(
        [string]$ConfigPath,
        [string]$InputName,
        [string]$BasePath,
        [string]$InputSteamId = ""
    )

    $finalSteamId = ""
    $finalName = ""
    $autoGenerateSteamId = $true

    # Identity source: the game's ReFix.ini, or on a first deploy the ReFix.ini of the package AutoDeploy runs from
    # (bin\ReFix.ini), so IdentityMode = fixed + SteamId set once there applies to every new folder (issue #30).
    $identitySource = $ConfigPath
    if (-not (Test-Path -LiteralPath $identitySource) -and $BinDir) {
        $packageIni = Join-Path $BinDir "ReFix.ini"
        if (Test-Path -LiteralPath $packageIni) { $identitySource = $packageIni }
    }
    if (Test-Path -LiteralPath $identitySource) {
        $iniLines = Get-Content -LiteralPath $identitySource -ErrorAction SilentlyContinue
        $identityMode = ""
        foreach ($line in $iniLines) {
            # IdentityMode is the documented switch; AutoGenerateSteamId is kept for older ReFix.ini files.
            if ($line -match "^\s*IdentityMode\s*=\s*(auto|fixed)\s*(;.*)?$") {
                $identityMode = $Matches[1].ToLowerInvariant()
            }
            if ($line -match "^\s*AutoGenerateSteamId\s*=\s*(false|0)\s*$") {
                $autoGenerateSteamId = $false
            }
            if ($line -match "^\s*SteamId\s*=\s*([0-9]{15,20})\s*$") {
                $candidate = $Matches[1].Trim()
                if ($candidate -ne "0" -and $candidate.Length -ge 15) {
                    $finalSteamId = $candidate
                }
            }
            if ($line -match "^\s*Name\s*=\s*(.+)$") {
                $n = $Matches[1].Trim()
                if ($n -and $n -ne "Player") {
                    $finalName = $n
                }
            }
        }
        if ($identityMode -eq "fixed") { $autoGenerateSteamId = $false }
        elseif ($identityMode -eq "auto") { $autoGenerateSteamId = $true }
    }

    # If an explicit SteamID was provided during deployment, prioritize it
    if ($InputSteamId -and $InputSteamId.Trim() -ne "" -and $InputSteamId.Trim() -match "^[0-9]{15,20}$") {
        $finalSteamId = $InputSteamId.Trim()
        $autoGenerateSteamId = $false
    }

    # If an explicit name was provided during deployment, prioritize it
    if ($InputName -and $InputName.Trim() -ne "") {
        $finalName = $InputName.Trim()
    }

    # Generate machine-unique SteamID if AutoGenerateSteamId is true or SteamId is missing
    if ($autoGenerateSteamId -or (-not $finalSteamId)) {
        $rawString = ""
        try {
            $guid = (Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Cryptography" -Name "MachineGuid" -ErrorAction SilentlyContinue).MachineGuid
            if ($guid) { $rawString += $guid }
        } catch {}
        if (-not $rawString) {
            $rawString += $env:COMPUTERNAME + "_" + $env:USERNAME
        }

        $md5 = [System.Security.Cryptography.MD5]::Create()
        $hashBytes = $md5.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($rawString))
        $accountId = [System.BitConverter]::ToUInt32($hashBytes, 0)
        $accountId = ($accountId -band 0x1FFFFFFF) + 100000000
        $basePrefix = [uint64]76561197960265728
        $generatedSteamId = $basePrefix + [uint64]$accountId
        $finalSteamId = "$generatedSteamId"

        Write-Host "  [IDENTITY] Machine-Unique SteamID64: $finalSteamId (AutoGenerate=true)" -ForegroundColor Yellow
    } else {
        Write-Host "  [IDENTITY] Preserving manual SteamID64: $finalSteamId (AutoGenerate=false)" -ForegroundColor Green
    }

    if (-not $finalName -or $finalName -eq "Player") {
        $shortHex = ($finalSteamId.Substring($finalSteamId.Length - 4))
        $finalName = "Player_$shortHex"
        Write-Host "  [IDENTITY] Assigned LAN persona name: $finalName" -ForegroundColor Yellow
    } else {
        Write-Host "  [IDENTITY] Persona Name: $finalName" -ForegroundColor Green
    }

    return @{
        SteamId             = $finalSteamId
        Name                = $finalName
        AutoGenerateSteamId = if ($autoGenerateSteamId) { "true" } else { "false" }
    }
}

# ============================================================
# ------------------------------------------------------------
# Helper: UNAE Network Topology Detection Engine (PowerShell)
# ------------------------------------------------------------
# An older ReFix copied the Fusion Shared server into every game: drop it where the game does not use Fusion.
function Remove-UnusedFusionServer([string]$Dir) {
    $fusion = Join-Path $Dir "ReFix\FusionShared"
    if (-not (Test-Path -LiteralPath (Join-Path $fusion "ReFixFusionShared.exe"))) { return }
    Remove-Item -LiteralPath $fusion -Recurse -Force -ErrorAction SilentlyContinue
    $parent = Join-Path $Dir "ReFix"
    if (-not (Get-ChildItem -LiteralPath $parent -Force -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $parent -Force -ErrorAction SilentlyContinue }
    Write-Host "  [OK] Removed the Fusion Shared server: this game does not use Photon Fusion" -ForegroundColor Green
}

function Detect-UNAE-Topology {
    param([string]$TargetDir)

    # ReFix's own Fusion Shared server (ReFix\FusionShared) carries Fusion/NanoSockets DLLs: never count it as the game's.
    $photonDlls = @(Get-ChildItem -LiteralPath $TargetDir -Filter "*.dll" -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\ReFix\\FusionShared\\' })
    $hasPhotonRealtime = ($photonDlls | Where-Object { $_.Name -in @("PhotonRealtime.dll","Photon.Realtime.dll","PhotonClient.dll") } | Measure-Object).Count -gt 0
    $hasPhoton3Unity   = ($photonDlls | Where-Object { $_.Name -eq "Photon3Unity3D.dll" } | Measure-Object).Count -gt 0
    $hasPhotonVoice    = ($photonDlls | Where-Object { $_.Name -eq "PhotonVoice.dll" } | Measure-Object).Count -gt 0
    $hasPhotonFusion   = ($photonDlls | Where-Object { $_.Name -eq "Fusion.Runtime.dll" } | Measure-Object).Count -gt 0
    $hasNanosockets    = ($photonDlls | Where-Object { $_.Name -eq "nanosockets.dll" } | Measure-Object).Count -gt 0
    $hasMirror         = ($photonDlls | Where-Object { $_.Name -eq "Mirror.dll" } | Measure-Object).Count -gt 0
    $hasKcp            = ($photonDlls | Where-Object { $_.Name -eq "kcp2k.dll" } | Measure-Object).Count -gt 0
    $hasEOS            = ($photonDlls | Where-Object { $_.Name -like "*EOSSDK*.dll" } | Measure-Object).Count -gt 0
    $hasPlayFab        = ($photonDlls | Where-Object { $_.Name -in @("PlayFabMultiplayerWin.dll","PartyWin.dll") } | Measure-Object).Count -gt 0

    $il2cppMeta = Get-ChildItem -LiteralPath $TargetDir -Filter "global-metadata.dat" -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1
    $il2cppPUN = $false
    $il2cppFusion = $false
    if ($il2cppMeta) {
        try {
            $bytes = [System.IO.File]::ReadAllBytes($il2cppMeta.FullName)
            $contentStr = [System.Text.Encoding]::ASCII.GetString($bytes, 0, [Math]::Min($bytes.Length, 4194304))
            if ($contentStr -match "Photon\.Pun|ConnectToRegionMaster|PhotonHandler") { $il2cppPUN = $true }
            if ($contentStr -match "Fusion\.NetworkRunner|Fusion\.Runtime") { $il2cppFusion = $true }
            # The Fusion names can sit past the first 4 MB: look at the whole file before leaving the server out.
            elseif ([System.Text.Encoding]::ASCII.GetString($bytes) -match "Fusion\.NetworkRunner|Fusion\.Runtime") { $il2cppFusion = $true }
            if ($contentStr -match "Photon\.Voice|VoiceClient") { $hasPhotonVoice = $true }
        } catch {}
    }

    # Only Photon Fusion games need ReFix's Fusion Shared server (ReFix\FusionShared, ~7 MB).
    $script:usesFusion = $hasPhotonFusion -or $il2cppFusion
    $usesPhoton = $hasPhotonRealtime -or $hasPhoton3Unity -or $hasPhotonVoice -or $hasPhotonFusion -or $il2cppPUN -or $il2cppFusion

    # Topology B: hybrid (Fusion + nanosockets, Mirror + EOS WebRTC). Checked before topology C so that
    # hybrid games with an auxiliary voice channel (Dumb Ways to Build) are not taken for pure cloud relay.
    if ($hasPhotonFusion -or $il2cppFusion -or $hasNanosockets -or $hasMirror -or $hasKcp -or $hasEOS) {
        $port = if ($hasNanosockets -or $hasPhotonFusion -or $il2cppFusion) { "27015" } else { "7777" }
        return @{
            Topology = "TopologyB"
            Name = "Topology B: hybrid (EOS P2P / Mirror / Fusion)"
            Transport = "WAN: Steam SDR P2P (AppID 480) / LAN: Sockets Directos (Hold Buffer)"
            Color = "Cyan"
            DirectP2PAllowed = $true
            P2PPort = $port
            UsesPhoton = $usesPhoton
            UsesPlayFab = $hasPlayFab
        }
    } elseif ($hasPhotonRealtime -or $hasPhoton3Unity -or $il2cppPUN -or $hasPhotonVoice) {
        return @{
            Topology = "TopologyC"
            Name = "Topology C: cloud relay (PUN 2 / Photon Voice)"
            Transport = "Tier 4 Photon Cloud Relay (DRPI Preservacion Dinamica)"
            Color = "Yellow"
            DirectP2PAllowed = $false
            P2PPort = "7777"
            UsesPhoton = $usesPhoton
            UsesPlayFab = $hasPlayFab
        }
    } else {
        $defaultP2PPort = if ($EngineType -eq "Source") { "27015" } else { "7777" }
        return @{
            Topology = "TopologyA"
            Name = "Topology A: direct sockets (P2P / LAN / Steam relay)"
            Transport = "Tier 1 LAN Autonoma / Tier 2 WAN Steam SDR P2P"
            Color = "Green"
            DirectP2PAllowed = $true
            P2PPort = $defaultP2PPort
            UsesPhoton = $usesPhoton
            UsesPlayFab = $hasPlayFab
        }
    }
}

# ------------------------------------------------------------
# Writes ReFix.ini, keeping the values a previous install or the user set
# ------------------------------------------------------------
function Generate-UNAE-ReFixIni {
    param(
        [string]$IniPath,
        [hashtable]$P
    )

    $existing = @{}
    if (Test-Path $IniPath) {
        $curSec = "General"
        Get-Content $IniPath -ErrorAction SilentlyContinue | ForEach-Object {
            $line = $_.Trim()
            if ($line -match "^\[(.*)\]$") {
                $curSec = $Matches[1].Trim()
            } elseif ($line -match "^([^=;]+)=(.*)$") {
                $existing["$curSec/$($Matches[1].Trim())"] = $Matches[2].Trim()
            }
        }
    }

    $Pick = {
        param($sec, $key, $fallback)
        if ($existing.ContainsKey("$sec/$key") -and $existing["$sec/$key"] -ne "") {
            return $existing["$sec/$key"]
        }
        return $fallback
    }

    $realtimeCandidate = if ($P.AppIdRealtime) { $P.AppIdRealtime } elseif ($P.PhotonAppId) { $P.PhotonAppId } else { "" }
    $regionCandidate   = if ($P.DefaultRegion) { $P.DefaultRegion } elseif ($P.PhotonRegion) { $P.PhotonRegion } else { "sa" }

    $appIdRealtime = & $Pick "Photon" "AppIdRealtime" $realtimeCandidate
    $appIdFusion   = & $Pick "Photon" "AppIdFusion"   $P.AppIdFusion
    $appIdVoice    = & $Pick "Voice"  "AppIdVoice"    $P.AppIdVoice
    $arbMode       = & $Pick "Network" "Mode"         $P.ArbitrationMode
    $defRegion     = & $Pick "Photon" "DefaultRegion" $regionCandidate
    $bypassVal     = if ($P.DLCMode -eq "none") { "false" } else { "true" }
    $hasEosOrig    = (Get-ChildItem -LiteralPath $TargetDir -Filter "EOSSDK_original.dll" -Recurse -File -ErrorAction SilentlyContinue | Measure-Object).Count -gt 0
    $eosModeDefault = if ($hasEosOrig) { "passthrough" } elseif ($P.OnlineMode -in @("goldberg", "offline", "lan", "mixed")) { "emulated" } else { "passthrough" }
    $eosMode       = & $Pick "EOS" "Mode" $eosModeDefault
    $eosAuthDefault = if ($eosMode -eq "passthrough") { "true" } elseif ($P.OnlineMode -in @("goldberg", "offline", "lan", "mixed")) { "false" } else { "true" }
    $eosAuth       = & $Pick "EOS" "DeviceIdAuth" $eosAuthDefault
    # ReFix decides the Photon backend: a detected Photon stack (PUN2/Realtime/Voice/Fusion) in a
    # no-third-party mode uses the local emulator (ReFixCloud over Steam P2P); otherwise real Photon.
    $photonDefault = if ($P.UsesPhoton -and ($P.OnlineMode -in @("valve","goldberg","offline","lan","mixed"))) { "ReFixCloud" } else { "OfficialPhoton" }
    $photonBackend = & $Pick "Photon" "Backend" $photonDefault
    # OfficialPhoton is what older ReFix versions wrote for every game, so an existing value is not a user
    # choice: re-decide it. Without this a redeploy keeps the emulator off on one PC while the other uses it,
    # and the joining player hits real Photon Cloud with a Spacewar ticket ("Custom Authentication Failed").
    if ($photonBackend -eq "OfficialPhoton") { $photonBackend = $photonDefault }
    $playFabDefault = if ($P.UsesPlayFab) { "ReFixPlayFab" } else { "auto" }
    $playFabBackend = & $Pick "PlayFab" "Backend" $playFabDefault
    if ($P.UsesPlayFab -and $playFabBackend -eq "auto") { $playFabBackend = "ReFixPlayFab" }
    if (-not $P.UsesPlayFab -and $playFabBackend -eq "ReFixPlayFab") { $playFabBackend = "auto" }
    # Server list: searched under the game's real AppID when it is known and masked (Spacewar), so the game's public
    # dedicated / community servers show up; as 480 they never did. An existing "false" is what older templates
    # always wrote, not a choice: re-decided like the Photon backend above. "true" set by hand is kept.
    $realId = "$($P.RealAppId)"
    $knowsReal = $realId -and $realId -ne "0" -and $realId -ne "480" -and $realId -ne "$($P.MaskAppId)"
    $serverListOverride = & $Pick "ServerBrowser" "OverrideServerListAppId" ""
    if ($serverListOverride -ne "true") { $serverListOverride = if ($knowsReal) { "true" } else { "false" } }
    $serverListAppId = & $Pick "ServerBrowser" "ServerListAppId" ""
    if (-not $serverListAppId -or $serverListAppId -eq "480") { $serverListAppId = if ($realId -and $realId -ne "0") { $realId } else { "480" } }
    # Fast-failing cloud TCP (443/80) only helps when there is no internet backend to reach; online it would
    # block EOS sign-in, PlayFab and other official services.
    $fastCloudFailDefault = if ($P.OnlineMode -in @("goldberg", "offline", "lan", "mixed")) { "true" } else { "false" }
    $fastCloudFail = & $Pick "P2P" "FastCloudFail" $fastCloudFailDefault

    $existingDiscoveryPort = if ($existing.ContainsKey("Network/DiscoveryPort") -and $existing["Network/DiscoveryPort"] -ne "") {
        $existing["Network/DiscoveryPort"]
    } elseif ($existing.ContainsKey("Network/ListenPort") -and $existing["Network/ListenPort"] -ne "") {
        $existing["Network/ListenPort"]
    } else {
        $P.ListenPort
    }

    $existingP2PPort = if ($existing.ContainsKey("P2P/P2PPort") -and $existing["P2P/P2PPort"] -ne "") {
        $existing["P2P/P2PPort"]
    } else {
        $P.P2PPort
    }

    $customBroadcasts = & $Pick "Network" "CustomBroadcasts" $P.CustomBroadcasts

    $modsEnabled = & $Pick "Mods" "Enabled" "true"
    $modsDevMode = & $Pick "Mods" "DevMode" "false"
    $needsSteamBootstrap = ($script:hasRealSteamDll -eq $false) -or ($script:storeType -in @("epic", "msstore"))
    $autoLoadDefault = if ($P.ContainsKey("AutoLoadSteamApi") -and $P.AutoLoadSteamApi) { $P.AutoLoadSteamApi } elseif ($needsSteamBootstrap) { "true" } else { "false" }
    $autoLoadSteamApi = if ($needsSteamBootstrap) { "true" } else { & $Pick "Paths" "AutoLoadSteamApi" $autoLoadDefault }
    $extraDlls = & $Pick "Paths" "ExtraDLLs" ""

    $iniContent = @"
; =============================================================================
; ReFix network configuration
; =============================================================================

[Game]
GameName=$($P.GameName)
EngineType=$($P.EngineType)

[Network]
; Network mode:
;   auto         - ReFix picks the transport from what the game uses (recommended).
;   force_p2p    - Direct P2P only (LAN or Steam relay). Fails when the game needs a cloud relay.
;   force_relay  - Skips direct P2P and goes through the cloud relays (EOS / Photon).
;   force_lan    - Local network only, nothing goes to the Internet.
;   offline      - No network traffic outside this PC.
Mode = $arbMode

; ReFix LAN: allow (default) lets the game reach its own Internet services (analytics, web APIs, mods).
; Steam and Photon stay emulated. block keeps every game socket on the local network.
InternetAccess = allow

; UDP port for LAN discovery (default 47584)
DiscoveryPort = $existingDiscoveryPort

; IPv4 multicast group used to find players on the same subnet
DiscoveryGroup = 239.255.71.84

; How long to wait for LAN hosts before trying the Internet (ms)
LanProbeTimeoutMs = 2500

; Extra broadcast addresses for VPNs (Radmin, Hamachi, ZeroTier), comma separated
CustomBroadcasts = $customBroadcasts

; Detailed network decisions in ReFix.log (diagnostics only)
VerboseArbitrationLog = false


; =============================================================================
; Direct P2P & Valve Steam Datagram Relay (SDR) Tunneling
; =============================================================================
[P2P]
; Hooks the game's sockets (sendto, recvfrom, connect, select, bind) to carry them over Steam P2P
EnableWinsockHooks = true

; Sends the game's UDP packets through Valve's Steam relay (AppID 480)
EnableSteamSDR = true

; Uses Valve relay servers when a direct P2P connection is not possible
AllowRelay = true

; Main UDP port of the game session (7777 for Unreal/Mirror, 27015 for Fusion)
P2PPort = $existingP2PPort

; Fails cloud TCP connections (443/80) at once, so the game does not hang 16 s without Internet.
; Only for LAN/offline: online it would block EOS, PlayFab and other official services.
FastCloudFail = $fastCloudFail

; How long a P2P session may take to connect before falling back (ms)
PeerHandshakeTimeoutMs = 5000

; Packet loss (%) tolerated before switching transport (default 40)
MaxPacketLossTolerance = 40


; =============================================================================
; Photon Ecosystem & Cloud Relay Configuration (PUN 2, Realtime & Fusion)
; =============================================================================
[Photon]
; Photon backend:
;   ReFixCloud      - ReFix's own Photon emulator over Steam P2P (no Photon account needed).
;   OfficialPhoton  - The real Photon Cloud (needs valid AppIDs).
;   CustomPhoton    - A self-hosted Photon Server.
Backend = $photonBackend

; Photon Realtime / PUN 2 AppID
AppIdRealtime = $appIdRealtime

; Photon Fusion AppID
AppIdFusion = $appIdFusion

; Region handling:
;   dynamic - Keeps the region the player picks in the game (recommended).
;   auto    - Pings the regions and joins the fastest one.
;   fixed   - Always uses DefaultRegion and ignores the game's choice.
RegionMode = dynamic

; Default or fallback region (sa, us, usw, use, eu, asia, jp, ru)
DefaultRegion = $defRegion

; Keeps the player's region choice in games such as Phasmophobia and R.E.P.O.
PreserveGameUiRegion = true


; =============================================================================
; PlayFab HTTP / Multiplayer / Party Networking
; =============================================================================
[PlayFab]
; PlayFab backend:
;   auto            - Auto-detects PlayFabMultiplayerWin.dll / PartyWin.dll.
;   ReFixPlayFab    - ReFix's local+SteamLink LAN/WAN PlayFab + Party emulator.
;   OfficialPlayFab - Real Microsoft Azure PlayFab servers (requires valid auth).
Backend = $playFabBackend


; =============================================================================
; Positional Audio & Voice Communications Subsystem
; =============================================================================
[Voice]
; Voice backend:
;   PhotonVoice - Photon Voice 2.
;   EOSRTC      - Epic Online Services voice rooms.
;   SteamVoice  - Steamworks ISteamUser::GetVoice.
;   Disabled    - No voice.
Backend = PhotonVoice

; Photon Voice 2 AppID
; Use a different key than AppIdRealtime, or both share one CCU limit.
AppIdVoice = $appIdVoice

; Voice bitrate in bps (default 32000)
Bitrate = 32000

; Lowers voice volume with the distance between players
EnableProximityVoice = true


; =============================================================================
; Emulated Steam Subsystems & User Identity
; =============================================================================
[Online]
Mode = $($P.OnlineMode)

[Steam]
MaskAppId = $($P.MaskAppId)
RealAppId = $($P.RealAppId)
Language = $($P.Language)
BypassLicenseCheck = $bypassVal
DLCs = $(if ($P.DLCs -eq "none") { "" } else { $P.DLCs })

[User]
; IdentityMode = auto  -> SteamID is derived from each PC (MachineGuid + instance slot). The patched game
;                         can be copied to other PCs as-is and every player still gets a distinct identity.
; IdentityMode = fixed -> always use SteamId below (same identity wherever this folder runs).
IdentityMode = $(if ($P.AutoGenerateSteamId -eq "true") { "auto" } else { "fixed" })
Name = $($P.UserName)
AutoGenerateSteamId = $($P.AutoGenerateSteamId)
SteamId = $(if ($P.AutoGenerateSteamId -eq "true") { "" } else { $P.SteamId })

[Overlay]
; Which overlay the game shows:
;   ReFix overlay -> Enabled = true,  BlockSteamOverlay = true
;   Steam overlay -> Enabled = false, BlockSteamOverlay = false  (only while the Steam client runs)
;   No overlay    -> Enabled = false, BlockSteamOverlay = true
; Enabled: ReFix overlay (Shift+Tab, or the Xbox / PS button of a controller): profiles, players on the
; LAN, invites and the game's web pages.
Enabled = $(if ($OverlayMode -eq "refix") { "true" } else { "false" })
; BlockSteamOverlay: keeps Steam's own overlay out of the game.
BlockSteamOverlay = $(if ($OverlayMode -eq "steam") { "false" } else { "true" })
; Short, quiet sounds when the ReFix overlay opens and closes, for invites and for controller navigation.
Sounds = true
; Each profile keeps its own Steam Cloud files and the game's known save folder (Unreal SaveGames, Unity LocalLow).
IsolateSaves = true
; FirstRunDialog: true = show the first-run profile creation dialog on first game launch
FirstRunDialog = true
; OpenBehavior: 0 = Keep active, 1 = Mute audio while overlay is open, 2 = Pause game while overlay is open
OpenBehavior = $(& $Pick "Overlay" "OpenBehavior" "0")
; Shortcut: 0 = Shift+Tab, 1 = Ctrl+Tab, 2 = Shift+F1, 3 = Shift+F2, 4 = F11, 5 = F12, 6 = Home, 7 = Insert
Shortcut = $(& $Pick "Overlay" "Shortcut" "0")
; DisplayMode: 0 = Fullscreen, 1 = Windowed, 2 = Fullscreen Windowed (default)
DisplayMode = $(& $Pick "Overlay" "DisplayMode" "2")
WindowWidth = $(& $Pick "Overlay" "WindowWidth" "1920")
WindowHeight = $(& $Pick "Overlay" "WindowHeight" "1080")

[Matchmaking]
EnableLobbyFilter = false
LobbyFilterKey = game_filter
LobbyFilterValue = $($P.MaskAppId)
LobbyDistanceFilter = worldwide
MaxLobbyResults = 50

[ServerBrowser]
; Server list of the game (dedicated / community servers). true: searched under ServerListAppId, the game's real
; AppID, so its public servers show up. false: searched as the masked AppID (Spacewar 480), where servers hosted
; with ReFix Online register.
OverrideServerListAppId = $serverListOverride
ServerListAppId = $serverListAppId

[Storage]
LocalSave = saves

[EOS]
Mode = $eosMode
DeviceIdAuth = $eosAuth
UnlockDLCs = $bypassVal

[Mods]
Enabled = $modsEnabled
DevMode = $modsDevMode

[Paths]
AutoLoadSteamApi = $autoLoadSteamApi
ExtraDLLs = $extraDlls

[Debug]
EnableLog = false
EnableConsole = false
"@
    [System.IO.File]::WriteAllText($IniPath, $iniContent)
}

# ============================================================
# ------------------------------------------------------------
# Helper: SteamStub DRM Detector & Automatic Unpacker
# ------------------------------------------------------------
function Unpack-SteamStubIfProtected {
    param(
        [string]$TargetFolder,
        [string]$ToolsBinDir
    )

    $steamlessCli = Join-Path $ToolsBinDir "tools\Steamless\Steamless.CLI.exe"
    if (-not (Test-Path $steamlessCli)) {
        return
    }

    $exeFiles = Get-ChildItem -Path $TargetFolder -Filter "*.exe" -File -Recurse -ErrorAction SilentlyContinue | 
        Where-Object { 
            $_.Name -notlike "*crashpad*" -and 
            $_.Name -notlike "*UnityCrashHandler*" -and 
            $_.Name -notlike "*.unpacked.exe" -and 
            $_.Name -notlike "*.steamstub.exe" -and 
            $_.Name -notlike "*.original.exe" 
        }

    foreach ($exe in $exeFiles) {
        try {
            $bytes = [System.IO.File]::ReadAllBytes($exe.FullName)
            if ($bytes.Length -lt 2048) { continue }
            
            $text = [System.Text.Encoding]::ASCII.GetString($bytes)
            if ($text -match "\.bind" -or $text -match "SteamDRMP\.dll") {
                Write-Host "  [SteamStub DRM] Detected Valve SteamStub protection on: $($exe.Name)" -ForegroundColor Yellow
                Write-Host "  [SteamStub DRM] Automatically unpacking with Steamless..." -ForegroundColor Cyan
                
                $backupPath = Join-Path $exe.DirectoryName "$($exe.BaseName).steamstub$($exe.Extension)"
                if (-not (Test-Path $backupPath)) {
                    Copy-Item -Path $exe.FullName -Destination $backupPath -Force
                    Write-Host "  [OK] Preserved original protected binary -> $($exe.BaseName).steamstub$($exe.Extension)" -ForegroundColor Green
                }

                $proc = Start-Process -FilePath $steamlessCli -ArgumentList "`"$($exe.FullName)`"" -WorkingDirectory $exe.DirectoryName -NoNewWindow -Wait -PassThru
                
                $unpackedFile = Join-Path $exe.DirectoryName "$($exe.Name).unpacked.exe"
                if (Test-Path $unpackedFile) {
                    Copy-Item -Path $unpackedFile -Destination $exe.FullName -Force
                    Remove-Item -Path $unpackedFile -Force
                    Write-Host "  [SUCCESS] Unpacked $($exe.Name) - SteamStub DRM removed successfully!" -ForegroundColor Green
                } else {
                    Write-Host "  [NOTICE] Binary is not packed with SteamStub DRM or is a custom engine wrapper." -ForegroundColor Yellow
                    if (Test-Path $backupPath) {
                        Remove-Item -Path $backupPath -Force
                    }
                }
            }
        } catch {
            Write-Host "  [DEBUG] Error checking SteamStub on $($exe.Name): $_"
        }
    }
}

# ============================================================
# Step 1: Scan and automatically unpack SteamStub DRM if present
# ============================================================
Write-Host "[1/6] Inspecting executables for SteamStub DRM..." -ForegroundColor Cyan
Unpack-SteamStubIfProtected -TargetFolder $TargetDir -ToolsBinDir $BinDir

# Step 2: Handle steam_api64.dll (x64) and steam_api.dll (x86) according to selected mode
# ============================================================
Write-Host "[2/6] Processing steam_api DLL instances (x64 + x86) & UNAE Network Topology..." -ForegroundColor Cyan

# Detect Network Topology via UNAE Engine Classifier
$unaeTopology = Detect-UNAE-Topology -TargetDir $TargetDir
Write-Host ""
Write-Host " ============================================================" -ForegroundColor DarkGray
Write-Host " Network topology:" -ForegroundColor Cyan
Write-Host "   -> $($unaeTopology.Name)" -ForegroundColor $($unaeTopology.Color)
Write-Host "   -> Transporte Optimo:   $($unaeTopology.Transport)" -ForegroundColor White
Write-Host "   -> Direct P2P Allowed:  $($unaeTopology.DirectP2PAllowed)" -ForegroundColor $(if ($unaeTopology.DirectP2PAllowed) { "Green" } else { "Yellow" })
Write-Host "   -> Puerto Asignado:     $($unaeTopology.P2PPort)" -ForegroundColor Cyan
Write-Host " ============================================================" -ForegroundColor DarkGray
Write-Host ""

# Discover all steam_api64.dll or backup steam_api64_valve.dll locations
$pluginDirs = @()

# A folder is a Steam plugin folder only if it holds a Steam API DLL (or ReFix's backup of one). Unity also
# ships Linux plugins in *_Data\Plugins\x86 / x86_64 (.so files): a proxy there has no genuine DLL behind it
# and fails post-deploy verification (e.g. Overcooked! 2, a 32-bit game using *_Data\Plugins\steam_api.dll).
function Test-HasSteamApi([string]$Dir, [string]$Pattern) {
    return [bool](Get-ChildItem -LiteralPath $Dir -Filter $Pattern -File -ErrorAction SilentlyContinue | Select-Object -First 1)
}

# Track native Steam DLL presence before adding ExeDir fallbacks, ignoring ReFix's own dropped DLLs on re-deploys.
function Test-HasNativeSteamInDir {
    param([string]$Dir, [string]$LiveName, [string]$OrigName)
    if (Test-Path -LiteralPath (Join-Path $Dir $OrigName)) { return $true }
    $live = Join-Path $Dir $LiveName
    if (-not (Test-Path -LiteralPath $live)) { return $false }
    try {
        $bytes = [System.IO.File]::ReadAllBytes($live)
        $marker = [System.Text.Encoding]::ASCII.GetBytes("ReFix")
        for ($i = 0; $i -le ($bytes.Length - $marker.Length); $i++) {
            $match = $true
            for ($j = 0; $j -lt $marker.Length; $j++) {
                if ($bytes[$i + $j] -ne $marker[$j]) { $match = $false; break }
            }
            if ($match) { return $false }
        }
        return $true
    } catch { return $true }
}

# Inspect PE import table so we don't confuse .rdata LoadLibrary strings with static IAT imports.
function Test-PeImportsDll {
    param([string]$ExePath, [string]$DllName)
    if (-not $ExePath -or -not (Test-Path -LiteralPath $ExePath)) { return $false }
    try {
        $bytes = [System.IO.File]::ReadAllBytes($ExePath)
        if ($bytes.Length -lt 0x100) { return $false }
        $peOff = [System.BitConverter]::ToInt32($bytes, 0x3C)
        if ($peOff -lt 0 -or $peOff + 0x18 -gt $bytes.Length) { return $false }
        if ([System.BitConverter]::ToUInt32($bytes, $peOff) -ne 0x00004550) { return $false }
        $numSec = [System.BitConverter]::ToUInt16($bytes, $peOff + 6)
        $optSize = [System.BitConverter]::ToUInt16($bytes, $peOff + 20)
        $optOff = $peOff + 24
        if ($optOff + $optSize -gt $bytes.Length) { return $false }
        $magic = [System.BitConverter]::ToUInt16($bytes, $optOff)
        $impDirOff = if ($magic -eq 0x20B) { $optOff + 112 + 8 } elseif ($magic -eq 0x10B) { $optOff + 96 + 8 } else { return $false }
        if ($impDirOff + 8 -gt $optOff + $optSize) { return $false }
        $impRva = [System.BitConverter]::ToUInt32($bytes, $impDirOff)
        if ($impRva -eq 0) { return $false }
        $secOff = $optOff + $optSize
        $rvaToOff = {
            param([uint32]$rva)
            for ($s = 0; $s -lt $numSec; $s++) {
                $o = $secOff + ($s * 40)
                if ($o + 40 -gt $bytes.Length) { break }
                $vSize = [System.BitConverter]::ToUInt32($bytes, $o + 8)
                $vAddr = [System.BitConverter]::ToUInt32($bytes, $o + 12)
                $rSize = [System.BitConverter]::ToUInt32($bytes, $o + 16)
                $rPtr  = [System.BitConverter]::ToUInt32($bytes, $o + 20)
                $span = [Math]::Max($vSize, $rSize)
                if ($rva -ge $vAddr -and $rva -lt ($vAddr + $span)) {
                    $filePos = $rPtr + ($rva - $vAddr)
                    if ($filePos -lt $bytes.Length) { return [int]$filePos }
                }
            }
            return -1
        }
        $descPos = & $rvaToOff $impRva
        if ($descPos -lt 0) { return $false }
        while ($descPos + 20 -le $bytes.Length) {
            $nameRva = [System.BitConverter]::ToUInt32($bytes, $descPos + 12)
            $ftRva   = [System.BitConverter]::ToUInt32($bytes, $descPos + 16)
            if ($nameRva -eq 0 -and $ftRva -eq 0) { break }
            if ($nameRva -ne 0) {
                $namePos = & $rvaToOff $nameRva
                if ($namePos -ge 0) {
                    $endPos = $namePos
                    while ($endPos -lt $bytes.Length -and $bytes[$endPos] -ne 0 -and ($endPos - $namePos) -lt 260) { $endPos++ }
                    $impName = [System.Text.Encoding]::ASCII.GetString($bytes, $namePos, $endPos - $namePos)
                    if ($impName -ieq $DllName) { return $true }
                }
            }
            $descPos += 20
        }
    } catch {}
    return $false
}

# Validate *_Data folders so unrelated *_Data directories in non-Unity games aren't treated as Unity plugins.
$unityPluginDirs = @()
$unityDataDirs = @(Get-ChildItem -LiteralPath $TargetDir -Directory -Filter "*_Data" -Recurse -ErrorAction SilentlyContinue | Where-Object {
    (Test-Path -LiteralPath (Join-Path $_.FullName "globalgamemanagers")) -or
    (Test-Path -LiteralPath (Join-Path $_.FullName "data.unity3d")) -or
    (Test-Path -LiteralPath (Join-Path $_.FullName "Managed")) -or
    (Test-Path -LiteralPath (Join-Path $_.FullName "il2cpp_data")) -or
    (Test-Path -LiteralPath (Join-Path $_.Parent.FullName "UnityPlayer.dll"))
})
foreach ($uData in $unityDataDirs) {
    $p64 = Join-Path $uData.FullName "Plugins\x86_64"
    $pRoot = Join-Path $uData.FullName "Plugins"
    if (Test-HasSteamApi $p64 "steam_api64*.dll") { $unityPluginDirs += $p64 }
    elseif (Test-HasSteamApi $pRoot "steam_api64*.dll") { $unityPluginDirs += $pRoot }
}

$steamDlls = Get-ChildItem -LiteralPath $TargetDir -Filter "steam_api64.dll" -Recurse -ErrorAction SilentlyContinue
foreach ($dll in $steamDlls) {
    if ($pluginDirs -notcontains $dll.DirectoryName) { $pluginDirs += $dll.DirectoryName }
}

$valveDlls = Get-ChildItem -LiteralPath $TargetDir -Filter "steam_api64_valve.dll" -Recurse -ErrorAction SilentlyContinue
foreach ($v in $valveDlls) {
    if ($pluginDirs -notcontains $v.DirectoryName) { $pluginDirs += $v.DirectoryName }
}

# Only clean stray ReFix proxies from $ExeDir when this is genuinely Unity; preserve original DLLs if unbacked.
if ($EngineType -eq "Unity" -and $unityPluginDirs.Count -gt 0) {
    foreach ($up in $unityPluginDirs) {
        if ($pluginDirs -notcontains $up) { $pluginDirs += $up }
    }
    if ($pluginDirs.Count -gt 1 -and ($pluginDirs -contains $ExeDir)) {
        if (-not (Test-HasNativeSteamInDir $ExeDir "steam_api64.dll" "steam_api64_original.dll")) {
            $pluginDirs = @($pluginDirs | Where-Object { $_ -ne $ExeDir })
            $straySteam = Join-Path $ExeDir "steam_api64.dll"
            $strayValve = Join-Path $ExeDir "steam_api64_valve.dll"
            if (Test-Path -LiteralPath $straySteam) { Remove-Item -LiteralPath $straySteam -Force -ErrorAction SilentlyContinue }
            if (Test-Path -LiteralPath $strayValve) { Remove-Item -LiteralPath $strayValve -Force -ErrorAction SilentlyContinue }
            Write-Host "  [OK] Cleaned stray steam_api64 DLLs from Unity root folder to prevent DLL shadowing" -ForegroundColor Green
        }
    }
}

# x86 discovery: detect steam_api.dll (32-bit) locations
$pluginDirs32 = @()

# Unity x86 plugin subfolder: *_Data\Plugins\x86
foreach ($uData in $unityDataDirs) {
    $p32 = Join-Path $uData.FullName "Plugins\x86"
    if ((Test-HasSteamApi $p32 "steam_api.dll") -or (Test-HasSteamApi $p32 "steam_api_*.dll")) {
        if ($pluginDirs32 -notcontains $p32) { $pluginDirs32 += $p32 }
    }
}

# Scan for standalone steam_api.dll (exactly "steam_api.dll", not steam_api64.dll)
$steamDlls32 = Get-ChildItem -LiteralPath $TargetDir -Filter "steam_api.dll" -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -eq "steam_api.dll" }
foreach ($dll32 in $steamDlls32) {
    if ($pluginDirs32 -notcontains $dll32.DirectoryName) { $pluginDirs32 += $dll32.DirectoryName }
}

# Also pick up dirs that only have steam_api_valve.dll (already-deployed x86)
$valveDlls32 = Get-ChildItem -LiteralPath $TargetDir -Filter "steam_api_valve.dll" -Recurse -ErrorAction SilentlyContinue
foreach ($v32 in $valveDlls32) {
    if ($pluginDirs32 -notcontains $v32.DirectoryName) { $pluginDirs32 += $v32.DirectoryName }
}

if ($pluginDirs32.Count -gt 0) {
    Write-Host "  [x86] Detected 32-bit steam_api.dll location(s): $($pluginDirs32 -join ', ')" -ForegroundColor Yellow
}

$script:hasRealSteamDll = $false
foreach ($d in $pluginDirs) {
    if (Test-HasNativeSteamInDir $d "steam_api64.dll" "steam_api64_original.dll") { $script:hasRealSteamDll = $true; break }
}
if (-not $script:hasRealSteamDll) {
    foreach ($d in $pluginDirs32) {
        if (Test-HasNativeSteamInDir $d "steam_api.dll" "steam_api_original.dll") { $script:hasRealSteamDll = $true; break }
    }
}

# Detect if game is 32-bit (x86) before adding ExeDir fallback.
$isX86Game = $null
$gameExesInDir = Get-ChildItem -LiteralPath $ExeDir -Filter "*.exe" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notlike "*UnityCrashHandler*" -and $_.Name -notlike "*crashpad*" -and $_.Name -notlike "*EOSBootstrapper*" -and $_.Name -notlike "*gamelaunchhelper*" }

$candidateExes = @()
$mainExe = $gameExesInDir | Where-Object { $_.Name -like "*$GameName*" } | Select-Object -First 1
if ($mainExe) { $candidateExes += $mainExe }
$candidateExes += ($gameExesInDir | Where-Object { $_.Name -notlike "*Launcher*" -and ($mainExe -eq $null -or $_.FullName -ne $mainExe.FullName) })
$candidateExes += ($gameExesInDir | Where-Object { $_.Name -like "*Launcher*" })

foreach ($ge in $candidateExes) {
    try {
        $fs = [System.IO.File]::OpenRead($ge.FullName)
        $peBytes = New-Object byte[] 1024
        $read = $fs.Read($peBytes, 0, 1024)
        $fs.Close()
        if ($read -ge 0x40) {
            $peOffset = [System.BitConverter]::ToInt32($peBytes, 0x3C)
            if ($peOffset + 6 -le $read) {
                $mach = [System.BitConverter]::ToUInt16($peBytes, $peOffset + 4)
                if ($mach -eq 0x014c) { $isX86Game = $true; break }
                elseif ($mach -eq 0x8664) { $isX86Game = $false; break }
            }
        }
    } catch {}
}

if ($isX86Game -eq $null -and $detectedProps -and $detectedProps.ContainsKey("IS_X86")) {
    if ($detectedProps["IS_X86"] -eq "True") { $isX86Game = $true }
    elseif ($detectedProps["IS_X86"] -eq "False") { $isX86Game = $false }
}
if ($isX86Game -eq $null) {
    $isX86Game = ($pluginDirs32.Count -gt 0 -and $pluginDirs.Count -eq 0)
}

if ($EngineType -eq "Unreal" -and (-not $isX86Game)) {
    $hasEngineSteamworks = ($pluginDirs | Where-Object { $_ -match '(?i)\\Engine\\Binaries\\ThirdParty\\Steamworks\\' } | Measure-Object).Count -gt 0
    $primaryExe = if ($detectedProps -and $detectedProps["GAME_EXE_PATH"]) { $detectedProps["GAME_EXE_PATH"] } elseif ($candidateExes.Count -gt 0) { $candidateExes[0].FullName } else { "" }
    $exeImportsSteam = $primaryExe -and (Test-PeImportsDll -ExePath $primaryExe -DllName "steam_api64.dll")
    if (($pluginDirs -notcontains $ExeDir) -and ((-not $hasEngineSteamworks) -or $exeImportsSteam)) {
        $pluginDirs += $ExeDir
    }
}
if ($pluginDirs.Count -eq 0 -and $pluginDirs32.Count -eq 0) {
    if ($isX86Game) { $pluginDirs32 += $ExeDir } else { $pluginDirs += $ExeDir }
}

switch ($OnlineMode) {
    "valve" {
        # --- Mode 1: ReFix Online por Steam (Valve Mode) ---
        # Uses ReFix proxy steam_api64.dll forwarding to steam_api64_valve.dll + AppID spoofing.
        # Enables direct .exe launching with full Steam Overlay injection.
        Write-Host "  [Valve Mode] Deploying ReFix proxy steam_api64.dll with Steam Overlay injection..." -ForegroundColor Cyan
        $proxyPath = Join-Path $ProductBinDir "steam_api64.dll"
        $valveStockDll = Join-Path $BinDir "valve\steam_api64.dll"
        $goldbergDll = Join-Path $BinDir "goldberg\steam_api64.dll"
        if (-not (Test-Path -LiteralPath $proxyPath)) {
            Write-Host "  [ERROR] ReFix proxy steam_api64.dll not found at: $proxyPath" -ForegroundColor Red
            exit 1
        }
        foreach ($dir in $pluginDirs) {
            $valvePath = Join-Path $dir "steam_api64_valve.dll"
            $steamPath = Join-Path $dir "steam_api64.dll"
            $origPath  = Join-Path $dir "steam_api64_original.dll"

            # Check if existing $valvePath is actually Goldberg (e.g. from previous Goldberg deployment)
            $isGoldbergAtValve = $false
            if (Test-Path -LiteralPath $valvePath) {
                if (Test-Path -LiteralPath $goldbergDll) {
                    if ((Get-Item -LiteralPath $valvePath).Length -eq (Get-Item -LiteralPath $goldbergDll).Length) {
                        $isGoldbergAtValve = $true
                    }
                }
            }

            # Online mode keeps ONE backup: steam_api64_original.dll (the game's genuine DLL). The proxy loads it when
            # no steam_api64_valve.dll backend is present; _valve is only needed for Re:Goldberg (emulator backend).
            if (Test-Path -LiteralPath $origPath) {
                if ($isGoldbergAtValve) {
                    Remove-Item -LiteralPath $valvePath -Force
                    Write-Host "  [OK] Removed Re:Goldberg backend steam_api64_valve.dll; proxy uses steam_api64_original.dll in $dir" -ForegroundColor Green
                    $isGoldbergAtValve = $false
                } elseif ((Test-Path -LiteralPath $valvePath) -and
                          (Get-FileHash -LiteralPath $valvePath).Hash -eq (Get-FileHash -LiteralPath $origPath).Hash) {
                    Remove-Item -LiteralPath $valvePath -Force
                    Write-Host "  [OK] Removed duplicate steam_api64_valve.dll (same as steam_api64_original.dll) in $dir" -ForegroundColor Green
                }
            } elseif (Test-Path -LiteralPath $steamPath) {
                $isAlreadyProxy = ((Get-Item -LiteralPath $steamPath).Length -eq (Get-Item -LiteralPath $proxyPath).Length)
                $isGoldbergAtSteam = (Test-Path -LiteralPath $goldbergDll) -and ((Get-Item -LiteralPath $steamPath).Length -eq (Get-Item -LiteralPath $goldbergDll).Length)
                if ((-not $isAlreadyProxy) -and (-not $isGoldbergAtSteam)) {
                    # This is genuine original DLL
                    Copy-Item -LiteralPath $steamPath -Destination $origPath -Force
                    Write-Host "  [OK] Preserved original steam_api64.dll -> steam_api64_original.dll in $dir" -ForegroundColor Green
                    $isGoldbergAtValve = $false
                }
            }

            # No genuine DLL of the game's own to forward to: use ReFix's stock Valve DLL as the backend.
            if ((-not (Test-Path -LiteralPath $origPath)) -and ((-not (Test-Path -LiteralPath $valvePath)) -or $isGoldbergAtValve)) {
                if (Test-Path -LiteralPath $valveStockDll) {
                    Copy-Item -LiteralPath $valveStockDll -Destination $valvePath -Force
                    Write-Host "  [OK] Deployed stock genuine Valve steam_api64.dll -> steam_api64_valve.dll in $dir" -ForegroundColor Green
                } else {
                    Write-Host "  [WARNING] Genuine Valve steam_api64.dll not found; Steam Spacewar overlay/connection may fail!" -ForegroundColor Red
                }
            }

            try {
                Copy-Item -LiteralPath $proxyPath -Destination $steamPath -Force -ErrorAction Stop
                if (-not (Test-Path -LiteralPath $steamPath)) { throw "Target file not created: $steamPath" }
                Write-Host "  [OK] Deployed ReFix proxy steam_api64.dll to $dir" -ForegroundColor Green
            } catch {
                Write-Host "  [ERROR] Failed to deploy steam_api64.dll to $dir : $_" -ForegroundColor Red
                exit 1
            }
        }

        # Also deploy x86 proxy if 32-bit game detected
        if ($pluginDirs32.Count -gt 0) {
            $proxyPath32 = Join-Path $ProductBinDir "x86\steam_api.dll"
            if (Test-Path -LiteralPath $proxyPath32) {
                foreach ($dir32 in $pluginDirs32) {
                    $steamPath32 = Join-Path $dir32 "steam_api.dll"
                    $origPath32  = Join-Path $dir32 "steam_api_original.dll"
                    # The x86 proxy forwards to steam_api_original.dll: that is the only backup kept.
                    $legacyPath32 = Join-Path $dir32 "steam_api_o.dll"
                    if ((-not (Test-Path -LiteralPath $origPath32)) -and (Test-Path -LiteralPath $legacyPath32)) {
                        Rename-Item -LiteralPath $legacyPath32 -NewName "steam_api_original.dll" -Force
                    } elseif (Test-Path -LiteralPath $legacyPath32) {
                        Remove-Item -LiteralPath $legacyPath32 -Force
                    }
                    if ((-not (Test-Path -LiteralPath $origPath32)) -and (Test-Path -LiteralPath $steamPath32)) {
                        $isAlreadyProxy = ((Get-Item -LiteralPath $steamPath32).Length -eq (Get-Item -LiteralPath $proxyPath32).Length)
                        if (-not $isAlreadyProxy) {
                            Move-Item -LiteralPath $steamPath32 -Destination $origPath32 -Force
                            Write-Host "  [OK] Backed up original x86 steam_api.dll -> steam_api_original.dll in $dir32" -ForegroundColor Green
                        }
                    }
                    try {
                        Copy-Item -LiteralPath $proxyPath32 -Destination $steamPath32 -Force -ErrorAction Stop
                        if (-not (Test-Path -LiteralPath $steamPath32)) { throw "Target x86 file not created: $steamPath32" }
                        Write-Host "  [OK] Deployed ReFix proxy x86 steam_api.dll to $dir32" -ForegroundColor Green
                    } catch {
                        Write-Host "  [ERROR] Failed to deploy x86 steam_api.dll to $dir32 : $_" -ForegroundColor Red
                        exit 1
                    }
                }
            }
        }

        # Also deploy winmm.dll to ExeDir for early Steam Overlay injection (64-bit only)
        # Note: Games that inspect loaded modules (e.g. Phasmophobia) detect root winmm.dll and self-terminate.
        $skipWinmm = $false
        if ($env:REFIX_SKIP_WINMM -eq "1" -or $GameName -match "Phasmophobia" -or $TargetDir -match "Phasmophobia" -or $ExeDir -match "Phasmophobia") {
            $skipWinmm = $true
        }
        $winmmPath = Join-Path $ProductBinDir "winmm.dll"
        if ((Test-Path -LiteralPath $winmmPath) -and (-not $isX86Game) -and (-not $skipWinmm)) {
            $targetWinmm = Join-Path $ExeDir "winmm.dll"
            $targetWinmmOrig = Join-Path $ExeDir "winmm_o.dll"
            try {
                if ((Test-Path -LiteralPath $targetWinmm) -and (-not (Test-Path -LiteralPath $targetWinmmOrig)) -and ((Get-Item -LiteralPath $targetWinmm).Length -ne (Get-Item -LiteralPath $winmmPath).Length)) {
                    Rename-Item -LiteralPath $targetWinmm -NewName "winmm_o.dll" -Force
                }
                Copy-Item -LiteralPath $winmmPath -Destination $targetWinmm -Force -ErrorAction Stop
                if (-not (Test-Path -LiteralPath $targetWinmm)) { throw "Target winmm.dll not created: $targetWinmm" }
                Write-Host "  [OK] Deployed ReFix winmm.dll proxy to root folder $ExeDir for early Steam Overlay injection" -ForegroundColor Green
            } catch {
                Write-Host "  [ERROR] Failed to deploy winmm.dll to $ExeDir : $_" -ForegroundColor Red
                exit 1
            }
        } elseif ($skipWinmm) {
            # Critical: Ensure no winmm.dll remains to avoid anti-cheat/integrity module blacklists
            $strayWinmm = Join-Path $ExeDir "winmm.dll"
            if (Test-Path -LiteralPath $strayWinmm) {
                Remove-Item -LiteralPath $strayWinmm -Force -ErrorAction SilentlyContinue
                Write-Host "  [NOTICE] Removed root winmm.dll to avoid anti-cheat/integrity scan blacklist in $GameName" -ForegroundColor Yellow
            }
        } elseif ($isX86Game) {
            # Critical: Ensure no 64-bit winmm.dll remains in 32-bit game directory
            $strayWinmm = Join-Path $ExeDir "winmm.dll"
            if (Test-Path -LiteralPath $strayWinmm) {
                try {
                    $wBytes = [System.IO.File]::ReadAllBytes($strayWinmm)
                    if ($wBytes.Length -ge 0x40) {
                        $peOff = [System.BitConverter]::ToInt32($wBytes, 0x3C)
                        $mach = [System.BitConverter]::ToUInt16($wBytes, $peOff + 4)
                        if ($mach -eq 0x8664) {
                            Remove-Item -LiteralPath $strayWinmm -Force -ErrorAction SilentlyContinue
                            Write-Host "  [CRITICAL FIX] Removed stray 64-bit winmm.dll from 32-bit game directory: $strayWinmm" -ForegroundColor Yellow
                        }
                    }
                } catch {}
            }
        }

        # Deploy ReFix companion tools (the Fusion Shared server) only for Photon Fusion games
        $refixBin = Join-Path $ProductBinDir "ReFix"
        if (-not $script:usesFusion) { Remove-UnusedFusionServer $ExeDir }
        elseif (Test-Path -LiteralPath $refixBin) {
            try {
                $targetRefix = Join-Path $ExeDir "ReFix"
                Copy-Item -LiteralPath $refixBin -Destination $ExeDir -Recurse -Force -ErrorAction Stop
                Write-Host "  [OK] Deployed ReFix support tools to $targetRefix" -ForegroundColor Green
            } catch {
                Write-Host "  [WARNING] Failed to deploy ReFix support tools: $_" -ForegroundColor Yellow
            }
        }

        # Synchronize ReFix.ini in ExeDir
        $reFixIniPath = Join-Path $ExeDir "ReFix.ini"
        $identity = Get-Or-Generate-Identity -ConfigPath $reFixIniPath -InputName $UserName -BasePath $TargetDir -InputSteamId $SteamId
        $finalUserName = if ($UserName) { $UserName } else { $identity.Name }
        $finalSteamId = $identity.SteamId
        $filterVal = if ($RealAppId -and $RealAppId -ne "0") { $RealAppId } else { "480" }
        $maskVal = if ($MaskAppId) { $MaskAppId } else { "480" }
        $p2pPortVal = if ($unaeTopology -and $unaeTopology.P2PPort) { $unaeTopology.P2PPort } else { "7777" }

        Generate-UNAE-ReFixIni -IniPath $reFixIniPath -P @{
            GameName            = $GameName
            EngineType          = $EngineType
            OnlineMode          = "valve"
            MaskAppId           = $maskVal
            RealAppId           = $filterVal
            Language            = $Language
            DLCMode             = $DLCMode
            DLCs                = $DLCs
            UserName            = $finalUserName
            SteamId             = $finalSteamId
            AutoGenerateSteamId = $identity.AutoGenerateSteamId
            ListenPort          = $ListenPort
            CustomBroadcasts    = $CustomBroadcasts
            AppIdRealtime       = $AppIdRealtime
            PhotonAppId         = $PhotonAppId
            AppIdFusion         = $AppIdFusion
            AppIdVoice          = $AppIdVoice
            ArbitrationMode     = $ArbitrationMode
            DefaultRegion       = $DefaultRegion
            PhotonRegion        = $PhotonRegion
            P2PPort             = $p2pPortVal
            UsesPhoton          = $(if ($unaeTopology) { $unaeTopology.UsesPhoton } else { $false })
            UsesPlayFab         = $(if ($unaeTopology) { $unaeTopology.UsesPlayFab } else { $false })
        }
        Write-Host "  [OK] Configured unified ReFix.ini in $ExeDir" -ForegroundColor Green
    }

    "photon" {
        # --- Photon Mode (Method 2) ---
        # Deploys ReFix proxy steam_api64.dll and BepInEx + NekogiriFix
        Write-Host "  [Photon Mode] Deploying ReFix proxy steam_api64.dll..." -ForegroundColor Cyan
        $proxyPath = Join-Path $ProductBinDir "steam_api64.dll"
        if (-not (Test-Path $proxyPath)) {
            Write-Host "  [ERROR] ReFix proxy steam_api64.dll not found at: $proxyPath" -ForegroundColor Red
            exit 1
        }
        foreach ($dir in $pluginDirs) {
            $valvePath = Join-Path $dir "steam_api64_valve.dll"
            $steamPath = Join-Path $dir "steam_api64.dll"
            if (Test-Path $steamPath) {
                $isAlreadyProxy = $false
                if (Test-Path $proxyPath) {
                    if ((Get-Item $steamPath).Length -eq (Get-Item $proxyPath).Length) {
                        $isAlreadyProxy = $true
                    }
                }
                if (-not (Test-Path $valvePath)) {
                    if (-not $isAlreadyProxy) {
                        Rename-Item -Path $steamPath -NewName "steam_api64_valve.dll" -Force
                        Write-Host "  [OK] Backed up original steam_api64.dll -> steam_api64_valve.dll in $dir" -ForegroundColor Green
                    } else {
                        Write-Host "  [NOTICE] Existing steam_api64.dll in $dir is already ReFix proxy (skipping backup to preserve original)" -ForegroundColor Yellow
                    }
                }
            }
            Copy-Item -Path $proxyPath -Destination $dir -Force
            Write-Host "  [OK] Deployed ReFix proxy steam_api64.dll to $dir" -ForegroundColor Green
        }

        # Synchronize unified ReFix.ini in ExeDir for UNAE and DRPI
        $reFixIniPath = Join-Path $ExeDir "ReFix.ini"
        $identity = Get-Or-Generate-Identity -ConfigPath $reFixIniPath -InputName $UserName -BasePath $TargetDir -InputSteamId $SteamId
        $finalUserName = if ($UserName) { $UserName } else { $identity.Name }
        $finalSteamId = $identity.SteamId
        $filterVal = if ($RealAppId -and $RealAppId -ne "0") { $RealAppId } else { "480" }
        $maskVal = if ($MaskAppId) { $MaskAppId } else { "480" }
        $p2pPortVal = if ($unaeTopology -and $unaeTopology.P2PPort) { $unaeTopology.P2PPort } else { "7777" }

        Generate-UNAE-ReFixIni -IniPath $reFixIniPath -P @{
            GameName            = $GameName
            EngineType          = $EngineType
            OnlineMode          = "photon"
            MaskAppId           = $maskVal
            RealAppId           = $filterVal
            Language            = $Language
            DLCMode             = $DLCMode
            DLCs                = $DLCs
            UserName            = $finalUserName
            SteamId             = $finalSteamId
            AutoGenerateSteamId = $identity.AutoGenerateSteamId
            ListenPort          = $ListenPort
            CustomBroadcasts    = $CustomBroadcasts
            AppIdRealtime       = $AppIdRealtime
            PhotonAppId         = $PhotonAppId
            AppIdFusion         = $AppIdFusion
            AppIdVoice          = $AppIdVoice
            ArbitrationMode     = $ArbitrationMode
            DefaultRegion       = $DefaultRegion
            PhotonRegion        = $PhotonRegion
            P2PPort             = $p2pPortVal
            UsesPhoton          = $(if ($unaeTopology) { $unaeTopology.UsesPhoton } else { $false })
            UsesPlayFab         = $(if ($unaeTopology) { $unaeTopology.UsesPlayFab } else { $false })
        }
        Write-Host "  [OK] Configured unified ReFix.ini in $ExeDir" -ForegroundColor Green
    }

    { $_ -in @("goldberg", "offline", "lan", "mixed") } {
        # --- Mode 2: Re:Goldberg LAN sin Steam ---
        # Deploys Goldberg Steam Emulator backend with complete local settings synchronization,
        # persistent identity, LAN matchmaking discovery, and portable saves.
        # ReFix LAN emulates Steam inside steam_api64.dll (LanCore): no Steam client, no Valve DLL and no
        # Goldberg backend are needed on x64. Goldberg is only used as the 32-bit backend further below.
        Write-Host "  [ReFix LAN Mode] Deploying standalone ReFix LAN Steam emulator..." -ForegroundColor Cyan

        # ReFix LAN has no winmm loader. A ReFix Online winmm.dll left by an earlier Online deploy would load
        # the Online product into the same process, so remove it and restore the game's own winmm if any.
        $lanWinmm = Join-Path $ExeDir "winmm.dll"
        $lanWinmmOrig = Join-Path $ExeDir "winmm_o.dll"
        if (Test-Path -LiteralPath $lanWinmm) {
            $winmmText = [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($lanWinmm))
            if ($winmmText.Contains("ReFix")) {
                Remove-Item -LiteralPath $lanWinmm -Force
                if (Test-Path -LiteralPath $lanWinmmOrig) {
                    Rename-Item -LiteralPath $lanWinmmOrig -NewName "winmm.dll" -Force
                    Write-Host "  [OK] Removed ReFix Online winmm.dll and restored the game's winmm.dll in $ExeDir" -ForegroundColor Green
                } else {
                    Write-Host "  [OK] Removed ReFix Online winmm.dll from $ExeDir (not used by ReFix LAN)" -ForegroundColor Green
                }
            }
        }

        # Step 2a: Generate steam_interfaces.txt from original DLL if interface generator is available
        $genTool = Join-Path $BinDir "goldberg\tools\generate_interfaces_file.exe"
        $generatedInterfacesFile = $null

        foreach ($dir in $pluginDirs) {
            $valvePath = Join-Path $dir "steam_api64_valve.dll"
            $steamPath = Join-Path $dir "steam_api64.dll"

            # Check if original DLL exists to extract interfaces before overwriting
            $targetForInterfaces = $null
            if (Test-Path $valvePath) {
                $targetForInterfaces = $valvePath
            } elseif (Test-Path $steamPath) {
                $targetForInterfaces = $steamPath
            }

            if ($targetForInterfaces -and (Test-Path $genTool)) {
                try {
                    $origWorkingDir = Get-Location
                    Set-Location $dir
                    & $genTool $targetForInterfaces | Out-Null
                    Set-Location $origWorkingDir

                    $localGenFile = Join-Path $dir "steam_interfaces.txt"
                    if (Test-Path -LiteralPath $localGenFile) {
                        # Clean and deduplicate keeping the highest interface version for each prefix
                        $rawLines = Get-Content -LiteralPath $localGenFile | Where-Object { $_.Trim() -ne "" }
                        $families = [ordered]@{}
                        foreach ($line in $rawLines) {
                            $trimmed = $line.Trim()
                            if ($trimmed -match "^([A-Za-z_]+?)(\d+)$") {
                                $prefix = $Matches[1]
                                $ver = [int]$Matches[2]
                                if (-not $families.Contains($prefix) -or $families[$prefix].ver -lt $ver) {
                                    $families[$prefix] = @{ line = $trimmed; ver = $ver }
                                }
                            } else {
                                $families[$trimmed] = @{ line = $trimmed; ver = 0 }
                            }
                        }
                        $cleanLines = @($families.Values | ForEach-Object { $_.line })
                        if ($cleanLines.Count -gt 0) {
                            [System.IO.File]::WriteAllLines($localGenFile, [string[]]$cleanLines)
                            $generatedInterfacesFile = $localGenFile
                            Write-Host "  [OK] Generated & optimized steam_interfaces.txt from original Steam API DLL" -ForegroundColor Green
                        }
                    }
                } catch {
                    Write-Host "  [NOTICE] Interface generator notice: $_" -ForegroundColor Yellow
                }
            }

            $proxyPath = Join-Path $ProductBinDir "steam_api64.dll"
            $origPath  = Join-Path $dir "steam_api64_original.dll"

            # Preserve the game's genuine Steam DLL so Uninstall can restore it
            if (Test-Path -LiteralPath $steamPath) {
                $isAlreadyProxy = (Test-Path -LiteralPath $proxyPath) -and ((Get-Item -LiteralPath $steamPath).Length -eq (Get-Item -LiteralPath $proxyPath).Length)
                if (-not $isAlreadyProxy) {
                    if (-not (Test-Path -LiteralPath $origPath)) {
                        Copy-Item -LiteralPath $steamPath -Destination $origPath -Force
                        Write-Host "  [OK] Preserved genuine Valve DLL -> steam_api64_original.dll in $dir" -ForegroundColor Green
                    }
                }
            }

            try {
                # Deploy ReFix LAN as steam_api64.dll (provides SteamInternal_SteamAPI_Init and all API exports)
                Copy-Item -LiteralPath $proxyPath -Destination $steamPath -Force -ErrorAction Stop
                if (-not (Test-Path -LiteralPath $steamPath)) { throw "Target file not created: $steamPath" }
                Write-Host "  [OK] Deployed ReFix proxy steam_api64.dll to $dir" -ForegroundColor Green
                # Steam online services (optional, switched on from the overlay; ReFix Online + LAN only, so only when
                # the product ships the helper process that talks to Steam). Valve's genuine DLL goes under its own
                # name, loaded only when the player turns them on: never *_valve / *_original, so Uninstall never
                # takes it for the game's DLL.
                $hostSrc = Join-Path $ProductBinDir "refix_steamhost64.exe"
                $linkSrc = Join-Path $BinDir "valve\steam_api64.dll"
                if ((Test-Path -LiteralPath $hostSrc) -and (Test-Path -LiteralPath $linkSrc)) {
                    Copy-Item -LiteralPath $linkSrc -Destination (Join-Path $dir "refix_steamlink64.dll") -Force -ErrorAction SilentlyContinue
                    Copy-Item -LiteralPath $hostSrc -Destination (Join-Path $dir "refix_steamhost64.exe") -Force -ErrorAction SilentlyContinue
                }
                # Photon Fusion Shared-mode server (ReFix\FusionShared), which the LAN emulator starts next to the game.
                # The LAN build does not carry its own copy: it is the same companion the Online product ships.
                $fusionSrc = Join-Path $BinDir "online\ReFix"
                if (-not $script:usesFusion) { Remove-UnusedFusionServer $ExeDir }
                elseif ($lanProduct -eq "lan" -and -not $script:fusionDeployed -and (Test-Path -LiteralPath $fusionSrc)) {
                    $script:fusionDeployed = $true
                    try {
                        Copy-Item -LiteralPath $fusionSrc -Destination $ExeDir -Recurse -Force -ErrorAction Stop
                        Write-Host "  [OK] Deployed ReFix support tools (Fusion Shared server) to $(Join-Path $ExeDir 'ReFix')" -ForegroundColor Green
                    } catch {
                        Write-Host "  [WARNING] Failed to deploy ReFix support tools: $_" -ForegroundColor Yellow
                    }
                }
            } catch {
                Write-Host "  [ERROR] Failed to deploy ReFix LAN proxy to $dir : $_" -ForegroundColor Red
                exit 1
            }
        }

        # --- x86 deployment: ReFix LAN for 32-bit games ---
        # Modern Steamworks SDK (flat API, e.g. Unity/Steamworks.NET like Overcooked! 2): the native 32-bit
        # ReFix LAN emulator (bin\lan\x86\steam_api.dll) replaces steam_api.dll. Same LanCore discovery and
        # identity rules as x64, no backend DLL and no Steam client.
        # Pre-flat-API SDKs (CS:GO 1.37, SDK ~1.39) use the same emulator: it serves their interface versions
        # and exports (verified in-game). Goldberg x86 is only a fallback when bin\lan\x86 was not built.
        if ($pluginDirs32.Count -gt 0) {
            $goldbergDll32 = Join-Path $BinDir "goldberg\steam_api.dll"
            $lanDll32      = Join-Path $ProductBinDir "x86\steam_api.dll"
            $backendPath32 = $null

            foreach ($dir32 in $pluginDirs32) {
                $steamPath32 = Join-Path $dir32 "steam_api.dll"
                $origPath32  = Join-Path $dir32 "steam_api_original.dll"  # game's genuine DLL (preserved)

                # Preserve the genuine DLL once: anything that is neither ReFix LAN nor Goldberg is the game's own
                if ((Test-Path -LiteralPath $steamPath32) -and (-not (Test-Path -LiteralPath $origPath32))) {
                    $existingSz = (Get-Item -LiteralPath $steamPath32).Length
                    $isOurs = ((Test-Path -LiteralPath $lanDll32) -and $existingSz -eq (Get-Item -LiteralPath $lanDll32).Length) -or
                              ((Test-Path -LiteralPath $goldbergDll32) -and $existingSz -eq (Get-Item -LiteralPath $goldbergDll32).Length)
                    if (-not $isOurs) {
                        Copy-Item -LiteralPath $steamPath32 -Destination $origPath32 -Force
                        Write-Host "  [OK] Backed up original x86 steam_api.dll -> steam_api_original.dll in $dir32" -ForegroundColor Green
                    }
                }

                try {
                    if (Test-Path -LiteralPath $lanDll32) {
                        Copy-Item -LiteralPath $lanDll32 -Destination $steamPath32 -Force -ErrorAction Stop
                        Write-Host "  [OK] Deployed ReFix LAN x86 steam_api.dll to $dir32" -ForegroundColor Green
                        $hostSrc32 = Join-Path $ProductBinDir "x86\refix_steamhost.exe"
                        if (Test-Path -LiteralPath $hostSrc32) {
                            Copy-Item -LiteralPath $hostSrc32 -Destination (Join-Path $dir32 "refix_steamhost.exe") -Force -ErrorAction SilentlyContinue
                            # Steam online services need a current Valve steam_api.dll (flat networking API); the
                            # game's own copy can be years older (CS:GO 2018 ships SDK 1.40, which lacks it).
                            $linkSrc32 = Join-Path $BinDir "valve\steam_api.dll"
                            if (Test-Path -LiteralPath $linkSrc32) {
                                Copy-Item -LiteralPath $linkSrc32 -Destination (Join-Path $dir32 "refix_steamlink.dll") -Force -ErrorAction SilentlyContinue
                            }
                        }
                    } elseif (Test-Path -LiteralPath $goldbergDll32) {
                        Copy-Item -LiteralPath $goldbergDll32 -Destination $steamPath32 -Force -ErrorAction Stop
                        $backendPath32 = $steamPath32
                        Write-Host "  [OK] Deployed standalone Goldberg x86 steam_api.dll to $dir32 (ReFix LAN x86 not built)" -ForegroundColor Green
                    } else {
                        Write-Host "  [ERROR] No 32-bit LAN emulator available (bin\lan\x86 or bin\goldberg) for $dir32" -ForegroundColor Red
                        exit 1
                    }
                    # A previous Re:Goldberg proxy deploy left the backend as steam_api_o.dll; it is unused now
                    $staleBackend = Join-Path $dir32 "steam_api_o.dll"
                    if ((Test-Path -LiteralPath $staleBackend) -and (Test-Path -LiteralPath $goldbergDll32) -and
                        (Get-Item -LiteralPath $staleBackend).Length -eq (Get-Item -LiteralPath $goldbergDll32).Length) {
                        Remove-Item -LiteralPath $staleBackend -Force -ErrorAction SilentlyContinue
                    }
                } catch {
                    Write-Host "  [ERROR] Failed to deploy 32-bit LAN emulator to $dir32 : $_" -ForegroundColor Red
                    exit 1
                }

                    # Generate steam_interfaces.txt for the Goldberg fallback (reads the game's genuine DLL)
                    if ($backendPath32 -and (Test-Path -LiteralPath $origPath32) -and (Test-Path -LiteralPath $genTool)) {
                        try {
                            $origWd32 = Get-Location
                            Set-Location $dir32
                            & $genTool $origPath32 | Out-Null
                            Set-Location $origWd32
                            $genFile32 = Join-Path $dir32 "steam_interfaces.txt"
                            if (Test-Path $genFile32) {
                                Write-Host "  [OK] Generated steam_interfaces.txt for x86 dir $dir32" -ForegroundColor Green
                            }
                        } catch {
                            Write-Host "  [NOTICE] x86 interface generator: $_" -ForegroundColor Yellow
                        }
                    }
            }
        }
    }
}

# Deploy legacy Steam2 x86 steam.dll emulator when a 32-bit binary references Steam.dll
if ($isX86Game) {
    $steam2Src = Join-Path $ProductBinDir "x86\steam.dll"
    if (-not (Test-Path -LiteralPath $steam2Src)) {
        $steam2Src = Join-Path $BinDir "lan\x86\steam.dll"
    }
    if (Test-Path -LiteralPath $steam2Src) {
        $needsSteam2 = (Test-Path -LiteralPath (Join-Path $ExeDir "steam.dll")) -or
                       (Test-Path -LiteralPath (Join-Path $ExeDir "steam_original.dll"))
        if (-not $needsSteam2) {
            $latin1 = [System.Text.Encoding]::GetEncoding("iso-8859-1")
            foreach ($ge in $candidateExes) {
                try {
                    if ($ge.Length -le 64MB) {
                        $txt = $latin1.GetString([System.IO.File]::ReadAllBytes($ge.FullName))
                        if ($txt -match '(?i)(?:^|[\x00/\\''"\s])steam\.dll\x00') {
                            $needsSteam2 = $true
                            break
                        }
                    }
                } catch {}
            }
        }
        if ($needsSteam2) {
            $dstSteam2 = Join-Path $ExeDir "steam.dll"
            $bakSteam2 = Join-Path $ExeDir "steam_original.dll"
            $srcLen = (Get-Item -LiteralPath $steam2Src).Length
            if ((Test-Path -LiteralPath $dstSteam2) -and (-not (Test-Path -LiteralPath $bakSteam2))) {
                if ((Get-Item -LiteralPath $dstSteam2).Length -ne $srcLen) {
                    Copy-Item -LiteralPath $dstSteam2 -Destination $bakSteam2 -Force -ErrorAction SilentlyContinue
                }
            }
            Copy-Item -LiteralPath $steam2Src -Destination $dstSteam2 -Force -ErrorAction Stop
            Write-Host "  [OK] Deployed legacy Steam2 x86 steam.dll emulator to $ExeDir" -ForegroundColor Green
        }
    }
}

# ============================================================
# Step 3: Engine-specific patches + Mode-specific deployment
# ============================================================
if ($OnlineMode -in @("goldberg", "offline", "lan", "mixed")) {
    # ------------------------------------------------------------
    # Mode 2: ReFix LAN sin Steam - Full Configuration Sync
    # ------------------------------------------------------------
    Write-Host "[3/6] Synchronizing ReFix LAN Configuration & Identity..." -ForegroundColor Cyan

    $reFixIniPath = Join-Path $ExeDir "ReFix.ini"
    $identity = Get-Or-Generate-Identity -ConfigPath $reFixIniPath -InputName $UserName -BasePath $TargetDir -InputSteamId $SteamId

    $finalRealAppId = $RealAppId
    if (-not $finalRealAppId -or $finalRealAppId -eq "0" -or $finalRealAppId -eq "480") {
        if (Test-Path $reFixIniPath) {
            $iniContent = Get-Content $reFixIniPath -ErrorAction SilentlyContinue
            foreach ($line in $iniContent) {
                if ($line -match "^\s*RealAppId\s*=\s*([0-9]+)") {
                    $existingId = $Matches[1].Trim()
                    if ($existingId -and $existingId -ne "0" -and $existingId -ne "480") {
                        $finalRealAppId = $existingId
                        break
                    }
                }
            }
        }
    }
    if (-not $finalRealAppId -or $finalRealAppId -eq "0") { $finalRealAppId = "480" }

    $finalLanguage = $Language
    if (-not $finalLanguage) { $finalLanguage = "english" }

    $finalListenPort = $ListenPort
    if (-not $finalListenPort -or $finalListenPort -eq "47584") {
        if (Test-Path $reFixIniPath) {
            $iniContent = Get-Content $reFixIniPath -ErrorAction SilentlyContinue
            foreach ($line in $iniContent) {
                if ($line -match "^\s*DiscoveryPort\s*=\s*([0-9]+)") { $finalListenPort = $Matches[1].Trim() }
                elseif ($line -match "^\s*ListenPort\s*=\s*([0-9]+)") { $finalListenPort = $Matches[1].Trim() }
            }
        }
    }
    if (-not $finalListenPort) { $finalListenPort = "47584" }

    # Create local saves folder in ExeDir for portable storage
    $savesDir = Join-Path $ExeDir "saves"
    if (-not (Test-Path -LiteralPath $savesDir)) {
        [System.IO.Directory]::CreateDirectory($savesDir) | Out-Null
        Write-Host "  [OK] Initialized portable save directory: $savesDir" -ForegroundColor Green
    }

    # Populate steam_settings in ExeDir and all plugin directories (x64 + x86)
    $settingsDirsToPopulate = @($ExeDir)
    foreach ($pDir in $pluginDirs) {
        if ($settingsDirsToPopulate -notcontains $pDir) { $settingsDirsToPopulate += $pDir }
    }
    # Also populate x86 dirs (e.g. HushHush_Data\Plugins\x86) so goldberg x86 backend finds its config
    foreach ($pDir32 in $pluginDirs32) {
        if ($settingsDirsToPopulate -notcontains $pDir32) { $settingsDirsToPopulate += $pDir32 }
    }

    foreach ($baseDir in $settingsDirsToPopulate) {
        $settingsDir = Join-Path $baseDir "steam_settings"
        if (-not (Test-Path -LiteralPath $settingsDir)) {
            [System.IO.Directory]::CreateDirectory($settingsDir) | Out-Null
        }

        # 1. Base legacy text configuration files (guaranteed support across all Goldberg versions)
        [System.IO.File]::WriteAllText((Join-Path $settingsDir "steam_appid.txt"), "$finalRealAppId`r`n")
        [System.IO.File]::WriteAllText((Join-Path $settingsDir "force_account_name.txt"), "$($identity.Name)")
        if ($identity.AutoGenerateSteamId -eq "true") {
            foreach ($sidFile in @("force_steamid.txt", "user_steam_id.txt")) {
                $sidPath = Join-Path $settingsDir $sidFile
                if (Test-Path -LiteralPath $sidPath) { Remove-Item -LiteralPath $sidPath -Force -ErrorAction SilentlyContinue }
            }
        } else {
            [System.IO.File]::WriteAllText((Join-Path $settingsDir "force_steamid.txt"), "$($identity.SteamId)")
            [System.IO.File]::WriteAllText((Join-Path $settingsDir "user_steam_id.txt"), "$($identity.SteamId)")
        }
        [System.IO.File]::WriteAllText((Join-Path $settingsDir "force_language.txt"), "$finalLanguage")
        [System.IO.File]::WriteAllText((Join-Path $settingsDir "force_listen_port.txt"), "$finalListenPort")
        [System.IO.File]::WriteAllText((Join-Path $settingsDir "local_save.txt"), "saves")

        # 2. Advanced INI configuration files (for modern gbe_fork builds)
        $configsUser = @"
; =============================================================================
; Goldberg Emulator - User Configuration (Auto-synchronized from ReFix.ini)
; =============================================================================
[user::general]
account_name=$($identity.Name)
$(if ($identity.AutoGenerateSteamId -eq "true") { "" } else { "account_steamid=$($identity.SteamId)" })
language=$finalLanguage

[user::saves]
local_save_path=saves
"@
        [System.IO.File]::WriteAllText((Join-Path $settingsDir "configs.user.ini"), $configsUser)

        $configsMain = @"
; =============================================================================
; Goldberg Emulator - Main Configuration (Auto-synchronized from ReFix.ini)
; =============================================================================
[main::connectivity]
listen_port=$finalListenPort
offline=false
disable_networking=false
disable_lan_only=false
"@
        [System.IO.File]::WriteAllText((Join-Path $settingsDir "configs.main.ini"), $configsMain)

        # Determine effective DLC configuration
        $effectiveDlcMode = if ($DLCMode) { $DLCMode.ToLower() } else { "none" }
        if ($DLCs -eq "none") { $effectiveDlcMode = "none" }
        elseif ($DLCs -eq "all") { $effectiveDlcMode = "all" }
        elseif ($DLCs -and $DLCs -ne "all" -and $DLCs -ne "none") { $effectiveDlcMode = "custom" }

        $unlockAllDlcStr = if ($effectiveDlcMode -eq "none") { "false" } elseif ($effectiveDlcMode -eq "custom") { "false" } else { "true" }
        $bypassLicenseVal = if ($effectiveDlcMode -eq "none") { "false" } else { "true" }

        $configsApp = @"
; =============================================================================
; Goldberg Emulator - App Configuration (Auto-synchronized from ReFix.ini)
; =============================================================================
[app::general]
appid=$finalRealAppId

[app::dlcs]
unlock_all=$unlockAllDlcStr
"@
        [System.IO.File]::WriteAllText((Join-Path $settingsDir "configs.app.ini"), $configsApp)

        # 3. Optional DLC and Broadcast configuration
        $dlcTxtPath = Join-Path $settingsDir "DLC.txt"
        if ($effectiveDlcMode -eq "none") {
            # Write empty DLC.txt so Goldberg explicitly disables/locks all DLCs
            [System.IO.File]::WriteAllText($dlcTxtPath, "")
        } elseif ($effectiveDlcMode -eq "custom" -or ($DLCs -and $DLCs -ne "all")) {
            $dlcLines = @()
            $dlcItems = $DLCs -split '[,;]'
            foreach ($item in $dlcItems) {
                $trimItem = $item.Trim()
                if ($trimItem) {
                    if ($trimItem -match "=") { $dlcLines += $trimItem }
                    else { $dlcLines += "$trimItem=DLC $trimItem" }
                }
            }
            [System.IO.File]::WriteAllText($dlcTxtPath, ($dlcLines -join "`r`n") + "`r`n")
        } elseif ($DLCs -and $DLCs -ne "all") {
            $dlcLines = @()
            $dlcItems = $DLCs -split '[,;]'
            foreach ($item in $dlcItems) {
                $trimItem = $item.Trim()
                if ($trimItem) {
                    if ($trimItem -match "=") { $dlcLines += $trimItem }
                    else { $dlcLines += "$trimItem=DLC $trimItem" }
                }
            }
            if ($dlcLines.Count -gt 0) {
                [System.IO.File]::WriteAllText($dlcTxtPath, ($dlcLines -join "`r`n") + "`r`n")
            }
        }

        if ($CustomBroadcasts) {
            $bcastLines = ($CustomBroadcasts -split ',') | ForEach-Object { $_.Trim() } | Where-Object { $_ }
            if ($bcastLines.Count -gt 0) {
                [System.IO.File]::WriteAllText((Join-Path $settingsDir "custom_broadcasts.txt"), ($bcastLines -join "`r`n") + "`r`n")
            }
        }

        # 4. Copy generated interfaces file into steam_settings if present
        if ($generatedInterfacesFile -and (Test-Path $generatedInterfacesFile)) {
            $destItf = Join-Path $settingsDir "steam_interfaces.txt"
            if ($generatedInterfacesFile -ne $destItf) {
                Copy-Item -Path $generatedInterfacesFile -Destination $destItf -Force
            }
        }

        # 5. Place steam_appid.txt and local_save.txt in baseDir
        [System.IO.File]::WriteAllText((Join-Path $baseDir "steam_appid.txt"), "$finalRealAppId`r`n")
        [System.IO.File]::WriteAllText((Join-Path $baseDir "local_save.txt"), "saves`r`n")

        Write-Host "  [OK] Synchronized steam_settings/ in $baseDir (User: $($identity.Name), SteamID: $($identity.SteamId), Port: $finalListenPort, DLC Mode: $effectiveDlcMode)" -ForegroundColor Green
    }

    # Synchronize and write unified ReFix.ini in ExeDir
    $p2pPortVal = if ($unaeTopology -and $unaeTopology.P2PPort) { $unaeTopology.P2PPort } else { "7777" }
    Generate-UNAE-ReFixIni -IniPath $reFixIniPath -P @{
        GameName            = $GameName
        EngineType          = $EngineType
        OnlineMode          = "goldberg"
        MaskAppId           = $MaskAppId
        RealAppId           = $finalRealAppId
        Language            = $finalLanguage
        DLCMode             = $effectiveDlcMode
        DLCs                = $DLCs
        UserName            = $identity.Name
        SteamId             = $identity.SteamId
        AutoGenerateSteamId = $identity.AutoGenerateSteamId
        ListenPort          = $finalListenPort
        CustomBroadcasts    = $CustomBroadcasts
        AppIdRealtime       = $AppIdRealtime
        PhotonAppId         = $PhotonAppId
        AppIdFusion         = $AppIdFusion
        AppIdVoice          = $AppIdVoice
        ArbitrationMode     = $ArbitrationMode
        DefaultRegion       = $DefaultRegion
        PhotonRegion        = $PhotonRegion
        P2PPort             = $p2pPortVal
        UsesPhoton          = $(if ($unaeTopology) { $unaeTopology.UsesPhoton } else { $false })
        UsesPlayFab         = $(if ($unaeTopology) { $unaeTopology.UsesPlayFab } else { $false })
    }
    Write-Host "  [OK] Written unified ReFix.ini in $ExeDir" -ForegroundColor Green

    # Remove any legacy firewall batch files inside the game directory (can trip anti-tamper directory scans)
    foreach ($fwDir in @($ExeDir, $TargetDir) | Select-Object -Unique) {
        if ($fwDir -and (Test-Path $fwDir)) {
            Get-ChildItem -Path $fwDir -Filter "Configure_LAN_Firewall*.bat" -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
        }
    }

    # Generate LAN Firewall helper outside the game folder in %APPDATA%\ReFix
    $refixFwDir = Join-Path $env:APPDATA "ReFix"
    if (-not (Test-Path $refixFwDir)) { New-Item -ItemType Directory -Path $refixFwDir -Force | Out-Null }
    $fwHelperBat = Join-Path $refixFwDir "Configure_LAN_Firewall.bat"
    $fwGameExe = ""
    $exeLeafCandidate = Get-ChildItem -Path $ExeDir -Filter "*.exe" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notmatch "(?i)(UnityCrash|crashpad|crash_handler|CrashReport|F10\.exe|EOSBootstrapper|gamelaunchhelper)" } |
        Sort-Object Length -Descending | Select-Object -First 1
    if ($exeLeafCandidate) { $fwGameExe = $exeLeafCandidate.FullName }
    $fwBatLines = @(
        '@echo off',
        'setlocal enabledelayedexpansion',
        'title ReFix - LAN Firewall Configuration Tool',
        '',
        "set `"GAME_EXE=$fwGameExe`"",
        "set `"LAN_PORT=$finalListenPort`"",
        '',
        'echo ====================================================================',
        'echo             ReFix - LAN Firewall Configuration Tool',
        'echo ====================================================================',
        'echo:',
        'echo This script authorizes the game and UDP LAN port in Windows Firewall',
        'echo to enable local multiplayer across LAN without warnings.',
        'echo:',
        '',
        'net session >nul 2>&1',
        'if !errorlevel! neq 0 (',
        '    echo [WARNING] Not running as Administrator: firewall rules cannot be applied.',
        '    echo [INFO] Re-run this tool as Administrator yourself if LAN discovery is blocked.',
        '    exit /b 1',
        ')',
        '',
        'echo Configuring Windows Firewall rules...',
        'if not "!GAME_EXE!"=="" (',
        '    for %%I in ("!GAME_EXE!") do set "EXE_NAME=%%~nxI"',
        '    netsh advfirewall firewall delete rule name="ReFix - !EXE_NAME! (TCP In)" >nul 2>&1',
        '    netsh advfirewall firewall delete rule name="ReFix - !EXE_NAME! (UDP In)" >nul 2>&1',
        '    netsh advfirewall firewall delete rule name="ReFix - !EXE_NAME! (TCP Out)" >nul 2>&1',
        '    netsh advfirewall firewall delete rule name="ReFix - !EXE_NAME! (UDP Out)" >nul 2>&1',
        '    netsh advfirewall firewall add rule name="ReFix - !EXE_NAME! (TCP In)" dir=in action=allow program="!GAME_EXE!" protocol=TCP enable=yes profile=any >nul 2>&1',
        '    netsh advfirewall firewall add rule name="ReFix - !EXE_NAME! (UDP In)" dir=in action=allow program="!GAME_EXE!" protocol=UDP enable=yes profile=any >nul 2>&1',
        '    netsh advfirewall firewall add rule name="ReFix - !EXE_NAME! (TCP Out)" dir=out action=allow program="!GAME_EXE!" protocol=TCP enable=yes profile=any >nul 2>&1',
        '    netsh advfirewall firewall add rule name="ReFix - !EXE_NAME! (UDP Out)" dir=out action=allow program="!GAME_EXE!" protocol=UDP enable=yes profile=any >nul 2>&1',
        '    echo [OK] Rules configured for executable: !EXE_NAME!',
        ')',
        '',
        'netsh advfirewall firewall delete rule name="ReFix - Goldberg LAN Discovery (UDP In)" >nul 2>&1',
        'netsh advfirewall firewall delete rule name="ReFix - Goldberg LAN Discovery (UDP Out)" >nul 2>&1',
        'netsh advfirewall firewall add rule name="ReFix - Goldberg LAN Discovery (UDP In)" dir=in action=allow protocol=UDP localport=!LAN_PORT! enable=yes profile=any >nul 2>&1',
        'netsh advfirewall firewall add rule name="ReFix - Goldberg LAN Discovery (UDP Out)" dir=out action=allow protocol=UDP remoteport=!LAN_PORT! enable=yes profile=any >nul 2>&1',
        'echo [OK] UDP Port !LAN_PORT! authorized for LAN discovery.',
        '',
        'echo:',
        'echo ====================================================================',
        'echo  Firewall configured successfully. Ready for LAN multiplayer!',
        'echo ====================================================================',
        'echo:',
        'echo Press any key to exit...',
        'pause >nul',
        'exit /b 0'
    )
    [System.IO.File]::WriteAllText($fwHelperBat, ($fwBatLines -join "`r`n") + "`r`n")
    Write-Host "  [OK] Generated LAN Firewall helper outside game dir: $fwHelperBat" -ForegroundColor Green

    # Audit log
    $auditLogPath = Join-Path $ExeDir "ReFix.log"
    $logEntry = "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] [ReFix AutoDeploy] Deployed Mode: ReFix LAN without Steam | Game: $GameName | AppID: $finalRealAppId | SteamID: $($identity.SteamId) | User: $($identity.Name) | Port: $finalListenPort | LocalSave: saves`r`n"
    [System.IO.File]::AppendAllText($auditLogPath, $logEntry)

}

# ============================================================
# Step 4: Engine-specific deployment & patches (All Modes)
# ============================================================
if ($EngineType -eq "Unity") {
    Write-Host "[4/6] Processing Unity deployment (mode: $OnlineMode)..." -ForegroundColor Cyan

    $reFixIni = Join-Path $ExeDir "ReFix.ini"
    $targetAppId = "480"
    if (Test-Path $reFixIni) {
        $iniLines = Get-Content $reFixIni -ErrorAction SilentlyContinue
        foreach ($line in $iniLines) {
            if ($OnlineMode -eq "valve") {
                if ($line -match "^\s*MaskAppId\s*=\s*(.+)") { $targetAppId = $Matches[1].Trim() }
            } else {
                if ($line -match "^\s*RealAppId\s*=\s*(.+)") { $targetAppId = $Matches[1].Trim() }
                if ($targetAppId -eq "0" -or -not $targetAppId) {
                    if ($line -match "^\s*MaskAppId\s*=\s*(.+)") { $targetAppId = $Matches[1].Trim() }
                }
            }
        }
    }
    if (-not $targetAppId -or $targetAppId -eq "0") { $targetAppId = "480" }

    # Place steam_appid.txt in game root and all plugin directories
    $exeAppIdPath = Join-Path $ExeDir "steam_appid.txt"
    [System.IO.File]::WriteAllText($exeAppIdPath, "$targetAppId`r`n")
    Write-Host "  [OK] Placed steam_appid.txt ($targetAppId) in $ExeDir" -ForegroundColor Green

    foreach ($dir in $pluginDirs) {
        if ($dir -ne $ExeDir) {
            $dirAppIdPath = Join-Path $dir "steam_appid.txt"
            [System.IO.File]::WriteAllText($dirAppIdPath, "$targetAppId`r`n")
            Write-Host "  [OK] Placed steam_appid.txt ($targetAppId) in $dir" -ForegroundColor Green
        }
    }

    # ------------------------------------------------------------
    # Photon Fusion / nanosockets Detection & Asset Configuration
    # ------------------------------------------------------------
    $nanosocketsDll = Get-ChildItem -Path $TargetDir -Filter "nanosockets.dll" -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\ReFix\\FusionShared\\' } | Select-Object -First 1
    if ($nanosocketsDll) {
        Write-Host "  [DETECT] Detected Photon Fusion nanosockets transport: $($nanosocketsDll.FullName)" -ForegroundColor Cyan
        
        # Check for level0 or serialized assets containing Photon AppID
        $level0Files = Get-ChildItem -Path $TargetDir -Filter "level0" -Recurse -File -ErrorAction SilentlyContinue
        foreach ($lvl in $level0Files) {
            try {
                $lvlBytes = [System.IO.File]::ReadAllBytes($lvl.FullName)
                $defaultFusionGuid = "1d51fe8a-4821-4958-86c2-896b93277d81"
                $defaultBytes = [System.Text.Encoding]::ASCII.GetBytes($defaultFusionGuid)
                
                # Check known offset 16052 first or scan full file
                $foundIdx = -1
                if ($lvlBytes.Length -ge (16052 + 36)) {
                    $matched16052 = $true
                    for ($j = 0; $j -lt 36; $j++) {
                        if ($lvlBytes[16052 + $j] -ne $defaultBytes[$j]) {
                            $matched16052 = $false
                            break
                        }
                    }
                    if ($matched16052) {
                        $foundIdx = 16052
                    } else {
                        # Check if offset 16052 contains a 36-char GUID string
                        $strAt16052 = [System.Text.Encoding]::ASCII.GetString($lvlBytes, 16052, 36)
                        if ($strAt16052 -match "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$") {
                            $foundIdx = 16052
                        }
                    }
                }

                # If not found at 16052, perform full file scan for default PlaySide GUID
                if ($foundIdx -lt 0) {
                    for ($i = 0; $i -le ($lvlBytes.Length - 36); $i++) {
                        $matched = $true
                        for ($j = 0; $j -lt 36; $j++) {
                            if ($lvlBytes[$i + $j] -ne $defaultBytes[$j]) {
                                $matched = $false
                                break
                            }
                        }
                        if ($matched) {
                            $foundIdx = $i
                            break
                        }
                    }
                }
                
                if ($foundIdx -ge 0) {
                    Write-Host "  [DETECT] Located Photon Fusion AppID in $($lvl.Name) at offset $foundIdx" -ForegroundColor Yellow
                    
                    # Determine target AppID to patch (if provided)
                    $patchAppId = $AppIdFusion
                    if (-not $patchAppId) { $patchAppId = $PhotonAppId }
                    if (-not $patchAppId -and (Test-Path $reFixIni)) {
                        $iniContent = Get-Content $reFixIni -ErrorAction SilentlyContinue
                        foreach ($l in $iniContent) {
                            if ($l -match "^\s*AppIdFusion\s*=\s*([a-f0-9\-]{36})") { $patchAppId = $Matches[1].Trim() }
                            if ($l -match "^\s*PhotonFusionAppId\s*=\s*([a-f0-9\-]{36})") { $patchAppId = $Matches[1].Trim() }
                            if ($l -match "^\s*PhotonAppId\s*=\s*([a-f0-9\-]{36})") { $patchAppId = $Matches[1].Trim() }
                        }
                    }
                    
                    $patchVoiceId = $AppIdVoice
                    if (-not $patchVoiceId -and (Test-Path $reFixIni)) {
                        $iniContent = Get-Content $reFixIni
                        foreach ($l in $iniContent) {
                            if ($l -match "^\s*AppIdVoice\s*=\s*([a-f0-9\-]{36})") { $patchVoiceId = $Matches[1].Trim() }
                            if ($l -match "^\s*PhotonVoiceAppId\s*=\s*([a-f0-9\-]{36})") { $patchVoiceId = $Matches[1].Trim() }
                        }
                    }

                    if ($patchAppId -and $patchAppId.Length -eq 36 -and $patchAppId -ne $defaultFusionGuid) {
                        $backupLvl = "$($lvl.FullName).original"
                        if (-not (Test-Path $backupLvl)) {
                            Copy-Item -Path $lvl.FullName -Destination $backupLvl -Force
                            Write-Host "  [OK] Preserved original level0 -> $($lvl.Name).original" -ForegroundColor Green
                        }
                        $newBytes = [System.Text.Encoding]::ASCII.GetBytes($patchAppId)
                        [System.Array]::Copy($newBytes, 0, $lvlBytes, $foundIdx, 36)
                        Write-Host "  [SUCCESS] Patched Photon Fusion AppID -> $patchAppId in $($lvl.Name) at offset $foundIdx" -ForegroundColor Green

                        # Also patch paired Voice AppID at offset foundIdx + 40 if present
                        $voiceIdx = $foundIdx + 40
                        if ($patchVoiceId -and $patchVoiceId.Length -eq 36 -and $lvlBytes.Length -ge ($voiceIdx + 36)) {
                            $strAtVoice = [System.Text.Encoding]::ASCII.GetString($lvlBytes, $voiceIdx, 36)
                            if ($strAtVoice -match "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$") {
                                $newVoiceBytes = [System.Text.Encoding]::ASCII.GetBytes($patchVoiceId)
                                [System.Array]::Copy($newVoiceBytes, 0, $lvlBytes, $voiceIdx, 36)
                                Write-Host "  [SUCCESS] Patched paired Photon Voice AppID -> $patchVoiceId in $($lvl.Name) at offset $voiceIdx" -ForegroundColor Green
                            }
                        }

                        [System.IO.File]::WriteAllBytes($lvl.FullName, $lvlBytes)
                    } else {
                        Write-Host "  [INFO] Photon Fusion AppID is PlaySide default or operating via UNAE SDR/P2P tunnel. (To use custom AppID, set AppIdFusion in ReFix.ini)" -ForegroundColor Gray
                    }
                }
            } catch {
                Write-Host "  [NOTICE] Error scanning $($lvl.Name): $_" -ForegroundColor Yellow
            }
        }
    }

    # For Mono games, apply Mono.Cecil patches across Managed assemblies
    $managedDir = Join-Path $TargetDir "*_Data\Managed"
    $managedFolders = Get-Item -Path $managedDir -ErrorAction SilentlyContinue

    $cecilPath = Join-Path $BinDir "bepinex\core\Mono.Cecil.dll"
    if (-not (Test-Path -LiteralPath $cecilPath)) {
        $cecilItem = Get-ChildItem -LiteralPath $BinDir -Filter "Mono.Cecil.dll" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($cecilItem) { $cecilPath = $cecilItem.FullName }
    }

    if ($managedFolders -and (Test-Path -LiteralPath $cecilPath)) {
        if (-not ("Mono.Cecil.DefaultAssemblyResolver" -as [type])) {
            try { Unblock-File -LiteralPath $cecilPath -ErrorAction SilentlyContinue } catch {}
            try {
                Add-Type -Path $cecilPath -ErrorAction Stop
            } catch {
                # Fallback to in-memory byte load: bypasses Mark-of-the-Web (Zone.Identifier) sandboxing
                # when ReFix was extracted from a browser-downloaded zip archive.
                try {
                    [void][System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($cecilPath))
                } catch {
                    Write-Host "  [WARN] Could not load Mono.Cecil.dll from $cecilPath : $_" -ForegroundColor Yellow
                }
            }
        }
    }

    if ($managedFolders -and (-not ("Mono.Cecil.DefaultAssemblyResolver" -as [type]))) {
        Write-Host "  [WARN] Mono.Cecil.dll could not be loaded; skipping managed assembly IL patches." -ForegroundColor Yellow
        $managedFolders = @()
    }

    foreach ($mFolder in $managedFolders) {
        $candidateDlls = Get-ChildItem -Path $mFolder.FullName -Filter "*.dll" -ErrorAction SilentlyContinue | 
            Where-Object { $_.Name -match "(?i)(steamworks|assembly-csharp|com\.rlabrecque|utilities)" }

        $resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
        $resolver.AddSearchDirectory($mFolder.FullName)

        foreach ($dllItem in $candidateDlls) {
            try {
                # Re-patch from the pristine backup so earlier (possibly broken) patches never accumulate.
                $backupPath = "$($dllItem.FullName).orig"
                if (Test-Path $backupPath) {
                    try {
                        $curName = [System.Reflection.AssemblyName]::GetAssemblyName($dllItem.FullName)
                        $bakName = [System.Reflection.AssemblyName]::GetAssemblyName($backupPath)
                        if ($curName.FullName -eq $bakName.FullName) {
                            Copy-Item -Path $backupPath -Destination $dllItem.FullName -Force
                            Write-Host "  [OK] Restored $($dllItem.Name) from .orig before patching" -ForegroundColor Green
                        }
                    } catch {
                        Write-Host "  [NOTICE] Could not compare $($dllItem.Name) with its .orig backup: $_" -ForegroundColor Yellow
                    }
                }

                $readerParams = New-Object Mono.Cecil.ReaderParameters
                $readerParams.ReadWrite = $true
                $readerParams.AssemblyResolver = $resolver
                $asmDef = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($dllItem.FullName, $readerParams)
                $modified = $false

                # 1. Patch Steamworks.NativeMethods + Steamworks.SteamAPI (Fix SteamInternal_SteamAPI_Init missing export on emulators)
                $nativeType = $asmDef.MainModule.Types | Where-Object { $_.FullName -eq "Steamworks.NativeMethods" }
                $apiType = $asmDef.MainModule.Types | Where-Object { $_.FullName -eq "Steamworks.SteamAPI" }
                $ctxType = $asmDef.MainModule.Types | Where-Object { $_.FullName -eq "Steamworks.CSteamAPIContext" }
                $cbType = $asmDef.MainModule.Types | Where-Object { $_.FullName -eq "Steamworks.CallbackDispatcher" }

                if ($nativeType -and $apiType -and $OnlineMode -eq "goldberg") {
                    $initNative = $nativeType.Methods | Where-Object { $_.Name -eq "SteamInternal_SteamAPI_Init" }
                    $apiInit = $apiType.Methods | Where-Object { $_.Name -eq "Init" }
                    if ($initNative -and $apiInit) {
                        # Change P/Invoke entry point from SteamInternal_SteamAPI_Init to SteamAPI_Init
                        if ($initNative.PInvokeInfo -and $initNative.PInvokeInfo.EntryPoint -ne "SteamAPI_Init") {
                            $initNative.PInvokeInfo.EntryPoint = "SteamAPI_Init"
                            $initNative.Parameters.Clear()
                            $initNative.ReturnType = $asmDef.MainModule.TypeSystem.Boolean
                            $modified = $true
                        }

                        # Rewrite SteamAPI.Init to safely initialize emulator and all contexts
                        $ctxInit = if ($ctxType) { $ctxType.Methods | Where-Object { $_.Name -eq "Init" } } else { $null }
                        $cbInit = if ($cbType) { $cbType.Methods | Where-Object { $_.Name -eq "Initialize" } } else { $null }
                        $shutdownMethod = $apiType.Methods | Where-Object { $_.Name -eq "Shutdown" }
                        $testPlat = if ($shutdownMethod -and $shutdownMethod.HasBody -and $shutdownMethod.Body.Instructions.Count -gt 0) { $shutdownMethod.Body.Instructions[0].Operand } else { $null }

                        $apiInit.Body.Instructions.Clear()
                        $apiInit.Body.ExceptionHandlers.Clear()
                        $apiInit.Body.Variables.Clear()

                        $il = $apiInit.Body.GetILProcessor()
                        $lblFail = $il.Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_0)
                        $lblRet = $il.Create([Mono.Cecil.Cil.OpCodes]::Ret)

                        if ($testPlat) { $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Call, $testPlat)) }
                        $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Call, $initNative))
                        $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Brfalse_S, $lblFail))
                        if ($ctxInit) {
                            $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Call, $ctxInit))
                            $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Pop))
                        }
                        if ($cbInit) {
                            $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Call, $cbInit))
                        }
                        $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_1))
                        $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ret))
                        $il.Append($lblFail)
                        $il.Append($lblRet)
                        $modified = $true

                        # Rewrite SteamAPI.InitEx
                        $apiInitEx = $apiType.Methods | Where-Object { $_.Name -eq "InitEx" }
                        if ($apiInitEx) {
                            $apiInitEx.Body.Instructions.Clear()
                            $apiInitEx.Body.ExceptionHandlers.Clear()
                            $apiInitEx.Body.Variables.Clear()

                            $ilEx = $apiInitEx.Body.GetILProcessor()
                            $lblExFail = $ilEx.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_0)
                            $lblExRet = $ilEx.Create([Mono.Cecil.Cil.OpCodes]::Ret)

                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_0))
                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Ldstr, ""))
                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Stind_Ref))
                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Call, $apiInit))
                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Brfalse_S, $lblExFail))
                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_0))
                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Ret))
                            $ilEx.Append($lblExFail)
                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Ldstr, "[Steamworks.NET] SteamAPI_Init() failed."))
                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Stind_Ref))
                            $ilEx.Append($ilEx.Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_1))
                            $ilEx.Append($lblExRet)
                            $modified = $true
                        }

                        Write-Host "  [OK] Rewrote SteamAPI.Init / InitEx in $($dllItem.Name) for native emulator compatibility" -ForegroundColor Green
                    }
                }

                # 2. Patch Steamworks.NET CSteamAPIContext::Init (fix Steam Timeline interface requirement)
                if ($ctxType) {
                    $ctxInitMethod = $ctxType.Methods | Where-Object { $_.Name -eq "Init" }
                    if ($ctxInitMethod -and $ctxInitMethod.HasBody) {
                        for ($i = 0; $i -lt $ctxInitMethod.Body.Instructions.Count; $i++) {
                            $instr = $ctxInitMethod.Body.Instructions[$i]
                            if ($instr.OpCode.Name -eq "ldstr" -and $instr.Operand -match "(?i)STEAMTIMELINE") {
                                for ($j = $i; $j -lt $ctxInitMethod.Body.Instructions.Count; $j++) {
                                    if ($ctxInitMethod.Body.Instructions[$j].OpCode.Name -eq "ldc.i4.0" -and $ctxInitMethod.Body.Instructions[$j+1].OpCode.Name -eq "ret") {
                                        $ctxInitMethod.Body.Instructions[$j].OpCode = [Mono.Cecil.Cil.OpCodes]::Ldc_I4_1
                                        $modified = $true
                                        Write-Host "  [OK] Patched CSteamAPIContext::Init in $($dllItem.Name) for Steam Timeline compatibility" -ForegroundColor Green
                                        break
                                    }
                                }
                                break
                            }
                        }
                    }
                }

                # 3. Patch Assembly-CSharp.dll SteamManager + SteamP2PManager
                $smType = $asmDef.MainModule.Types | Where-Object { $_.Name -eq "SteamManager" }
                if ($smType) {
                    # Disable RestartAppIfNecessary application quitting
                    $awakeMethod = $smType.Methods | Where-Object { $_.Name -eq "Awake" }
                    if ($awakeMethod -and $awakeMethod.HasBody) {
                        for ($i = 0; $i -lt $awakeMethod.Body.Instructions.Count; $i++) {
                            $instr = $awakeMethod.Body.Instructions[$i]
                            if ($instr.OpCode.Name -eq "call" -and $instr.Operand.ToString() -match "RestartAppIfNecessary") {
                                for ($j = $i; $j -lt [Math]::Min($i + 6, $awakeMethod.Body.Instructions.Count); $j++) {
                                    if ($awakeMethod.Body.Instructions[$j].OpCode.Name -eq "call" -and $awakeMethod.Body.Instructions[$j].Operand.ToString() -match "Application::Quit") {
                                        $awakeMethod.Body.Instructions[$j].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                                        $awakeMethod.Body.Instructions[$j].Operand = $null
                                        $modified = $true
                                        Write-Host "  [OK] Neutralized RestartAppIfNecessary Application.Quit in $($dllItem.Name)" -ForegroundColor Green
                                        break
                                    }
                                }
                                break
                            }
                        }
                    }

                    # Patch Photon CustomAuth if in photon mode
                    if ($OnlineMode -eq "photon") {
                        $authMethod = $smType.Methods | Where-Object { $_.Name -eq "SendSteamAuthTicket" }
                        if ($authMethod -and $authMethod.HasBody) {
                            $alreadyPatched = $false
                            foreach ($instr in $authMethod.Body.Instructions) {
                                if ($instr.OpCode.Name -eq "ldstr" -and $instr.Operand -eq "appid") { $alreadyPatched = $true; break }
                            }
                            if (-not $alreadyPatched) {
                                $targetInstr = $null
                                $getAuthValues = $null
                                foreach ($instr in $authMethod.Body.Instructions) {
                                    if ($instr.OpCode.Name -eq "callvirt" -and $instr.Operand.Name -eq "AddAuthParameter") { $targetInstr = $instr }
                                    if ($instr.OpCode.Name -eq "call" -and $instr.Operand.Name -eq "get_AuthValues") { $getAuthValues = $instr.Operand }
                                }
                                if ($targetInstr -and $getAuthValues) {
                                    $il = $authMethod.Body.GetILProcessor()
                                    $i1 = $il.Create([Mono.Cecil.Cil.OpCodes]::Call, $getAuthValues)
                                    $i2 = $il.Create([Mono.Cecil.Cil.OpCodes]::Ldstr, "appid")
                                    $i3 = $il.Create([Mono.Cecil.Cil.OpCodes]::Ldstr, "480")
                                    $i4 = $il.Create([Mono.Cecil.Cil.OpCodes]::Callvirt, $targetInstr.Operand)

                                    $il.InsertAfter($targetInstr, $i1)
                                    $il.InsertAfter($i1, $i2)
                                    $il.InsertAfter($i2, $i3)
                                    $il.InsertAfter($i3, $i4)

                                    $modified = $true
                                    Write-Host "  [OK] Injected appid=480 for Photon CustomAuth in $($dllItem.Name)" -ForegroundColor Green
                                }
                            } else {
                                Write-Host "  [INFO] Photon CustomAuth appid=480 already patched in $($dllItem.Name)" -ForegroundColor Yellow
                            }
                        }
                    }
                }

                # Patch SteamP2PManager in Assembly-CSharp.dll (Neutralize premature InCurrentLobby rejections)
                $p2pType = $asmDef.MainModule.Types | Where-Object { $_.Name -eq "SteamP2PManager" }
                if ($p2pType) {
                    $osrMethod = $p2pType.Methods | Where-Object { $_.Name -eq "OnSessionRequest" }
                    if ($osrMethod -and $osrMethod.HasBody) {
                        for ($i = 0; $i -lt $osrMethod.Body.Instructions.Count; $i++) {
                            $instr = $osrMethod.Body.Instructions[$i]
                            if ($instr.OpCode.Name -eq "callvirt" -and $instr.Operand -and $instr.Operand.ToString() -like "*InCurrentLobby*") {
                                $osrMethod.Body.Instructions[$i - 2].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                                $osrMethod.Body.Instructions[$i - 2].Operand = $null
                                $osrMethod.Body.Instructions[$i - 1].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                                $osrMethod.Body.Instructions[$i - 1].Operand = $null
                                $osrMethod.Body.Instructions[$i].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                                $osrMethod.Body.Instructions[$i].Operand = $null
                                $osrMethod.Body.Instructions[$i + 1].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                                $osrMethod.Body.Instructions[$i + 1].Operand = $null
                                $modified = $true
                                Write-Host "  [OK] Patched SteamP2PManager::OnSessionRequest (Neutralized InCurrentLobby race condition)" -ForegroundColor Green
                                break
                            }
                        }
                    }

                    $prmMethod = $p2pType.Methods | Where-Object { $_.Name -eq "ProcessReceivedMessage" }
                    if ($prmMethod -and $prmMethod.HasBody) {
                        for ($i = 0; $i -lt $prmMethod.Body.Instructions.Count; $i++) {
                            $instr = $prmMethod.Body.Instructions[$i]
                            if ($instr.OpCode.Name -eq "callvirt" -and $instr.Operand -and $instr.Operand.ToString() -like "*InCurrentLobby*") {
                                $prmMethod.Body.Instructions[$i - 2].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                                $prmMethod.Body.Instructions[$i - 2].Operand = $null
                                $prmMethod.Body.Instructions[$i - 1].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                                $prmMethod.Body.Instructions[$i - 1].Operand = $null
                                $prmMethod.Body.Instructions[$i].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                                $prmMethod.Body.Instructions[$i].Operand = $null
                                $prmMethod.Body.Instructions[$i + 1].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                                $prmMethod.Body.Instructions[$i + 1].Operand = $null
                                $modified = $true
                                Write-Host "  [OK] Patched SteamP2PManager::ProcessReceivedMessage (Prevented premature player kick)" -ForegroundColor Green
                                break
                            }
                        }
                    }
                }

                # 4. Patch Utilities.dll (Map<T1, T2>.Remove safe TryGetValue)
                $mapType = $asmDef.MainModule.Types | Where-Object { $_.Name -eq 'Map`2' }
                if ($mapType) {
                    $fwdField = $mapType.Fields | Where-Object { $_.Name -eq '_forward' }
                    $revField = $mapType.Fields | Where-Object { $_.Name -eq '_reverse' }
                    if ($fwdField -and $revField) {
                        foreach ($m in $mapType.Methods) {
                            if ($m.Name -eq 'Remove' -and $m.Parameters.Count -eq 1) {
                                $paramType = $m.Parameters[0].ParameterType
                                $isT1 = ($paramType.Name -eq 'T1')
                                $dictSourceField = if ($isT1) { $fwdField } else { $revField }
                                $dictTargetField = if ($isT1) { $revField } else { $fwdField }
                                $targetType = if ($isT1) { $mapType.GenericParameters[1] } else { $mapType.GenericParameters[0] }

                                $m.Body.Instructions.Clear()
                                $m.Body.ExceptionHandlers.Clear()
                                $m.Body.Variables.Clear()

                                $var0 = New-Object Mono.Cecil.Cil.VariableDefinition($targetType)
                                $m.Body.Variables.Add($var0)

                                $il = $m.Body.GetILProcessor()
                                $pDef1 = New-Object Mono.Cecil.ParameterDefinition($paramType)
                                $byRefTarget = New-Object Mono.Cecil.ByReferenceType($targetType)
                                $pDef2 = New-Object Mono.Cecil.ParameterDefinition($byRefTarget)

                                $tryGetRef = New-Object Mono.Cecil.MethodReference('TryGetValue', $asmDef.MainModule.TypeSystem.Boolean, $dictSourceField.FieldType)
                                $tryGetRef.HasThis = $true
                                $tryGetRef.Parameters.Add($pDef1)
                                $tryGetRef.Parameters.Add($pDef2)

                                $pDefTarget = New-Object Mono.Cecil.ParameterDefinition($targetType)
                                $remTargetRef = New-Object Mono.Cecil.MethodReference('Remove', $asmDef.MainModule.TypeSystem.Boolean, $dictTargetField.FieldType)
                                $remTargetRef.HasThis = $true
                                $remTargetRef.Parameters.Add($pDefTarget)

                                $pDefSource = New-Object Mono.Cecil.ParameterDefinition($paramType)
                                $remSourceRef = New-Object Mono.Cecil.MethodReference('Remove', $asmDef.MainModule.TypeSystem.Boolean, $dictSourceField.FieldType)
                                $remSourceRef.HasThis = $true
                                $remSourceRef.Parameters.Add($pDefSource)

                                $lblFail = $il.Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_0)
                                $lblRet = $il.Create([Mono.Cecil.Cil.OpCodes]::Ret)

                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_0))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldfld, $dictSourceField))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_1))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldloca_S, $var0))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Callvirt, $tryGetRef))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Brfalse_S, $lblFail))

                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_0))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldfld, $dictTargetField))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldloc_0))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Callvirt, $remTargetRef))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Pop))

                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_0))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldfld, $dictSourceField))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ldarg_1))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Callvirt, $remSourceRef))
                                $il.Append($il.Create([Mono.Cecil.Cil.OpCodes]::Ret))

                                $il.Append($lblFail)
                                $il.Append($lblRet)

                                $modified = $true
                                Write-Host "  [OK] Patched Map::Remove($($paramType.Name)) in $($dllItem.Name) with safe TryGetValue" -ForegroundColor Green
                            }
                        }
                    }
                }

                if ($modified) {
                    $origPath = "$($dllItem.FullName).orig"
                    if (-not (Test-Path $origPath)) {
                        Copy-Item -Path $dllItem.FullName -Destination $origPath -Force
                        Write-Host "  [OK] Backed up $($dllItem.Name) -> $($dllItem.Name).orig" -ForegroundColor Green
                    }
                    $asmDef.Write()
                }
                if ($asmDef) { $asmDef.Dispose() }
            } catch {
                # Skip non-managed or unreadable DLL
            }
        }
    }

    # --- Photon mode: Deploy BepInEx + UniversalPhotonFix ---
    if ($OnlineMode -eq "photon") {
        if ($EngineType -ne "Unity") {
            Write-Host "  [ERROR] Photon mode is only supported for Unity games!" -ForegroundColor Red
            exit 1
        }
        Write-Host "  [Photon] Deploying BepInEx framework + UniversalPhotonFix plugin..." -ForegroundColor Cyan

        $bepinexSrc = Join-Path $BinDir "bepinex"
        if (-not (Test-Path $bepinexSrc)) {
            Write-Host "  [ERROR] BepInEx source not found at: $bepinexSrc" -ForegroundColor Red
            exit 1
        }

        # Deploy winhttp.dll (doorstop proxy) to game root
        $winhttpSrc = Join-Path $bepinexSrc "winhttp.dll"
        if (Test-Path $winhttpSrc) {
            Copy-Item -Path $winhttpSrc -Destination $TargetDir -Force
            Write-Host "  [OK] Deployed winhttp.dll (BepInEx doorstop) to game root" -ForegroundColor Green
        }

        # Deploy doorstop_config.ini to game root
        $doorstopSrc = Join-Path $bepinexSrc "doorstop_config.ini"
        if (Test-Path $doorstopSrc) {
            Copy-Item -Path $doorstopSrc -Destination $TargetDir -Force
            Write-Host "  [OK] Deployed doorstop_config.ini to game root" -ForegroundColor Green
        }

        # Deploy BepInEx/core/ directory
        $coreSrc = Join-Path $bepinexSrc "core"
        $coreDst = Join-Path $TargetDir "BepInEx\core"
        if (-not (Test-Path $coreDst)) { New-Item -ItemType Directory -Path $coreDst -Force | Out-Null }
        Copy-Item -Path "$coreSrc\*" -Destination $coreDst -Recurse -Force
        Write-Host "  [OK] Deployed BepInEx\core\ ($(Get-ChildItem $coreDst -File | Measure-Object | Select-Object -Exp Count) files)" -ForegroundColor Green

        # Deploy UniversalPhotonFix plugin
        $pluginsSrc = Join-Path $bepinexSrc "plugins"
        $pluginsDst = Join-Path $TargetDir "BepInEx\plugins"
        if (-not (Test-Path $pluginsDst)) { New-Item -ItemType Directory -Path $pluginsDst -Force | Out-Null }
        $pluginSrc = Join-Path $pluginsSrc "UniversalPhotonFix.dll"
        if (Test-Path $pluginSrc) {
            Copy-Item -Path $pluginSrc -Destination $pluginsDst -Force
            Write-Host "  [OK] Deployed UniversalPhotonFix.dll plugin" -ForegroundColor Green
        } else {
            $nekogiriSrc = Join-Path $pluginsSrc "NekogiriFix.dll"
            if (Test-Path $nekogiriSrc) {
                Copy-Item -Path $nekogiriSrc -Destination $pluginsDst -Force
                Write-Host "  [OK] Deployed NekogiriFix.dll plugin" -ForegroundColor Green
            } else {
                Write-Host "  [WARNING] UniversalPhotonFix.dll not found in $pluginsSrc" -ForegroundColor Yellow
            }
        }

        # Create BepInEx\config directory
        $configDst = Join-Path $TargetDir "BepInEx\config"
        if (-not (Test-Path $configDst)) { New-Item -ItemType Directory -Path $configDst -Force | Out-Null }

        # Generate Kirigiri.ini from ReFix.ini Photon settings
        Write-Host "  [Photon] Generating Kirigiri.ini from Photon configuration..." -ForegroundColor Cyan

        $reFixIni = Join-Path $ExeDir "ReFix.ini"
        $steamAppIdValue = "480"
        $effectiveRealtime = if ($PhotonAppId) { $PhotonAppId } else { $AppIdRealtime }
        $effectiveVoice = $AppIdVoice
        $effectiveFusion = $AppIdFusion
        $effectiveRegion = if ($PhotonRegion) { $PhotonRegion } else { $DefaultRegion }

        if (Test-Path $reFixIni) {
            $iniContent = Get-Content $reFixIni -ErrorAction SilentlyContinue
            foreach ($line in $iniContent) {
                if ($line -match "^\s*MaskAppId\s*=\s*(.+)") { $steamAppIdValue = $Matches[1].Trim() }
                if (-not $effectiveRealtime -and $line -match "^\s*AppIdRealtime\s*=\s*(.+)") { $effectiveRealtime = $Matches[1].Trim() }
                if (-not $effectiveVoice -and $line -match "^\s*AppIdVoice\s*=\s*(.+)") { $effectiveVoice = $Matches[1].Trim() }
                if (-not $effectiveFusion -and $line -match "^\s*AppIdFusion\s*=\s*(.+)") { $effectiveFusion = $Matches[1].Trim() }
                if ($line -match "^\s*DefaultRegion\s*=\s*(.+)") { $effectiveRegion = $Matches[1].Trim() }
            }
        }

        $kirigiriPath = Join-Path $TargetDir "Kirigiri.ini"
        $kirigiriContent = @"
; ============================================================
; Kirigiri.ini - UniversalPhotonFix Configuration
; ============================================================
; Auto-generated by ReFix AutoDeploy (Photon mode)
;
; This file is read by BepInEx/UniversalPhotonFix at game startup.
; To change Photon settings, edit ReFix.ini [Photon] section
; and re-run AutoDeploy, or edit this file directly.
;
; Get your free Photon AppID at:
;   https://dashboard.photonengine.com
;   Dashboard > Create App > Select "Photon Realtime" (NOT PUN2 or Fusion)
; ============================================================

[Settings]
SteamAppId=$steamAppIdValue
AppIdRealtime=$effectiveRealtime
AppIdVoice=$effectiveVoice
AppIdFusion=$effectiveFusion
Auth=None
FixedRegion=$effectiveRegion
"@
        [System.IO.File]::WriteAllText($kirigiriPath, $kirigiriContent)
        Write-Host "  [OK] Generated Kirigiri.ini (AppIdRealtime=$effectiveRealtime, FixedRegion=$effectiveRegion)" -ForegroundColor Green

        if (-not $effectiveRealtime) {
            Write-Host "  [REMINDER] Photon AppIdRealtime is empty!" -ForegroundColor Yellow
            Write-Host "  [REMINDER] Edit Kirigiri.ini or ReFix.ini [Photon] section before launching the game." -ForegroundColor Yellow
        }
    }

} elseif ($EngineType -eq "Godot") {
    Write-Host "[4/6] Processing Godot deployment (mode: $OnlineMode)..." -ForegroundColor Cyan

    $reFixIni = Join-Path $ExeDir "ReFix.ini"
    $targetAppId = "480"
    if (Test-Path -LiteralPath $reFixIni) {
        $iniLines = Get-Content -LiteralPath $reFixIni -ErrorAction SilentlyContinue
        foreach ($line in $iniLines) {
            if ($OnlineMode -eq "valve") {
                if ($line -match "^\s*MaskAppId\s*=\s*(.+)") { $targetAppId = $Matches[1].Trim() }
            } else {
                if ($line -match "^\s*RealAppId\s*=\s*(.+)") { $targetAppId = $Matches[1].Trim() }
            }
        }
    }
    if (-not $targetAppId -or $targetAppId -eq "0") { $targetAppId = "480" }

    # Place steam_appid.txt in Godot root folder
    try {
        $exeAppIdPath = Join-Path $ExeDir "steam_appid.txt"
        [System.IO.File]::WriteAllText($exeAppIdPath, "$targetAppId`r`n")
        if (-not (Test-Path -LiteralPath $exeAppIdPath)) { throw "Failed to write steam_appid.txt" }
        Write-Host "  [OK] Placed steam_appid.txt ($targetAppId) in Godot root $ExeDir" -ForegroundColor Green
    } catch {
        Write-Host "  [ERROR] Failed to write steam_appid.txt: $_" -ForegroundColor Red
        exit 1
    }

    $winmmPath = Join-Path $ProductBinDir "winmm.dll"
    if (Test-Path -LiteralPath $winmmPath) {
        $targetWinmm = Join-Path $ExeDir "winmm.dll"
        $targetWinmmOrig = Join-Path $ExeDir "winmm_o.dll"
        try {
            if ((Test-Path -LiteralPath $targetWinmm) -and (-not (Test-Path -LiteralPath $targetWinmmOrig)) -and ((Get-Item -LiteralPath $targetWinmm).Length -ne (Get-Item -LiteralPath $winmmPath).Length)) {
                Rename-Item -LiteralPath $targetWinmm -NewName "winmm_o.dll" -Force
            }
            Copy-Item -LiteralPath $winmmPath -Destination $targetWinmm -Force -ErrorAction Stop
            if (-not (Test-Path -LiteralPath $targetWinmm)) { throw "Failed to copy winmm.dll" }
            Write-Host "  [OK] Deployed ReFix winmm.dll proxy to Godot root folder $ExeDir" -ForegroundColor Green
        } catch {
            Write-Host "  [ERROR] Failed to deploy winmm.dll: $_" -ForegroundColor Red
            exit 1
        }
    }
    Write-Host "  [OK] Godot adapter ready (GodotSteam & SteamMultiplayerPeer supported)" -ForegroundColor Green

} elseif ($EngineType -eq "Unreal") {
    Write-Host "[4/6] Processing Unreal Engine deployment (mode: $OnlineMode)..." -ForegroundColor Cyan
    
    $reFixIni = Join-Path $ExeDir "ReFix.ini"
    $targetAppId = "480"
    if (Test-Path -LiteralPath $reFixIni) {
        $iniLines = Get-Content -LiteralPath $reFixIni -ErrorAction SilentlyContinue
        foreach ($line in $iniLines) {
            if ($OnlineMode -eq "valve") {
                if ($line -match "^\s*MaskAppId\s*=\s*(.+)") { $targetAppId = $Matches[1].Trim() }
            } else {
                if ($line -match "^\s*RealAppId\s*=\s*(.+)") { $targetAppId = $Matches[1].Trim() }
            }
        }
    }
    if (-not $targetAppId -or $targetAppId -eq "0") { $targetAppId = "480" }

    # 1. Place steam_appid.txt in ExeDir and TargetDir root
    try {
        $exeAppIdPath = Join-Path $ExeDir "steam_appid.txt"
        [System.IO.File]::WriteAllText($exeAppIdPath, "$targetAppId`r`n")
        if (-not (Test-Path -LiteralPath $exeAppIdPath)) { throw "Failed to write steam_appid.txt in ExeDir" }
        Write-Host "  [OK] Placed steam_appid.txt ($targetAppId) in $ExeDir" -ForegroundColor Green

        $rootAppIdPath = Join-Path $TargetDir "steam_appid.txt"
        if ($rootAppIdPath -ne $exeAppIdPath) {
            [System.IO.File]::WriteAllText($rootAppIdPath, "$targetAppId`r`n")
        }
    } catch {
        Write-Host "  [ERROR] Failed to write steam_appid.txt: $_" -ForegroundColor Red
        exit 1
    }

    # 2. Deploy winmm.dll proxy to Unreal root folder ExeDir
    $winmmPath = Join-Path $ProductBinDir "winmm.dll"
    if (Test-Path -LiteralPath $winmmPath) {
        $targetWinmm = Join-Path $ExeDir "winmm.dll"
        $targetWinmmOrig = Join-Path $ExeDir "winmm_o.dll"
        try {
            if ((Test-Path -LiteralPath $targetWinmm) -and (-not (Test-Path -LiteralPath $targetWinmmOrig)) -and ((Get-Item -LiteralPath $targetWinmm).Length -ne (Get-Item -LiteralPath $winmmPath).Length)) {
                Rename-Item -LiteralPath $targetWinmm -NewName "winmm_o.dll" -Force
            }
            Copy-Item -LiteralPath $winmmPath -Destination $targetWinmm -Force -ErrorAction Stop
            if (-not (Test-Path -LiteralPath $targetWinmm)) { throw "Failed to copy winmm.dll" }
            Write-Host "  [OK] Deployed ReFix winmm.dll proxy to Unreal root folder $ExeDir" -ForegroundColor Green
        } catch {
            Write-Host "  [ERROR] Failed to deploy winmm.dll to $($ExeDir): $_" -ForegroundColor Red
            exit 1
        }
    }
} elseif ($EngineType -eq "Source") {
    Write-Host "[4/6] Processing Source Engine deployment (mode: $OnlineMode)..." -ForegroundColor Cyan
    
    $reFixIni = Join-Path $ExeDir "ReFix.ini"
    $targetAppId = "480"
    if (Test-Path -LiteralPath $reFixIni) {
        $iniLines = Get-Content -LiteralPath $reFixIni -ErrorAction SilentlyContinue
        foreach ($line in $iniLines) {
            if ($OnlineMode -eq "valve") {
                if ($line -match "^\s*MaskAppId\s*=\s*(.+)") { $targetAppId = $Matches[1].Trim() }
            } else {
                if ($line -match "^\s*RealAppId\s*=\s*(.+)") { $targetAppId = $Matches[1].Trim() }
            }
        }
    }
    if (-not $targetAppId -or $targetAppId -eq "0") { $targetAppId = "480" }

    # Place steam_appid.txt in game root ($ExeDir) and bin\ directory
    try {
        $exeAppIdPath = Join-Path $ExeDir "steam_appid.txt"
        [System.IO.File]::WriteAllText($exeAppIdPath, "$targetAppId`r`n")
        Write-Host "  [OK] Placed steam_appid.txt ($targetAppId) in Source root $ExeDir" -ForegroundColor Green
        
        $binDir = Join-Path $TargetDir "bin"
        if (Test-Path -LiteralPath $binDir) {
            $binAppIdPath = Join-Path $binDir "steam_appid.txt"
            [System.IO.File]::WriteAllText($binAppIdPath, "$targetAppId`r`n")
            $binIniPath = Join-Path $binDir "ReFix.ini"
            if ((Test-Path -LiteralPath $reFixIni) -and (-not (Test-Path -LiteralPath $binIniPath))) {
                Copy-Item -LiteralPath $reFixIni -Destination $binIniPath -Force -ErrorAction SilentlyContinue
            }
        }
    } catch {
        Write-Host "  [ERROR] Failed to write Source steam_appid.txt: $_" -ForegroundColor Red
        exit 1
    }
} elseif ($EngineType -eq "Mono" -or $EngineType -eq "DotNet") {
    Write-Host "[4/6] Processing Mono/.NET deployment (mode: $OnlineMode)..." -ForegroundColor Cyan
    $exeAppIdPath = Join-Path $ExeDir "steam_appid.txt"
    $targetAppId = if ($OnlineMode -eq "valve") { $MaskAppId } else { $finalRealAppId }
    if (-not $targetAppId -or $targetAppId -eq "0") { $targetAppId = "480" }
    try {
        [System.IO.File]::WriteAllText($exeAppIdPath, "$targetAppId`r`n")
        Write-Host "  [OK] Placed steam_appid.txt ($targetAppId) in $ExeDir" -ForegroundColor Green

        $rootAppIdPath = Join-Path $TargetDir "steam_appid.txt"
        if ($rootAppIdPath -ne $exeAppIdPath) {
            [System.IO.File]::WriteAllText($rootAppIdPath, "$targetAppId`r`n")
        }
    } catch {
        Write-Host "  [ERROR] Failed to write steam_appid.txt: $_" -ForegroundColor Red
        exit 1
    }
} else {
    Write-Host "[4/6] Processing Native/Custom deployment (mode: $OnlineMode)..." -ForegroundColor Cyan
    $exeAppIdPath = Join-Path $ExeDir "steam_appid.txt"
    $targetAppId = if ($OnlineMode -eq "valve") { $MaskAppId } else { $finalRealAppId }
    if (-not $targetAppId -or $targetAppId -eq "0") { $targetAppId = "480" }
    try {
        [System.IO.File]::WriteAllText($exeAppIdPath, "$targetAppId`r`n")
        if (-not (Test-Path -LiteralPath $exeAppIdPath)) { throw "Failed to write steam_appid.txt" }
        Write-Host "  [OK] Placed steam_appid.txt ($targetAppId) in $ExeDir" -ForegroundColor Green

        $rootAppIdPath = Join-Path $TargetDir "steam_appid.txt"
        if ($rootAppIdPath -ne $exeAppIdPath) {
            [System.IO.File]::WriteAllText($rootAppIdPath, "$targetAppId`r`n")
        }
    } catch {
        Write-Host "  [ERROR] Failed to write steam_appid.txt: $_" -ForegroundColor Red
        exit 1
    }
}

# Steam shortcuts are managed by BlueStar; no shortcut scripts are deployed into the game folder.

# ============================================================
# Step 5: Universal Epic Online Services (EOS) & Redpoint Deployment
# (Applies to all engines: Unity, Unreal, Godot, Custom)
# ============================================================
Write-Host "[5/6] Checking for Epic Online Services (EOS / Redbone)..." -ForegroundColor Cyan

$eosProxyPath = Join-Path $ProductBinDir "EOSSDK-Win64-Shipping.dll"
$redboneProxyPath = Join-Path $ProductBinDir "RedboneEOS.dll"
if ((-not (Test-Path -LiteralPath $redboneProxyPath)) -and (Test-Path -LiteralPath $eosProxyPath)) {
    $redboneProxyPath = $eosProxyPath
}

$eosDlls = Get-ChildItem -LiteralPath $TargetDir -Filter "EOSSDK-Win64-Shipping.dll" -Recurse -File -ErrorAction SilentlyContinue
$redboneDlls = Get-ChildItem -LiteralPath $TargetDir -Filter "RedboneEOS*.dll" -Recurse -File -ErrorAction SilentlyContinue

$eosDirs = @()
foreach ($dll in $eosDlls) {
    if ($eosDirs -notcontains $dll.DirectoryName) { $eosDirs += $dll.DirectoryName }
}
foreach ($dll in $redboneDlls) {
    if ($eosDirs -notcontains $dll.DirectoryName) { $eosDirs += $dll.DirectoryName }
}

if ($eosDirs.Count -eq 0) {
    $redpointFolder = Get-ChildItem -LiteralPath $TargetDir -Filter "RedpointEOS" -Directory -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($redpointFolder) { $eosDirs += $redpointFolder.FullName }
}

if ($eosDirs.Count -gt 0 -and (Test-Path -LiteralPath $eosProxyPath)) {
    $proxySize = (Get-Item -LiteralPath $eosProxyPath).Length
    foreach ($dir in $eosDirs) {
        $eosOriginal = Join-Path $dir "EOSSDK_original.dll"
        $eosPath = Join-Path $dir "EOSSDK-Win64-Shipping.dll"

        if (Test-Path -LiteralPath $eosPath) {
            $curSize = (Get-Item -LiteralPath $eosPath).Length
            if ($curSize -ne $proxySize -and (-not (Test-Path -LiteralPath $eosOriginal))) {
                Rename-Item -LiteralPath $eosPath -NewName "EOSSDK_original.dll" -Force
                Write-Host "  [OK] Preserved original EOSSDK -> EOSSDK_original.dll in $dir" -ForegroundColor Green
            }
        }
        Copy-Item -LiteralPath $eosProxyPath -Destination $eosPath -Force
        Write-Host "  [OK] Deployed Dual-Mode EOSSDK-Win64-Shipping.dll proxy to $dir" -ForegroundColor Green

        # If RedboneEOS.dll exists, replace with proxy
        $targetRedbone = Join-Path $dir "RedboneEOS.dll"
        if (Test-Path -LiteralPath $targetRedbone) {
            Copy-Item -LiteralPath $redboneProxyPath -Destination $targetRedbone -Force
            Write-Host "  [OK] Deployed RedboneEOS.dll proxy to $dir" -ForegroundColor Green
        }
    }

    # If EOS was found in a subfolder (like Unity Plugins\x86_64 or RedpointEOS), clean up redundant proxy from ExeDir
    if ($eosDirs.Count -gt 0 -and ($eosDirs -notcontains $ExeDir)) {
        $exeEos = Join-Path $ExeDir "EOSSDK-Win64-Shipping.dll"
        $exeEosOrig = Join-Path $ExeDir "EOSSDK_original.dll"
        if ((Test-Path -LiteralPath $exeEos) -and (-not (Test-Path -LiteralPath $exeEosOrig))) {
            if ((Get-Item -LiteralPath $exeEos).Length -eq $proxySize) {
                Remove-Item -LiteralPath $exeEos -Force -ErrorAction SilentlyContinue
                Write-Host "  [OK] Cleaned redundant EOS proxy from $ExeDir" -ForegroundColor Green
            }
        }
    }
} else {
    Write-Host "  [INFO] No Epic Online Services (EOS) libraries detected in game files." -ForegroundColor Gray
}

# ============================================================
# Step 5b: Universal EasyAntiCheat (EAC) & winhttp.dll Proxy Deployment
# ============================================================
Write-Host "[5b/6] Checking for EasyAntiCheat (EAC) / Anti-Cheat protection..." -ForegroundColor Cyan

$eacDirs = Get-ChildItem -LiteralPath $TargetDir -Filter "*EasyAntiCheat*" -Recurse -Directory -ErrorAction SilentlyContinue
$eacFiles = Get-ChildItem -LiteralPath $TargetDir -Filter "*EasyAntiCheat*" -Recurse -File -ErrorAction SilentlyContinue
$eacProtected = Get-ChildItem -LiteralPath $TargetDir -Filter "*start_protected_game*" -Recurse -File -ErrorAction SilentlyContinue

$isEacPresent = (($eacDirs.Count -gt 0) -or ($eacFiles.Count -gt 0) -or ($eacProtected.Count -gt 0))

$winhttpProxy = Join-Path $ProductBinDir "winhttp.dll"
if (-not (Test-Path -LiteralPath $winhttpProxy)) {
    $winhttpProxy = Join-Path $BinDir "lan\winhttp.dll"
}
if (-not (Test-Path -LiteralPath $winhttpProxy)) {
    $winhttpProxy = Join-Path $BinDir "winhttp.dll"
}

if ($isEacPresent) {
    Write-Host "  [DETECTION] EasyAntiCheat (EAC) detected in game directory." -ForegroundColor Yellow
    $proxyWinhttpSize = 0
    if (Test-Path -LiteralPath $winhttpProxy) {
        $proxyWinhttpSize = (Get-Item -LiteralPath $winhttpProxy).Length
    }

    # Replace EAC launchers (start_protected_game.exe / EasyAntiCheat_EOS.exe) with ReFix's shim so the game launches directly
    $eacBypassExe = Join-Path $ProductBinDir "refix_eac_bypass.exe"
    if (-not (Test-Path -LiteralPath $eacBypassExe)) {
        $eacBypassExe = Join-Path $BinDir "refix_eac_bypass.exe"
    }
    $eacLaunchers = @(Get-ChildItem -LiteralPath $TargetDir -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -in @("start_protected_game.exe", "EasyAntiCheat_EOS.exe") })
    if ($eacLaunchers.Count -gt 0 -and (Test-Path -LiteralPath $eacBypassExe)) {
        foreach ($eacExe in $eacLaunchers) {
            $origBackup = "$($eacExe.FullName).refix_orig"
            $isAlreadyBypass = $false
            try {
                $bBytes = [System.IO.File]::ReadAllBytes($eacExe.FullName)
                $bText = [System.Text.Encoding]::ASCII.GetString($bBytes)
                if ($bText.Contains("REFIX_EAC_BYPASS")) { $isAlreadyBypass = $true }
            } catch {}
            if ((-not $isAlreadyBypass) -and (-not (Test-Path -LiteralPath $origBackup))) {
                Copy-Item -LiteralPath $eacExe.FullName -Destination $origBackup -Force
                Write-Host "  [OK] Backed up EAC launcher -> $($eacExe.Name).refix_orig" -ForegroundColor Green
            }
            Copy-Item -LiteralPath $eacBypassExe -Destination $eacExe.FullName -Force -ErrorAction Stop
            Write-Host "  [OK] Deployed ReFix EAC bypass shim to $($eacExe.FullName)" -ForegroundColor Green
        }
    }

    # Check if ReFix is already hooked through a native Steam or EOS SDK import
    $hasNativeHook = ($script:hasRealSteamDll -or $eosDirs.Count -gt 0)
    if ($hasNativeHook) {
        Write-Host "  [INFO] ReFix is already hooked via Steam / EOS SDK. winhttp.dll proxy is omitted to avoid EAC 0xc000007b conflict." -ForegroundColor Gray
        # Purge any previously deployed winhttp.dll proxy in ExeDir to prevent EAC from blocking it with 0xc000007b
        $targetWinhttp = Join-Path $ExeDir "winhttp.dll"
        $targetWinhttpOrig = Join-Path $ExeDir "winhttp_original.dll"
        if (Test-Path -LiteralPath $targetWinhttp) {
            $curWSize = (Get-Item -LiteralPath $targetWinhttp).Length
            if ($curWSize -eq $proxyWinhttpSize -or (Test-Path -LiteralPath $targetWinhttpOrig)) {
                Remove-Item -LiteralPath $targetWinhttp -Force -ErrorAction SilentlyContinue
                if (Test-Path -LiteralPath $targetWinhttpOrig) {
                    Rename-Item -LiteralPath $targetWinhttpOrig -NewName "winhttp.dll" -Force -ErrorAction SilentlyContinue
                    Write-Host "  [OK] Restored genuine winhttp.dll in $ExeDir" -ForegroundColor Green
                } else {
                    Write-Host "  [OK] Removed redundant winhttp.dll proxy from $ExeDir" -ForegroundColor Green
                }
            }
        }
    } elseif (Test-Path -LiteralPath $winhttpProxy) {
        # Directories needing winhttp.dll proxy when no Steam/EOS hook exists:
        $deployDirs = @($ExeDir)
        foreach ($pExe in $eacProtected) {
            if ($deployDirs -notcontains $pExe.DirectoryName) {
                $deployDirs += $pExe.DirectoryName
            }
        }

        foreach ($d in $deployDirs) {
            $targetWinhttp = Join-Path $d "winhttp.dll"
            $targetWinhttpOrig = Join-Path $d "winhttp_original.dll"

            if (Test-Path -LiteralPath $targetWinhttp) {
                $curWSize = (Get-Item -LiteralPath $targetWinhttp).Length
                if ($curWSize -ne $proxyWinhttpSize -and (-not (Test-Path -LiteralPath $targetWinhttpOrig))) {
                    Rename-Item -LiteralPath $targetWinhttp -NewName "winhttp_original.dll" -Force
                    Write-Host "  [OK] Preserved original winhttp.dll -> winhttp_original.dll in $d" -ForegroundColor Green
                }
            }

            Copy-Item -LiteralPath $winhttpProxy -Destination $targetWinhttp -Force -ErrorAction Stop
            Write-Host "  [OK] Deployed ReFix winhttp.dll Anti-Cheat bypass proxy to $d" -ForegroundColor Green
        }
    }
} elseif ((-not $script:hasRealSteamDll -or $script:storeType -in @("epic", "msstore")) -and (Test-Path -LiteralPath $winhttpProxy)) {
    # Pure Epic / MS Store / non-Steam games do not import steam_api64.dll natively;
    # deploy winhttp.dll so ReFix bootstraps steam_api64.dll, LanCore, SteamLink, and the overlay.
    $targetWinhttp = Join-Path $ExeDir "winhttp.dll"
    $targetWinhttpOrig = Join-Path $ExeDir "winhttp_original.dll"
    $proxyWinhttpSize = (Get-Item -LiteralPath $winhttpProxy).Length
    if (Test-Path -LiteralPath $targetWinhttp) {
        $curWSize = (Get-Item -LiteralPath $targetWinhttp).Length
        if ($curWSize -ne $proxyWinhttpSize -and (-not (Test-Path -LiteralPath $targetWinhttpOrig))) {
            Rename-Item -LiteralPath $targetWinhttp -NewName "winhttp_original.dll" -Force
            Write-Host "  [OK] Preserved original winhttp.dll -> winhttp_original.dll in $ExeDir" -ForegroundColor Green
        }
    }
    Copy-Item -LiteralPath $winhttpProxy -Destination $targetWinhttp -Force -ErrorAction Stop
    Write-Host "  [OK] Deployed ReFix winhttp.dll bootstrapper to $ExeDir (AutoLoadSteamApi=true)" -ForegroundColor Green
    if ($script:storeType -eq "msstore" -and $TargetDir -ne $ExeDir -and (Test-Path -LiteralPath (Join-Path $TargetDir "gamelaunchhelper.exe"))) {
        $rootWinhttp = Join-Path $TargetDir "winhttp.dll"
        Copy-Item -LiteralPath $winhttpProxy -Destination $rootWinhttp -Force -ErrorAction SilentlyContinue
        Write-Host "  [OK] Deployed ReFix winhttp.dll watchdog alongside gamelaunchhelper.exe in $TargetDir" -ForegroundColor Green
    }
} else {
    Write-Host "  [INFO] No EasyAntiCheat (EAC) detected. winhttp proxy not required." -ForegroundColor Gray
}

# ============================================================
# Step 6: Final Verification & Post-Deploy Validation (FASE 6)
# ============================================================
function Verify-ReFixDeployment {
    param(
        [string]$TargetDir,
        [string]$ExeDir,
        [string]$BinDir,
        [string]$OnlineMode,
        [string]$EngineType,
        [string]$GameName,
        [array]$PluginDirs,
        [array]$PluginDirs32,
        [bool]$IsX86
    )

    Write-Host "`n============================================================" -ForegroundColor Cyan
    Write-Host " [POST-DEPLOY VERIFICATION] Validating Deployment Integrity..." -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan

    $errors = @()

    # 1. Target Directory & Exe Directory
    if (-not (Test-Path -LiteralPath $TargetDir)) {
        $errors += "Target directory does not exist: $TargetDir"
    }
    if (-not (Test-Path -LiteralPath $ExeDir)) {
        $errors += "Executable directory does not exist: $ExeDir"
    }

    # 2. ReFix.ini check (Mandatory for all deployments)
    $iniPath = Join-Path $ExeDir "ReFix.ini"
    if (-not (Test-Path -LiteralPath $iniPath)) {
        $errors += "Mandatory ReFix.ini missing in $ExeDir"
    } else {
        $iniLen = (Get-Item -LiteralPath $iniPath).Length
        if ($iniLen -le 0) {
            $errors += "ReFix.ini in $ExeDir is empty (0 bytes)"
        } else {
            Write-Host "  [VERIFY OK] ReFix.ini verified in $ExeDir ($iniLen bytes)" -ForegroundColor Green
        }
    }

    # 3. steam_appid.txt check (Mandatory)
    $appIdPath = Join-Path $ExeDir "steam_appid.txt"
    if (-not (Test-Path -LiteralPath $appIdPath)) {
        $foundInPlugin = $false
        foreach ($p in $PluginDirs) {
            if (Test-Path -LiteralPath (Join-Path $p "steam_appid.txt")) { $foundInPlugin = $true; break }
        }
        if (-not $foundInPlugin) {
            $errors += "Mandatory steam_appid.txt missing in $ExeDir and plugin directories"
        }
    } else {
        $appIdContent = (Get-Content -LiteralPath $appIdPath -Raw -ErrorAction SilentlyContinue)
        if (-not $appIdContent -or $appIdContent.Trim() -eq "") {
            $errors += "steam_appid.txt in $ExeDir is empty"
        } else {
            Write-Host "  [VERIFY OK] steam_appid.txt verified ($($appIdContent.Trim()))" -ForegroundColor Green
        }
    }

    # 4. Steam API DLL and Backup verification
    if (-not $IsX86) {
        $proxyPath = Join-Path $ProductBinDir "steam_api64.dll"
        $expectedProxySize = if (Test-Path -LiteralPath $proxyPath) { (Get-Item -LiteralPath $proxyPath).Length } else { 0 }

        foreach ($pDir in $PluginDirs) {
            $steamDllPath = Join-Path $pDir "steam_api64.dll"
            if (-not (Test-Path -LiteralPath $steamDllPath)) {
                $errors += "steam_api64.dll missing in $pDir"
            } else {
                $dllSize = (Get-Item -LiteralPath $steamDllPath).Length
                if ($expectedProxySize -gt 0 -and $dllSize -ne $expectedProxySize) {
                    $errors += "steam_api64.dll size mismatch in $pDir (Expected $expectedProxySize, got $dllSize)"
                } else {
                    Write-Host "  [VERIFY OK] steam_api64.dll proxy verified in $pDir ($dllSize bytes)" -ForegroundColor Green
                }
            }

            # Check backup
            $valveBackup = Join-Path $pDir "steam_api64_valve.dll"
            $origBackup  = Join-Path $pDir "steam_api64_original.dll"
            if ((-not (Test-Path -LiteralPath $valveBackup)) -and (-not (Test-Path -LiteralPath $origBackup))) {
                if ($OnlineMode -eq "valve") {
                    $errors += "Mandatory original/backend DLL backup missing in $pDir (neither steam_api64_valve.dll nor steam_api64_original.dll exists)"
                } else {
                    # ReFix LAN runs without any backend DLL; the backup only matters for Uninstall.
                    Write-Host "  [VERIFY NOTICE] No original steam_api64.dll backup in $pDir (not needed by ReFix LAN)" -ForegroundColor Yellow
                }
            } else {
                $bkName = if (Test-Path -LiteralPath $valveBackup) { "steam_api64_valve.dll" } else { "steam_api64_original.dll" }
                Write-Host "  [VERIFY OK] Backup DLL $bkName verified in $pDir" -ForegroundColor Green
            }
        }
    } else {
        # x86 game verification
        $proxyPath32 = Join-Path $ProductBinDir "x86\steam_api.dll"
        $expectedProxy32Size = if (Test-Path -LiteralPath $proxyPath32) { (Get-Item -LiteralPath $proxyPath32).Length } else { 0 }

        foreach ($pDir32 in $PluginDirs32) {
            $steamDllPath32 = Join-Path $pDir32 "steam_api.dll"
            if (-not (Test-Path -LiteralPath $steamDllPath32)) {
                $errors += "x86 steam_api.dll missing in $pDir32"
            } else {
                $dllSize32 = (Get-Item -LiteralPath $steamDllPath32).Length
                Write-Host "  [VERIFY OK] x86 steam_api.dll proxy verified in $pDir32 ($dllSize32 bytes)" -ForegroundColor Green
            }

            $bk32b = Join-Path $pDir32 "steam_api_original.dll"
            $bk32c = Join-Path $pDir32 "steam_api_valve.dll"
            if ((-not (Test-Path -LiteralPath $bk32b)) -and (-not (Test-Path -LiteralPath $bk32c))) {
                $errors += "Mandatory x86 backup DLL missing in $pDir32"
            } else {
                Write-Host "  [VERIFY OK] x86 backup DLL verified in $pDir32" -ForegroundColor Green
            }
        }
    }

    # 5. Loader proxy verification (winmm.dll)
    # Required for Valve mode on 64-bit games
    $skipWinmmVerify = $false
    if ($env:REFIX_SKIP_WINMM -eq "1" -or $GameName -match "Phasmophobia" -or $TargetDir -match "Phasmophobia" -or $ExeDir -match "Phasmophobia") {
        $skipWinmmVerify = $true
    }
    if ($OnlineMode -eq "valve" -and (-not $IsX86) -and (-not $skipWinmmVerify)) {
        $winmmPath = Join-Path $ProductBinDir "winmm.dll"
        if (Test-Path -LiteralPath $winmmPath) {
            $destWinmm = Join-Path $ExeDir "winmm.dll"
            if (-not (Test-Path -LiteralPath $destWinmm)) {
                $errors += "Mandatory winmm.dll proxy missing in $ExeDir (required for Valve mode overlay injection)"
            } else {
                $wSize = (Get-Item -LiteralPath $destWinmm).Length
                $expectedWSize = (Get-Item -LiteralPath $winmmPath).Length
                if ($wSize -ne $expectedWSize) {
                    $errors += "winmm.dll in $ExeDir size mismatch (Expected $expectedWSize, got $wSize)"
                } else {
                    Write-Host "  [VERIFY OK] winmm.dll proxy verified in $ExeDir ($wSize bytes)" -ForegroundColor Green
                }
            }
        }
    }

    # 5b. Anti-Cheat winhttp.dll verification (only when no native Steam/EOS SDK hook exists)
    $hasNativeHook = ($script:hasRealSteamDll -or $eosDirs.Count -gt 0)
    $eacCheck = Get-ChildItem -LiteralPath $TargetDir -Filter "*EasyAntiCheat*" -Recurse -File -ErrorAction SilentlyContinue
    $eacExes = Get-ChildItem -LiteralPath $TargetDir -Filter "*start_protected_game*" -Recurse -File -ErrorAction SilentlyContinue
    if (($eacCheck.Count -gt 0 -or $eacExes.Count -gt 0) -and (-not $IsX86) -and (-not $hasNativeHook)) {
        $winhttpPath = Join-Path $ProductBinDir "winhttp.dll"
        if (-not (Test-Path -LiteralPath $winhttpPath)) { $winhttpPath = Join-Path $BinDir "lan\winhttp.dll" }
        if (Test-Path -LiteralPath $winhttpPath) {
            $destWinhttp = Join-Path $ExeDir "winhttp.dll"
            if (-not (Test-Path -LiteralPath $destWinhttp)) {
                $errors += "Anti-Cheat proxy winhttp.dll missing in $ExeDir (required for EAC bypass)"
            } else {
                $expectedWhSize = (Get-Item -LiteralPath $winhttpPath).Length
                $whSize = (Get-Item -LiteralPath $destWinhttp).Length
                if ($whSize -ne $expectedWhSize) {
                    $errors += "winhttp.dll in $ExeDir size mismatch (Expected $expectedWhSize, got $whSize)"
                } else {
                    Write-Host "  [VERIFY OK] winhttp.dll Anti-Cheat bypass proxy verified in $ExeDir ($whSize bytes)" -ForegroundColor Green
                }
            }
        }
    }

    # 6. Goldberg mode specific verification
    if ($OnlineMode -in @("goldberg", "offline", "lan", "mixed")) {
        $settingsDir = Join-Path $ExeDir "steam_settings"
        if (-not (Test-Path -LiteralPath $settingsDir)) {
            $errors += "steam_settings directory missing in $ExeDir"
        } else {
            $cfgApp = Join-Path $settingsDir "configs.app.ini"
            $txtAppId = Join-Path $settingsDir "steam_appid.txt"
            if ((-not (Test-Path -LiteralPath $cfgApp)) -and (-not (Test-Path -LiteralPath $txtAppId))) {
                $errors += "steam_settings configuration files missing in $settingsDir"
            } else {
                Write-Host "  [VERIFY OK] steam_settings configuration verified in $settingsDir" -ForegroundColor Green
            }
        }
    }

    # 7. Final verdict
    if ($errors.Count -gt 0) {
        Write-Host "`n[FATAL VERIFICATION FAILURE] Deployment failed validation checks:" -ForegroundColor Red
        foreach ($err in $errors) {
            Write-Host "  [-] $err" -ForegroundColor Red
        }
        Write-Host "============================================================" -ForegroundColor Red
        return $false
    } else {
        Write-Host "`n  [SUCCESS] All mandatory binaries, backups, configurations, and proxies verified successfully!" -ForegroundColor Green
        Write-Host "============================================================" -ForegroundColor Cyan
        return $true
    }
}

# ============================================================
# Game mods: refix_mods\catalog.tsv lists mods made for one game; the first row that matches is installed
# into <exe folder>\refix_mods, where ReFix loads it. The package comes from the release folder or is
# downloaded from the repository, and must match the catalog's SHA-256.
# ============================================================
function Install-GameMods {
    # REFIX_GAME_MODS (set by BlueStar's install presets): unset = the first catalog row that matches the game,
    # "none" = no mods, otherwise a comma-separated list of mod ids; each listed mod is installed if it matches.
    $only = $null
    if ($env:REFIX_GAME_MODS) {
        if ($env:REFIX_GAME_MODS.Trim() -ieq "none") { Write-Host "  [*] Game mods disabled (REFIX_GAME_MODS=none)" -ForegroundColor DarkGray; return }
        $only = @($env:REFIX_GAME_MODS -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    }
    $modsUrl = if ($env:REFIX_MODS_URL) { $env:REFIX_MODS_URL } else { "https://raw.githubusercontent.com/Coronitaa/ReFix/main/refix_mods" }
    $repoRoot = if (Test-Path $BinDir) { (Resolve-Path (Join-Path $BinDir "..")).Path } else { $PSScriptRoot }
    $localMods = Join-Path $repoRoot "refix_mods"
    $catalogPath = Join-Path $localMods "catalog.tsv"
    try {
        $lines = if (Test-Path -LiteralPath $catalogPath) { Get-Content -LiteralPath $catalogPath }
                 else { (Invoke-WebRequest -UseBasicParsing -TimeoutSec 30 -Uri "$modsUrl/catalog.tsv").Content -split "`n" }
    } catch {
        Write-Host "  [*] Mod catalog not reachable; no game mods installed" -ForegroundColor DarkGray
        return
    }
    foreach ($line in $lines) {
        $line = $line.TrimEnd("`r")
        if ($line -eq "" -or $line.StartsWith("#")) { continue }
        $c = $line -split "`t"
        if ($c.Count -lt 7) { continue }
        $id, $product, $exe, $matchFile, $matchText, $file, $sum = $c[0..6]
        if ($only -and $only -notcontains $id) { continue }
        if ($product -ne "any" -and $product -ne $productName) { continue }
        $exeItem = Get-ChildItem -LiteralPath $TargetDir -Filter $exe -Recurse -Depth 2 -File -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $exeItem) { continue }
        if ($matchFile) {
            $mf = Join-Path $exeItem.DirectoryName $matchFile
            if (-not (Test-Path -LiteralPath $mf) -or -not (Select-String -LiteralPath $mf -SimpleMatch -Pattern $matchText -Quiet)) { continue }
        }
        $dest = Join-Path $exeItem.DirectoryName "refix_mods"
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        $part = Join-Path $dest "$file.part"
        try {
            $src = Join-Path $localMods $file
            if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $part -Force }
            else { Invoke-WebRequest -UseBasicParsing -TimeoutSec 120 -Uri "$modsUrl/$file" -OutFile $part }
        } catch {
            Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue
            Write-Host "  [WARN] Could not download the $id mod: $_" -ForegroundColor Yellow
            continue
        }
        if ((Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash -ne $sum.ToUpperInvariant()) {
            Remove-Item -LiteralPath $part -Force
            Write-Host "  [WARN] The $id package does not match the catalog; not installed" -ForegroundColor Yellow
            continue
        }
        Move-Item -LiteralPath $part -Destination (Join-Path $dest $file) -Force
        $marker = Join-Path $dest ".refix_installed"
        if (-not ((Test-Path -LiteralPath $marker) -and (Get-Content -LiteralPath $marker) -contains $file)) { Add-Content -LiteralPath $marker -Value $file }
        Write-Host "  [OK] Installed the $id mod in $dest" -ForegroundColor Green
        if (-not $only) { return }
    }
}

# ============================================================
# Portable DirectX runtime: a game copied to a clean PC (no Steam, no DirectX June 2010 runtime) fails silently when its
# binaries import d3dx9_43.dll & co. Steam would run the game's directx_installer on first launch; instead extract just
# the referenced legacy DLLs from the redistributable cabs the game itself ships, next to the exe (the application
# folder is always searched first). Nothing is downloaded or installed system-wide. Only files that were absent are
# extracted, and they are listed in <exe folder>\.refix_installed so Uninstall_ReFix.bat removes exactly those.
# ============================================================
function Install-BundledDirectXRuntime {
    param([string]$GameDir, [string]$ExeFolder, [bool]$IsX86)
    $arch = if ($IsX86) { "x86" } else { "x64" }
    $cabs = @(Get-ChildItem -LiteralPath $GameDir -Filter "*.cab" -Recurse -Depth 4 -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like "*_$arch.cab" })
    if ($cabs.Count -eq 0) { return }
    # Cheap case-insensitive scan: import and delay-import tables hold the DLL name as plain ASCII, so a regex over the
    # file finds them (it also catches LoadLibrary("d3dx9_43.dll") strings, which need the same DLL).
    $rx = [regex]'(?i)\b(d3dx9_\d\d|d3dx10_\d\d|d3dx11_\d\d|d3dcompiler_(?:3\d|4[0-6])|xinput1_[1-3]|xaudio2_[0-7]|x3daudio1_[0-7]|xapofx1_[0-5])\.dll'
    # dll -> folders of the binaries that reference it. Engines often load their DLLs with an altered search path
    # (e.g. Source loads bin\shaderapidx9.dll so only bin\ and System32 are searched), so the runtime DLL must sit next
    # to each referencing binary; next to the exe alone is not enough.
    $needed = @{}
    $cabDirs = @($cabs | ForEach-Object { $_.DirectoryName } | Sort-Object -Unique)  # the redist installer itself is not the game
    $bins = Get-ChildItem -LiteralPath $ExeFolder -Recurse -Depth 3 -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -in '.exe', '.dll' -and $_.Length -lt 100MB -and $cabDirs -notcontains $_.DirectoryName -and
                       $_.Name -notmatch '^(d3dx|d3dcompiler_|xinput1_|xaudio2_|x3daudio1_|xapofx1_)' }
    foreach ($b in $bins) {
        try { $text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($b.FullName)) } catch { continue }
        foreach ($m in $rx.Matches($text)) {
            $dll = $m.Groups[1].Value.ToLowerInvariant() + ".dll"
            if (-not $needed.ContainsKey($dll)) { $needed[$dll] = @{} }
            $needed[$dll][$b.DirectoryName] = $true
        }
    }
    foreach ($dll in ($needed.Keys | Sort-Object)) {
        $base = $dll.Substring(0, $dll.Length - 4)
        # d3dx*/d3dcompiler cabs are named after the DLL; xinput/xaudio/x3daudio cabs hold several versions, so try each.
        $family = $base -replace '[\d_.]+$', ''
        $cands = @($cabs | Where-Object { $_.Name -like "*_${base}_$arch.cab" })
        if ($cands.Count -eq 0) { $cands = @($cabs | Where-Object { $_.Name -like "*_${family}_$arch.cab" }) }
        foreach ($dir in ($needed[$dll].Keys | Sort-Object)) {
            if (Test-Path -LiteralPath (Join-Path $dir $dll)) { continue }
            foreach ($cab in $cands) {
                & "$env:windir\System32\expand.exe" $cab.FullName "-F:$dll" $dir 2>&1 | Out-Null
                if (Test-Path -LiteralPath (Join-Path $dir $dll)) {
                    $marker = Join-Path $dir ".refix_installed"
                    if (-not ((Test-Path -LiteralPath $marker) -and (Get-Content -LiteralPath $marker) -contains $dll)) { Add-Content -LiteralPath $marker -Value $dll }
                    Write-Host "  [OK] Extracted $dll ($arch) from $($cab.Name) into $dir (portable DirectX runtime)" -ForegroundColor Green
                    break
                }
            }
            if (-not (Test-Path -LiteralPath (Join-Path $dir $dll))) {
                Write-Host "  [NOTICE] $dll is referenced in $dir but no bundled $arch cab provides it" -ForegroundColor DarkGray
            }
        }
    }
}

# Opt-out only: AutoDeploy asks (default yes); BlueStar passes the choice through REFIX_PORTABLE_RUNTIME.
if ("$PortableRuntime".Trim() -match '^(?i:n|no|false|0|off)$') {
    Write-Host "  [INFO] Portable runtime libraries skipped (PortableRuntime=$PortableRuntime)" -ForegroundColor DarkGray
} else {
    try { Install-BundledDirectXRuntime -GameDir $TargetDir -ExeFolder $ExeDir -IsX86 ([bool]$isX86Game) }
    catch { Write-Host "  [WARN] Could not extract the bundled DirectX runtime: $_" -ForegroundColor Yellow }
}

Install-GameMods

# Keep SmokeAPI / ScreamAPI updated from GitHub, or deploy XStoreUnlocker for Microsoft Store / XGameRuntime games.
try {
    $isXGame = ($script:storeType -eq "msstore") -or ((Get-Command Test-UsesXGameRuntime -ErrorAction SilentlyContinue) -and (Test-UsesXGameRuntime -TargetDir $TargetDir))
    $isEpic = ($script:storeType -eq "epic") -or ((Get-Command Test-UsesEOS -ErrorAction SilentlyContinue) -and (Test-UsesEOS -TargetDir $TargetDir))
    if ($isXGame -and (Get-Command Install-XStoreUnlocker -ErrorAction SilentlyContinue)) {
        if ("$DLCMode".ToLower() -ne "none") {
            $xDirs = @($ExeDir)
            if ($TargetDir -and $TargetDir -ne $ExeDir -and (Test-Path -LiteralPath (Join-Path $TargetDir "XGameRuntime.dll"))) {
                $xDirs += $TargetDir
            }
            Install-XStoreUnlocker -TargetDirs $xDirs -BinDir $BinDir -DLCMode $DLCMode | Out-Null
        }
    } elseif ($isEpic -and (Get-Command Ensure-DlcTool -ErrorAction SilentlyContinue)) {
        Ensure-DlcTool -Tool "scream" -BinDir $BinDir | Out-Null
    } elseif (Get-Command Ensure-DlcTool -ErrorAction SilentlyContinue) {
        Ensure-DlcTool -Tool "smoke" -BinDir $BinDir | Out-Null
    }
} catch {
    Write-Host "  [NOTICE] DLC runtime update skipped: $_" -ForegroundColor Yellow
}

$verifySuccess = Verify-ReFixDeployment `
    -TargetDir $TargetDir `
    -ExeDir $ExeDir `
    -BinDir $BinDir `
    -OnlineMode $OnlineMode `
    -EngineType $EngineType `
    -GameName $GameName `
    -PluginDirs $pluginDirs `
    -PluginDirs32 $pluginDirs32 `
    -IsX86 ([bool]$isX86Game)

if (-not $verifySuccess) {
    Write-Host "[FATAL ERROR] Post-deploy verification failed! Mandatory files are missing or corrupted." -ForegroundColor Red
    exit 1
}

Write-Host "  [SUCCESS] ReFix deployment verified successfully for $GameName!" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Cyan
exit 0

