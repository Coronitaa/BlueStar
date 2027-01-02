# Empaquetado Windows (Blood): Inno primario, MSIX solo Store

Diseño de la vía T, implementado en la vía Y: existe
`packaging/blood/installer-blood.iss` (mismo AppId, stage compartido,
Evergreen, relaunch también en silencioso), `package-windows.ps1
-BuildSetup` lo compila desde el stage setup persistente y
`docs/ci/package-blood.yml` instala Inno Setup 6.7.3 pineado por
SHA-256 y hace smoke de instalación silenciosa. Nada está activado ni
publicado: la CI sigue en `docs/ci/` sin activar, el .iss no se compiló
todavía en Windows real y el .NET sigue intacto hasta el corte.

Complementa `docs/PACKAGING.md` (portable actual) y
`docs/WEBVIEW2_BRIDGE.md` (loader, ACL, licencia BSD).

## 1. Relevamiento: qué hay hoy

### 1.1 Inno .NET (`installer.iss` + `build-release.ps1`)

- Inno Setup 6, `AppId={{5E97D4B6-7E93-4B9C-A20D-D1F5B4E2B1A8}`,
  `PrivilegesRequired=lowest`, `DefaultDirName={autopf}\BlueStar`,
  idiomas en/es con diálogo, `WizardStyle=modern`, LZMA2 ultra64 sólido.
- Arquitectura por define: `/DAppArch=x64|arm64` →
  `ArchitecturesAllowed=x64compatible|arm64`; salida
  `dist\BlueStar-v<ver>-Setup-win-<arch>.exe`.
- `[Files]` copia **todo** `dist\publish\*` recursivo a `{app}` con
  `ignoreversion`: publish self-contained .NET + `settings.json` semilla +
  `bluestar.dat` + `prerequisites\` (VC++ x64/x86[/arm64] offline,
  `dxwebsetup.exe`, bootstrapper Evergreen
  `MicrosoftEdgeWebview2Setup.exe` ~2 MB).
- `[Code]` post-install: detecta VC++ 2015-2022 por registro
  (`Installed=1`, `Major>=14`, `Bld>=24215`) y WebView2 por `pv` de
  EdgeUpdate (HKLM WOW6432 / HKLM / HKCU, GUID
  `{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}`); instala lo que falta desde
  `{app}\prerequisites` (VC++ requerido solo si `IsAdminInstallMode`,
  WebView2 opcional: la app lo ofrece adentro). Código 3010 →
  `RebootRequiredFlag`. Después reescribe `language` en
  `{app}\settings.json` y en `%APPDATA%\BlueStar\settings.json`
  (creándolo desde la semilla si no existe) según idioma del asistente.
- `[Registry]` HKA: protocolos `nxm://`, `vortex://`,
  `nxm-protocol://` y `bluestar://` → `"{app}\BlueStar.exe" "%1"`,
  con `uninsdeletekey` en la clave raíz. El portable registra lo
  mismo en HKCU al abrir la GUI (vía AP, shim `bs_protocol_*`;
  opt-out `BLUESTAR_NO_PROTOCOL_REGISTRATION=1`), así mover el exe
  y reabrir repara los handlers.
- `[Icons]`: menú Inicio siempre, escritorio opcional (`desktopicon`,
  unchecked). `[Run]`: lanzar al terminar, `skipifsilent
  runasoriginaluser`.
- Firma: `build-release.ps1` firma exe/dll propios y el Setup con
  certificado **autofirmado** (`CN=BlueStar Devs`, fallback
  `CN=16138BAA-…`, creado si falta, 5 años) + timestamp DigiCert SHA-256.
  No es cadena confiable: SmartScreen avisa igual que sin firmar, solo
  da identidad estable y timestamp.

### 1.2 Por qué el Inno .NET no se reutiliza tal cual para Blood

