# Checklist de prueba real en Windows (BlueStar Blood)

Para la primera corrida física en Windows x64. Todo lo de acá está
verificado en VM Linux x64 + IR windows-x64; **nada** de esto corrió
todavía en Windows real. Marcar cada ítem pasa / falla / bloqueado con
evidencia (versión, hash del artefacto, salida de comandos, captura).
Nunca pegar en el reporte códigos BLU, claves ni cookies.

Binarios: portable `bluestar.exe`, instalado `BlueStar.exe`, sidecar
`DepotDownloaderMod.exe` junto al exe. Sin argumentos (o `--gui`) abre
la GUI; `cli <comando> --json` es el CLI; `cli` solo es el REPL.
Flags GUI de captura: `--fixture --detail --settings --explore
--downloads --bigpicture`.

## 0. Precondiciones y aislamiento

- [ ] Anotar hash del zip/Setup (`Get-FileHash -Algorithm SHA256`)
  contra su `.sha256`, contenido de `VERSION` (pasa si
  `engine=sidecar DepotDownloaderMod.exe` y
  `webview2_loader=packaged`; `missing` es falla de artefacto),
  versión de Windows, WebView2 Evergreen sí/no, Steam sí/no,
  gamepad XInput sí/no.
- [ ] Backup de `%APPDATA%\BlueStar` y `%APPDATA%\ReFix` antes de
  cualquier paso que toque datos reales (Inno in-place, DPAPI,
  update). El resto corre aislado:
  `$env:BLUESTAR_DATA_DIR="C:\BlueStarTest\BlueStar"` (el hermano
  `C:\BlueStarTest\ReFix` se crea solo para `blu.lic`/perfiles),
  sin `BLUESTAR_DEPOT_ENGINE` ni `BLUESTAR_DEPOT_FFI` seteadas.
- [ ] Doble clic al exe y acceso directo del instalador abren la GUI
  (sin argumentos = GUI; Inno pasa `--gui` explícito). Si abre una
  consola/REPL o nada, es falla bloqueante.

## A. Artefacto y dependencias nativas

- [ ] `dumpbin /dependents .\bluestar.exe` y
  `.\DepotDownloaderMod.exe`. Registrar: ¿`wgpu_native.dll`
  dinámico/estático/ausente?, ¿CRT `vcruntime140/msvcp140`
  dinámico?, ¿`xinput1_4.dll` delay-load?
- [ ] `Get-AuthenticodeSignature` en exe/sidecar/Setup/loader.
  Esperado hoy: sin firmar salvo el loader de Microsoft;
  SmartScreen debería decir lo mismo que las notas del artefacto.

## B. Portable + sidecar + CLI

- [ ] En carpeta limpia: `.\bluestar.exe cli version --json` y
  `cli doctor --json`. Pasa si exit 0, JSON parseable, `appData` es
  la carpeta de prueba, y queda anotado si el prompt espera y
  `$LASTEXITCODE` es correcto sin pipe (la afirmación WinExe de
  `docs/CLI.md` está sin verificar en Blood).
- [ ] `.\bluestar.exe --gui --fixture`: ventana, Home/Library
  renderizan, teclado navega. Después `--gui` con data dir vacío:
  sincroniza catálogo o estado vacío honesto, sin crash.
- [ ] Descarga real de un juego chico desde la GUI sin variables de
  entorno: progreso, pausa/resume/cancel, llega a Ready **sin
  reiniciar** (el bug original). Repetir en una copia sin
  `DepotDownloaderMod.exe`: error honesto, nunca Ready falso.

## C. GUI general

- [ ] Home/Explore/Library/Downloads/Settings/Detail (8 tabs),
  búsqueda/filtros, command palette, confirmaciones, import
  carpeta y ZIP, picker nativo (abrir/guardar/carpeta, cancelar),
  OpenFolder abre Explorer, CopyLogs deja texto en el portapapeles.
- [ ] Hover/pressed en botones y cards, Play aqua solo en Ready
  (Install accent, Stop danger), iconos de nav vectoriales,
  animaciones con el toggle de Settings en vivo (vía AT).
- [ ] Settings: idioma EN/ES persiste tras reinicio, tema BLU
  bloqueado sin membresía, download-dir por picker persiste.
  Divergencias conocidas: ToggleLanguage del sidebar no persiste;
  Play/Kill de card actúan sobre la card enfocada.

## D. BigPicture + gamepad XInput

- [ ] `--gui --bigpicture` y entrada desde nav/palette; 5 layouts
  distinguibles, foco visible, artwork real o fallback.
- [ ] Pad XInput: d-pad/stick navegan, LB/RB cambian zona, A
  confirma, B vuelve, X drawer, Y OSK (escribir/borrar), Start
  power menu; hold Back/Guide ~1 s fuera de BigPicture lo abre;
  desconectar/conectar en caliente no cuelga. Shutdown muestra
  notice honesto y **no** apaga. DualSense/Pro sin wrapper XInput:
  invisible esperado (WinMM no portado), limitación conocida.

## E. WebView2 + cookies

