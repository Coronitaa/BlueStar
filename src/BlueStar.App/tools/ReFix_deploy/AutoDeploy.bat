@echo off
chcp 65001 >nul
setlocal disabledelayedexpansion
title ReFix - Universal AutoDeploy Tool v2.7.0

set "SCRIPT_DIR=%~dp0"
if "%SCRIPT_DIR:~-1%"=="\" set "SCRIPT_DIR=%SCRIPT_DIR:~0,-1%"
set "BIN_DIR=%SCRIPT_DIR%\bin"

echo ====================================================================
echo                   ReFix Universal AutoDeploy Tool
echo ====================================================================
echo:

if not exist "%BIN_DIR%\online\steam_api64.dll" if not exist "%BIN_DIR%\lan\steam_api64.dll" if not exist "%BIN_DIR%\lan_offline\steam_api64.dll" if not exist "%BIN_DIR%\steam_api64.dll" (
    echo [ERROR] Required binaries not found in "%BIN_DIR%"!
    echo Please make sure 'bin\lan' ^(ReFix Mixed, LAN + Online^), 'bin\lan_offline' ^(ReFix Offline LAN^) and/or 'bin\online' ^(ReFix Online Legacy^) contain steam_api64.dll.
    goto ERROR_EXIT
)

if not "%~1"=="" (
    set "TARGET_DIR=%~1"
    goto GOT_TARGET_DIR
)

echo Select deployment target mode:
echo [1] Deploy to game in CURRENT folder (%SCRIPT_DIR%)
echo [2] Select game folder using File Explorer (GUI Picker)
echo [3] Enter game folder path manually
echo:
set "TARGET_CHOICE=2"
set /p "TARGET_CHOICE=Select option [1-3] (Default: 2): "
if "%TARGET_CHOICE%"=="" set "TARGET_CHOICE=2"

if "%TARGET_CHOICE%"=="1" (
    set "TARGET_DIR=%SCRIPT_DIR%"
    goto GOT_TARGET_DIR
)
if "%TARGET_CHOICE%"=="3" goto MANUAL_TARGET_INPUT

:: Option 2: GUI Picker
echo:
echo [INFO] Opening File Explorer folder selection dialog...
if exist "%BIN_DIR%\select_folder.ps1" (
    for /f "usebackq delims=" %%I in (`powershell -NoProfile -ExecutionPolicy Bypass -File "%BIN_DIR%\select_folder.ps1" ^<nul`) do (
        set "TARGET_DIR=%%I"
    )
)
goto GOT_TARGET_DIR

:MANUAL_TARGET_INPUT
echo:
set /p "TARGET_DIR=Enter target game directory path: "
goto GOT_TARGET_DIR

:GOT_TARGET_DIR
if "%TARGET_DIR%"=="" (
    echo:
    echo [NOTICE] No folder was selected or operation was cancelled by user.
    goto ERROR_EXIT
)

:: Strip trailing backslash, forward slash, spaces and quotes if present
set "TARGET_DIR=%TARGET_DIR:"=%"
:TRIM_TARGET_DIR
if "%TARGET_DIR:~-1%"==" " set "TARGET_DIR=%TARGET_DIR:~0,-1%" & goto TRIM_TARGET_DIR
if "%TARGET_DIR:~-1%"=="\" set "TARGET_DIR=%TARGET_DIR:~0,-1%" & goto TRIM_TARGET_DIR
if "%TARGET_DIR:~-1%"=="/" set "TARGET_DIR=%TARGET_DIR:~0,-1%" & goto TRIM_TARGET_DIR

if not exist "%TARGET_DIR%" (
    echo:
    echo [ERROR] Directory does not exist: "%TARGET_DIR%"
    goto ERROR_EXIT
)

echo:
echo ====================================================================
echo Analyzing Game Directory: "%TARGET_DIR%"
echo ====================================================================
echo:

:: Run smart game detector to find exact EXE_DIR, GAME_EXE_PATH, ENGINE_TYPE, GAME_NAME, and DETECTED_APPID
set "ENGINE_TYPE=Native"
set "STORE_TYPE=steam"
set "EXE_DIR=%TARGET_DIR%"
set "GAME_EXE_PATH="
set "DEFAULT_GAME_NAME="
set "DETECTED_APPID="
set "CANDIDATE_EXES="

