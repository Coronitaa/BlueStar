# Empaqueta BlueStar (Blood) portable para Windows: .zip.
#
# Layout de referencia: build-release.ps1 (.NET) generaba
# BlueStar-v<ver>-Portable-win-<arch>.zip con el publish self-contained y el
# marcador .portable, más instalador Inno (installer.iss) y MSIX. Acá se
# produce solo el portable Blood: bluestar.exe + motor Rust sidecar
# (DepotDownloaderMod.exe), su DLL FFI, WebView2Loader.dll junto al exe,
# licencias (GPL-3, wgpu-native, WebView2Loader), README y checksums.
# Con -BuildSetup además compila el instalador Inno
# (packaging/blood/installer-blood.iss, mismo AppId que el .NET) desde
# un stage setup persistente sin .portable; MSIX/firma siguen brecha
# documentada (docs/PACKAGING_WINDOWS.md).
# wgpu_native.dll NO se empaqueta todavía: falta verificar con dumpbin
# real qué importa bluestar.exe en Windows (ver docs/PACKAGING.md).
#
# Orden de build (importa): el binario Blood linkea la staticlib del motor
# (`depotdownloader_mod`, ver blood/package.blood), así que el motor se
# compila/deposita ANTES que `blood build`:
#   1. cargo build del motor (si -EngineSrc) o artefactos ya compilados.
#   2. Depósito de la staticlib en blood\native\windows-<arch>\ y, como
#      fallback honesto, copia plana en blood\native\ (hoy package.blood
#      declara lib_dirs: ["native"] sin subdir por target; el marcador
#      blood\native\.depotdownloader_mod.target dice qué target es la
#      copia plana). Sin staticlib y sin -BloodBin, el script falla
#      temprano: un árbol limpio no linkea sin el motor.
#   3. blood build.
#   4. Stage del portable: sidecar, FFI DLL, loader, licencias, checksums.
#
# Pensado para correr en Windows (CI windows-latest o máquina de Valen);
# no se finge un build Windows desde Linux.
#
# Uso:
#   pwsh packaging/blood/package-windows.ps1 [-Arch x64] [-EngineSrc ..\DepotDownloaderMod\rust]
#   pwsh packaging/blood/package-windows.ps1 -BloodBin .\bluestar.exe -EngineBin .\DepotDownloaderMod.exe
#   pwsh packaging/blood/package-windows.ps1 -EngineSrc ..\DepotDownloaderMod\rust -DryRun
#
# Entorno: BLOOD, CARGO, SOURCE_DATE_EPOCH (reproducibilidad del zip;
# default 0, clamp al mínimo zip 1980-01-01).
param(
    [ValidateSet("x64", "arm64")] [string] $Arch = "x64",
    [string] $Version = "",
    [string] $Out = "",
    [string] $BloodBin = "",
    [string] $EngineBin = "",
    [string] $EngineSrc = "",
    [string] $EngineLib = "",
    [string] $EngineStaticLib = "",
    [string] $EngineLicense = "",
    [string] $CargoTarget = "",
    [string] $WebView2Loader = "",
    [string] $WebView2License = "",
    [string] $WgpuLicenseDir = $env:WGPU_LICENSE_DIR,
    [switch] $NoEngine,
    [switch] $RequireWebView2Loader,
    [switch] $StrictLicenses,
    [switch] $BuildSetup,
    [string] $InnoCompiler = $env:INNO_COMPILER,
    [string] $WebView2Bootstrapper = "",
    [switch] $DryRun
)
$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = (Resolve-Path (Join-Path $scriptDir "..\..")).Path
if (-not $Out) { $Out = Join-Path $repo "dist\blood" }
$target = "windows-$Arch"
$nativeDir = Join-Path $repo "blood\native"
$nativeTargetDir = Join-Path $nativeDir $target
$licensesDir = Join-Path $repo "blood\tools\licenses"

$epoch = 0L
if ($env:SOURCE_DATE_EPOCH) {
    if (-not [long]::TryParse($env:SOURCE_DATE_EPOCH, [ref]$epoch)) {
        throw "SOURCE_DATE_EPOCH no numérico: $($env:SOURCE_DATE_EPOCH)"
    }
}

