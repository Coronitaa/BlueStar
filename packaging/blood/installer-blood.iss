; BlueStar (Blood) — instalador Inno Setup.
;
; Convive con installer.iss (.NET) hasta el corte; no lo reemplaza.
; Diseño: docs/PACKAGING_WINDOWS.md §3-§7. Claves:
;   - Mismo AppId que el Inno .NET: la primera release Blood actualiza
;     in-place la instalación .NET (mismo {app}, queda unins000.exe y
;     el updater sigue en canal Setup).
;   - Stage compartido con el portable (package-windows.ps1 -BuildSetup
;     deja dist\blood\stage-win-<arch>-setup): base sin .portable ni
;     README, con prerequisites\ solo en esta variante.
;   - WebView2 Evergreen: bootstrapper oficial en prerequisites\, se
;     instala solo si falta y un fallo NO aborta (la app lo reofrece).
;     El portable lleva Fixed Version; el Setup nunca.
;   - [Files] explícito por archivo, sin recursivo ciego. Los
;     condicionales del stage (loader, FFI, licencias completas,
;     bootstrapper) van con skipifsourcedoesntexist.
;   - [InstallDelete] solo rutas .NET exactas enumeradas: prohibidos
;     wildcards tipo DepotDownloaderMod.* o tools\* (matarían el
;     sidecar Rust, que en Blood vive en la raíz de {app}).
;   - Relaunch también en silencioso: el updater lanza
;     /VERYSILENT ... /CLOSEAPPLICATIONS y sale, así que sin esto la
;     app no reabre tras auto-update (brecha que updates_apply nombra).
;     En interactivo sigue siendo checkbox postinstall.
;   - Firma: SignTool/SignedUninstaller comentados hasta que haya
;     certificado (confiable preferido; si no, autofirmada estable,
;     nunca una nueva por build). No re-firmar WebView2Loader.dll.
;
; Compilar (ISCC de Inno Setup 6 pineado en docs/ci/package-blood.yml):
;   ISCC /DMyAppVersion=<x.y.z> /DAppArch=x64 ^
;        /DStageDir=dist\blood\stage-win-x64-setup ^
;        packaging\blood\installer-blood.iss
; Salida: dist\blood\BlueStar-v<ver>-Setup-win-<arch>.exe
; (nombre que el updater busca: sufijo -setup-win-<arch>.exe).

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif
#ifndef AppArch
  #define AppArch "x64"
#endif
#ifndef StageDir
  #define StageDir "..\..\dist\blood\stage-win-x64-setup"
#endif

#define MyAppName "BlueStar"
#define MyAppPublisher "BlueStar Devs"
#define MyAppURL "https://github.com/Coronitaa/BlueStar"
#define MyAppExeName "BlueStar.exe"