set "REFIX_TARGET_DIR=%TARGET_DIR%"
set "REFIX_BIN_DIR=%BIN_DIR%"

if exist "%BIN_DIR%\detect_game.ps1" (
    for /f "usebackq tokens=1,* delims==" %%A in (`powershell -NoProfile -ExecutionPolicy Bypass -File "%BIN_DIR%\detect_game.ps1" -TargetDir "%TARGET_DIR%" ^<nul`) do (
        if /i "%%A"=="ENGINE_TYPE" set "ENGINE_TYPE=%%B"
        if /i "%%A"=="STORE_TYPE" set "STORE_TYPE=%%B"
        if /i "%%A"=="EXE_DIR" set "EXE_DIR=%%B"
        if /i "%%A"=="GAME_EXE_PATH" set "GAME_EXE_PATH=%%B"
        if /i "%%A"=="GAME_NAME" set "DEFAULT_GAME_NAME=%%B"
        if /i "%%A"=="DETECTED_APPID" set "DETECTED_APPID=%%B"
        if /i "%%A"=="HAS_EAC" set "HAS_EAC=%%B"
        if /i "%%A"=="CANDIDATE_EXES" set "CANDIDATE_EXES=%%B"
    )
)

if "%DEFAULT_GAME_NAME%"=="" (
    for %%I in ("%TARGET_DIR%") do set "DEFAULT_GAME_NAME=%%~nxI"
)

if "%DETECTED_APPID%"=="" if not "%DEFAULT_GAME_NAME%"=="" (
    set "REFIX_SEARCH_NAME=%DEFAULT_GAME_NAME%"
    for /f "usebackq delims=" %%A in (`powershell -NoProfile -Command "try { $q = [uri]::EscapeDataString($env:REFIX_SEARCH_NAME); $r = Invoke-RestMethod -TimeoutSec 4 -Uri ('https://store.steampowered.com/api/storesearch/?term=' + $q + '&l=english&cc=US'); if ($r.items -and $r.items.Count -gt 0) { $r.items[0].id } } catch {}" ^<nul`) do (
        if not "%%A"=="" set "DETECTED_APPID=%%A"
    )
    set "REFIX_SEARCH_NAME="
)

echo [DETECTION] Detected Store Platform: %STORE_TYPE%
echo [DETECTION] Detected Engine Type: %ENGINE_TYPE%
echo [DETECTION] Executable Location: "%EXE_DIR%"
if not "%GAME_EXE_PATH%"=="" echo [DETECTION] Game Executable: "%GAME_EXE_PATH%"
if not "%DETECTED_APPID%"=="" echo [DETECTION] Detected Steam AppID: %DETECTED_APPID%
if /i "%HAS_EAC%"=="True" echo [DETECTION] Detected Anti-Cheat: EasyAntiCheat (EAC)
echo:

:: Executable Location and Selection Prompt
echo Confirm or Change Executable Location:
echo [1] Use detected executable and location (Default)
echo [2] Select game executable using File Explorer (GUI Picker)
echo [3] Enter game executable path manually (.exe)
echo [4] Enter executable directory path manually (folder)
echo:
set "EXE_CHOICE=1"
if not "%REFIX_NON_INTERACTIVE%"=="1" set /p "EXE_CHOICE=Select option [1-4] (Default: 1): "
if "%EXE_CHOICE%"=="" set "EXE_CHOICE=1"

if "%EXE_CHOICE%"=="2" goto EXE_CHOICE_GUI
if "%EXE_CHOICE%"=="3" goto EXE_CHOICE_MANUAL_FILE
if "%EXE_CHOICE%"=="4" goto EXE_CHOICE_MANUAL_DIR
goto AFTER_EXE_CHOICE