$packageBlood = Get-Content (Join-Path $repo "blood\package.blood") -Raw
if (-not $Version) {
    if ($packageBlood -match 'version:\s*"([^"]+)"') { $Version = $Matches[1] }
    else { throw "no pude leer version de blood/package.blood" }
}
$bloodVersion = if ($packageBlood -match 'toolchain:\s*"([^"]+)"') { $Matches[1] } else { "?" }

if ($Arch -eq "arm64") {
    Write-Warning "Windows arm64 es solo cross/ABI-check en Blood 0.x; el portable arm64 no es target de entrega (docs/BLOOD_MIGRATION.md)."
}

# Nombre público que el updater busca (sufijo -portable-win-<arch>.zip);
# el stem anterior -blood-win-<arch>-portable no matcheaba.
$stem = "BlueStar-v$Version-Portable-win-$Arch"
$setupStem = "BlueStar-v$Version-Setup-win-$Arch"
if (-not $WebView2Loader) {
    $WebView2Loader = Join-Path $nativeDir "webview\vendor\$Arch\WebView2Loader.dll"
}

if ($DryRun) {
    Write-Host "[dry-run] target=$target stem=$stem out=$Out SOURCE_DATE_EPOCH=$epoch"
    if ($EngineSrc) {
        $cargoArgs = "cargo build --release --locked"
        if ($CargoTarget) { $cargoArgs += " --target $CargoTarget" }
        Write-Host "[dry-run] 1. $cargoArgs en $EngineSrc"
    } elseif (-not $NoEngine) {
        Write-Host "[dry-run] 1. motor precompilado: $(if ($EngineBin) { $EngineBin } else { '<falta -EngineBin>' })"
    } else {
        Write-Host "[dry-run] 1. sin motor (-NoEngine)"
    }
    if ($BloodBin) {
        Write-Host "[dry-run] 2. blood precompilado: $BloodBin (sin requisito de staticlib)"
    } else {
        Write-Host "[dry-run] 2. depositar staticlib del motor en $nativeTargetDir (+ copia plana $nativeDir con marcador)"
        Write-Host "[dry-run] 3. blood build bluestar.main --release (después del motor)"
    }
    Write-Host "[dry-run] 4. stage: bluestar.exe, DepotDownloaderMod.exe, lib/ FFI, WebView2Loader.dll desde $WebView2Loader, LICENSE, LICENSE-DepotDownloaderMod (si hay motor), LICENSE-wgpu-native.md, LICENSE-WebView2Loader.md (+ textos en licenses/ si se encuentran), README, VERSION, SHA256SUMS, .portable"
    Write-Host "[dry-run] 5. $Out\$stem.zip reproducible (entradas ordenadas, mtime SOURCE_DATE_EPOCH) + .sha256 + SHA256SUMS de esta corrida"
    if ($BuildSetup) {
        Write-Host "[dry-run] 6. stage setup persistente $Out\stage-win-$Arch-setup (base sin .portable/README + prerequisites\MicrosoftEdgeWebview2Setup.exe si -WebView2Bootstrapper) y SHA256SUMS interno regenerado"
        Write-Host "[dry-run] 7. ISCC /DMyAppVersion=$Version /DAppArch=$Arch /DStageDir=<stage setup> packaging\blood\installer-blood.iss -> $Out\$setupStem.exe + .sha256; SHA256SUMS combinado zip+Setup"
    }
    Write-Host "[dry-run] nota: wgpu_native.dll no se empaqueta hasta verificar imports con dumpbin real."
    return
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) ("bluestar-pack-" + [guid]::NewGuid())
$stage = Join-Path $work $stem
New-Item -ItemType Directory -Force -Path $stage, $Out | Out-Null
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