- [ ] Con Evergreen y loader junto al exe, desde Detail: Store,
  Workshop, Nexus (gate BLU), mod page; back/forward/reload/close.
  La ventana es separada (embedding bloqueado: `ui` no expone
  HWND); registrar foco/z-order, no exigir paridad. Login Steam
  persiste tras reiniciar (perfil `webview` en el data dir).
- [ ] Login QR (vía AV): `steam login --qr --remember` muestra el
  QR en terminal; escanearlo con la app de Steam y confirmar.
  Pasa si autentica, persiste la cuenta aprendida y una descarga
  con cuenta funciona después (scope del token para CM); falla si
  el QR no escanea, expira sin rotar, o el logon CM rechaza el
  token. La challenge URL no debe quedar en logs ni settings.
- [ ] Cookies: sesión Steam en cliente CEF/Edge/Brave/Chrome y
  perfil WebView vacío → abrir Store entra logueado sin tipear
  (import AF-2) o pide login manual en caso v20 app-bound. Nunca
  deben aparecer valores de cookie en logs/status.
- [ ] `nxm://` dentro del panel Nexus: captura sin token y navega a
  descarga manual.
- [ ] Protocolos desde el navegador (vías AM+AP): con BlueStar
  instalado vía Setup (Inno registra `nxm://`, `vortex://`,
  `nxm-protocol://` y `bluestar://` en HKA →
  `BlueStar.exe "%1"`), click en un link `nxm://` de Nexus y en uno
  `bluestar://`. Pasa si la app abre y procesa el link (descarga
  manual Nexus / acción bluestar) sin caer en `unknown_command` ni
  mostrar el token en logs; falla si el navegador no ofrece
  BlueStar, si abre sin procesar el link o si crashea. Repetir con
  la app ya abierta (incl. minimizada): pasa si NO abre segunda
  instancia/ventana, la viva procesa el link (IPC mutex + pipe
  `BlueStar_Blood_Ipc` con ack) y no instala headless en paralelo;
  registrar si viene al frente (sin raise conocido: brecha
  declarada). Portable sin Setup: al abrir la GUI registra los
  handlers en HKCU; mover el exe y reabrir repara la ruta.
- [ ] Sin runtime/loader (copia sin `WebView2Loader.dll`): fallback
  «WebView unavailable», sin crash. Fixed Runtime + ACL
  AppContainer: no aplicable al artefacto actual (no se bundlea).

## F. BLU + DPAPI + claves

- [ ] `cli blu status --json` (None en data dir limpio) → activar
  con código real por stdin, nunca como argumento:
  `"CODIGO" | .\bluestar.exe cli blu activate --json` (ojo: un
  tercer PC desplaza el más viejo). Pasa si `Active`, existe
  `C:\BlueStarTest\ReFix\blu.lic`, sobrevive reinicio,
  `cli blu verify --json` ok, la GUI muestra la membresía y los
  mods se desbloquean. Código inválido: error, licencia intacta.
- [ ] DPAPI: Settings → Advanced, guardar una clave personal,
  reiniciar: estado `personal`, el valor no está en
  `settings.json` ni en logs, existe blob en `<data>\secure\*.dat`;
  borrar y reiniciar vuelve a no configurada. Opcional con backup:
  el `.dat` lo lee la app .NET y viceversa (interchange).

## G. Mods, archivos, loader, perfiles

- [ ] Con BLU activo e instancia descartable Ready: instalar un
  mod `.rar` y uno `.7z` (GUI o `cli mods install`), sin
  `BLUESTAR_ARCHIVE_EXTRACTOR` (debe usar `tar.exe` del sistema).
  Pasa si despliega, queda en el ledger y desinstalar restaura.
  Cifrado/corrupto: `unsupported_archive` honesto sin tocar el juego.
- [ ] Loader: `cli mods loader-releases <ref> --loader bepinex
  --json`, `loader-install --dry-run`, install real (anotar
  `digestVerified`), botones BepInEx/UE4SS en tab Mods,
  `loader-uninstall --yes` conserva mods/config.
  `loader-status` muestra estado+versión y `loader-toggle
  --off/--on` renombra solo el entrypoint a `.disabled` sin tocar
  mods/config (fila estado+versión+Enable/Disable en tab Mods).