:EXE_CHOICE_GUI
echo:
echo [INFO] Opening File Explorer to select executable...
set "REFIX_EXE_DIR=%EXE_DIR%"
if exist "%BIN_DIR%\select_exe.ps1" (
    set "USER_EXE="
    for /f "usebackq delims=" %%I in (`powershell -NoProfile -ExecutionPolicy Bypass -File "%BIN_DIR%\select_exe.ps1" -InitialDir "%EXE_DIR%" ^<nul`) do (
        set "USER_EXE=%%I"
    )
    if not "%USER_EXE%"=="" (
        set "GAME_EXE_PATH=%USER_EXE%"
        for %%F in ("%USER_EXE%") do set "EXE_DIR=%%~dpF"
        if "%EXE_DIR:~-1%"=="\" set "EXE_DIR=%EXE_DIR:~0,-1%"
        for %%F in ("%USER_EXE%") do set "DEFAULT_GAME_NAME=%%~nF"
    )
)
goto AFTER_EXE_CHOICE

:EXE_CHOICE_MANUAL_FILE
echo:
set /p "MANUAL_EXE_PATH=Enter full executable file path (.exe): "
if not "%MANUAL_EXE_PATH%"=="" (
    set "MANUAL_EXE_PATH=%MANUAL_EXE_PATH:"=%"
    set "GAME_EXE_PATH=%MANUAL_EXE_PATH%"
    for %%F in ("%MANUAL_EXE_PATH%") do set "EXE_DIR=%%~dpF"
    if "%EXE_DIR:~-1%"=="\" set "EXE_DIR=%EXE_DIR:~0,-1%"
    for %%F in ("%MANUAL_EXE_PATH%") do set "DEFAULT_GAME_NAME=%%~nF"
)
goto AFTER_EXE_CHOICE

:EXE_CHOICE_MANUAL_DIR
echo:
set /p "MANUAL_EXE_DIR=Enter executable directory path: "
if not "%MANUAL_EXE_DIR%"=="" (
    set "MANUAL_EXE_DIR=%MANUAL_EXE_DIR:"=%"
    set "EXE_DIR=%MANUAL_EXE_DIR%"
    if "%EXE_DIR:~-1%"=="\" set "EXE_DIR=%EXE_DIR:~0,-1%"
)
goto AFTER_EXE_CHOICE

:AFTER_EXE_CHOICE
echo:
set "USER_ENGINE_CHOICE="
if not "%REFIX_NON_INTERACTIVE%"=="1" set /p "USER_ENGINE_CHOICE=Confirm Engine [Unity/Godot/Unreal/Source/Mono/Native] (Default: %ENGINE_TYPE%): "
if not "%USER_ENGINE_CHOICE%"=="" set "ENGINE_TYPE=%USER_ENGINE_CHOICE%"

:: Read existing settings from ReFix.ini if it already exists in target
set "EXISTING_REAL_APPID=%DETECTED_APPID%"
set "EXISTING_USERNAME="
set "EXISTING_STEAMID="
set "EXISTING_LAN_PORT=47584"
if exist "%EXE_DIR%\ReFix.ini" (
    for /f "usebackq tokens=1,* delims== " %%A in ("%EXE_DIR%\ReFix.ini") do (
        if /i "%%A"=="RealAppId" (
            if not "%%B"=="" if not "%%B"=="0" if not "%%B"=="480" set "EXISTING_REAL_APPID=%%B"
        )
        if /i "%%A"=="Name" set "EXISTING_USERNAME=%%B"
        if /i "%%A"=="SteamId" set "EXISTING_STEAMID=%%B"
        if /i "%%A"=="ListenPort" set "EXISTING_LAN_PORT=%%B"
    )
)
if "%EXISTING_REAL_APPID%"=="" set "EXISTING_REAL_APPID=480"

set "GAME_NAME="
if not "%REFIX_NON_INTERACTIVE%"=="1" set /p "GAME_NAME=Enter Game Name (Default: %DEFAULT_GAME_NAME%): "
if "%GAME_NAME%"=="" set "GAME_NAME=%DEFAULT_GAME_NAME%"

