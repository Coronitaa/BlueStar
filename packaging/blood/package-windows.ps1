# Empaqueta BlueStar (Blood) portable para Windows: .zip.
#
# Layout de referencia: build-release.ps1 (.NET) generaba
# BlueStar-v<ver>-Portable-win-<arch>.zip con el publish self-contained y el
# marcador .portable, más instalador Inno (installer.iss) y MSIX. Acá se
# produce solo el portable Blood: bluestar.exe + motor Rust sidecar
# (DepotDownloaderMod.exe) y su DLL FFI, licencia GPL-3, README y checksums.
# Inno/MSIX/firma quedan como brecha documentada (docs/PACKAGING.md).
#
# Pensado para correr en Windows (CI windows-latest o máquina de Valen);
# no se finge un build Windows desde Linux.
#
# Uso:
#   pwsh packaging/blood/package-windows.ps1 [-Arch x64] [-EngineSrc ..\DepotDownloaderMod\rust]
#   pwsh packaging/blood/package-windows.ps1 -BloodBin .\bluestar.exe -EngineBin .\DepotDownloaderMod.exe
param(
    [ValidateSet("x64", "arm64")] [string] $Arch = "x64",
    [string] $Version = "",
    [string] $Out = "",
    [string] $BloodBin = "",
    [string] $EngineBin = "",
    [string] $EngineSrc = "",
    [string] $EngineLib = "",
    [switch] $NoEngine
)
$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = (Resolve-Path (Join-Path $scriptDir "..\..")).Path
if (-not $Out) { $Out = Join-Path $repo "dist\blood" }

$packageBlood = Get-Content (Join-Path $repo "blood\package.blood") -Raw
if (-not $Version) {
    if ($packageBlood -match 'version:\s*"([^"]+)"') { $Version = $Matches[1] }
    else { throw "no pude leer version de blood/package.blood" }
}
$bloodVersion = if ($packageBlood -match 'toolchain:\s*"([^"]+)"') { $Matches[1] } else { "?" }

if ($Arch -eq "arm64") {
    Write-Warning "Windows arm64 es solo cross/ABI-check en Blood 0.x; el portable arm64 no es target de entrega (docs/BLOOD_MIGRATION.md)."
}

$stem = "BlueStar-v$Version-blood-win-$Arch-portable"
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("bluestar-pack-" + [guid]::NewGuid())
$stage = Join-Path $work $stem
New-Item -ItemType Directory -Force -Path $stage, $Out | Out-Null

try {
    # --- Binario Blood -------------------------------------------------------
    if ($BloodBin) {
        Copy-Item $BloodBin (Join-Path $stage "bluestar.exe")
    } else {
        $blood = if ($env:BLOOD) { $env:BLOOD } else { "blood" }
        Write-Host "==> blood build (bluestar.main, release)"
        Push-Location (Join-Path $repo "blood")
        try { & $blood build bluestar.main --release -o (Join-Path $stage "bluestar.exe") }
        finally { Pop-Location }
        if ($LASTEXITCODE -ne 0) { throw "blood build falló ($LASTEXITCODE)" }
    }

    # --- Motor Rust (sidecar + FFI) ------------------------------------------
    $engineNote = "sin motor (-NoEngine)"
    if (-not $NoEngine) {
        $engineLicense = ""; $engineHeader = ""
        if ($EngineSrc) {
            $cargo = if ($env:CARGO) { $env:CARGO } else { "cargo" }
            Write-Host "==> cargo build --release --locked ($EngineSrc)"
            Push-Location $EngineSrc
            try { & $cargo build --release --locked } finally { Pop-Location }
            if ($LASTEXITCODE -ne 0) { throw "cargo build falló ($LASTEXITCODE)" }
            if (-not $EngineBin) { $EngineBin = Join-Path $EngineSrc "target\release\DepotDownloaderMod.exe" }
            $dll = Join-Path $EngineSrc "target\release\depotdownloader_mod.dll"
            if (-not $EngineLib -and (Test-Path $dll)) { $EngineLib = $dll }
            $engineLicense = Join-Path $EngineSrc "LICENSE"
            $engineHeader = Join-Path $EngineSrc "include\depotdownloader_mod.h"
        }
        if (-not $EngineBin -or -not (Test-Path $EngineBin)) {
            throw "falta el motor: pasá -EngineBin, -EngineSrc o -NoEngine"
        }
        Copy-Item $EngineBin (Join-Path $stage "DepotDownloaderMod.exe")
        $engineNote = "sidecar DepotDownloaderMod.exe"
        if ($EngineLib -and (Test-Path $EngineLib)) {
            New-Item -ItemType Directory -Force -Path (Join-Path $stage "lib") | Out-Null
            Copy-Item $EngineLib (Join-Path $stage "lib\depotdownloader_mod.dll")
            $engineNote += " + lib/depotdownloader_mod.dll (FFI)"
            if ($engineHeader -and (Test-Path $engineHeader)) {
                New-Item -ItemType Directory -Force -Path (Join-Path $stage "include") | Out-Null
                Copy-Item $engineHeader (Join-Path $stage "include\depotdownloader_mod.h")
            }
        }
        if ($engineLicense -and (Test-Path $engineLicense)) {
            Copy-Item $engineLicense (Join-Path $stage "LICENSE-DepotDownloaderMod")
        }
    }

    # Marcador portable, mismo convenio que el zip .NET de build-release.ps1.
    New-Item -ItemType File -Force -Path (Join-Path $stage ".portable") | Out-Null

    # --- Licencia, README, metadatos -----------------------------------------
    Copy-Item (Join-Path $repo "LICENSE") (Join-Path $stage "LICENSE")
    $readme = Get-Content (Join-Path $scriptDir "portable-README.md") -Raw
    $readme = $readme.Replace("@VERSION@", $Version).
        Replace("@PLATFORM@", "win-$Arch").
        Replace("@BLOOD_VERSION@", $bloodVersion).
        Replace("@BIN@", "bluestar.exe").
        Replace("@ENGINE@", "DepotDownloaderMod.exe")
    Set-Content -Encoding utf8 (Join-Path $stage "README.md") $readme
    @(
        "name=BlueStar"
        "version=$Version"
        "platform=win-$Arch"
        "blood_toolchain=$bloodVersion"
        "engine=$engineNote"
    ) | Set-Content -Encoding utf8 (Join-Path $stage "VERSION")

    # Checksums internos (rutas relativas con /).
    $sums = Get-ChildItem $stage -Recurse -File |
        Where-Object { $_.Name -ne "SHA256SUMS" } |
        Sort-Object FullName |
        ForEach-Object {
            $rel = $_.FullName.Substring($stage.Length + 1).Replace("\", "/")
            "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $rel"
        }
    Set-Content -Encoding ascii (Join-Path $stage "SHA256SUMS") $sums

    # --- Zip portable ---------------------------------------------------------
    $zip = Join-Path $Out "$stem.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
    Set-Content -Encoding ascii "$zip.sha256" "$hash  $stem.zip"
    Write-Host "==> $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 2)) MB)"
    Write-Host "    sha256 $hash"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