1. **`[InstallDelete]` borraría el sidecar Rust.** La sección limpia
   restos ≤1.4.8: `tools\DepotDownloaderMod.*` y DLLs .NET
   (`QRCoder.dll`, `SteamKit2.dll`, …). En Blood el motor es
   `DepotDownloaderMod.exe` **junto al exe principal** (raíz de
   `{app}`, no `tools\`), pero cualquier limpieza heredada por patrón
   (`DepotDownloaderMod.*`) o una futura poda de `tools\` lo mataría en
   la actualización in-place. Regla para el script Blood: ningún
   `InstallDelete` por wildcard sobre nombres del stage nuevo; solo
   rutas .NET exactas y conocidas (§4.3).
2. **El publish no es el stage.** `[Files] dist\publish\*` arrastraría
   `bluestar.dat`, `settings.json` semilla y `prerequisites\` .NET sin
   criterio. Blood no tiene `bluestar.dat` (brecha en
   `docs/PACKAGING.md`) ni necesita VC++ x86/DirectX para sí mismo
   (§6.3): copiar el árbol .NET infla y confunde.
3. **Prerrequisitos distintos.** El chequeo VC++/WebView2 asume app
   .NET/WPF. Blood+Rust+shim C tienen otro conjunto de dependencias
   nativas, todavía **sin verificar con `dumpbin`** (§9): no se puede
   heredar la lista ni prometer que sobra.
4. **Nombre del exe.** El portable Blood hoy produce `bluestar.exe`
   (minúscula); el .NET, accesos, protocolos y detección de instalado
   (`unins000.exe` junto al exe, `updates.blood`) asumen `BlueStar.exe`.
   En Windows el filesystem es case-insensitive, pero el stage debe
   fijar un nombre canónico (§3.2).

### 1.3 MSIX .NET (`src/BlueStar.Package/`)

- `Package.appxmanifest`: Identity `CornasStudios.BlueStarLauncher`,
  Publisher `CN=16138BAA-C137-4D82-9EB1-FA186856FF82`, versión 4 partes,
  `ProcessorArchitecture=x64`, `Windows.FullTrustApplication`,
  `runFullTrust` + `internetClient`, protocolo `bluestar` (no `nxm`),
  MinVersion 10.0.19041.
- `build-msix.ps1 -Target Store`: `.msixupload` sin firmar vía
  MSBuild/DesktopBridge (WAPProj) para Partner Center; exige workload
  DesktopBridge, no se finge con MakeAppx.
- `-Target LocalTest`: MakeAppx + signtool con certificado autofirmado
  cuyo subject = Publisher del manifest, exporta `.cer` para confiar
  localmente. Excluye `prerequisites\`, `WebView2Runtime\` y
  `.portable` (si entrara, la app escribiría settings en
  `WindowsApps`). Esto es lo que `build-release.ps1` paso 7 genera hoy
  y sube como `BlueStar-v<ver>-win-<arch>.msix`.
- O sea: el `.msix` público actual **no es instalable sin confiar el
  `.cer` a mano** y no es el paquete de Store. Como canal de
  distribución fuera de Store no aporta nada sobre Inno y suma
  fricción (sideload, certificado, contenedor).

### 1.4 Portable Blood actual (`packaging/blood/package-windows.ps1`)

Zip `BlueStar-v<ver>-blood-win-<arch>-portable.zip` con stage temporal:
`bluestar.exe`, `DepotDownloaderMod.exe`, `lib\depotdownloader_mod.dll`
+ `include\depotdownloader_mod.h` (si la build del motor los produjo),
`.portable`, `LICENSE`, `LICENSE-DepotDownloaderMod`, `README.md`,
`VERSION`, `SHA256SUMS` interno + `.sha256` hermano. Sin WebView2
(loader ni Fixed), sin VC++ app-local, sin firma. El sidecar se
resuelve junto al exe si existe (integración R+S+T:
`depot_sidecar.resolve_engine_program`, con test; nunca contra el
cwd), y `BLUESTAR_DEPOT_ENGINE` lo pisa si está seteada, así que un
Setup que instale y lance sin esa variable encuentra el motor.
FFI opt-in (`BLUESTAR_DEPOT_FFI=1`, estático linkeado desde
`blood/native/`, gitignored) sigue siendo la alternativa.

### 1.5 Auto-update: el contrato de nombres ya existe

`blood/src/services/updates.blood` (espejo de
`GitHubUpdateService.cs`): instalado (`unins000.exe` presente) →
sufijo `-setup-win-<arch>.exe`; portable → `-portable-win-<arch>.zip`;
arm64 cae a x64, x64 nunca a arm64; comparación case-insensitive por
sufijo; el `digest` `sha256:<hex>` del asset de GitHub se usa para
verificar la descarga. Fixture real v1.9.1:
`BlueStar-v1.9.1-Setup-win-x64.exe`,
`BlueStar-v1.9.1-Portable-win-x64.zip`,
`BlueStar-v1.9.1-win-x64.msix` (el MSIX no lo elige el updater).

Consecuencia dura: **los nombres de asset Blood deben terminar en los
mismos sufijos** o el updater de instalaciones .NET existentes no ve
la release Blood. El portable Blood actual
(`-blood-win-x64-portable.zip`) **no matchea** `-portable-win-x64.zip`:
hoy es artefacto de migración, no canal de update. Al cortar, o se
renombra el asset, o se actualiza el selector en la misma release que
introduce el nombre nuevo (y las instalaciones viejas quedan sin verla:
peor). §7 fija nombres.

## 2. Decisión

| Canal | Rol | WebView2 | Firma |
|---|---|---|---|
| **Inno Setup (primario)** | Instalación normal fuera de Store; es lo que el auto-update ya sabe bajar y ejecutar | Evergreen: bootstrapper si falta | Confiable si hay certificado; si no, autofirmada estable + checksums (§5) |
| **Portable zip** | Sin instalación, sin privilegios, carpeta del usuario | Fixed Version bundleado en `WebView2Runtime\` + ACL AppContainer (§6.2) | Checksums; exe firmado igual que Setup si hay certificado |
| **MSIX** | **Solo si se publica en Microsoft Store** (§8). No se genera `.msix` sideload como asset público | Evergreen del sistema (Store no admite bootstrapper propio) | La pone Store al firmar el `.msixupload`; LocalTest solo para probar |

Un solo stage (§3) alimenta portable y Setup; MSIX, si aparece, consume
el mismo stage con exclusiones. Nada de tres árboles divergentes como
hoy (`dist\publish` + retoques por formato en `build-release.ps1`).

## 3. Stage compartido

### 3.1 Layout

`dist\blood\stage-win-<arch>\` (fuera de git), producido por un único
paso de staging; portable y Setup solo empaquetan desde ahí:

```
stage-win-x64\
  BlueStar.exe                  ; Blood, nombre canónico (§3.2)
  DepotDownloaderMod.exe        ; sidecar Rust, junto al exe (obligatorio)
  WebView2Loader.dll            ; loader oficial, junto al exe (§6.1)
  LICENSE                       ; GPL-3.0 BlueStar
  LICENSE-DepotDownloaderMod    ; GPL-3.0-or-later motor
  LICENSE-WebView2Loader        ; aviso BSD-3-Clause Microsoft (§6.1), texto vendorizado en blood/tools/licenses/WebView2Loader/ (vía V)
  VERSION                       ; versión, arch, toolchain Blood, motor, runtime WebView2
  SHA256SUMS                    ; de todo el stage (sin sí mismo)
  lib\depotdownloader_mod.dll   ; FFI dinámico SOLO si se decide distribuirlo (§3.3)
  include\depotdownloader_mod.h ; solo con la DLL FFI
  prerequisites\                ; SOLO variante Setup (§3.4)
    MicrosoftEdgeWebview2Setup.exe   ; bootstrapper Evergreen oficial firmado
    vc_redist.<arch>.exe             ; solo si dumpbin lo exige (§6.3)
  WebView2Runtime\              ; SOLO variante portable (§6.2)
    msedgewebview2.exe + resto del Fixed Version
  .portable                     ; SOLO variante portable
  README.md                     ; SOLO portable (uso/verificación)
```

Variantes = stage base + delta explícito, nunca borrados sobre la
marcha dentro del zip como hace hoy `build-release.ps1` (que quita el
bootstrapper del zip y le inyecta Fixed + CRT). El staging produce
`stage-…-setup\` y `stage-…-portable\` desde la misma base y genera
`SHA256SUMS` **después** del delta, para que el checksum interno
describa lo que realmente viaja.

### 3.2 Nombre canónico del exe

Diseño: `BlueStar.exe` en ambas variantes Windows. **Estado
actual: solo el instalador Inno renombra; el portable sigue
saliendo `bluestar.exe`** (decisión de corte pendiente, ver
`docs/CUTOVER_CHECKLIST.md` Fase 0). Motivos: protocolos
`nxm://`/`bluestar://`, accesos directos, `UninstallDisplayIcon`,
detección `unins000.exe` y paridad con la instalación .NET que se
actualiza in-place. Invocar `bluestar.exe` sigue funcionando
(case-insensitive). El staging renombra la salida de `blood build`
(`bluestar.exe`) al copiar; el portable deja de llevar minúscula y el
`README.md` del portable se actualiza en el mismo cambio.

### 3.3 Sidecar y FFI

- **Sidecar por defecto**: `DepotDownloaderMod.exe` en la raíz del
  stage, siempre (sin `-NoEngine` en builds de release). Blood ya
  resuelve el motor junto al exe cuando `BLUESTAR_DEPOT_ENGINE` no
  está seteada (integración R+S+T, con test; la env var sigue
  ganando), así que Setup/portable instalan un motor que la app
  encuentra sin configuración.
- **FFI**: el motor en proceso hoy es estático (`libdepotdownloader_mod`
  en `blood/native/`, opt-in `BLUESTAR_DEPOT_FFI=1`). La DLL dinámica
  `lib\depotdownloader_mod.dll` + header que el portable actual incluye
  «si la build la produjo» es superficie de SDK, no runtime: decisión
  propuesta **no distribuirla en Setup** y mantenerla en portable solo
  si Valen la quiere como SDK; si va, va firmada y en `SHA256SUMS`
  como todo. Nunca las dos cosas a medias según qué produjo cargo.
- Ningún `InstallDelete`/limpieza puede tocar `DepotDownloaderMod.exe`
  ni `lib\` (§4.3).

### 3.4 Qué no va en el stage

- `settings.json` semilla ni `bluestar.dat`: Blood lee
  `%APPDATA%\BlueStar\settings.json` (`blood/src/platform.blood`) y
  todavía no tiene secretos bundleados (brecha conocida). Si el corte
  necesita semilla de idioma, la genera el instalador (§4.4), no un
  archivo del stage que pise datos del usuario en cada update.
- `.portable` en Setup/MSIX jamás: en .NET ese marcador cambia la ruta
  de settings a la carpeta de la app; en `{autopf}` o `WindowsApps`
  eso es no escribible o se pierde al desinstalar. Verificar que Blood
  respete la misma semántica antes del corte (§9).
- `wgpu_native.dll`: **no se incluye hasta tener `dumpbin /dependents`
  real** del `BlueStar.exe` Windows (§9). En Linux el binario linkea
  `libwgpu_native.so` dinámico (dep `ui`); en Windows puede ser
  estático, dinámico o delay-load: adivinarlo mete una DLL equivocada
  o de otra versión. Si dumpbin muestra dependencia, se bundlea junto
  al exe desde la misma build de wgpu-native que linkeó, con su
  licencia, y entra en `SHA256SUMS`.
- PDBs, objetos, `vendor\` del SDK WebView2 (header es solo build;
  nunca commitear `WebView2.h`/`WebView2Loader.dll` al repo).

## 4. Inno Setup (implementado en vía Y, sin activar ni compilar en Windows real)

Script nuevo propuesto: `packaging/blood/installer-blood.iss`,
compilado por el paso de packaging con defines
`/DMyAppVersion=<x.y.z> /DAppArch=x64 /DStageDir=dist\blood\stage-win-x64-setup`.
No reemplaza `installer.iss` hasta el corte; conviven.

### 4.1 Esqueleto

```iss
; BlueStar (Blood) - instalador primario. ESQUELETO DE DISENO (via T):
; no compilar/publicar hasta verificar la lista de docs/PACKAGING_WINDOWS.md §9.
#ifndef MyAppVersion
  #error Pasar /DMyAppVersion=x.y.z
#endif
#ifndef StageDir
  #error Pasar /DStageDir=<stage setup>
#endif
#ifndef AppArch
  #define AppArch "x64"
#endif
#define MyAppName "BlueStar"
#define MyAppPublisher "BlueStar Devs"
#define MyAppURL "https://github.com/Coronitaa/BlueStar"
#define MyAppExeName "BlueStar.exe"

[Setup]
; Mismo AppId que el Inno .NET: actualiza in-place la instalacion
; existente (mismo {app}, mismo desinstalador, unins000.exe presente
; => el auto-update sigue eligiendo el asset Setup).
AppId={{5E97D4B6-7E93-4B9C-A20D-D1F5B4E2B1A8}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} v{#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
DisableProgramGroupPage=yes
ShowLanguageDialog=yes
#if AppArch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
OutputDir=dist\blood
; Nombre final de asset: ver §7. Durante la migracion, sufijo -blood
; SOLO en artefactos internos, nunca en la release que ve el updater.
OutputBaseFilename=BlueStar-v{#MyAppVersion}-Setup-win-{#AppArch}
SetupIconFile=src\BlueStar.App\Assets\bluestar.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
; Firma del Setup: SignTool configurado por el paso de packaging (§5);
; sin certificado confiable se firma autofirmado o no se firma, pero
; nunca se finge cadena de confianza.
; SignTool=bluestar
; SignedUninstaller=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Stage explicito, sin recursivo ciego sobre un publish: cada entrada
; es decision. prerequisites\ viaja para el post-install y queda en
; {app} como hoy (la app puede reofrecer WebView2 desde ahi).
Source: "{#StageDir}\BlueStar.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\DepotDownloaderMod.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\LICENSE*"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\VERSION"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\SHA256SUMS"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\prerequisites\*"; DestDir: "{app}\prerequisites"; Flags: ignoreversion
; Solo si dumpbin prueba dependencia dinamica (§3.4/§9):
; Source: "{#StageDir}\wgpu_native.dll"; DestDir: "{app}"; Flags: ignoreversion
; Solo si se distribuye FFI dinamico (§3.3):
; Source: "{#StageDir}\lib\depotdownloader_mod.dll"; DestDir: "{app}\lib"; Flags: ignoreversion

[InstallDelete]
; SOLO restos .NET exactos al actualizar in-place. PROHIBIDO:
; DepotDownloaderMod.*, tools\* por wildcard, lib\*, WebView2Runtime\*
; (eso ultimo puede ser de un portable conviviendo; no es nuestro).
Type: files; Name: "{app}\prerequisites\MicrosoftEdgeWebView2RuntimeInstallerX64.exe"
Type: files; Name: "{app}\tools\DepotDownloaderMod.exe"
Type: files; Name: "{app}\tools\DepotDownloaderMod.dll"
Type: files; Name: "{app}\QRCoder.dll"
; ... resto de DLLs .NET conocidas, enumeradas una a una tras relevar
; un publish real v1.9.1 (§9). Sin enumerar, no se borra.

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Identicos al .NET: nxm:// y bluestar:// a BlueStar.exe "%1" (HKA).
; (copiar las 8 entradas de installer.iss sin cambios)

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
{ Reutilizar de installer.iss, adaptado:
  - NeedWebView2(): mismo chequeo pv EdgeUpdate (3 claves).
  - InstallPrerequisite(): solo bootstrapper Evergreen
    (MicrosoftEdgeWebview2Setup.exe /silent /install, Required=False:
    si falla, la app lo ofrece adentro; nunca aborta el Setup).
  - VC++: SOLO si dumpbin + prueba en VM limpia lo exige (§6.3);
    en ese caso mismo patron que .NET (registro + vc_redist offline,
    Required solo con IsAdminInstallMode, 3010 -> reinicio).
  - Idioma: NO reescribir settings.json del usuario. Si %APPDATA%\
    BlueStar\settings.json no existe y Blood soporta semilla, crearla
    con language del asistente; si existe, no tocarla. (El .NET
    reescribe siempre: no heredar eso.)
  - Cerrar BlueStar/DepotDownloaderMod en ejecucion antes de copiar:
    AppMutex o RestartManager (CloseApplications) para que el update
    in-place no falle por exe bloqueado; verificar nombre de mutex
    real en Blood (§9). }
```

### 4.2 Decisiones del esqueleto

- **Mismo `AppId`** que .NET: la primera release Blood actualiza la
  instalación .NET en el mismo `{app}`, conserva accesos/protocolos y
  deja `unins000.exe`, así el selector de updates no cambia de canal.
  Riesgo: desinstalar después borra archivos Blood con el
  desinstalador nuevo (correcto) pero una vuelta atrás a un Setup .NET
  viejo sobre la carpeta Blood dejaría el sidecar huérfano (inocuo,
  documentar en notas de release del corte).
- **`PrivilegesRequired=lowest`** como hoy: instala per-user en
  `{autopf}`→`%LocalAppData%\Programs` sin UAC; los prerrequisitos que
  pidan admin degradan a «la app lo ofrece» en vez de abortar (patrón
  .NET actual).
- **Arch**: x64 es el target de entrega. arm64 solo cuando Blood
  Windows arm64 sea target real (hoy cross/ABI-check, ver
  `docs/PACKAGING.md`); el esqueleto lo soporta por define pero no se
  publica asset arm64 Blood hasta verificarlo en hardware/VM arm64.
  Ojo: el updater arm64 cae al asset x64, así que publicar solo x64 no
  deja a nadie sin update, lo corre emulado.
- **Sin `[Dirs]`/permisos especiales**: datos en `%APPDATA%\BlueStar`,
  nada escribible en `{app}` salvo `prerequisites\` de solo lectura.
  El ACL AppContainer es problema del portable Fixed, no del Setup
  Evergreen (§6).

### 4.3 Limpieza in-place

La lista `[InstallDelete]` se construye relevando un `dist\publish`
real de la última versión .NET (v1.9.1) y enumerando archivo por
archivo lo que Blood no usa (DLLs .NET, `tools\`, runtimes). Nada de
wildcards sobre nombres que el stage Blood también usa. Lo que no se
enumera queda huérfano: preferible a borrar el sidecar. La limpieza se
prueba actualizando una instalación .NET real (§9), no en abstracto.

### 4.4 Idioma y settings

El .NET reescribe `language` en cada instalación, pisando la elección
del usuario si reinstala en otro idioma. Blood: crear semilla solo si
no existe `%APPDATA%\BlueStar\settings.json`; si existe, intacto.
Confirmar formato/semántica de settings Blood antes de escribir nada
desde Inno (§9); si Blood detecta idioma del sistema en primer inicio
(como la semilla `system` .NET), el instalador no necesita tocar
settings en absoluto y este paso desaparece. Esa es la opción
preferida.

## 5. Firma de código

Estado: autofirmada (`CN=BlueStar Devs` / `CN=16138BAA-…`) con
timestamp, aplicada a exe/dll .NET y al Setup; MSIX LocalTest con
certificado cuyo subject = Publisher. Blood hoy sin firmar.

Diseño, en orden de preferencia:

1. **Certificado confiable** (OV/EV o Azure Trusted Signing si aplica):
   firmar `BlueStar.exe`, `DepotDownloaderMod.exe`,
   `WebView2Loader.dll` **no** (ya viene firmado por Microsoft; no
   re-firmar binarios de terceros), DLL FFI si va, el Setup y el
   desinstalador (`SignedUninstaller=yes` + `SignTool` de Inno).
   Timestamp RFC3161 SHA-256 siempre. Esto es lo único que baja el
   aviso de SmartScreen con reputación acumulada por identidad.
2. **Sin certificado confiable**: mantener autofirmada **estable**
   (mismo subject siempre, clave respaldada fuera del repo; nunca
   generar una nueva por build como hace hoy `build-release.ps1` si no
   encuentra la suya: eso rompe cualquier confianza manual previa y la
   reputación). Decirlo en notas de release: SmartScreen va a avisar,
   verificar SHA-256. No presentar la autofirmada como «firmado» a
   secas en la web/README.
3. **Nunca**: firmar con clave en el repo, subir `.pfx` a CI sin
   secreto protegido, ni firmar el `.msixupload` de Store (lo firma
   Store; firmarlo rompe la ingesta).

Orden en el pipeline: build → firmar binarios del stage → generar
`SHA256SUMS` → empaquetar portable/Setup → firmar Setup → checksums de
assets (§7). Firmar después de checksum interno lo invalida; el
`SHA256SUMS` del stage describe binarios ya firmados.

Verificación por asset antes de publicar: `Get-AuthenticodeSignature`
status/subject/timestamp en cada exe propio y en el Setup, y firma
Microsoft válida en bootstrapper/Fixed/loader (patrón `Get-MicrosoftFile`
de `build-release.ps1`: descargar de Microsoft, verificar
`CN=Microsoft Corporation*`, cachear fuera de git).

## 6. WebView2: Evergreen en Setup, Fixed en portable

El shim (`blood/native/webview/bs_webview_windows.c`, ver
`docs/WEBVIEW2_BRIDGE.md`) resuelve runtime así: carpeta explícita de
config → Evergreen instalado → `WebView2Runtime\` junto al exe con
`msedgewebview2.exe`; sin runtime, `available=0` y la GUI ofrece
instalar. El loader se busca junto al exe primero. El diseño de
empaquetado se apoya en eso sin cambios de código.

### 6.1 Común: loader + licencia BSD

- `WebView2Loader.dll` oficial (del NuGet `Microsoft.Web.WebView2`
  pineado 1.0.2903.40 que ya usa `blood/tools/build-webview-native.ps1`)
  junto a `BlueStar.exe` en **ambas** variantes y en MSIX si existe.
  Arquitectura coincidente con el exe; verificar firma Microsoft.
- **Licencia BSD-3-Clause del loader: incluida** (vía V): aviso
  `LICENSE-WebView2Loader.md` y texto completo vendorizado en
  `blood/tools/licenses/WebView2Loader/LICENSE.txt`, copiados a
  `licenses/` del portable; `--strict-licenses` lo exige. El header
  `WebView2.h` es solo de build y no viaja.
- Pin de versión: loader, header de build y Fixed Version salen de la
  misma línea de SDK/runtime y quedan registrados en `VERSION`. Hoy el
  Fixed .NET es 156.0.4314.42 (URL CAB en `build-release.ps1`); al
  implementar, re-pinear a una versión vigente verificando firma y
  hash del CAB, no copiar la URL a ciegas.

### 6.2 Portable: Fixed Version + ACL AppContainer [pendiente]

- `WebView2Runtime\` con el Fixed Version extraído (sin el
  bootstrapper: en portable no se instala nada). Es lo que hace el
  portable .NET x64; en arm64 .NET usa Evergreen preinstalado y el
  portable Blood arm64, si algún día existe, sigue ese criterio.
- **ACL AppContainer: pendiente.** El renderer corre en sandbox
  AppContainer (`S-1-15-2-1`/`S-1-15-2-2`) y no puede leer carpetas
  tipo Escritorio/Descargas donde se extrae un portable. La app .NET
  lo resuelve una vez con
  `icacls <WebView2Runtime> /grant *S-1-15-2-1:(OI)(CI)(RX) *S-1-15-2-2:(OI)(CI)(RX) /T /Q`
  y marcador `.acl-granted` dentro de la carpeta. El shim Blood **no**
  lo hace (brecha documentada en `docs/WEBVIEW2_BRIDGE.md`).
  Opciones, en orden:
  1. La capa Blood concede el ACL antes del primer `create` cuando el
     runtime resuelto es el bundleado (espejo .NET, marcador incluido).
     Es la correcta: funciona extraiga donde extraiga el usuario.
  2. Un `post-extract` manual documentado en el README portable
     (comando icacls): frágil, solo como fallback documentado.
  El instalador Inno no puede resolverlo para el portable (no hay
  instalación), y pre-conceder ACL en el zip no sobrevive a la
  extracción. Hasta que (1) exista, el portable con Fixed en
  Escritorio/Descargas puede fallar al abrir paneles web: decirlo en
  el README, no esconderlo.
- El marcador `.acl-granted` no va en el stage: lo crea la app en la
  carpeta extraída. Si el usuario mueve la carpeta, el ACL viaja con
  ella en NTFS; en FAT/exFAT no hay ACL y el sandbox puede fallar
  igual: caso a probar (§9).

### 6.3 Setup: Evergreen + prerrequisitos

- Bootstrapper oficial `MicrosoftEdgeWebview2Setup.exe` (~2 MB) en
  `prerequisites\`, ejecutado `/silent /install` solo si el chequeo
  `pv` dice que falta; fallo no aborta (la app lo reofrece desde
  `{app}\prerequisites`). No bundlear Fixed en Setup: Evergreen se
  actualiza solo y el Fixed quedaría viejo dentro de `{app}`.
- VC++ redistributable: **decisión pendiente de evidencia**. Blood,
  el shim C y el sidecar Rust (MSVC) pueden necesitar
  `vcruntime140.dll`/`msvcp140.dll` o venir estáticos; el .NET los
  instala porque WPF/self-contained los pide. Hasta tener
  `dumpbin /dependents` de `BlueStar.exe` y `DepotDownloaderMod.exe` y
  una prueba en VM Windows limpia sin VC++ (§9), el esqueleto no
  incluye `vc_redist` ni DLLs CRT app-local. Si hacen falta: mismo
  patrón .NET (offline en `prerequisites\`, chequeo por registro,
  requerido solo con admin) para Setup, y CRT app-local junto al exe
  (+ `vcruntime\x86` solo si algo x86 lo pide, como los prerrequisitos
  de juegos que detecta `prerequisites.blood`, que es otro tema: eso
  es para los juegos, no para BlueStar).
- DirectX `dxwebsetup.exe`: es prerrequisito de juegos, no de la app;
  no viaja en el Setup Blood salvo que se decida mantener la oferta
  in-app con instalador bundleado. Por defecto, fuera.

## 7. Assets, nombres estables y checksums

Nombres finales (release de corte en adelante), idénticos en forma a
los .NET para que el auto-update existente los elija:

```
BlueStar-v<ver>-Setup-win-x64.exe
BlueStar-v<ver>-Portable-win-x64.zip
BlueStar-v<ver>-Setup-win-arm64.exe      ; solo si arm64 es target verificado
BlueStar-v<ver>-Portable-win-arm64.zip   ; idem
SHA256SUMS                              ; de todos los assets de la release
```

- Sin `-blood` en el nombre público del corte: el sufijo que matchea
  el updater es `-setup-win-<arch>.exe` / `-portable-win-<arch>.zip`
  (case-insensitive). Los artefactos internos de migración pueden
  seguir con `-blood-…-portable.zip`, pero **nunca** mezclados en la
  misma release que el updater consume, porque un sufijo que no
  matchea es invisible y uno que matchea a medias es peor.
- Versión: 3 partes en nombres/tag (`v1.9.1`), 4 partes solo donde
  Windows lo exige (PE/MSIX `1.9.1.0`). Una sola fuente de versión por
  build (hoy conviven `Directory.Build.props`, `installer.iss`,
  manifest y `blood/package.blood`, sincronizados a regex por
  `build-release.ps1`: el packaging Blood lee `blood/package.blood` y
  pasa defines, sin reescribir archivos del repo).
- Checksums en tres capas, sin duplicar criterio:
  1. `SHA256SUMS` interno del stage (archivos ya firmados).
  2. `.sha256` hermano por asset + `SHA256SUMS` combinado de la
     release (lo que ya hace el portable Blood).
  3. `digest` `sha256:` que GitHub calcula al subir el asset: es el
     que verifica el auto-update; no hay que generarlo, hay que no
     romperlo (subir el asset final, no reemplazarlo después).
- El updater descarga y verifica contra el digest; qué hace después
  (ejecutar Setup silencioso / reemplazar portable) es del servicio de
  updates, fuera de este diseño, pero el Setup debe soportar
  `/SILENT`/`/VERYSILENT` estándar de Inno y no pedir interacción en
  update in-place (idioma: reusar el anterior, `UsePreviousLanguage`
  por defecto de Inno con mismo `AppId`).

## 8. MSIX: condiciones para que exista

MSIX Blood solo si se cumplen **todas**:

1. Decisión explícita de publicar en Microsoft Store (cuenta Partner
   Center, identidad reservada). Sin Store, no hay MSIX: el sideload
   autofirmado actual no es canal.
2. Identidad/Publisher de Store reales en el manifest (los de Partner
   Center, no el GUID autofirmado actual si Store asigna otros), y
   `.msixupload` generado con DesktopBridge/MSBuild como el target
   `Store` actual, sin firmar localmente.
3. Stage MSIX = stage base sin `prerequisites\`, sin
   `WebView2Runtime\`, sin `.portable`, con `WebView2Loader.dll` y
   sidecar dentro del paquete; ejecutable en la raíz del paquete o
   subcarpeta declarada en el manifest (hoy `BlueStar.App\BlueStar.exe`
   por el WAPProj .NET: para Blood, raíz y manifest acorde).
4. Protocolos declarados en manifest: `bluestar` y, si Store lo
   permite para esta app, `nxm` (hoy solo `bluestar`; sin `nxm` la
   integración Nexus de un clic no funciona en la build Store:
   limitación a declarar, no a descubrir después).
5. Datos fuera del contenedor: settings en `%APPDATA%\BlueStar` con
   `runFullTrust` (como hoy) o `LocalState` si se migra; nunca
   escribir en la carpeta del paquete. Verificar que sidecar, descargas
   a carpetas del usuario, accesos directos y lanzamiento de juegos
   funcionan bajo el contenedor full-trust (§9).
6. WebView2 Evergreen del sistema; sin runtime, la app ofrece la
   página oficial (no puede correr bootstrapper propio como admin).
   Fixed dentro del paquete solo si se prueba el ACL AppContainer en
   `WindowsApps` (probablemente innecesario e indeseable).
7. Actualizaciones por Store; el auto-update GitHub debe detectar
   build MSIX/Store y no ofrecer el Setup encima. Hoy el selector solo
   distingue instalado/portable por `unins000.exe`: una build MSIX
   caería en «portable» y ofrecería el zip. Requisito previo de
   código si MSIX existe.

Mientras tanto, `src/BlueStar.Package/` queda como está (referencia
.NET) y no se genera asset `.msix` Blood.

## 9. Qué falta verificar en Windows real

Nada de esto se puede cerrar desde la VM Linux. Lista mínima antes de
compilar/publicar un Setup Blood:

**Dependencias nativas**
- [ ] `dumpbin /dependents` (y `/imports` si hace falta) de
      `BlueStar.exe` y `DepotDownloaderMod.exe` release: ¿`wgpu_native.dll`
      dinámico, estático o delay-load? ¿CRT (`vcruntime140`/`msvcp140`)
      dinámico? ¿`xinput1_4.dll` delay-load presente? Con eso se cierra
      §3.4/§6.3 y la lista `[Files]`.
- [ ] Arranque en VM Windows 10/11 limpia (sin VC++, sin WebView2
      Evergreen, sin SDKs): portable con Fixed, Setup con bootstrapper,
      y GUI completa (Home/Library/BigPicture) + panel web.

**WebView2**
- [ ] Loader junto al exe carga y `available=1` con Evergreen y con
      Fixed; versión reportada coherente con `VERSION`.
- [ ] Portable extraído en Escritorio y en Descargas: panel web abre
      (ACL AppContainer concedido por la app, marcador `.acl-granted`);
      repetir en carpeta movida y, si se puede, en exFAT.
- [ ] Sin runtime y sin Fixed: `available=0`, fallback + oferta de
      instalación, sin crash.
- [ ] Aviso BSD-3-Clause del loader incluido en el stage y revisado
      contra el texto que trae el NuGet pineado.

**Inno / update in-place**
- [ ] Instalar .NET v1.9.1, actualizar con Setup Blood (mismo
      `AppId`): sidecar presente y funcional, protocolos `nxm`/
      `bluestar` apuntando al exe nuevo, settings del usuario intactos,
      restos .NET enumerados en `[InstallDelete]` efectivamente fuera,
      nada del stage Blood borrado.
- [ ] Update con BlueStar abierto (y descarga en curso): cierre/
      RestartManager sin perder datos; `/VERYSILENT` sin prompts.
- [ ] Desinstalar: fuera `{app}` y protocolos; `%APPDATA%\BlueStar`
      queda (datos del usuario), como hoy.
- [ ] Per-user sin admin (`PrivilegesRequired=lowest`) y con admin:
      rutas `{autopf}`/`{autoprograms}` correctas en ambos modos.
- [ ] Auto-update desde build .NET instalada y desde portable .NET
      elige los assets Blood por sufijo y verifica digest.

**Sidecar / FFI**
- [ ] Descarga real de depot con sidecar resuelto junto al exe (sin
      `BLUESTAR_DEPOT_ENGINE`), en Setup y en portable; cancelación y
      error sin motor (renombrar el exe) con mensaje honesto.
- [ ] Si va DLL FFI: carga, símbolos y firma; si no va, que ningún
      camino la requiera.

**Firma / SmartScreen**
- [ ] `Get-AuthenticodeSignature` en exe/sidecar/Setup/desinstalador:
      subject esperado, timestamp válido; bootstrapper/Fixed/loader
      con firma Microsoft válida.
- [ ] Descarga desde navegador en máquina limpia: qué dice SmartScreen
      con la firma que haya (confiable o autofirmada) y que el texto de
      la release coincida con eso.

**MSIX (solo si §8 se activa)**
- [ ] LocalTest instalado y funcional: sidecar, descargas, protocolos,
      WebView2 Evergreen, settings fuera del paquete.
- [ ] `.msixupload` aceptado por Partner Center (validación WACK) y
      auto-update GitHub inhibido en build Store.

## 10. Orden de implementación sugerido (cuando se apruebe)

1. ~~Resolución del sidecar junto al exe~~ (hecha en la integración
   R+S+T) + semántica `.portable`/settings en Blood.
2. ACL AppContainer en capa Blood + `LICENSE-WebView2Loader` en stage.
3. Staging único portable+Setup en `packaging/blood/` (extiende
   `package-windows.ps1`, no lo duplica) con nombres de §7 tras flag
   de corte.
4. `installer-blood.iss` desde el esqueleto §4.1 + lista
   `[InstallDelete]` relevada de un publish v1.9.1 real.
5. Firma (§5) integrada al staging, antes de checksums.
6. Verificación §9 en Windows real; recién ahí, release de corte.
7. MSIX solo bajo §8, como trabajo separado.

Sin PR, merge a `main`, issues, releases ni workflows en esta vía:
solo este documento.