echo:
echo ====================================================================
echo                  Select Connectivity Mode
echo ====================================================================
echo:
echo  [1] ReFix Mixed - LAN + Online  (recommended)
echo      - Plays on the local network: Steam does not need to be installed or running.
echo      - Optional: the Steam button in the ReFix overlay (Shift+Tab) adds your Steam friends
echo        to the same rooms over the Internet.
echo      - Automatic per-PC identity: copy the patched game to other PCs as-is.
echo      - Profile sync to Google Drive, OneDrive or a USB drive (overlay settings).
echo:
echo  [2] ReFix Offline LAN
echo      - The LAN version of the previous release: local network only, no Steam services.
echo:
echo  [3] ReFix Online Legacy via Steam
echo      - The Online version of the previous release: uses the Steam client and Spacewar (AppID 480).
echo      - Enables online multiplayer matchmaking via Steam servers.
echo:
set "ONLINE_MODE_CHOICE=1"
:: Unattended deploys pick the product with REFIX_DEPLOY_MODE=1 (Mixed: LAN + Online), 2 (Offline LAN) or 3 (Online Legacy)
if not "%REFIX_DEPLOY_MODE%"=="" set "ONLINE_MODE_CHOICE=%REFIX_DEPLOY_MODE%"
if not "%REFIX_NON_INTERACTIVE%"=="1" set /p "ONLINE_MODE_CHOICE=Select Option [1-3] (Default: 1): "
if "%ONLINE_MODE_CHOICE%"=="" set "ONLINE_MODE_CHOICE=1"

:: ONLINE_MODE_NAME drives the prompts ("goldberg" = a LAN product, "valve" = Online Legacy); HELPER_MODE tells
:: deploy_helper.ps1 which product folder to deploy (bin\lan, bin\lan_offline or bin\online).
set "ONLINE_MODE_NAME=goldberg"
set "HELPER_MODE=goldberg"
set "PRODUCT_LABEL=ReFix Mixed - LAN + Online"
if "%ONLINE_MODE_CHOICE%"=="2" (
    set "HELPER_MODE=lanoffline"
    set "PRODUCT_LABEL=ReFix Offline LAN"
)
if "%ONLINE_MODE_CHOICE%"=="3" (
    set "ONLINE_MODE_NAME=valve"
    set "HELPER_MODE=valve"
    set "PRODUCT_LABEL=ReFix Online Legacy via Steam"
)

set "OVERLAY_MODE=refix"
if "%ONLINE_MODE_NAME%"=="goldberg" goto GOLDBERG_PROMPTS

:VALVE_PROMPTS
echo:
echo [INFO] Selected Mode: ReFix Online Legacy via Steam
echo:
set "MASK_APPID=480"
set "REAL_APPID=%EXISTING_REAL_APPID%"
if "%REAL_APPID%"=="" set "REAL_APPID=480"
if not "%REFIX_NON_INTERACTIVE%"=="1" (
    if not "%EXISTING_REAL_APPID%"=="" if not "%EXISTING_REAL_APPID%"=="480" (
        set /p "REAL_APPID=Enter Real Steam AppID (Default: %EXISTING_REAL_APPID%): "
        if "%REAL_APPID%"=="" set "REAL_APPID=%EXISTING_REAL_APPID%"
    ) else (
        set /p "REAL_APPID=Enter Real Steam AppID: "
        if "%REAL_APPID%"=="" set "REAL_APPID=480"
    )
)

set "CUSTOM_USERNAME=%EXISTING_USERNAME%"
if "%CUSTOM_USERNAME%"=="" set "CUSTOM_USERNAME=%USERNAME%"
if not "%REFIX_NON_INTERACTIVE%"=="1" (
    set /p "CUSTOM_USERNAME=Enter Custom Username (Optional - Enter to use Steam name): "
    if "%CUSTOM_USERNAME%"=="" set "CUSTOM_USERNAME=%EXISTING_USERNAME%"
    if "%CUSTOM_USERNAME%"=="" set "CUSTOM_USERNAME=%USERNAME%"
)
set "LAN_PORT=47584"
set "CUSTOM_BROADCASTS="
goto AFTER_MODE_PROMPTS