[Setup]
; Mismo AppId que installer.iss (.NET): update in-place, no instalación
; paralela. No cambiar sin plan de migración de instalaciones.
AppId={{5E97D4B6-7E93-4B9C-A20D-D1F5B4E2B1A8}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DisableProgramGroupPage=yes
ShowLanguageDialog=yes
UsePreviousLanguage=yes
LicenseFile={#StageDir}\LICENSE
UninstallDisplayIcon={app}\{#MyAppExeName}
OutputDir=..\..\dist\blood
OutputBaseFilename=BlueStar-v{#MyAppVersion}-Setup-win-{#AppArch}
SetupIconFile=..\..\src\BlueStar.App\Assets\bluestar.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
#if AppArch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
; Cerrar la app en ejecución (el updater ya pasa /CLOSEAPPLICATIONS;
; esto cubre la instalación interactiva sobre una instancia abierta).
; AppMutex: la app Blood crea Global\BlueStar_Blood_SingleInstance
; (vía AP); queda verificar en Windows real el nombre que Inno espera.
CloseApplications=yes
RestartApplications=no
; Firma (docs/PACKAGING_WINDOWS.md §5): descomentar con certificado.
; SignTool=bluestar-sign
; SignedUninstaller=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
english.WebView2Missing=WebView2 runtime could not be installed automatically. BlueStar will offer to install it on first use.
spanish.WebView2Missing=No se pudo instalar el runtime WebView2 automáticamente. BlueStar ofrecerá instalarlo al primer uso.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Explícito por archivo desde el stage setup. El exe del stage es
; bluestar.exe (salida de blood build); se instala con el nombre
; canónico BlueStar.exe que esperan accesos directos, registro y el
; updater. Nunca .portable en esta variante.
Source: "{#StageDir}\bluestar.exe"; DestDir: "{app}"; DestName: "{#MyAppExeName}"; Flags: ignoreversion
Source: "{#StageDir}\DepotDownloaderMod.exe"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#StageDir}\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#StageDir}\lib\depotdownloader_mod.dll"; DestDir: "{app}\lib"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#StageDir}\include\depotdownloader_mod.h"; DestDir: "{app}\include"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#StageDir}\VERSION"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\SHA256SUMS"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\LICENSE-DepotDownloaderMod"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#StageDir}\LICENSE-wgpu-native.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\LICENSE-WebView2Loader.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\licenses\wgpu-native-LICENSE-MIT"; DestDir: "{app}\licenses"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#StageDir}\licenses\wgpu-native-LICENSE-APACHE"; DestDir: "{app}\licenses"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#StageDir}\licenses\WebView2Loader-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion skipifsourcedoesntexist
; Evergreen bootstrapper (solo Setup). Si el stage no lo trae, el
; instalador compila igual y la app ofrece WebView2 al primer uso.
Source: "{#StageDir}\prerequisites\MicrosoftEdgeWebview2Setup.exe"; DestDir: "{app}\prerequisites"; Flags: ignoreversion skipifsourcedoesntexist

[InstallDelete]
; Solo rutas .NET exactas (relevadas de installer.iss v1.9.1).
; PROHIBIDO: DepotDownloaderMod.* / tools\* / lib\* / WebView2Runtime\*
; por wildcard: el sidecar Rust vive en {app}\DepotDownloaderMod.exe.
Type: files; Name: "{app}\tools\DepotDownloaderMod.exe"
Type: files; Name: "{app}\tools\DepotDownloaderMod.dll"
Type: files; Name: "{app}\tools\QRCoder.dll"
Type: files; Name: "{app}\tools\SteamKit2.dll"
Type: files; Name: "{app}\tools\System.IO.Hashing.dll"
Type: files; Name: "{app}\tools\ZstdSharp.dll"
Type: files; Name: "{app}\tools\protobuf-net.dll"
Type: files; Name: "{app}\tools\protobuf-net.Core.dll"
Type: files; Name: "{app}\prerequisites\MicrosoftEdgeWebView2RuntimeInstallerX64.exe"

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--gui"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--gui"; Tasks: desktopicon

[Registry]
; Handlers nxm://, vortex://, nxm-protocol:// y bluestar:// (los
; cuatro que el entry reconoce; el .NET registraba dos acá). El "%1"
; va entrecomillado: la URL llega como único argv[1] al handler.
Root: HKA; Subkey: "Software\Classes\nxm"; ValueType: string; ValueName: ""; ValueData: "URL:BlueStar Nexus Mod Manager Protocol"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\nxm"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\nxm\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKA; Subkey: "Software\Classes\nxm\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\vortex"; ValueType: string; ValueName: ""; ValueData: "URL:BlueStar Nexus Mod Manager Protocol"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\vortex"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\vortex\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKA; Subkey: "Software\Classes\vortex\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\nxm-protocol"; ValueType: string; ValueName: ""; ValueData: "URL:BlueStar Nexus Mod Manager Protocol"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\nxm-protocol"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\nxm-protocol\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKA; Subkey: "Software\Classes\nxm-protocol\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\bluestar"; ValueType: string; ValueName: ""; ValueData: "URL:BlueStar Protocol"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\bluestar"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\bluestar\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKA; Subkey: "Software\Classes\bluestar\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""

[Run]
; Interactivo: checkbox postinstall como el .NET.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--gui"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser
; Silencioso (auto-update): relanzar igual. Sin esto, el updater
; /VERYSILENT deja la app cerrada. Check: WizardSilent evita doble
; lanzamiento en interactivo.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--gui"; Flags: nowait runasoriginaluser; Check: WizardSilent

[Code]
const
  WebView2ClientGuid = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function WebView2Installed: Boolean;
var
  Pv: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\' + WebView2ClientGuid, 'pv', Pv) and (Pv <> '') and (Pv <> '0.0.0.0')) or
    (RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\' + WebView2ClientGuid, 'pv', Pv) and (Pv <> '') and (Pv <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\' + WebView2ClientGuid, 'pv', Pv) and (Pv <> '') and (Pv <> '0.0.0.0'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Bootstrapper: String;
  ResultCode: Integer;
begin
  if CurStep <> ssPostInstall then
    Exit;
  { Evergreen solo si falta; fallo no aborta: la app lo reofrece desde
    {app}\prerequisites al primer uso. No se toca settings.json del
    usuario (el .NET reescribía language; Blood detecta idioma solo). }
  if WebView2Installed then
    Exit;
  Bootstrapper := ExpandConstant('{app}\prerequisites\MicrosoftEdgeWebview2Setup.exe');
  if not FileExists(Bootstrapper) then
    Exit;
  if not Exec(Bootstrapper, '/silent /install', '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
  begin
    if not WizardSilent then
      MsgBox(CustomMessage('WebView2Missing'), mbInformation, MB_OK);
  end;
end;