try {
    # --- 1. Motor Rust primero (sidecar + FFI + staticlib) --------------------
    $engineLicenseFromSrc = ""; $engineHeader = ""
    if ($EngineSrc) {
        $cargo = if ($env:CARGO) { $env:CARGO } else { "cargo" }
        Write-Host "==> cargo build --release --locked ($EngineSrc) [antes que Blood]"
        Push-Location $EngineSrc
        try {
            if ($CargoTarget) { & $cargo build --release --locked --target $CargoTarget }
            else { & $cargo build --release --locked }
        } finally { Pop-Location }
        if ($LASTEXITCODE -ne 0) { throw "cargo build falló ($LASTEXITCODE)" }
        $releaseDir = if ($CargoTarget) {
            Join-Path $EngineSrc "target\$CargoTarget\release"
        } else {
            Join-Path $EngineSrc "target\release"
        }
        if (-not $EngineBin) { $EngineBin = Join-Path $releaseDir "DepotDownloaderMod.exe" }
        $dll = Join-Path $releaseDir "depotdownloader_mod.dll"
        if (-not $EngineLib -and (Test-Path $dll)) { $EngineLib = $dll }
        if (-not $EngineStaticLib) {
            # Cargo MSVC produce depotdownloader_mod.lib; GNU,
            # libdepotdownloader_mod.a. Se acepta el que exista.
            foreach ($name in @("depotdownloader_mod.lib", "libdepotdownloader_mod.a")) {
                $cand = Join-Path $releaseDir $name
                if (Test-Path $cand) { $EngineStaticLib = $cand; break }
            }
        }
        $engineLicenseFromSrc = Join-Path $EngineSrc "LICENSE"
        $engineHeader = Join-Path $EngineSrc "include\depotdownloader_mod.h"
    }

    # --- 2. Depósito de la staticlib por target (antes de blood build) -------
    # package.blood linkea `depotdownloader_mod` desde lib_dirs ["native"]
    # (plano). El layout canónico es blood\native\<target>\; la copia plana
    # es el fallback hasta que package.blood declare lib_dirs por target.
    # Se depositan ambos nombres (.lib y .a, mismos bytes): qué nombre y
    # formato espera el linker de Blood en Windows está sin verificar con
    # un link real (brecha en docs/PACKAGING.md).
    $staticSrc = ""; $staticOrigin = ""
    if ($EngineStaticLib -and (Test-Path $EngineStaticLib)) {
        $staticSrc = $EngineStaticLib; $staticOrigin = "-EngineStaticLib/EngineSrc"
    } else {
        foreach ($dir in @($nativeTargetDir, $nativeDir)) {
            foreach ($name in @("depotdownloader_mod.lib", "libdepotdownloader_mod.a")) {
                $cand = Join-Path $dir $name
                if (Test-Path $cand) { $staticSrc = $cand; break }
            }
            if ($staticSrc) {
                $staticOrigin = if ($dir -eq $nativeTargetDir) {
                    "ya depositada en native\$target"
                } else {
                    "copia plana preexistente en native\ (target no verificado)"
                }
                break
            }
        }
    }
    if (-not $BloodBin -and -not $staticSrc) {
        throw "falta la staticlib del motor (depotdownloader_mod.lib / libdepotdownloader_mod.a) para $target`: blood build no linkea en un árbol limpio sin el motor. Pasá -EngineSrc DIR (compila y deposita en blood\native\$target\), -EngineStaticLib PATH, o -BloodBin PATH precompilado."
    }
    if ($staticSrc) {
        New-Item -ItemType Directory -Force -Path $nativeTargetDir | Out-Null
        $marker = Join-Path $nativeDir ".depotdownloader_mod.target"
        if (Test-Path $marker) {
            $prev = (Get-Content $marker | Where-Object { $_ -like "target=*" } |
                Select-Object -First 1) -replace "^target=", ""
            if ($prev -and $prev -ne $target) {
                Write-Warning "la copia plana blood\native\ de la staticlib era de $prev; se reemplaza por $target (fallback plano de package.blood)."
            }
        }
        foreach ($name in @("depotdownloader_mod.lib", "libdepotdownloader_mod.a")) {
            Copy-Item -Force $staticSrc (Join-Path $nativeTargetDir $name)
            Copy-Item -Force $staticSrc (Join-Path $nativeDir $name)
        }
        $staticHash = (Get-FileHash $staticSrc -Algorithm SHA256).Hash.ToLower()
        [System.IO.File]::WriteAllText($marker,
            "target=$target`norigin=$staticOrigin`nsha256=$staticHash`n", $utf8NoBom)
        Write-Host "==> staticlib del motor depositada en blood\native\$target\ (+ copia plana con marcador; origen: $staticOrigin)"
    }

    # --- 3. Binario Blood ------------------------------------------------------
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

    # --- 4. Stage del motor + licencia GPL-3 siempre que haya motor -----------
    $engineNote = "sin motor (-NoEngine)"
    $engineLicenseSrc = "none"
    if (-not $NoEngine) {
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
        # La GPL-3 del motor viaja siempre que el motor se redistribuye,
        # también con -EngineBin precompilado (antes se omitía).
        if ($EngineLicense -and (Test-Path $EngineLicense)) {
            Copy-Item $EngineLicense (Join-Path $stage "LICENSE-DepotDownloaderMod")
            $engineLicenseSrc = "-EngineLicense"
        } elseif ($engineLicenseFromSrc -and (Test-Path $engineLicenseFromSrc)) {
            Copy-Item $engineLicenseFromSrc (Join-Path $stage "LICENSE-DepotDownloaderMod")
            $engineLicenseSrc = "engine-src"
        } else {
            Copy-Item (Join-Path $repo "LICENSE") (Join-Path $stage "LICENSE-DepotDownloaderMod")
            $engineLicenseSrc = "fallback-repo-license"
            Write-Warning "sin LICENSE del motor (-EngineSrc/-EngineLicense); se empaqueta el texto GPL-3 de este repo como LICENSE-DepotDownloaderMod (el motor es GPL-3.0-or-later). Verificá que coincida con la del binario."
        }
    }

    # --- WebView2Loader.dll junto al exe + su licencia -------------------------
    $loaderState = "missing"
    if (Test-Path $WebView2Loader) {
        Copy-Item $WebView2Loader (Join-Path $stage "WebView2Loader.dll")
        $loaderState = "packaged"
        Write-Host "==> WebView2Loader.dll empaquetado desde $WebView2Loader"
    } else {
        $msg = "WebView2Loader.dll no encontrado en $WebView2Loader; el portable queda sin loader (el puente WebView2 degrada a no disponible). Corré blood\tools\build-webview-native.ps1 o pasá -WebView2Loader."
        if ($RequireWebView2Loader) { throw $msg }
        Write-Warning $msg
    }
    Copy-Item (Join-Path $licensesDir "WebView2Loader-NOTICE.md") `
        (Join-Path $stage "LICENSE-WebView2Loader.md")
    $webviewLicenseState = "notice-only"
    $webviewLicenseCands = @(
        $WebView2License,
        (Join-Path $nativeDir "webview\vendor\LICENSE-WebView2Loader.txt"),
        (Join-Path $licensesDir "WebView2Loader\LICENSE.txt"),
        (Join-Path $licensesDir "WebView2Loader\LICENSE")
    )
    foreach ($cand in $webviewLicenseCands) {
        if ($cand -and (Test-Path $cand)) {
            New-Item -ItemType Directory -Force -Path (Join-Path $stage "licenses") | Out-Null
            Copy-Item $cand (Join-Path $stage "licenses\WebView2Loader-LICENSE.txt")
            $webviewLicenseState = "full-text"
            break
        }
    }
    if ($webviewLicenseState -eq "notice-only") {
        Write-Warning "WebView2Loader viaja solo con aviso de licencia (BSD-3-Clause), sin texto completo: brecha documentada en LICENSE-WebView2Loader.md."
        if ($StrictLicenses) { throw "-StrictLicenses y falta el texto completo BSD-3 de WebView2Loader." }
    }

    # --- Licencia wgpu-native siempre; la DLL no, hasta dumpbin real ----------
    Copy-Item (Join-Path $licensesDir "wgpu-native-NOTICE.md") `
        (Join-Path $stage "LICENSE-wgpu-native.md")
    $wgpuLicenseState = "notice-only"
    foreach ($candDir in @($WgpuLicenseDir, (Join-Path $licensesDir "wgpu-native"))) {
        if (-not $candDir -or -not (Test-Path $candDir)) { continue }
        foreach ($name in @("LICENSE-MIT", "LICENSE-APACHE", "LICENSE.txt", "LICENSE")) {
            $cand = Join-Path $candDir $name
            if (Test-Path $cand) {
                New-Item -ItemType Directory -Force -Path (Join-Path $stage "licenses") | Out-Null
                Copy-Item $cand (Join-Path $stage "licenses\wgpu-native-$name")
                $wgpuLicenseState = "full-text"
            }
        }
        if ($wgpuLicenseState -eq "full-text") { break }
    }
    if ($wgpuLicenseState -eq "notice-only") {
        Write-Warning "wgpu-native viaja solo con aviso de licencia (MIT OR Apache-2.0), sin textos completos: brecha documentada en LICENSE-wgpu-native.md."
        if ($StrictLicenses) { throw "-StrictLicenses y falta el texto completo de wgpu-native." }
    }
    Write-Warning "wgpu_native.dll no se empaqueta: falta verificar con dumpbin real qué importa bluestar.exe en Windows (docs/PACKAGING.md)."

    # Marcador portable, mismo convenio que el zip .NET de build-release.ps1.
    New-Item -ItemType File -Force -Path (Join-Path $stage ".portable") | Out-Null

    # --- Licencia, README, metadatos -------------------------------------------
    # Texto con LF y UTF-8 sin BOM para que el zip sea reproducible entre
    # Windows PowerShell 5.1 y pwsh 7 (Set-Content difiere entre ambos).
    Copy-Item (Join-Path $repo "LICENSE") (Join-Path $stage "LICENSE")
    $readme = Get-Content (Join-Path $scriptDir "portable-README.md") -Raw
    $readme = $readme.Replace("@VERSION@", $Version).
        Replace("@PLATFORM@", "win-$Arch").
        Replace("@BLOOD_VERSION@", $bloodVersion).
        Replace("@BIN@", "bluestar.exe").
        Replace("@ENGINE@", "DepotDownloaderMod.exe").
        Replace("`r`n", "`n")
    [System.IO.File]::WriteAllText((Join-Path $stage "README.md"), $readme, $utf8NoBom)
    $versionLines = @(
        "name=BlueStar"
        "version=$Version"
        "platform=win-$Arch"
        "target=$target"
        "blood_toolchain=$bloodVersion"
        "engine=$engineNote"
        "engine_license=$engineLicenseSrc"
        "webview2_loader=$loaderState"
        "webview2_license=$webviewLicenseState"
        "wgpu_dll=not-packaged-pending-dumpbin"
        "wgpu_license=$wgpuLicenseState"
        "source_date_epoch=$epoch"
    )
    [System.IO.File]::WriteAllText((Join-Path $stage "VERSION"),
        (($versionLines -join "`n") + "`n"), $utf8NoBom)

    # Checksums internos (rutas relativas con /, orden determinista).
    $sums = Get-ChildItem $stage -Recurse -File |
        Where-Object { $_.Name -ne "SHA256SUMS" } |
        Sort-Object { $_.FullName.Substring($stage.Length + 1).Replace("\", "/") } |
        ForEach-Object {
            $rel = $_.FullName.Substring($stage.Length + 1).Replace("\", "/")
            "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $rel"
        }
    [System.IO.File]::WriteAllText((Join-Path $stage "SHA256SUMS"),
        (($sums -join "`n") + "`n"), [System.Text.Encoding]::ASCII)

    # --- Zip portable reproducible ----------------------------------------------
    # Compress-Archive embebe mtimes reales y orden no garantizado; se
    # escribe a mano: entradas ordenadas por ruta, mtime = SOURCE_DATE_EPOCH
    # (clamp al mínimo del formato zip, 1980-01-01).
    $zip = Join-Path $Out "$stem.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    try { Add-Type -AssemblyName System.IO.Compression } catch { }
    try { Add-Type -AssemblyName System.IO.Compression.FileSystem } catch { }
    $zipTime = [System.DateTimeOffset]::FromUnixTimeSeconds($epoch)
    $zipMin = [System.DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [System.TimeSpan]::Zero)
    if ($zipTime -lt $zipMin) { $zipTime = $zipMin }
    $files = Get-ChildItem $stage -Recurse -File |
        Sort-Object { $_.FullName.Substring($stage.Length + 1).Replace("\", "/") }
    $zipStream = [System.IO.File]::Open($zip, [System.IO.FileMode]::CreateNew)
    try {
        $archive = [System.IO.Compression.ZipArchive]::new(
            $zipStream, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($file in $files) {
                $rel = $file.FullName.Substring($stage.Length + 1).Replace("\", "/")
                $entry = $archive.CreateEntry("$stem/$rel",
                    [System.IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = $zipTime
                $in = [System.IO.File]::OpenRead($file.FullName)
                try {
                    $outStream = $entry.Open()
                    try { $in.CopyTo($outStream) } finally { $outStream.Dispose() }
                } finally { $in.Dispose() }
            }
        } finally { $archive.Dispose() }
    } finally { $zipStream.Dispose() }
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
    [System.IO.File]::WriteAllText("$zip.sha256", "$hash  $stem.zip`n",
        [System.Text.Encoding]::ASCII)
    # SHA256SUMS combinado solo de los artefactos de esta corrida.
    [System.IO.File]::WriteAllText((Join-Path $Out "SHA256SUMS"),
        "$hash  $stem.zip`n", [System.Text.Encoding]::ASCII)
    Write-Host "==> $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 2)) MB)"
    Write-Host "    sha256 $hash"

    # --- Setup Inno opcional: stage compartido, variante setup ---------------
    # Misma base que el portable menos .portable/README (solo portable),
    # más prerequisites\ con el bootstrapper Evergreen si se pasó. El
    # stage setup queda persistente en $Out para inspección/ISCC manual.
    if ($BuildSetup) {
        $setupStage = Join-Path $Out "stage-win-$Arch-setup"
        if (Test-Path $setupStage) { Remove-Item $setupStage -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $setupStage | Out-Null
        Copy-Item (Join-Path $stage "*") $setupStage -Recurse -Force
        Remove-Item (Join-Path $setupStage ".portable") -Force -ErrorAction SilentlyContinue
        Remove-Item (Join-Path $setupStage "README.md") -Force -ErrorAction SilentlyContinue
        if ($WebView2Bootstrapper) {
            if (-not (Test-Path $WebView2Bootstrapper)) {
                throw "-WebView2Bootstrapper no existe: $WebView2Bootstrapper"
            }
            New-Item -ItemType Directory -Force -Path (Join-Path $setupStage "prerequisites") | Out-Null
            Copy-Item $WebView2Bootstrapper (Join-Path $setupStage "prerequisites\MicrosoftEdgeWebview2Setup.exe")
        } else {
            Write-Warning "sin -WebView2Bootstrapper: el Setup no embebe el bootstrapper Evergreen; la app ofrecerá WebView2 al primer uso."
        }
        # SHA256SUMS interno regenerado para la variante setup.
        $setupSums = Get-ChildItem $setupStage -Recurse -File |
            Where-Object { $_.Name -ne "SHA256SUMS" } |
            Sort-Object { $_.FullName.Substring($setupStage.Length + 1).Replace("\", "/") } |
            ForEach-Object {
                $rel = $_.FullName.Substring($setupStage.Length + 1).Replace("\", "/")
                "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $rel"
            }
        [System.IO.File]::WriteAllText((Join-Path $setupStage "SHA256SUMS"),
            (($setupSums -join "`n") + "`n"), [System.Text.Encoding]::ASCII)

        if (-not $InnoCompiler) {
            foreach ($cand in @(
                "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
                "$env:ProgramFiles\Inno Setup 6\ISCC.exe")) {
                if ($cand -and (Test-Path $cand)) { $InnoCompiler = $cand; break }
            }
        }
        if (-not $InnoCompiler -or -not (Test-Path $InnoCompiler)) {
            throw "-BuildSetup sin ISCC: pasá -InnoCompiler PATH o INNO_COMPILER (Inno Setup 6 pineado en docs/ci/package-blood.yml). Stage setup listo en $setupStage."
        }
        $iss = Join-Path $scriptDir "installer-blood.iss"
        Write-Host "==> ISCC $iss (stage $setupStage)"
        & $InnoCompiler "/DMyAppVersion=$Version" "/DAppArch=$Arch" "/DStageDir=$setupStage" "/O$Out" $iss
        if ($LASTEXITCODE -ne 0) { throw "ISCC falló ($LASTEXITCODE)" }
        $setupExe = Join-Path $Out "$setupStem.exe"
        if (-not (Test-Path $setupExe)) { throw "ISCC no produjo $setupExe" }
        $setupHash = (Get-FileHash $setupExe -Algorithm SHA256).Hash.ToLower()
        [System.IO.File]::WriteAllText("$setupExe.sha256", "$setupHash  $setupStem.exe`n",
            [System.Text.Encoding]::ASCII)
        # SHA256SUMS combinado de la corrida: zip + Setup.
        [System.IO.File]::WriteAllText((Join-Path $Out "SHA256SUMS"),
            "$hash  $stem.zip`n$setupHash  $setupStem.exe`n",
            [System.Text.Encoding]::ASCII)
        Write-Host "==> $setupExe ($([math]::Round((Get-Item $setupExe).Length / 1MB, 2)) MB)"
        Write-Host "    sha256 $setupHash"
    }
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