- [ ] Perfiles ReFix: `cli refix profiles <ref> --json`,
  `profile-create`, `profile-activate`, `profile-import`,
  `profile-progress` (progreso/logros + `sync.ini`, sin Steam
  ids); swap de saves transaccional, root en el hermano `ReFix\`
  de prueba. GUI: sección perfiles en tab Emulator (activo,
  progreso, crear/activar/importar/renombrar --también el activo--;
  activar con el juego abierto se rechaza, renombrar no).
  `cli refix profile-rename <id> --name X` refleja el mismo nombre.
  Delete (vía AW): GUI eliminar un perfil no activo pide
  confirmación inline y lo borra con sus saves; el activo no
  ofrece delete y con el juego abierto se rechaza.
  `cli refix profile-delete <id>` sin `--yes` pide confirmación
  (exit 2), `--dry-run` no toca nada, y borrar el activo/default
  o el dueño de saves vivos falla sin borrar.
  Artwork completo: `shortcuts add --steam` sin artwork local baja
  capsule/hero/logo/header/icono (PICS `clienticon`) con `_2x` y
  los 5 hosts, guarda en `instances/<id>/artworks/` y despliega en
  el grid; repetir no re-descarga (fuente `cache`). GUI: crear
  shortcut Steam desde Detail despliega el mismo artwork.
- [ ] Campos enmascarados (vía AW): branch password en el modal
  de instalación, código BLU y claves personales se ven como
  bullets al tipear/pegar; backspace y pegar una clave larga
  guardan el valor real (verificar con una clave descartable),
  copiar el campo da bullets, nunca el secreto.
- [ ] Clave DepotBox personal: Settings → Advanced, guardar y
  reiniciar: precedencia personal > env > bundled en pump de
  manifests y game fixes, sin aparecer en `settings.json`/logs.

## H. Shortcuts

- [ ] GUI: shortcut Desktop y Start Menu; el `.lnk` abre el juego
  directo (sin tracking de playtime). Steam: aparece tras reiniciar
  Steam y lanza vía BlueStar con playtime.
- [ ] CLI: `cli shortcuts add <ref> --desktop --json` hoy devuelve
  `lnk_not_ported` (divergencia GUI↔CLI conocida).

## I. Prerrequisitos

- [ ] `cli prerequisites check --json` y con `<ref>`: lista
  coherente con lo instalado (VC++, WebView2, DirectX, .NET).
  Instalar un faltante reconocido: descarga oficial, firma
  Authenticode verificada, re-scan lo marca presente; desconocido
  solo con consentimiento. Anotar prompts UAC.

## J. Inno Setup

- [ ] Instalación limpia per-user sin admin: `BlueStar.exe` +
  `DepotDownloaderMod.exe` + `unins000.exe`, sin `.portable`,
  accesos y protocolos registrados, datos del usuario intactos.
  Lanzar desde el acceso abre la GUI.
- [ ] In-place sobre instalación .NET v1.9.1 real (con backup):
  mismo `{app}`, sidecar funcional, restos .NET enumerados fuera,
  datos intactos.
- [ ] Silencioso `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART
  /CLOSEAPPLICATIONS` con la app abierta: sin prompts, sin pérdida
  de datos, relanza la GUI. Desinstalar: fuera `{app}` y
  protocolos; `%APPDATA%\BlueStar` queda.
- [ ] Sin WebView2 Evergreen y con bootstrapper en
  `prerequisites\`: lo instala o avisa sin abortar. Si el artefacto
  se construyó sin `-WebView2Bootstrapper`, declarar esa rama no
  probada.

## K. Update apply (solo con release más nueva y backup)

- [ ] `cli updates check --json` elige asset por canal (Setup si
  hay `unins000.exe`, Portable si hay `.portable`);
  `cli updates install --yes --dry-run --json` muestra el plan sin
  descargar.
- [ ] Portable: apply real (banner GUI o CLI): digest verificado,
  swap con journal, archivos del usuario conservados,
  `pending_update.json` reconciliado al reabrir, restart manual
  indicado. Setup: descarga verificada + Setup silencioso detached
  que relanza la GUI. Digest que no coincide: rechaza, no aplica.

## K2. Cuenta Steam / branch / Workshop (vía AS)

- [ ] `steam status` sin cuenta: presencia local declarada no
  validada, sin valores. `steam login` con cuenta de prueba:
  Guard por app o código, token guardado 0600-equivalente, la
  password nunca aparece en argv/logs; `steam logout` borra la
  sesión local y el status lo refleja. `steam login --qr`
  muestra el QR y el escaneo con la app de Steam completa el
  login (challenge rotando, cancelar con Ctrl+C/stdin).
- [ ] GUI Settings → Advanced → Steam account (vía AY): estado
  anónimo/configurada + sesión guardada, «Sign in with QR»
  pinta el QR escaneable (blanco/negro, rota solo), Cancel
  corta el login sin guardar nada, el escaneo guarda la cuenta
  y las descargas siguientes la usan sin reiniciar; «Sign out»
  borra la sesión del motor y vuelve a anónimo; cerrar la
  ventana con un QR pendiente no deja el proceso colgado.
- [ ] Descarga de una branch protegida con password por job
  (diálogo GUI y `downloads start --branch`): password no
  persiste ni se loguea; password incorrecta falla honesto.
- [ ] Workshop depot tras gate BLU (legacy y depot moderno) con
  cuenta y anónimo según corresponda; sin BLU, `blu_required`
  antes de bajar nada.

## L. Cierre

- [ ] Tabla pasa/falla/bloqueado por sección con versión, hash,
  `VERSION`, dumpbin y capturas GUI/BigPicture/WebView. Lo no
  probado se declara no probado (Fixed/ACL, MSIX, Windows arm64,
  auth Steam con cuenta/QR, Workshop depot, protocolos).