:GOLDBERG_PROMPTS
echo:
echo [INFO] Selected Mode: %PRODUCT_LABEL%
echo:
set "CUSTOM_USERNAME=%EXISTING_USERNAME%"
if "%CUSTOM_USERNAME%"=="" set "CUSTOM_USERNAME=%USERNAME%"
if not "%REFIX_NON_INTERACTIVE%"=="1" (
    set /p "CUSTOM_USERNAME=Enter Player Username (Leave empty to auto-generate): "
    if "%CUSTOM_USERNAME%"=="" set "CUSTOM_USERNAME=%EXISTING_USERNAME%"
    if "%CUSTOM_USERNAME%"=="" set "CUSTOM_USERNAME=%USERNAME%"
)

set "REAL_APPID=%EXISTING_REAL_APPID%"
if "%REAL_APPID%"=="" set "REAL_APPID=480"
if not "%REFIX_NON_INTERACTIVE%"=="1" (
    if not "%EXISTING_REAL_APPID%"=="" if not "%EXISTING_REAL_APPID%"=="480" (
        set /p "REAL_APPID=Enter Real Steam AppID (Default: %EXISTING_REAL_APPID%): "
        if "%REAL_APPID%"=="" set "REAL_APPID=%EXISTING_REAL_APPID%"
    ) else (
        set /p "REAL_APPID=Enter Real Steam AppID: "
        if "%REAL_APPID%"=="" set "REAL_APPID=480"
    )
)
set "MASK_APPID=%REAL_APPID%"

set "LAN_PORT=%EXISTING_LAN_PORT%"
if not "%REFIX_NON_INTERACTIVE%"=="1" (
    set /p "LAN_PORT=Enter LAN Listen Port (Default: %EXISTING_LAN_PORT%): "
    if "%LAN_PORT%"=="" set "LAN_PORT=%EXISTING_LAN_PORT%"
)

set "CUSTOM_BROADCASTS="
if not "%REFIX_NON_INTERACTIVE%"=="1" (
    set /p "CUSTOM_BROADCASTS=Enter Custom Broadcast IPs [Comma-separated, Optional]: "
)

:: In-game overlay (ReFix LAN). Labels, not a parenthesized block: see the firewall prompt below.
echo:
echo ====================================================================
echo                  In-game Overlay
echo ====================================================================
echo:
echo  [1] ReFix overlay (Shift+Tab, or the Xbox / PS button of a controller)
echo      - Profiles, players on the LAN, invites and the game's web pages.
echo  [2] Steam overlay
echo      - Only shows up while the Steam client is running.
echo  [3] No overlay
echo:
set "OVERLAY_CHOICE=1"
:: Unattended deploys: REFIX_OVERLAY_MODE=1/2/3 or refix/steam/none
if not "%REFIX_OVERLAY_MODE%"=="" set "OVERLAY_CHOICE=%REFIX_OVERLAY_MODE%"
if not "%REFIX_NON_INTERACTIVE%"=="1" set /p "OVERLAY_CHOICE=Select Option [1-3] (Default: 1): "
set "OVERLAY_MODE=refix"
if "%OVERLAY_CHOICE%"=="2" set "OVERLAY_MODE=steam"
if /i "%OVERLAY_CHOICE%"=="steam" set "OVERLAY_MODE=steam"
if "%OVERLAY_CHOICE%"=="3" set "OVERLAY_MODE=none"
if /i "%OVERLAY_CHOICE%"=="none" set "OVERLAY_MODE=none"
goto AFTER_MODE_PROMPTS

:AFTER_MODE_PROMPTS
set "PHOTON_APPID="
set "PHOTON_REGION="
set "CUSTOM_PUBLIC_IP="
set "FIREWALL_AUTO_APPLY=false"

