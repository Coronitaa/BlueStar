# BlueStar vX.Y.Z — Blood rewrite (preview)

> **BORRADOR — no publicar.** Pendiente: prueba Windows real
> (`docs/WINDOWS_TEST_CHECKLIST.md`), CI activada, decisiones de
> firma/MSIX/BLU en Linux y versión/canal definidos por Valen.
> Hasta cerrar eso, v1.9.1 sigue siendo la versión estable
> recomendada y esta preview es opt-in.

BlueStar fue reescrito: deja .NET 10/WPF y pasa a
[Blood](https://github.com/anomalyco/blood) 0.0.29 (pre-alpha,
pineado), con el motor de depots reescrito en Rust
(GPL-3.0-or-later, `DepotDownloaderMod` como sidecar junto al
ejecutable) en reemplazo del motor .NET, que consumía de más y a
veces no liberaba el proceso.

Tus datos no cambian de formato: `instance.json`,
`settings.json` y `blu.lic` son byte-compatibles con v1.9.1, el
instalador Windows conserva el mismo AppId (instalación in-place)
y los nombres de asset son los que el updater ya espera. Igual,
hacé backup de `%APPDATA%\BlueStar` y `%APPDATA%\ReFix` antes de
probar. Las reglas de producto se mantienen: los mods son
membresía BLU, «Import DLCs» lleva su disclaimer, y el CLI tiene
paridad de gestión con la GUI (códigos y claves por stdin/entorno,
nunca por argumentos).

## Plataformas

| Plataforma | Estado |
|---|---|
| Windows 10/11 x64 (Setup + Portable) | Preview; requiere WebView2 Evergreen; sin firma por ahora, SmartScreen va a avisar |
| Linux x64 (tar.gz / AppImage) | Nuevo; usa librerías del sistema (Wayland/X11, Vulkan) |
| Linux arm64 | Experimental hasta CI/hardware |
| Windows arm64 | No soportado (límite de Blood) |

## Novedades frente a v1.9.1

- **Linux nativo** con el mismo binario y la misma GUI.
- **Fix install→ready**: al terminar una instalación la instancia
  queda lista para jugar sin reiniciar la app; una instalación
  multi-depot ya no marca Ready tras el primer depot.
- **Instalación fresca que se autoabastece**: sync de catálogo al
  arrancar y provisión verificada por digest de los payloads
  ReFix/Smoke/Cream.
- **CLI expandido** (55 → 87 comandos agrupados): paridad de
  instalación con la GUI, perfiles ReFix, loaders BepInEx/UE4SS,
  modpacks, REPL y paso directo al motor con `--depotdownloader`.
- **Motor nuevo**: cuenta Steam (login/Guard por el motor),
  Workshop depot tras gate BLU, branch protegida con password por
  job, descargas directas segmentadas, dependencias Thunderstore
  instaladas, y RAR/7z mediante el extractor del sistema (nada
  bundleado, por licencias).
- **Claves personales** CurseForge/Nexus/Steam/DepotBox en secure
  storage (DPAPI/keyring) y búsqueda de texto en Nexus/Workshop
  con clave propia.
- **Protocolos** `nxm://`/`vortex://`/`bluestar://` con
  single-instance, artwork Steam completo (PICS, icono, `_2x`),
  perfiles ReFix con progreso/logros, rename y delete, ratings de
  comunidad, e import desde Steam/Epic/Xbox/carpeta/ZIP.
- **Update más estricto**: digest SHA-256 obligatorio y URL
  validada; v1.9.1 descargaba sin verificar si faltaba el digest.
- **GUI rehecha**: Home/Library/Explore/Downloads/Settings,
  Detail con 8 tabs, BigPicture con 5 layouts y gamepad,
  hover/pressed y animaciones. No es paridad pixel-perfect con la
  WPF.

## Brechas conocidas

- **Mods en Linux**: BLU hoy es `None` en Linux (paridad .NET),
  así que los mods están inutilizables ahí hasta que se decida
  habilitarlo. Es la brecha de producto más visible.
- Windows x64, Linux arm64, WebView2/WebKitGTK, gamepad y claves
  reales están en verificación en hardware; esta nota se
  actualiza con el resultado del checklist antes de publicar.
- El panel WebView2 abre en ventana separada (el kit `ui` no
  expone HWND para embeberlo), no hay drag-and-drop de archivos
  del sistema operativo ni raise de ventana al clickear un
  protocolo con la app ya abierta.
- Login QR de Steam por CLI (`steam login --qr`) y desde la GUI
  (Settings → Advanced → Steam account, QR pintado en canvas con
  cancelación; begin verificado en vivo, el escaneo real queda
  en el checklist) y captcha de
  login sin respuesta posible por diseño del protocolo (exit 5
  sugiriendo QR). La password de branch y las claves se tipean
  enmascaradas (caret/undo degradados al insertar en el medio).
- La cola activa de descargas vive en memoria (no sobrevive un
  reinicio; el historial sí).
- Sin firma de código; MSIX/Store sin definir.

## Cómo probar

1. Backup de `%APPDATA%\BlueStar` y `%APPDATA%\ReFix`.
2. Bajá el Portable y verificá el SHA-256 contra el `.sha256`
   publicado y el contenido de `VERSION`.
3. Prueba aislada: `BLUESTAR_DATA_DIR` a una carpeta de prueba,
   `bluestar cli version --json`, `bluestar cli doctor --json`,
   después la GUI.
4. Descargá un juego chico y confirmá que llega a Ready sin
   reiniciar.
5. Reportá con versión, hash, `VERSION` y capturas. Nunca códigos
   BLU, claves ni cookies. Guía completa:
   `docs/WINDOWS_TEST_CHECKLIST.md`.

Para volver atrás: reinstalá v1.9.1 (sigue en Releases) y
restaurá el backup si hace falta. El downgrade de datos no está
garantizado hasta probarlo.

Créditos: Blood, aurelia (GPL-3), wgpu-native y WebView2Loader.
Detalle técnico de la migración: `docs/BLOOD_MIGRATION.md`.