:: ====================================================================
:: DLC Selection Prompt (All, None, or Custom)
:: ====================================================================
echo:
echo ====================================================================
echo               Import DLCs Configuration
echo ====================================================================
echo:
echo  [NOTE] Only declare/import DLCs that you have legally purchased and own.
echo  [DISCLAIMER] This option only exists to declare legally owned DLCs for
echo  local/offline compatibility. Corøna's Studios does not endorse piracy or
echo  take responsibility for misuse or unauthorized DLC declarations; users
echo  are solely responsible for complying with applicable laws and platform terms.
echo:
echo  [1] Import ALL DLCs (Declare all DLCs)
echo  [2] Import NO DLCs (None)
echo  [3] Choose specific DLCs to import (Steam Store catalog or manual IDs)
echo:
set "DLC_CHOICE=1"
if not "%REFIX_NON_INTERACTIVE%"=="1" set /p "DLC_CHOICE=Select Option [1-3] (Default: 1): "
if "%DLC_CHOICE%"=="" set "DLC_CHOICE=1"

set "DLC_MODE=all"
set "DLCS=all"

if "%DLC_CHOICE%"=="2" (
    set "DLC_MODE=none"
    set "DLCS=none"
)
if "%DLC_CHOICE%"=="3" goto DLC_CUSTOM_SELECT
goto AFTER_DLC_SELECT

:DLC_CUSTOM_SELECT
set "DLC_MODE=custom"
set "TMP_DLC_OUT=%TEMP%\refix_dlc_sel_%RANDOM%.txt"
if exist "%BIN_DIR%\select_dlcs.ps1" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%BIN_DIR%\select_dlcs.ps1" -AppId "%REAL_APPID%" -GameName "%GAME_NAME%" -OutputFile "%TMP_DLC_OUT%"
    if exist "%TMP_DLC_OUT%" (
        set "DLC_MODE_SET="
        for /f "usebackq delims=" %%L in ("%TMP_DLC_OUT%") do (
            if not defined DLC_MODE_SET (
                set "DLC_MODE=%%L"
                set "DLC_MODE_SET=1"
            ) else (
                set "DLCS=%%L"
            )
        )
        set "DLC_MODE_SET="
        del "%TMP_DLC_OUT%" >nul 2>&1
    )
) else (
    set /p "DLCS=Enter DLC AppIDs [Comma-separated, e.g. 12345,67890]: "
)

:AFTER_DLC_SELECT
set "BYPASS_LICENSE=true"
if "%DLC_MODE%"=="none" set "BYPASS_LICENSE=false"

:: Windows Firewall rules for LAN. Labels instead of a parenthesized block: with delayed expansion
:: disabled, %FW_CHOICE% inside a block is expanded before set /p runs, so "N" was never honoured.
set "FIREWALL_AUTO_APPLY=false"
if not "%ONLINE_MODE_NAME%"=="goldberg" goto AFTER_FIREWALL_PROMPT
echo:
echo ====================================================================
echo             Windows Firewall Configuration for LAN
echo ====================================================================
echo:
echo  Do you want to automatically authorize the game and UDP port %LAN_PORT%
echo  in Windows Firewall to ensure LAN discovery?
echo:
set "FW_CHOICE=Y"
:: Unattended deploys never touch Windows Firewall unless REFIX_FIREWALL=Y is set explicitly
if "%REFIX_NON_INTERACTIVE%"=="1" set "FW_CHOICE=N"
if "%REFIX_NON_INTERACTIVE%"=="1" if /i "%REFIX_FIREWALL%"=="Y" set "FW_CHOICE=Y"
if not "%REFIX_NON_INTERACTIVE%"=="1" set /p "FW_CHOICE=Apply Firewall rules? [Y/N] (Default: Y): "
if /i not "%FW_CHOICE%"=="N" set "FIREWALL_AUTO_APPLY=true"
:AFTER_FIREWALL_PROMPT

:: Portable runtime libraries. Labels, not a parenthesized block (same reason as the firewall prompt).
echo:
echo ====================================================================
echo                  Portable Runtime Libraries
echo ====================================================================
echo:
echo  Copy the DirectX runtime DLLs the game needs (d3dx9, XAudio2, XInput...)
echo  from its own redist folder next to its binaries, so it runs on PCs
echo  without the DirectX June 2010 runtime. Nothing is installed system-wide.
echo:
set "PORTABLE_CHOICE=Y"
:: Unattended deploys: REFIX_PORTABLE_RUNTIME=Y/N (default Y)
if not "%REFIX_PORTABLE_RUNTIME%"=="" set "PORTABLE_CHOICE=%REFIX_PORTABLE_RUNTIME%"
if not "%REFIX_NON_INTERACTIVE%"=="1" set /p "PORTABLE_CHOICE=Include portable runtime libraries? [Y/N] (Default: Y): "
set "PORTABLE_RUNTIME=true"
if /i "%PORTABLE_CHOICE%"=="N" set "PORTABLE_RUNTIME=false"
if /i "%PORTABLE_CHOICE%"=="NO" set "PORTABLE_RUNTIME=false"

echo:
echo ====================================================================
echo Starting ReFix Deployment... (%PRODUCT_LABEL%)
echo ====================================================================

:: Set process environment variables for 100% path safety transport across CMD/PowerShell boundary
set "REFIX_TARGET_DIR=%TARGET_DIR%"
set "REFIX_BIN_DIR=%BIN_DIR%"
set "REFIX_EXE_DIR=%EXE_DIR%"
set "REFIX_ENGINE_TYPE=%ENGINE_TYPE%"
set "REFIX_ONLINE_MODE=%ONLINE_MODE_NAME%"
set "REFIX_GAME_NAME=%GAME_NAME%"
set "REFIX_USER_NAME=%CUSTOM_USERNAME%"
set "REFIX_REAL_APPID=%REAL_APPID%"
set "REFIX_MASK_APPID=%MASK_APPID%"
set "REFIX_LANGUAGE=english"
set "REFIX_DLCS=%DLCS%"
set "REFIX_DLC_MODE=%DLC_MODE%"
set "REFIX_LISTEN_PORT=%LAN_PORT%"
set "REFIX_CUSTOM_BROADCASTS=%CUSTOM_BROADCASTS%"
set "REFIX_PHOTON_APPID=%PHOTON_APPID%"
set "REFIX_PHOTON_REGION=%PHOTON_REGION%"

if not exist "%BIN_DIR%\deploy_helper.ps1" (
    echo [ERROR] Required script missing: "%BIN_DIR%\deploy_helper.ps1"
    goto ERROR_EXIT
)

echo [1/3] Running ReFix deployment and topology engine...
powershell -NoProfile -ExecutionPolicy Bypass -File "%BIN_DIR%\deploy_helper.ps1" -TargetDir "%TARGET_DIR%" -BinDir "%BIN_DIR%" -ExeDir "%EXE_DIR%" -EngineType "%ENGINE_TYPE%" -OnlineMode "%HELPER_MODE%" -GameName "%GAME_NAME%" -UserName "%CUSTOM_USERNAME%" -RealAppId "%REAL_APPID%" -MaskAppId "%MASK_APPID%" -Language "english" -DLCs "%DLCS%" -DLCMode "%DLC_MODE%" -ListenPort "%LAN_PORT%" -CustomBroadcasts "%CUSTOM_BROADCASTS%" -PhotonAppId "%PHOTON_APPID%" -PhotonRegion "%PHOTON_REGION%" -OverlayMode "%OVERLAY_MODE%" -PortableRuntime "%PORTABLE_RUNTIME%"
if errorlevel 1 (
    echo:
    echo [ERROR] Deployment engine reported failure! Aborting.
    goto ERROR_EXIT
)

:: BlueStar manages Steam shortcuts itself; ReFix shortcut scripts are not deployed into the game folder.
echo [2/3] Finalizing portable configuration...

:: Apply Windows Firewall Rules dynamically
if "%FIREWALL_AUTO_APPLY%"=="true" (
    echo:
    echo [3/3] Configuring Windows Firewall rules for game and LAN network...
    if exist "%BIN_DIR%\apply_firewall.ps1" (
        powershell -NoProfile -ExecutionPolicy Bypass -File "%BIN_DIR%\apply_firewall.ps1" -GameExe "%GAME_EXE_PATH%" -GameName "%GAME_NAME%" -LanPort "%LAN_PORT%" -Mode "%ONLINE_MODE_NAME%"
    )
) else (
    echo [3/3] Skipping Windows Firewall configuration...
)

:: ============================================================
:: Post-Deployment Sanity Verification (FASE 6)
:: ============================================================
echo:
echo [VERIFICATION] Verifying deployed files on disk...
if not exist "%EXE_DIR%" (
    echo [ERROR] Target executable directory does not exist: "%EXE_DIR%"
    goto ERROR_EXIT
)
if not exist "%EXE_DIR%\ReFix.ini" (
    echo [ERROR] Verification failed: Mandatory ReFix.ini missing in "%EXE_DIR%"
    goto ERROR_EXIT
)
if not exist "%EXE_DIR%\steam_appid.txt" (
    echo [ERROR] Verification failed: Mandatory steam_appid.txt missing in "%EXE_DIR%"
    goto ERROR_EXIT
)
if "%ONLINE_MODE_NAME%"=="valve" if not "%REFIX_SKIP_WINMM%"=="1" if /i not "%GAME_NAME%"=="Phasmophobia" (
    if not exist "%EXE_DIR%\winmm.dll" (
        if exist "%EXE_DIR%\steam_api64.dll" (
            echo [ERROR] Verification failed: Mandatory winmm.dll proxy missing in "%EXE_DIR%"
            goto ERROR_EXIT
        )
    )
)
echo [VERIFICATION OK] Critical deployment files verified in "%EXE_DIR%".

echo:
echo ====================================================================
echo  DEPLOY COMPLETE
echo  Game: "%GAME_NAME%"  ^|  Engine: %ENGINE_TYPE%
if "%ONLINE_MODE_NAME%"=="goldberg" goto SUMMARY_GOLDBERG

:SUMMARY_VALVE
echo  Mode: ReFix Online Legacy via Steam [Spacewar 480]
echo  Location: "%EXE_DIR%"
echo  AppID: MaskAppId=%MASK_APPID%  /  RealAppId=%REAL_APPID%
echo  DLCs: Mode=%DLC_MODE% [%DLCS%]
goto AFTER_SUMMARY

:SUMMARY_GOLDBERG
echo  Mode: %PRODUCT_LABEL% [no Steam client needed]
echo  Location: "%EXE_DIR%"
echo  AppID: RealAppId=%REAL_APPID%
echo  DLCs: Mode=%DLC_MODE% [%DLCS%]
echo  LAN Port: %LAN_PORT% [UDP Broadcast Discovery]
echo  Overlay: %OVERLAY_MODE% [ReFix.ini, section Overlay]
echo  Storage: Portable in saves\ [USB / Flash Drive Compatible]
echo  Firewall Helper: "%EXE_DIR%\Configure_LAN_Firewall.bat"
goto AFTER_SUMMARY

:AFTER_SUMMARY
echo ====================================================================
echo:

:: Offer one-click launch if game executable is found
if "%GAME_EXE_PATH%"=="" goto SKIP_LAUNCH_OFFER
if "%REFIX_NON_INTERACTIVE%"=="1" goto SKIP_LAUNCH_OFFER

echo  Executable ready: "%GAME_EXE_PATH%"
echo:
set "LAUNCH_NOW=Y"
set /p "LAUNCH_NOW=Launch game now? [Y/N] (Default: Y): "
if /i "%LAUNCH_NOW%"=="N" goto SKIP_LAUNCH_OFFER

echo:
echo [LAUNCH] Starting "%GAME_NAME%"...
start "" "%GAME_EXE_PATH%"
echo [OK] Game started.
goto SUCCESS_EXIT

:SKIP_LAUNCH_OFFER

:: Steam shortcut creation is handled by BlueStar, not by ReFix deploy scripts.

:SUCCESS_EXIT
echo:
echo Deployment completed successfully.
echo:
if "%REFIX_NON_INTERACTIVE%"=="" (
    echo Press any key to exit...
    pause >nul
)
exit /b 0

:ERROR_EXIT
echo:
echo [FATAL ERROR] The operation could not be completed. Check the messages above.
echo:
if "%REFIX_NON_INTERACTIVE%"=="" (
    echo Press any key to exit...
    pause >nul
)
exit /b 1
