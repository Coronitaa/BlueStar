# BlueStar → Blood: mapa de migración y paridad

Fuente de verdad del progreso de la migración de BlueStar (.NET 10/WPF) a
[Blood](https://github.com/anomalyco/blood). Se actualiza en cada slice.
La app .NET queda intacta en esta rama hasta lograr paridad; la migración
vive en `blood/`. Rama: `feat/blood-migration`, desde `main` `702f6b4`
(v1.9.1, 2026-12-18). Sin PR ni merge a `main` sin pedido explícito.

Estados: `pendiente` · `en curso` · `portado` (código Blood escrito) ·
`verificado` (check/test/build en verde con evidencia) · `bloqueado`
(con causa concreta).

## Toolchain pineado

- **Blood 0.0.29** pineado (`toolchain: "0.0.29"` en
  `blood/package.blood`), adoptado en la vía AJ (2027-01-01,
  entrada 49) con `blood rewrite` (0 archivos cambiados) +
  `validate_paths: false` explícito en los `zip.Options` de
  producción. v0.0.29 salió el 2026-12-31 (tag `e81cbcb1…`);
  evaluado en vía V: 717 commits, 365 reglas de migración, 193
  firmas removidas. Targets sin cambios (linux x64/arm64,
  windows x64; sin windows-arm64). Hashes y riesgos en
  `docs/ci/README.md`; CI real todavía no corrió con 0.0.29.
- Instalación verificada en VM Linux x86_64: instalador oficial
  `https://blood-lang.org/install.sh` auditado antes de ejecutar
  (SHA-256 original `29e42b57…b526251`, el script del tag v0.0.28;
  re-auditado en vía V el script actual `aa370ee4…a6e`, que es el del
  tag v0.0.29 y el pin vigente en `docs/ci/` — diff solo en el
  mensaje final); baja el tarball del release de GitHub, verifica
  SHA-256 fail-closed y no pide sudo ni telemetría. Artefacto
  `blood-0.0.28-linux-x86_64.tar.gz`, SHA-256
  `6722f48ec0407017595c0539682077132385607710f1657e3766884a6483365b`.
- Smoke verificado: `blood check` ok, `blood test` 2/2, `blood lint`
  0 findings, `blood build` + ejecución en Linux x86_64 (binario
  132.544 B, solo `libc.so.6`).
- Blood es pre-alpha sin compatibilidad hacia atrás antes de 1.0
  (ejemplo real: `let mut` dejó de existir en 0.0.28). Mitigación:
  pin de toolchain + `blood rewrite` al subir de versión. No aceptan
  PRs externos: un bloqueo del compilador se resuelve esperando
  release o vendorizando.

## Matriz de plataformas

| Target | Estado en Blood 0.0.29 | Verificado acá |
|---|---|---|
| Linux x86_64 (`linux-x64`) | CI + release | ✅ check/test/build/run en VM |
| Linux arm64 (`linux-arm64`) | release CI (cross + QEMU) | ⚠️ codegen IR ok; link sin sysroot glibc arm64 en la VM (`ld.lld: cannot open Scrt1.o`). Ejecutable y tests: CI arm64 |
| Windows x86_64 (`windows-x64`) | experimental en todo 0.x | ⚠️ codegen IR ok; link exige libs MSVC/Windows SDK. Build/test: CI Windows |
| Windows arm64 (`windows-arm64`) | experimental, solo cross-compile + ABI checks, sin CI | ❌ no es target soportado para entregar; límite de Blood, no de BlueStar |

Requisitos de host: Linux glibc 2.27+ y Clang 16+ (x64 y arm64);
Windows 10/11 x64 con Clang/lld-link + VS Build Tools C++ + SDK.
Piso de CPU por defecto Haswell/Zen+ (x64) y Graviton2/RPi5+ (arm64);
`BLOOD_CPU=generic` para CPUs más viejas. Regla de código: sin
supuestos x64/Windows-only fuera de la capa de plataforma.

CI de la rama (diseñada, **sin activar**: hoy no corre nada): Linux
x64 y Linux arm64 compilarían/testearían el árbol `blood/`; Windows
x64 correría como experimental. El workflow está en
`docs/ci/blood-migration.yml` porque el conector de GitHub no puede
crear archivos de workflow (403 «Resource not accessible by
integration» al pushear `.github/workflows/blood-migration.yml`,
2026-12-30): hay que moverlo a `.github/workflows/` con una sesión
que tenga ese permiso. Hasta entonces arm64/Windows no tienen
verificación CI y quedan pendientes de hardware/Windows real.

## Superficie .NET de partida (inventario histórico 2026-12-30, `main` 702f6b4)

Producción: 403 archivos .cs / 128.410 líneas + 33 XAML/AXAML /
~32.859 líneas. Tests: 169 .cs / 39.659 líneas, 1.162 métodos
`[Fact]/[Theory]` + 546 `[InlineData]`. `tools/` bundleado: 137
archivos / ~86 MB (ReFix_deploy v2.7.3 + StandardDeploy, ~9.400
líneas de scripts). i18n: 2.186 claves EN y 2.186 ES. CLI: 55
comandos. El submódulo DepotDownloader (`13ceb0c`) no estaba
inicializado en el clon de trabajo: su inventario sale de los
consumidores, no de su código.

## Mapa de paridad por dominio

| Dominio | Superficie .NET hoy | Estado Blood | Notas / brecha |
|---|---|---|---|
| Core: modelos, estados, helpers | `BlueStar.Core` 148 .cs / 15.345, sin NuGet | verificado (slice 1) | `blood/src/core/instances.blood`: `InstanceStatus`, fases de job, máquina de instalación con store versionado |
| Instancias + storage JSON | `InstanceManager`, `instance.json`/`mods.json`/`settings.json` | verificado (lectura+escritura instance) | Lector Blood del formato real (camelCase, enums numéricos, Guid/TimeSpan/DateTimeOffset, u64) con fixtures generados por el código .NET; secretos descartados en parseo (solo flags). Writer `instance.json` byte-compatible por parcheo de spans (slice 9b): round-trip identidad en fixtures .NET, Ready persistido atómico, gate `InstanceManager` .NET PASS; writer general/settings sigue pendiente |
| Bug install→ready | snapshot inmutable + vistas que no refrescan (ver abajo) | verificado (.NET + Blood) | Fix .NET compilado y testeado en VM Linux x64 el 2026-12-30 con OK de Valen: regresión 2/2, Infrastructure 887/900, Core 277/282 (4 fallas de entorno, ninguna del fix). Semántica corregida también en Blood (46/46) |
| Descargas: cola, fases, progreso, límites | `DownloadQueueManager` y afines, ~4.113 líneas | verificado (cola sin motor) | Máquina de cola pura en `blood/src/downloads/queue.blood`: 6 estados, gate concurrencia 1, pausa=cancelar+resume, fases/progreso/velocidad ventana 4 s/ETA, horario, limiter token-bucket (solo DirectHttp en .NET), historial cap 100. CLI `downloads list/history/clear-completed/control` real y `start` ejecutando el camino DirectHttp/archivos (runner slice 9a: probe/Range resume, validación tamaño+SHA-256, extracción Zip-Slip, historial persistido, instancia Ready en el store); depots vía sidecar Rust acotado (slice 9b fixture local; slice 9c CM anónimo en vivo: solo `BLUESTAR_DEPOT_ENGINE`, sin manifest/key/CDN override, Spacewar Ready persistido en 4,5 s; sin engine sigue `not_ported` honesto) |
| DepotDownloader (motor de depots/workshop) | submódulo `DepotDownloaderMod`, protocolo Steam | en curso (reescritura Rust) | Decisión de Valen 2026-12-30: reimplementar por inestable/consumo/procesos no liberados, en Rust GPL-3.0-or-later en `Coronitaa/DepotDownloaderMod` rama `feat/rust-rewrite` (`rust/`, código nuevo cleanroom desde contrato observable; el .NET histórico conserva su licencia). v0.1: librería+FFI C y CLI compatible, pool acotado con backpressure, cancelación por token, resume, sin procesos persistentes; descarga con manifest+key del usuario desde CDN base (tests 4/4, fixture 64 MiB, cancel/resume verificados, binario 2,9 MB, RSS ≈27 MB, cero GPL-2 en 85 crates). Slice 9b: integración Blood↔Rust sidecar verificada (progreso JSON en cola, cancel/timeout/kill sin residuales, RSS 32,7 MiB fixture 16 MiB, e2e 22/22); FFI verificado vía H (ver abajo). Capa CM integrada (slice 9c): feature `cm` default ON, adaptador propio `src/cm.rs` sobre aurelia-steam-vent 0.9.0 + aurelia-steam-cdn 6.0.0 GPL-3 pineadas (auditoría lock 364 paquetes, cero GPL-2/AGPL), sesión anónima con transporte CONNECT tras proxy y retry rotando CM, PICS/key/request code/CDN, chunks con nuestro motor rotando bases; Spacewar 481 en vivo completo (8 chunks, RSS pico 20 MiB, cancel exit 3 + resume, validate SHA-1 con 8/8 reusados), binario 10,5 MB, cargo test 8/8. Hallazgo: el magic real de payload es `0x71F617D0` y `0x1B81B817` es la firma (fixture viejo corregido). Pendiente: auth con cuenta/QR, Workshop, branch protegida, manifest v4/delta, CI arm64/Windows (aws-lc-sys en el árbol CM) |
| Manifests/proveedores (DepotBox, Hubcap, ManifestHub, local) | `Providers/Manifest/*`, `DepotBox/*` 2.400 | verificado (parsers/requests/transporte) | `blood/src/downloads/manifests.blood`: orden caché→ManifestHub→DepotBox→Hubcap, circuit breaker 3 fallos/1 min, parsers JSON tolerantes + Lua, validación magic/gzip/deflate, layout caché, request builders con auth por header. Transporte real `transport.blood` sobre `pkg/http` (streaming a archivo atómico con progreso, verificado stub + sonda local). TLS: `tls.awslc` (AWS-LC FFI) verificado en linux-x64 (slice 9a: fail-closed, CA propia, SAN, tests upstream 18/18; prebuilt vendorizado verificado por SHA-256, binario solo `libc.so.6`); arm64/Windows con prebuilt pero sin build+run real todavía. Wiring del runner cambiado a `tls.awslc` (slice 9b): fail-closed verificado con binario real contra HTTPS loopback, `blood test` 157/157; arm64/Windows sin build+run |
| Catálogo SQLite + búsqueda | `Catalog/*` 2.855, `catalog.db` WAL/FTS | verificado (lectura) | Lector Blood read-only sobre `bsqlite` directo (`blood/src/catalog/`): metadata, get-by-id, search 3 etapas, query facetada filtros/11 sorts. Compatibilidad de archivo probada en ambos sentidos contra .NET/SQLite C (incl. WAL sin checkpoint). Sustituciones: `rank`→`bm25(apps_fts)`, UDF `bs_released`→filtro Blood, FTS rebuild→drop+recreate+populate. Gate oráculo .NET 21/21 byte a byte |
| CatalogBuilder (herramienta interna) | cáscara 390 líneas + pipeline `Infrastructure/Catalog/*` | verificado (offline + cableado en vivo, vía F) | Generador Blood `bluestar.catalog_builder.main`, mismos flags/assets: `--from-existing --no-enrich` completo y `--community-stats-only` sin bases; gate vs generador .NET misma semilla 24/24 lógico, DB Blood legible por `LocalCatalogRepository` .NET. Cableado en vivo (vía F): ingesta GetAppList paginada con guardas anti-truncado, enriquecimiento GetItems lotes 100 con retry y `--enrich-limit`, community-stats fetch con anti-vacío/deltas; corrida temporal sobre semilla fixture (52 apps) empaquetó baseline y el enriquecimiento real quedó bloqueado por la política de red de la VM sin empaquetar parcial. PICS/SteamKit2 sigue brecha: sin semilla + enriquecer = exit 1 honesto; con semilla las specs sobreviven por COALESCE. Workflows actualizados en `docs/ci/catalog-sync.yml` y `docs/ci/community-stats-sync.yml` sin activar (conector 403); corte real con aprobación de Valen |
| CLI (55 comandos, `--json`, REPL, dry-run/yes) | `Infrastructure/Cli/*` 2.156, `docs/CLI.md` | verificado (esqueleto + lectura + downloads + slice 10 A/B) | `help`/`version`/`doctor` reales + lectura real sobre storage: `instances list/show`, `depots list`, `dlc list`, `settings show` (secretos redactados), con paridad byte a byte 15/15 y JSON semántica 13/13 contra el CLI .NET (gate blood-anything con oráculo .NET). Catálogo local real: `catalog search/show/explore` sobre `catalog.db` (divergencia: el CLI .NET catalog es online Steam; `suggest/metadata/dlc/events/tags` siguen `not_ported`). Slice 10 vía A: `emulator`/`dlc`/`mods`/`blu`/`shortcuts`/`launch`/`kill` conectados con `--yes`/`--dry-run` (gate vs oráculo .NET: 12 comandos, exits/códigos/campos núcleo idénticos; Blood agrega campos aditivos y ordena emulator options canónico vs ranking .NET). Vía B: `instances launch` real (dry-run paridad, `--wait` supervisado, sin wait detached), `instances kill` paridad proceso fresco, `engine detect` y `prerequisites check` (Linux) reales. El resto sigue `not_ported` exit 1, nunca éxito falso; verificación del CLI ya integrado A+B pendiente |
| BLU (membresía, activación, licencia) | `BluMembershipService`, `BluActivationService`, `blu.lic` | verificado (gate/estados + offline slice 10 + activación vía S, stub) | Gate de mods en servicios con verificación offline de `blu.lic` (ECDSA P-256 puro, fixture efímero). Vía S: servicio completo en `blood/src/services/blu_activation.blood` — POST JSON `{code,device}` (+`refresh:true`), endpoint env `BLUESTAR_BLU_ACTIVATE_URL` (inválida = sin fallback → Offline) o bundled `bluActivateUrl`, UA `BlueStar`, timeout 15 s, cap 4096, sin redirects, body manda sobre status, errores unknown/slot_lost/expired/revoked, token verificado offline antes de guardar, backoff transitorio 429/5xx en refresh (Retry-After clamp [5 min, 24 h], cuota 1 h, resto 15 min) con single-flight; writer atómico `blu.lic` 5 líneas ASCII (temp+rename durable, 10 reintentos, no pisa si cambió código+token, revoked borra, slot_lost preserva); machine-id Windows por shim C propio `blood/native/machineid/` (MachineGuid registry 64-bit + SMBIOS RSMB, Wine `linux|`), Linux `None` como .NET; cableado CLI `blu activate` (stdin/env, nunca argv) y `blu verify` con reactor estricto (HTTPS, sin IPs privadas), diálogo GUI + fila Settings (estado, verify con cooldown 30 min) y renovación al arranque si Expired o edad ≥48 h. Divergencias: endpoint solo HTTPS (en .NET cualquier URI absoluta), licencia 0600, clave bundled vía `BLUESTAR_SECRETS_KEY` hasta que packaging la embeba como AssemblyMetadata. Brechas: build+run Windows real (shim/IR sí, runtime no), activación contra endpoint real sin probar (solo stub con clave efímera), en Linux activación responde ServerError como .NET |
| Mods + Workshop + Thunderstore/CurseForge/Nexus/mod.io | `Mods/*` 9.658, `Workshop/*` 2.288 | verificado (local + online, vías F+W) | Gate BLU en servicio con verificación offline de `blu.lic` (ECDSA P-256 puro, fixture efímero); ledger writer byte a byte; install/toggle/uninstall/update local archivo/carpeta/zip con placement reducido, conflicto y rollback. Online (vía F, `services/mods_online.blood`): Thunderstore completo público, CurseForge con clave, Nexus nxm/metadata, Workshop metadata + descarga CDN con marcador, loaders BepInEx/UE4SS parsers GitHub, validación de claves, GameModPathResolver reducido, modpacks como servicio, download+install tras gate con ledger source real; CLI `mods search|communities` y `workshop info|support` reales. Búsquedas de texto (vía W, entrada 29): Nexus vía GraphQL v2 (`POST /v2/graphql`, clave en header `apikey`, sin clave `api_key_required` y sin camino anónimo; instalación sigue manual nxm) y Workshop vía `IPublishedFileService/QueryFiles` solo con la clave personal de Steam del usuario (header `x-webapi-key`, nunca en la URL; sin clave, id/URL keyless y `api_key_required` honesto), ambas tras el gate BLU y despachadas desde `host_mods`. Claves personales CurseForge/Nexus/Steam en secure storage con resolución personal > entorno > bundled (Steam sin bundled; ver fila Secretos). Brechas: búsquedas Nexus/Workshop y claves sin verificar en vivo con claves reales (solo stub/fixtures sintéticos), Workshop depot/SteamCMD (motor), dependencias Thunderstore registradas no instaladas, mod.io no existe en .NET (feature nueva), WebView Nexus/Workshop del head; BLU Active en Windows vía machine-id FFI (vía S, runtime sin verificar), en Linux `None` como .NET hoy |
| Emulador/ReFix + perfiles/saves | `Emulators/*` 4.320 + scripts `tools/` | verificado (archivos + plan de suite, vía F) | Deploy/switch/uninstall reducido sobre archivos con payload fixture, sanitización sin shortcuts ni elevación, status heurístico; los scripts/binarios Windows x86/x64 reales se empaquetan, no se reescriben en Blood. `services/refix_suite.blood` (vía F): snapshot+detect puro, SuitePlan tipado deploy/uninstall/switch con pasos externos Windows declarativos (SteamStub/IL/firewall, nunca ejecutados acá), manifiesto de payload con SHA-256 y cache content-addressed, perfiles/saves UTF-16 con swap transaccional y ZIP con manifiesto validado anti-traversal. Brechas: ejecución de pasos externos en Windows, deploy completo por engine sobre el plan, update de suite transaccional |
| Import DLCs | `CreamInstallerService` 688 + disclaimer | verificado (slice 10 A; nombre/disclaimer/gate) | Nombre y disclaimer EN/ES exactos y gate; install nativo Smoke/Cream + camino ini con ReFix, configs byte a byte, uninstall restaura y apaga bypass (corrección del histórico); scripts sin shortcuts ni elevación, Win+Linux, operaciones entrelazadas. Brechas: descarga de payloads y XStore/Scream pendientes |
| Shortcuts/playtime Steam | `ShortcutHelper` ~1.500, `shortcuts.vdf` binario, COM .lnk | verificado (VDF, slice 10 A) | Parser/writer binario byte-idéntico, upsert sin duplicar preservando appid/LastPlayTime/tags, multi-perfil, dry-run; playtime de sesión con checkpoint 60 s (vía B, ver Launcher). Artwork completo vía AU (PICS/CDN, caché canónica por instancia, deploy a grid). Brechas: .lnk COM solo Windows (FFI)/registry y persistencia completa de playtime pendientes |
| Launcher/procesos/Proton | `GameLauncherService` 1.046, `Compat/*` | verificado (A+B, Linux: plan+sesión/supervisor) | Vía A: plan por plataforma/arch (directo/Steam/umu/Proton, anti-loop), sesión real con adopción Linux /proc, handoff 9,1 s, kill. Vía B: `blood/src/launcher/session.blood` máquina pura (handoff delays, adopción solo procesos nuevos bajo raíz, playtime 1x checkpoint 60 s, kill) + `supervisor.blood` Linux (spawn own_group, adopción de sucesor vía /proc cmdline —sin readlink en std—, kill de grupo sin residuales, e2e fixture launcher→sucesor) + `compat.blood` Plan/env/prefix/locator/health puros. CLI `instances launch` real (dry-run paridad, `--wait` supervisado, sin wait detached) y `instances kill` paridad proceso fresco. Brechas de ambas: cableado Compat/Proton y Steam URL en launch, adopción Windows por main module, locator compat real/cableado, persistencia completa de playtime, kill interactivo entre procesos |
| GUI principal WPF | App 103 .cs / 56.943 + 31 XAML / 32.711 (89.654 total, 527 comandos, 3.034 bindings) | Home+Library+InstanceDetail reales (vías G+J+K) + superficies vía P | `ui` de Blood NO es solo render GPU: Elm draw/on, layout col/row/stack/scroll/grid/list virtualizada, `ui.kit` (tabs/diálogo/toast/progress/card/select/slider/menú…), texto/campos/imágenes/canvas, foco Tab/programático, springs, a11y, tests FakeShell. Spike `blood/src/gui_spike/home.blood`: Home (sidebar+grilla 12 instancias fixture+badges de estado+foco flechas) y BigPicture Horizon (hero+shelf) sobre la lógica portada, 4/4 tests headless, suite 282/282, binario Linux x64 1,18 MB sin renderer (`ui.run` exit 2 limpio); render real verificado con el smoke upstream: wgpu-native v29.0.1.1 + lavapipe en VM sin display → PNG 1280×800 determinista, RSS ~146 MB caliente; Vía G: empaquetado wgpu Linux resuelto — el paquete `ui` fetched confina headers a su raíz o árboles de sistema, así que wgpu-native v29.0.1.1 pineado (sha256 verificado) se instala en `/usr/local` sin wrapper (`blood/tools/build-gui-linux.sh`, `docs/GUI_BUILD_LINUX.md`, bundle `$ORIGIN` opcional); nuestro binario GUI compila y renderiza PNG headless real con lavapipe. Home+Library reales en `blood/src/gui/` (1.860 líneas): datos storage+catálogo, portadas `ui.ImageId` con caché y placeholder (sin decoder JPEG/PNG en deps), búsqueda/filtros estado-género/sorts, teclado completo, i18n EN/ES, tema desde apariencia/settings, lanzar registra intención+plan real sin ejecutar, detalle stub navegable; 15 tests nuevos, suite 387/387, IR arm64 275/windows 276 shards del entry GUI. Vía J: InstanceDetail real en `blood/src/gui/detail.blood` (1.487 líneas, namespace `bluestar.gui.detail`) compuesto en `Screen.Detail` vía `View.scope` (`Msg.Detail`), con Home reteniendo records/catálogo/ledgers de mods reales cargados por el entry (fixture y app-data) y sincronizando record/status/mods/launch-log de vuelta a la biblioteca; header fijo (back, portada placeholder, nombre, AppID, playtime, badge, acción primaria Play/Install/Stop, tarjeta de descarga activa con pausa/resume/cancel/retry), rail con los 8 tabs en orden XAML (Overview, Version/Files, DLCs, Mods, Emulator, Prerequisites, Settings, Logs) y reglas de visibilidad del view model (`IsInstalled`/`IsVersionsTabVisible`/`IsModsTabVisible`/`IsPrerequisitesTabVisible`, `SwitchTab` rechaza ocultos), breadcrumb `Name › Tab`, secciones por tab sobre record/catálogo/ledger/cola reales, teclado en Detail (←/→/Tab cicla tabs visibles, Enter acción primaria, Esc vuelve a Library) y flag `--detail` del entry para abrir el primer Ready (renders headless). Acciones con backend puro/host real donde existe (plan de lanzamiento + registro de sesión, cola start/pause/resume/cancel/retry, gate BLU de mods en servicio, gate de disclaimer Import DLCs, catálogo de opciones de emulador); el resto registra `Effect` estructurado honesto (`host_required`/`not_ported`/`no_live_session`/`webview2_host_required`/`install_modal_required`), nunca éxito falso: spawn del juego, escritura de archivos/ledgers, file pickers y páginas store/mods WebView2 (se mantiene, decisión Valen 2026-12-31; puente FFI futuro) quedan del lado host. Divergencias nombradas vs .NET: `CanManageDepots` no persistido → proxy app-id presente para el tab Files; membresía BLU resuelta por el entry GUI desde vía K (gate de mods y tema con la membresía real); mutaciones de record/ledger solo en memoria (sin persistir `instance.json`/`mods.json`); portada de Detail con la imagen real subida por Home cuando la caché la tiene, iniciales si no; sin modales (install one-click, confirmaciones destructivas) ni paridad pixel-perfect/animaciones BLU. 8 tests nuevos (7 detail + 1 cableado Home↔Detail), suite nativa 428/428, check/lint verdes (354 advice preexistentes, ninguno en `src/gui/`), IR entry GUI linux-arm64 269/windows-x64 270 shards, render headless real con lavapipe del detalle fixture (PNG 2360×1520, 338.027 bytes, sha256 `b2ec60cb…`). Estimación funcional 32–47 slices, paridad BLU/variantes/animación +10–16 (InstanceDetail sola 24% del XAML, 8 tabs, 29 modales). Brechas: build+run Windows (Win32/D3D12 experimental) y arm64 (pinear asset wgpu aarch64), gamepad inexistente en `ui` (FFI evdev/XInput, vía I), file pickers/drop sin puente, descarga remota de portadas, kill de sesión supervisada desde la GUI (Stop se rechaza con aviso honesto), resto de páginas (Settings, diálogos/modales de InstanceDetail) y variantes BLU |
| Diálogos/modales | 47 `ModalOverlay` XAML (InstanceDetail 29, ImportModalsOverlay 5, Settings 5, Library 4, MainWindow/Home/Browse/Downloads 1 c/u) + command palette, flyout de tareas, 7 popups, toasts, banner update, overlay arranque, 6 overlays Big Picture, 3 ventanas, 1 `MessageBox` y 24 call-sites de file/folder picker | vías M+P: sistema modal genérico en `blood/src/gui/dialogs.blood` + superficies en `gui/surfaces.blood`/`gui/detail_surfaces.blood` (pila como `ModalOverlay`, `ui.kit.dialog` con scrim/bloqueo/Esc/clic fuera, foco Tab/flechas/Enter/Esc + gamepad `NavAction`/`PadButton`, i18n `t`/`t_or`, tema `GuiTheme`; toasts propios con acción y cola cap 5/TTL porque `ui.kit.toast_stack` no trae acción) | Variantes con estado/render/`Effect` honesto (`confirmed` vs `ok`, host = `host_required`): confirmación destructiva reutilizable dos alcances (eliminar instancia/lote, descarga, mod, modpack, loader, archivos, limpiar caché con checkbox manifiestos, borrar datos), import (selector de fuente + duplicado), activación BLU (código solo en `Effect.value`, nunca logueado), disclaimer Import DLCs texto exacto `core/dlc` con checkbox, errores callout/toast con reintento, progreso descarga (barra/%/velocidad/ETA/cancelar), pickers como efecto host estructurado (`host_required:open_file/open_folder/save_file` + `PickerPicked`), install one-click reducido (ruta+Examinar, emulador, depots, DLCs+disclaimer propiedad) y elecciones (requisitos, Steam necesario, reinicio idioma, artwork, feedback 1 paso, actualización depots, aviso DLC/Online Fix, forzar desbloqueador/todos DLCs, destino de mod, prompt UE4SS). Integración mínima: Home (import→fuente→picker, eliminar desde Library/tecla X, gate de teclas de fondo) y Detail (install sustituye `install_modal_required` y encola en la cola real, eliminar/desinstalar/mod con confirmación, disclaimer al importar DLCs). Brechas de los 47: páginas WebView2 tienda/mod (2–5), flujos import 7–11 más allá de fuente/duplicado/picker, crear grupo (12), editores BLU (19/20), accesos (21), custom build (26), asociación (28), exportar (35), config/perfiles ReFix (36/37), navegador de mods (39), crear/gestionar modpack (40/41), ajustes UE4SS (47), install completo (versión/rama/manifiesto, identidad, accesos, prerrequisitos, avanzada, Smoke/Cream) y superficies B1/B3/B5/B6/B8/B12; ejecución host (borrar/instalar/activar/picker nativo) pendiente de cableado |
| BigPicture | ventana 3.451 + VM 3.338, 5 layouts, OSK, power menu | verificado headless (vía I: 5 layouts + gamepad físico, FakeShell/fixtures) | UI completa en `blood/src/gui/bigpicture.blood` sobre la lógica pura de `core/bigpicture.blood`: 5 layouts distinguibles (Horizon hero+drawer, Steam editorial+modal, Inline shelf+modal, Spotlight minimal+bottom sheet, Dock hero+dock), zonas Recent/Installed/PopularNew/Catalog con foco visible, navegación gamepad/teclado/mouse (d-pad/flechas, LB/RB o Tab/Shift+Tab zonas, A/Enter, B/Esc, X drawer, Y OSK, Start power), OSK 4×10 exacto del .NET, power menu con hold 1500 ms/drain 350 ms, i18n `String_BigPicture*` EN/ES y tema classic+BLU con gate; acciones salientes como `Effect` para el host (nada se ejecuta). Gamepad físico en `blood/src/platform/gamepad.blood`: evdev Linux (enumeración sysfs, clasificación/exclusiones, decoder `input_event`, hotplug, merge) y XInput Windows por FFI (`XInputGetState`, delay-load `xinput1_4.dll` en `package.blood`), máquina de estados con números .NET exactos (deadzone 18000/12500, trigger 140, repeat 310/155 ms, activity 120 ms, hold Back/Guide 1000 ms) y adaptador `msg_for_event` evento físico→`Msg`. Vía AC: alcanzable desde Home (nav/palette, full-screen), datos reales biblioteca/catálogo con caps por zona, efectos ejecutados/ruteados por Home+host y coordinador gamepad (evdev Linux / XInput Windows `shareable`, mailbox, tick 50 ms con `StepHold`, hold fuera abre BigPicture). Artwork real en tiles+hero desde AF-3 (`Fixture.cover_image` proyectado desde la caché de portadas de Home para poseídos y `AppMeta` de Explore para catálogo, refresh si aterriza con la pantalla abierta; hue/iniciales solo sin artwork). Brechas: shutdown no ejecutado (notice honesto), render real wgpu/Windows sin verificar, gamepad real sin probar en hardware (permisos `/dev/input`, rangos `EVIOCGABS` sin ioctl), link/runtime XInput sin verificar en Windows real, WinMM no portado (DualSense/Pro sin wrapper XInput invisibles en Windows; en Linux entran por evdev), vibración/LED/batería fuera de contrato |
| Head Linux (Avalonia beta) | 631 líneas C# + ~148 AXAML | pendiente | Referencia de superficie Linux actual; en Blood es el mismo binario que Windows |
| WebView2 (Steam store/sesión, Workshop, Nexus) | App Services + vistas, 6 elementos en 5 vistas | puente FFI implementado (vía N, headless/stub verificado; runtime real sin verificar) | «na, deja el webview2» (Valen, 2026-12-31): descartados híbrido APIs+navegador externo y CEF. Vía N: contrato puro + política en `blood/src/platform/webview.blood` (superficies store/workshop/nexus/mod_page, allowlist Nexus, captura `nxm://` sin token + URL manual, rewrite `nmm=1→0`, mod page fija tras carga, args livianos y trackers .NET, JS bridge `window.BlueStar.postMessage`, slow-download, config/command/event JSON, servicio `WebViewHost` Live/NoWebView, callback a box compartida) y shim C propio en `blood/native/webview/` compilado por Blood vía `c_sources`: WebView2 COM en Windows (loader dinámico, Evergreen o Fixed `WebView2Runtime`, perfil compartido `webview`, settings/trackers 204, descargas, cookies, low-memory) y WebKitGTK 6.0 en Linux (NetworkSession persistente, decide-policy, descargas, bridge), stub honesto si faltan headers/runtime; doc `docs/WEBVIEW2_BRIDGE.md`, scripts `blood/tools/build-webview-native.{sh,ps1}` (NuGet WebView2 1.0.2903.40 pineado, header/loader nunca commiteados). GUI: Detail sustituye el stub `webview2_host_required` por panel store/workshop/nexus/mod page con gate BLU en mods, slot `View.surface`, back/forward/reload/close, tick de poll y tarea webview dedicada que serializa FFI (mailbox Elm↔tarea); fallback `WebView unavailable` honesto sin runtime. Evidencia VM: check ok, suite 456/456, lint exit 0 solo advices, IR linux-arm64/windows-x64 278 shards c/u, shim stub/Linux/Windows TU compila `-Wall -Wextra -Werror` cayendo a stub (sin headers WebKitGTK ni WebView2.h en VM) con los 8 símbolos. Brechas: build+run real Windows (COM) y Linux (WebKitGTK dev) sin verificar; embedding dentro de la ventana Blood bloqueado porque `ui` no expone HWND/superficie nativa (ventana propia del shim; child ya soportado si llega HWND); import de cookies Steam portado en vía AF-2 (entrada 40; runtime Windows real sin verificar, v20 app-bound fuera); ACL AppContainer del Fixed Runtime queda paso de packaging; Home/Explore store y ModBrowser completo fuera de esta vía (Detail sí) |
| Settings + apariencia BLU + i18n | ~35 campos, 26 estilos, 9 layouts shell, 2.566 claves ×2 | verificado (datos/writer/i18n, vía E) | Writer `settings.json` byte-compatible por parcheo de spans (secretos/desconocidos preservados, atómico tmp+rename, corrupto no se pisa —divergencia deliberada), migraciones LoadSettings puras, CLI `settings get/set` whitelist .NET (secretos nunca por argv) + `--dry-run`. Apariencia como datos: 26 estilos/9 layouts/11 colores/16 presets/6 secciones con gate BLU y efectivos Free. i18n: 2.566 claves EN/ES con paridad total de claves y placeholders (2.209 antes de vía AW, que sumó 21 de notices del host; vía AZ sumó 210 de notices de servicios/host, vía AY 18 del panel de cuenta Steam y vía BC 108 de detalle estructurado launch/download/import), lookup/fallback/formato `string.Format` subconjunto, generador reproducible `blood/tools/generate_i18n.py`. Filas de claves personales CurseForge/Nexus/Steam en Advanced (vía W): solo estado configurada + fuente efectiva (`personal`/`env`/`bundled`/`none`), editor inline con draft vacío que se descarta al guardar/cancelar/cambiar de sección, guardar/borrar como efectos host a secure storage y estado que recién cambia cuando el host confirma; el valor nunca vuelve a pantalla, no va a `settings.json` ni a logs (el log de efectos lo saltea y Home lo limpia al encolar). Brechas: aplicación visual sin GUI, persistencia de idioma/LanguageChanged, serialización fresca sin original pierde valores secretos (solo flags en record), campo de clave enmascarado propio desde vía AW (entrada 66; caret/undo degradados al insertar en el medio), guardar en Windows usa DPAPI CurrentUser (vía X, blob `.dat` compatible .NET; runtime Windows sin verificar) |
| Secretos (DPAPI, keyring Linux, `bluestar.dat`) | `SecureStorage`, `LinuxSecureStorage`, `BundledSecrets` | verificado parcial (vía E) | `blood/src/services/secrets.blood`: keyring Linux vía secret-tool (argv/stdin .NET), fallback archivo AEAD ChaCha20-Poly1305 0600 clave HKDF de machine-id con warning (no equivale DPAPI/keyring: machine-id es world-readable), plano solo opt-in, `bluestar.dat` AES-256-CBC+HMAC descifrado tras MAC (fixture openssl + vector FIPS), machine-id Linux /etc/machine-id y parser SMBIOS. Claves personales (vía W, `blood/src/services/personal_keys.blood`): CurseForge/Nexus/Steam bajo `mod_api_key_<provider>` solo en secure storage (keyring vía `secret-tool` con el valor por stdin, o archivo AEAD 0600; nunca `settings.json`, argv, logs ni errores con el valor), resolución personal > entorno (`BLUESTAR_CURSEFORGE_API_KEY`/`BLUESTAR_NEXUSMODS_API_KEY`/`BLUESTAR_STEAM_API_KEY`) > bundled (Steam sin bundled: la clave es de la cuenta del usuario y no se embarca ninguna), placeholder/blancos como ausentes y flags legacy `*_configured` sin tocar. DPAPI Windows (vía X): shim C propio `blood/native/dpapi/` CryptProtectData/CryptUnprotectData CurrentUser + CRYPTPROTECT_UI_FORBIDDEN, sin entropía como .NET, blob crudo en `<hash>.dat` intercambiable con SecureStorage .NET, seam `Dpapi` Live/NoDpapi, guardar en Windows ya no falla cerrado y sin shim sigue sin degradar a plano (`dpapi_unavailable`). Brechas: build+run Windows real del shim sin verificar (stub/IR + fixture en VM; tu prueba con clave real pendiente), clave bundled es del build, sin verificar en vivo con claves reales ni contra un keyring real (fixtures AEAD/stub) |
| Steam cliente (registry, VDF, sesión, biblioteca) | `Steam/*` 2.637, sin SDK Steamworks enlazado | verificado (parsers vía B + shortcuts VDF vía A) | Vía B: `blood/src/launcher/steam_local.blood`: parser VDF, registry.vdf (Pid/ActiveUser/AutoLoginUser, claves sensibles descartadas), libraryfolders + appmanifest → biblioteca/is_installed. Vía A: `shortcuts.vdf` binario byte-idéntico con upsert multi-perfil preservando appid/LastPlayTime/tags (ver Shortcuts). Brechas: registry Windows real, sesión/token (nunca expuesto), doctor Steam sin cablear, .lnk COM pendiente |
| Prerequisitos/hardware/engine | `PrerequisiteService` 977, `EngineDetector` 1.179 | verificado (scan real, vía AF-1; runtime Windows sin verificar) | `blood/src/launcher/engine.blood` detección por marcas en el orden .NET + primary executable; `prerequisites.blood` modelo/detección por hechos + LinuxRequirements puro. Vía AF-1: `services/prereq_host.blood` recolecta hechos reales — Windows: registro (vista 64-bit, shim C `native/prereq/` con WinVerifyTrust) + fallback de archivos System32/SysWOW64/app/portable, carpetas dotnet 8.* y WebView2 versionado, igual que `DetectInstalled` .NET; Linux: glibc desde banner de libc, python3 en PATH, userns por sysctls /proc, Vulkan y loader 32-bit en disco. Instaladores reconocidos se ejecutan (descarga oficial HTTPS o interno/bundleado, firma Authenticode obligatoria, exit codes .NET o re-scan; desconocidos solo con consentimiento explícito e interactivos, install-all los saltea). CLI `prerequisites check` real en Linux y Windows; Detail y post-pasos del plan escanean de verdad (fuera de Windows: solo bundleados, parcial honesto). Brechas: runtime Windows/arm64 del shim e instaladores sin verificar en VM, sin verb `runas` (elevación = UAC del instalador), hechos de binario (PE arch, Unity FileVersion) y hardware |
| Update GitHub, notificaciones, fondo | `GitHubUpdateService` 609 y afines | verificado (check vía E + download/apply vía U) | Check: `blood/src/services/updates.blood` + CLI `updates check` campos/mensajes .NET exactos, latest→fallback lista, comparación System.Version, selección asset/digest; en vivo contra GitHub público 200 v1.9.1. Fallo de red = unavailable (divergencia: .NET decía up-to-date). Download/apply (`services/updates_apply.blood`, vía U): detección de canal real (unins000.exe/.portable/WindowsApps/$APPIMAGE/VERSION+SHA256SUMS), plan validado (digest SHA-256 obligatorio —.NET descargaba sin verificar si faltaba—, URL solo asset de release Coronitaa/BlueStar, flavor/arch por canal), descarga atómica acotada al tamaño exacto con re-hash antes de aplicar (mismatch borra el asset), `pending_update.json` compatible .NET + sha256/flavor/phase/backupDir, reconciliación al arrancar (backup se limpia cuando la versión nueva corre). Apply: portable ZIP a staging con validación de entradas (zip-slip/duplicados/reservados), unwrap de carpeta, exe+VERSION requeridos, SHA256SUMS si viene, swap archivo por archivo con journal de backup y rollback inverso ante fallo (archivos del usuario se conservan); AppImage rename con rollback; Setup Inno verificado y lanzado detached `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS` + log; tar.gz aplica igual que el portable vía AG (lector tar puro Blood ustar/GNU/PAX en `services/archive_extract`, sums con prefijo `./` normalizados, bit ejecutable restaurado en staging; AppImage también recupera +x); MSIX/packaged se inhibe (`packaged_store`). Cableado: banner GUI (Install now / After downloads al drenar descargas / Later) ejecuta en el executor con datos retenidos, CLI `updates install --yes [--dry-run]`, reactor estricto HTTPS sin IPs privadas para comandos updates. Brechas: sin resume (cancel entre fases), hash de verificación en memoria (asset portable ~459 MB), restart tras swap requiere cerrar/reabrir (`ui` sin quit programático; relaunch del Setup depende del instalador sin `skipifsilent`), Later sin snooze persistido, TTLs de caché, notificaciones/fondo, build+run Windows/arm64 del apply sin verificar |
| Empaquetado (portable, Inno, MSIX, tar.gz/AppImage x64/arm64) | `build-release.ps1`, `installer.iss`, `packaging/linux/` | verificado Linux x64 (vía H) | `packaging/blood/package-linux.sh` tar.gz reproducible + AppImage opcional con binario Blood, sidecar Rust, librería FFI+header, wgpu empaquetado, checksums; artefacto real 15,3 MB verificado desde directorio limpio y hash reproducible. Windows portable `package-windows.ps1` (asset `BlueStar-v<ver>-Portable-win-<arch>.zip`, nombre que el updater busca) y Setup Inno `packaging/blood/installer-blood.iss` mismo AppId .NET compilable con `-BuildSetup` desde stage compartido sin `.portable`, Evergreen y relaunch silencioso; CI `docs/ci/package-blood.yml` con Inno 6.7.3 pineado SHA-256 y smoke silent install, sin activar. Brechas: .iss sin compilar en Windows real, MSIX/firma, libs sistema Linux asumidas, CI pendiente de Valen |
| Tests como oráculo | 1.162 métodos xUnit | en curso | Portar primero Core/Infrastructure sin WPF; cada slice Blood con tests propios |

## Paridad restante (auditoría vía Z, 2026-12-31, sobre `2872407`)

Auditoría fila por fila del mapa contra el código Blood (el checkout
de trabajo es sparse: sin fuentes WPF/.NET, el contraste .NET sale de
`docs/CLI.md` y de las cabeceras que citan el contrato). Veredicto:
el backend y la GUI están mucho más completos de lo que las filas
históricas de arriba declaran (varias quedaron en las vías G–M: «sin
modales», «Stop se rechaza», «aplicación visual sin GUI» y la lista
de brechas de diálogos ya no son ciertas), pero el problema real ya
no es «pantallas que faltan» sino **superficie implementada pero no
alcanzable o no ejecutada**, más tres huecos de instalación fresca.
Esta sección manda sobre las brechas viejas de las filas cuando
conflicten; la cronología conserva la historia.

### Cerrado en esta vía

- **Multi-depot falso Ready**: `downloads start` corría solo el
  primer depot seleccionado y marcaba Ready. Ahora corre todos los
  depots seleccionados en orden, Ready/historial persisten solo en
  el último (una falla intermedia nunca sella una instalación
  parcial), y los overrides de un solo depot (manifest file/id,
  clave) con varios depots seleccionados responden `usage`.
- **`migrate_settings` sin caller**: `load_settings` ahora aplica
  las migraciones puras en cada carga y persiste best-effort si
  algo cambió (la remoción de clave bundleada sigue necesitando el
  secreto, que storage no conoce).
- **CI que nacía roja**: `blood-migration`, `catalog-sync` y
  `community-stats-sync` no construían la staticlib Rust que
  `package.blood` enlaza siempre; un runner limpio no linkeaba.
  Ahora checkout pineado del motor + cargo + depósito en
  `blood/native/`, igual que `package-blood`. Siguen sin activar.
- **`blood/README.md`** reescrito: decía que GUI/servicios no
  existían y que casi todo el CLI era `not_ported`.

### Bloqueantes de paridad (orden sugerido)

| # | Brecha | Evidencia | Esfuerzo |
|---|---|---|---|
| 1 | **Descargas GUI cableadas (vía AA), brechas de alcance**: instalar desde la GUI prepara/persiste el plan y encola en el pump global FIFO (1 a la vez) que corre el runner/sidecar o FFI opt-in con progreso/pause/cancel reales; pantalla Downloads con cola/historial, snapshot refresca cards/records/Detail a Ready sin reinicio y al completar corren los post-pasos del plan (emulador→Import DLCs→fixes→shortcuts→prereqs→finalize, fallo parcial honesto). Queda: proveedores de manifests orquestados en el camino GUI (vía AE, `services/manifest_acquire`: caché validada → ManifestHub → DepotBox → Hubcap con circuit breaker; pin de manifest con sidecar adquiere el `.manifest` y sigue, rama no pública sigue exigiendo FFI; claves DepotBox/Hubcap por entorno `BLUESTAR_DEPOTBOX_API_KEY`/`BLUESTAR_HUBCAP_API_KEY`, base DepotBox desde `defaultApiUrl`), cola activa solo en memoria (no sobrevive reinicio; el historial sí persiste), payloads ReFix/Smoke/Cream provisionados lazy vía AB en los post-pasos (root por método `tools/dlc/smoke|cream`, legacy plano como fallback; sin red/digest el paso falla honesto), prereqs con scan real e instaladores ejecutados y online fix/fixes extra desplegados por el servicio real de fixes (vía AF-1: catálogo DepotBox/OnlineFix, descarga, deploy con backup/rollback y capa `installedFixLayers` persistida; vía AG: RAR/7z por extractor del sistema (Windows `tar.exe`/libarchive, bsdtar, 7z; nada bundleado por licencias UnRAR/7-Zip, `BLUESTAR_ARCHIVE_EXTRACTOR` fija programa) a staging revalidado, ZIP/tar/tar.gz en Blood, mismo extractor para mods; catálogo de fixes cargado al modal de instalación (online principal + extras, preselección pending redeploy, estado loading/empty/offline honesto); clave DepotBox personal de settings —storage solo expone el flag— queda pendiente), auth Steam/Workshop/branch cableados en vía AS y QR en vía AV, executor bloqueado durante la descarga (otros pumps esperan) y runtime Windows/arm64 sin verificar | `services/download_pump.blood`, `services/install_plan_apply.blood`, `gui/downloads.blood`, `gui/home.blood`, `gui/main.blood`, `gui/detail.blood` | cola persistente 1; verificación Windows/arm64 con Valen |
| 2 | ~~**Instalación fresca sin catálogo ni payloads**~~ cerrado en vía AB: sync semanal del snapshot al arrancar la GUI (due con catálogo vacío), import atómico verificado, community-stats, y provisión lazy digest-verificada de ReFix/Smoke + Cream por commit en `emulator deploy`/`dlc install` y en la GUI (post-pasos AA + acciones AC vía `ensured_*_payload_root`); queda verificación en vivo (red real, Windows) | `services/fresh_install.blood`, `gui/main.blood`, `cli.blood` | verificación |
| 3 | **BigPicture alcanzable (vía AC)**: `Screen.BigPicture` full-screen, entrada en nav + palette (gate por setting), datos reales de biblioteca/catálogo (`set_items`, vacío real no muestra fixtures), efectos ruteados (launch/stop/install→Detail/search→Explore/settings/exit, drawer/sheet) y coordinador gamepad evdev/XInput con mailbox + tick de hold; hold Back/Guide fuera abre BigPicture. Artwork real desde AF-3 (portadas de la caché/decoder de Home y meta de Explore en tiles+hero, hue/iniciales solo fallback). Queda: shutdown no ejecutado (notice honesto del host), filtros→Explore por término, gamepad en hardware y paridad pixel sin verificar | `gui/home.blood`, `gui/bigpicture.blood`, `gui/main.blood` | hardware |
| 4 | **Importar importa (vía AC)**: servicio `services/import_instance.blood` — scan Steam (libraryfolders+appmanifest, excluidos fuera), Epic (`%ProgramData%` manifests `.item`), Microsoft/XboxGames (sin caminar `WindowsApps` por ACL, notice honesto), carpeta (metadata `instance.json` si parsea, sin moverla) y ZIP (validación zip-slip/duplicados antes de inflar, wrapper, límites 1 GiB/20k entradas/4 GiB inflado por dep in-memory, destino `imports/<slug>-<hash>` sin pisar); id determinístico GUID, duplicado por ruta/source-archive/origen+platform, persistencia atómica `instance.json`, host pliega records/cards/covers. Queda: drag-and-drop sin API en `ui`, Epic/Microsoft reales en Windows sin verificar | `services/import_instance.blood`, `gui/home.blood`, `gui/main.blood` | drag-and-drop (toolchain) |
| 5 | **Acciones Detail/Settings ruteadas (vía AC)**: Import DLCs (selección+método en el efecto, payload provisionado lazy vía AB o legacy tools/cache, `payload_unavailable` honesto si la provisión falla, persistencia de flags), deploy/uninstall emulador (option id, switch preservando DLC como CLI), scan prerequisites (walk acotado + lista en tab), OpenFolder (explorer/xdg-open/open), FindSimilar→Explore, CopyLogs→clipboard por stdin (texto scrubbeado del log de Home), LaunchAdditional→segundo intent supervisado; Settings `clear_cache`/download-dir (picker→`SetDownloadDirectory`+persist)/api-keys (editor personal Advanced)/download-server (notice localizado) sin ids crudos. Queda: clipboard/opener reales por plataforma y provisión de payloads en vivo sin verificar | `gui/detail.blood`, `gui/home.blood`, `gui/main.blood`, `services/emulator_dlc.blood` | verificación plataforma |
| 6 | ~~**CLI: 14 comandos `not_ported`**~~ cerrado en vía AD: `instances clone\|delete\|import\|create\|update` (clone parchea el JSON almacenado con id/nombre nuevos y playtime reseteado; delete con `--yes`/`--delete-files` y guardas home/raíz; import carpeta/ZIP vía `import_instance` con overrides; create NotInstalled con dedupe por appId; update byte-preserving), `catalog suggest` local, `metadata`/`dlc` appdetails en vivo + local, `events` secciones featured de la tienda, `tags` conteos locales + diccionario Steam (`services/catalog_online.blood`), `refix show` (INI con SteamId redactado), `check-update`/`releases`/`update-outdated` (refresh de suite + redeploy por instancia). REPL interactivo (`json on\|off`, `exit`/`quit`, comillas) y `--depotdownloader` reenviando argv al motor sidecar (sin engine, `not_ported` honesto; auth cuenta cableada en vía AS y QR en vía AV). Paridad mods GUI↔CLI: `mods search --provider` (4 proveedores), `mods install-online`, `mods manual` (nxm por stdin/env) y grupo `modpack list\|create\|apply\|default\|delete\|import\|export`, todo tras gate BLU con claves personal>env>bundled resueltas en el entry. `docs/CLI.md` reescrito contra el dispatch real. Queda: verificación en vivo (appdetails/tags/events/releases y providers con claves reales) y snapshot del REPL sin refresco entre comandos | `cli.blood`, `main.blood`, `services/catalog_online.blood`, `docs/CLI.md` | verificación |
| 7 | ~~**Módulos puros sin caller / ratings / perfiles / loaders**~~ cerrado en vía AI: ratings de comunidad reales (`services/community_ratings`: store local + snapshot semanal mergeado como .NET, ranking con gate de 10 votos, `emulator options` con `ratingsPorted:true` y `ratingsAvailable` honesto offline, voto GUI works/doesn't-work local-first + POST best-effort con dedupe 24 h y circuit breaker persistido, base env sobre bundled `emulatorRatingsUrl` nunca logueada); perfiles/saves ReFix con raíz confirmada contra .NET (`%APPDATA%\ReFix`, Linux `~/.config/ReFix`), executor de `SuitePlan` filesystem transaccional con journal/rollback y externos Windows declarativos que bloquean si son fatales sin reporte, API por instancia y CLI `refix profiles|profile-create|profile-activate|profile-import`; loaders BepInEx/UE4SS instalables/desinstalables tras gate BLU en servicio, CLI `mods loader-releases|loader-install|loader-uninstall` y botones en tab Mods, destino por engine fiel a .NET, ZIP confinado con rollback, mods/config preservados, manifiesto propio y SHA-256 verificado cuando GitHub publica digest (sin digest se declara `digestVerified:false`). Queda: runner externo Windows (Steamless/Cecil/firewall), verificación en vivo (voto real, descarga loader real, Windows/arm64); toggle/versión de loader, progreso/logros por perfil y `sync.ini` cerrados en vía AK | `services/community_ratings.blood`, `services/refix_suite.blood`, `services/emulator_dlc.blood`, `services/host_mods.blood`, `cli.blood`, `gui/detail.blood`, `gui/main.blood` | verificación |
| 8 | **Verificación que falta, no código**: build+run Windows/arm64, runtime WebView2/WebKitGTK real (embedding bloqueado por `ui` sin HWND), gamepad en hardware, BLU/claves/búsquedas con claves reales, auth Steam/Workshop depot/branch protegida/QR reales (vías AS+AV), paridad pixel/animaciones BLU | matriz de plataformas | CI de Valen + su prueba física; código 1 slice por plataforma |

### Gaps chicos conocidos (<1 slice, sin cerrar acá)

Actualizado en la auditoría vía AL (2027-01-01, sobre `c48b0ec`):
salieron de esta lista `prerequisites check` solo-Linux (scan real
Windows/Linux desde AF-1), AddInstance sin guard de duplicado
(existe) y tab Logs sin poblar (se puebla con efectos/webview).
Vigentes: botones Play/Kill de card actúan sobre la card enfocada y
no la clickeada; `ToggleLanguage` del sidebar y toggles de Explore
no persisten; `engine detect` pasa `empty_facts()` (nunca lee
PE/Unity de disco; hay parser PE sin caller en `refix_suite`);
playtime sin checkpoint de 60 s (`commit_playtime` sin caller
productivo) y `lastPlayedAt` con hora de arranque
(`now_unix` congelado al iniciar el proceso); `already_running:
false` hardcodeado (`--allow-multiple` decorativo); shortcuts CLI `--desktop/--start-menu` siguen
`lnk_not_ported` aunque la GUI ya crea `.desktop`/`.lnk` (el `.lnk`
de GUI apunta al exe del juego, sin playtime); marker `.portable`
no mueve los datos junto al exe (sigue `%APPDATA%`); smoke de
`package-blood` no detecta GUI/webview compilados fuera (falta
wgpu/WebKitGTK en el workflow y `-RequireWebView2Loader` en
Windows; el job Windows tampoco corre lint y
`blood-migration.yml` solo dispara en push a `feat/blood-migration`);
exe portable Windows en minúscula (`bluestar.exe`) contra el nombre
canónico `BlueStar.exe` del diseño; runners `ubuntu-latest`
flotantes en catalog/community contra pineados en el resto;
licencias: el portable no incluye avisos de las deps Blood
enlazadas (ui/bsqlite/http/zip/tls.awslc) ni de los crates Rust más
allá del GPL-3 del motor; headers de código obsoletos en
`platform/webview.blood`, `gui/bigpicture.blood`, `gui/main.blood` y
`gui/settings.blood` (declaran brechas ya cerradas).

### Lista final honesta (auditoría vía AL, actualizada vías AX/BA/BB/BC/BD)

Lo que queda, sin maquillar, tras la integración AS+AT+AU sobre
`52f8d4d` (entradas 61-63: auth con cuenta/Workshop depot/branch
protegida, GUI kit con hover/pressed/Play aqua/animaciones y
artwork completo + rename de perfil; 86 comandos CLI agrupados
(+3 meta), 2.209 claves i18n ×2, toolchain Blood 0.0.29;
suite 756/756, entrada 64). Vías AV/AW/AX (entradas 65-67,
sobre `9b3d210`): login QR, delete de perfil GUI+CLI con
campos enmascarados y notices del host por i18n, y release
prep (notas borrador + checklist de corte, sin publicar);
87 comandos, 2.230 claves ×2, suite 758/758. Vías AY/AZ/BA
(entradas 69-71, sobre la integración AV+AW+AX `d8683c3`):
superficie GUI de login Steam (panel en Settings → Advanced
con QR en canvas, logout y estado de sesión; tarea auth propia
fuera del executor, cancelación al cerrar), notices de
servicios/host por i18n y README raíz en dos tiempos (frente
estable v1.9.1 + sección Blood preview sin descargas ni
paridad prometidas, Import DLCs con disclaimer y mods BLU
corregidos también en el frente estable) con wgpu-native
pineado en CI (asset aarch64 pineado, `--install-only`,
`--require-wgpu`, smoke con `wgpu_lib_packaged=1` + DT_NEEDED;
pins del motor a `3a53a3d` en los 4 workflows); notices con
args estructurados (detalle localizado launch/download/import,
entrada 73); 2.566 claves ×2, suite 761/761. Vías BB/BC/BD
(entradas 73-75, sobre `2e9f2c8`): notices con args
estructurados, paridad visual profunda contra XAML WPF y
font/effect de tema con botones secundarios tematizados;
87 comandos, 2.566 claves ×2, suite 761/761 (integración
entrada 76). Los «gaps chicos» de arriba
(Play/Kill sobre la card enfocada, ToggleLanguage sin persistir,
`engine detect` con facts vacíos, playtime sin checkpoint,
`already_running` fijo, `--desktop` CLI `lnk_not_ported`,
`.portable` sin mover datos, exe portable en minúscula,
licencias de dependencias, smoke de `package-blood` sin
WebKitGTK/`-RequireWebView2Loader` en Windows —la parte wgpu
cerró en vía BA—) siguen vigentes y forman parte de
esta lista aunque no se repitan ítem por ítem.

1. **Verificación real** (el bloque grande): build+run Windows x64
   y Linux arm64, WebView2/WebKitGTK real, gamepad en hardware,
   BLU/claves/búsquedas con claves reales, Inno compilado en
   Windows, DPAPI/cookies/`.lnk`/update apply en Windows, paridad
   pixel, click de protocolos `nxm://`/`bluestar://` desde el
   navegador (con la app cerrada y abierta), power
   action/telemetría/hardware en vivo, providers de manifests con
   claves reales. Checklist listo en
   `docs/WINDOWS_TEST_CHECKLIST.md`; CI diseñada sin activar en
   `docs/ci/` (desde vía BA los jobs Linux instalan wgpu-native
   pineado y el portable exige `wgpu_lib_packaged=1`, pero CI
   real todavía no corrió: verificarlo en la primera corrida,
   en especial arm64).
2. **Protocolos `nxm://`/`bluestar://`**: handler en el entry
   (vía AM, entrada 55), registro completo e IPC single-instance
   cerrados en vía AP (entrada 57): los cuatro schemes
   (`nxm`/`vortex`/`nxm-protocol`/`bluestar`) en Inno HKA,
   `.desktop` y auto-registro al abrir la GUI (HKCU vía shim
   `bs_protocol_*` en Windows, `.desktop` de usuario + `xdg-mime`
   en Linux, opt-out `BLUESTAR_NO_PROTOCOL_REGISTRATION=1`); con
   la GUI viva, un segundo proceso reenvía el enlace por el shim
   `bs_ipc_*` (mutex + pipe dúplex `BlueStar_Blood_Ipc` en
   Windows, flock + unix socket en Linux, nombres propios, ack
   al encolar, token solo en memoria) y sale; sin ack cae al
   arranque en frío. Queda verificación real: click desde
   navegador en Windows y Linux, app cerrada y abierta, y traer
   la ventana al frente (sin raise: el kit `ui` no lo expone).
   Residuales: `InstanceChangedMessage` del launch headless .NET
   sin equivalente, MSIX solo declara `bluestar`. La captura
   `nxm` dentro del panel Nexus ya funcionaba.
3. **Motor de depots** (vía AS, entrada 61): cuenta Steam
   (`steamAccount` solo username, password/token/Guard del
   motor), Workshop depot por sidecar tras gate BLU y branch
   protegida con password por job en ambos motores. QR
   implementado en vía AV (entrada 65): begin/poll HTTP propio
   del motor + `steam login --qr` streaming en BlueStar, y
   superficie GUI en vía AY (entrada 69): panel Steam account
   en Settings → Advanced (estado anónimo/configurada + sesión
   guardada, login QR pintado desde el `qr_ascii` del motor en
   canvas blanco/negro con rotación y fallback URL, cancelar,
   logout y check de sesión; tarea auth fork propia para no
   frenar descargas/launches, cuenta persistida solo tras
   confirmación del motor con token guardado y propagada al
   pump sin reiniciar).
   Queda: captcha de login con contraseña sin respuesta
   posible (el protocolo no trae gid ni campo; exit 5
   sugiriendo QR), FFI cuenta/Workshop ya
   expuesto por el motor (`feat/rust-rewrite` `3a53a3d` con QR;
   ojo: `steam login|logout|status` exige el programa sidecar,
   el FFI no expone login/logout;
   motor viejo responde exit 4, nunca baja anónimo en
   silencio), campo
   de password de branch enmascarado al tipear desde vía AW
   (entrada 66; caret/undo degradados al insertar en el medio),
   manifest v4/delta y verificación real con
   cuenta/branch/Workshop de Valen.
4. **Executor SuitePlan y huérfanas** (cerrado en vía AN,
   entrada 53): el executor es alcanzable por CLI
   `refix suite-deploy`/`suite-uninstall` con journal AK e
   install manifest registrado (externos Windows siguen
   declarativos: fatales bloquean, warning quedan
   `pendingExternal`, nada se ejecuta ni se reclama; manifest
   self-pinned, no del publisher; host GUI sigue con el deploy
   reducido). Superficie para `validate_api_key`,
   `uninstall_fix_layer`, `pump_clear_completed/history` (+
   resume-all), artwork grid local y demás nombradas;
   `run_session` dado de baja como duplicado del supervisor
   (rescatado `wineserver -k`). Quedan huérfanas menores sin
   superficie (constructores de diálogos sin flujo, helpers
   puros testeados, queue de `host_mods`, ratings). La descarga
   de artwork desde CDN Steam cerró en vía AQ (entrada 58) y el
   contrato completo en vía AU (entrada 63): PICS por el espejo
   `api.steamcmd.net` (sin SteamCMD binario, como .NET), icono
   `clienticon`, variantes `_2x`, 5 hosts en orden .NET, caché
   canónica `instances/<id>/artworks/` con companions
   `instance_banner`/`instance_logo`, y un solo orquestador
   (`deploy_shortcut_artwork`) para CLI, executor GUI y
   post-paso de instalación. Residuales AU: sin extracción de
   icono del exe ni conversión custom→ICO, sin crop/validación
   de dimensiones de artwork custom, borrar un slot no limpia
   la grid (paridad .NET) y delete de perfil sigue sin
   superficie (rename GUI+CLI sí, vía AU).
5. **Settings sin consumidor** (cerrado en vía AN, entrada
   53): los 7 settings tienen consumidor real (pump pausa al
   jugar/power action con cuenta regresiva cancelable/cleanup
   de depots, startup check de requisitos, telemetría opt-in,
   debug system con log y reporte, comparación de hardware en
   Detail). Brechas declaradas: endpoint de telemetría
   supuesto sobre el worker de ratings, hardware solo RAM en
   Linux (resto desconocido, nunca inventado), power sin
   verificar en Windows real.
6. ~~**CLI sin paridad total de instalación con la GUI**~~
   cerrado en vía AO,
   entrada 54: `downloads start` orquesta manifest
   providers para pines instalados (sidecar), rechaza rama no
   pública sin FFI, descarga depots de DLC del plan pendiente y
   corre los post-pasos al completar (`postSteps` en la salida;
   `pendingInstallPrerequisites` persiste la intención de
   prerrequisitos entre procesos); `instances create` resuelve
   depots por providers (Lua→DepotBox→Hubcap, best-effort,
   sana existentes sin depots); `dlc install --dlcs
   all|none|<ids>` con selección efectiva en list/status;
   `instances launch --profile <id>` activa el perfil antes del
   spawn. Perfiles ReFix con superficie GUI desde vía AQ
   (entrada 58), rename GUI+CLI desde vía AU (entrada 63) y
   delete GUI+CLI desde vía AW (entrada 66, con confirmación y
   rechazo si profiles.ini/saves.ini aún lo referencian).
   Queda: contents sin metadata no preselecciona
   y verificación en vivo con claves reales.
7. ~~**Descargas directas sin segmentado ni streaming**~~ cerrado
   en vía AR, entrada 59: segmentado 4 conexiones/8 MiB con
   offsets persistidos y fallback single-stream, SHA-256 por
   chunks y extracción entrywise a staging en updates. Queda:
   cola activa solo en memoria (paridad .NET), ZIP/tar.gz leen la
   imagen del archivo en RAM (sin lector file-backed en `pkg/zip`),
   mods/fixes despliegan whole-buffer, RAR/7z depende de
   extractor del sistema, y el segmentado drena interleaved en
   un hilo (no hilos OS; sin speedup prometido ni verificado en
   red real).
8. ~~**Dependencias Thunderstore no instaladas**~~ cerrado en vía
   AR, entrada 59: resolución contra el catálogo de comunidad,
   deps primero, pin ya instalado se saltea, ciclo/missing falla
   antes de descargar. Queda: si una dep falla a mitad, las ya
   instaladas quedan (reintento resume del ledger); Nexus manual
   `nxm` por stdin/env convive con el handler
   `nxm://` del entry (vía AM). Loader toggle/versión, progreso/logros por
   perfil + `sync.ini` y clave DepotBox personal cerrados en vía
   AK (quedan: versión de loader preexistente desconocida por
   diseño, pump toma la clave al reiniciar; progreso con
   superficie GUI desde vía AQ).
9. **GUI**: hover/pressed + Play aqua, iconos stroke, tema
   (border/skin/effect/floating/bottom) y `animations_enabled`
   consumidos desde vía AT (entrada 62); font de estilo, fondo
   por efecto (gradiente por familia + franja de patrón canvas),
   switch tematizado y botones secundarios/`ui.kit.button`
   tematizados desde vía BD (entrada 75); paridad visual
   profunda contra XAML WPF desde vía BB (entrada 74: tokens de
   botón, `compact_button`, shell/Settings/Detail/Explore/
   BigPicture medidos). Queda: cards con artwork inset (WPF
   flush), Home sin carrusel/scroll de página, Explore sin panel
   de filtros 296, Settings sin expanders 2 columnas,
   BigPicture sin backdrop full-bleed ni tiles overlay y sin
   consumir font/effect BD en su render, diálogos/toasts del kit
   sin geometría propia, badges/callouts/dialog `.Dark`,
   toggles/tiles visuales de Settings, familia tipográfica real (el kit
   0.0.29 solo expone slots de peso/mono: el trait mapea a
   mono/peso/tamaño, no a una familia), drag-and-drop de
   archivos del SO sin API en `ui`, embedding WebView bloqueado
   sin HWND, raise de ventana sin API. Login Steam GUI cerrado
   en vía AY (entrada 69); queda su escaneo real en hardware.
10. **Decisiones de Valen**: activar CI, firma/MSIX/Store, BLU en
    Linux, clave bundleada embebida, corte de catálogo/community
    a los workflows Blood, versión/canal de la release Blood e
    inversión del README al frente Blood en el corte (vía BA lo
    dejó en dos tiempos). (Blood v0.0.29 adoptado en vía AJ.)

### Depende de Valen

Activar workflows (copiar `docs/ci/*.yml` a `.github/workflows/`;
catalog/community encienden publicación automática y necesitan
secrets + apagar el equivalente .NET), prueba Windows real
(build+run, `dumpbin`, portable/Setup, update in-place), claves
reales (BLU, Nexus/Workshop, keyring/DPAPI), firma de código, y
decisiones: Store/MSIX, BLU en Linux
(hoy `None` por paridad .NET: mods inutilizables en Linux), clave
bundleada embebida por packaging.

## Bug install→ready: causa raíz

`GameInstance` es un record inmutable sin `INotifyPropertyChanged`:
cada vista guarda un snapshot y, si no lo reemplaza, muestra el
estado viejo para siempre. Cadena verificada por lectura de código:

1. `MainViewModel.ApplyVisibleRecentShortcuts` sincroniza la sidebar
   comparando solo `Id/Name/NavLogoUrl`, sin `Status` ni depots: el
   shortcut conserva el snapshot `NotInstalled` pre-descarga y abrirlo
   pasa ese objeto al detalle, que nunca re-lee de disco. Mismo patrón
   en command palette, historial de Downloads (retry) e `IsInLibrary`
   de BigPicture. Reiniciar re-lee disco y «se arregla».
2. Handlers async sin guarda de secuencia en Detail/Library/BigPicture
   pueden terminar fuera de orden y restaurar el snapshot viejo.
3. `InstanceManager` invoca `InstancesChanged` dentro del `try` y el
   `catch` libera el semáforo de nuevo (`SemaphoreFullException`); un
   handler que lanza corta la cadena multicast para los demás.
4. `DownloadQueueManager` marca `Completed` fuera del hilo UI y
   remueve el job: desaparece el fallback y queda el snapshot viejo.
5. Browse/Explore y el head Linux no escuchan `InstancesChanged`.
6. Cancelar una instalación nueva puede dejar `Ready` sin archivos
   (`InstalledManifestMap` se guarda antes de descargar).

Fix en el código .NET de esta rama: evento `InstancesChanged` aislado
por suscriptor y lock liberado una sola vez (`InstanceManager`),
snapshot viejo no degrada un `Ready` persistido, match de sidebar con
`Status`/depots, re-lectura del registro persistido al cargar el
detalle, guardas de secuencia en Detail/Library/BigPicture, retry de
Downloads desde el registro persistido, suscripción en el head Linux
y cancelación de instalación nueva nunca `Ready` sin depots. Test de
regresión: `tests/BlueStar.Infrastructure.Tests/InstanceInstallStateRefreshTests.cs`.
**Verificado en la VM el 2026-12-30** (Valen autorizó compilar/testear
.NET pese al aviso del chequeo de riesgo sobre el submódulo
DepotDownloader): SDK 10.0.405 oficial (SHA-512 verificado contra
release-metadata de Microsoft). Compilan en Linux x64 Core,
DepotDownloaderMod (net8.0), Infrastructure, CatalogBuilder y
BlueStar.Linux con 0 warnings; BlueStar.App (WPF) da `NETSDK1100` sin
propiedad extra y compila con `/p:EnableWindowsTargeting=true`
(incluidos los 5 ViewModels del fix, 1 warning CS8602 preexistente).
`dotnet test` se cuelga en esta VM: testhost intenta conectar a
127.0.0.1 y la intercepción de red lo deriva al proxy de egress; los
tests corrieron con un runner propio que invoca los mismos métodos
[Fact]/[Theory] compilados. Resultados: regresión
`InstanceInstallStateRefreshTests` 2/2; Infrastructure relevante
(Instance/Download/Depot) 192 pass / 2 fail / 1 skip de 195; suite
Infrastructure 887/4/9 de 900; suite Core 277/0/5 de 282. Las 4
fallas son de entorno (loopback TCP bloqueado ×2, pipeline en vivo sin
clave de depot local, dependencia de CWD del runner), ninguna del
fix, y no hizo falta tocar ningún archivo del fix. App.Tests compila
pero no corre en Linux (WPF). Dato: el `global.json` del repo es
inválido (`rollForward` sin `sdk/version`) y el SDK lo ignora. La
misma semántica está portada y verificada en Blood
(`blood/src/core/instances.blood`, dentro de los 46/46).
Browse/Explore sigue sin estado de instalación en su modelo
(`SearchResult`): no se inventó un badge; queda como brecha de GUI.

## Reglas de producto que la migración preserva

- CLI con paridad de gestión de la GUI, incluida BLU; código de
  activación por stdin o `BLUESTAR_BLU_CODE`, nunca como argumento.
- Mods = característica de la membresía BLU, gate en la capa de
  servicios (no solo UI/CLI): sin BLU activo, `blu_required`.
- «Import DLCs / Importar DLCs» con su disclaimer (importar solo DLC
  adquiridos; los desarrolladores no se hacen responsables del mal uso).
- Scripts de deploy/desinstalador/DLC sin script de shortcuts ni
  elevación, Windows+Linux, operaciones entrelazadas en cualquier orden.
- Docs del CLI en inglés, completas y sin relleno.

## blood-anything

Gate de ports (analyze/record/replay/diff/gate). **0.5.0 pineado y
verificado como vigente** el 2026-12-30 (npm `dist-tags.latest` y
último release de GitHub, con OK explícito de Valen pese al aviso del
chequeo de riesgo). Hallazgo: la vía npm está rota — los paquetes de
plataforma (`blood-anything-linux-x64`, etc.) dan 404, nunca se
publicaron; el launcher instala pero no encuentra binario. La
instalación efectiva es el binario oficial del release v0.5.0,
verificado contra su `SHA256SUMS`. `doctor` verde con Blood 0.0.28 y
clang 23. `analyze` sobre copia de `main` 702f6b4: 842 escaneados,
595 archivos, 176.947 líneas (C# 168.070, PowerShell 7.882, Shell
975, C 20), 399 riesgos contados sin detalle y solo 7 dependencias
internas resueltas: sirve como censo, no como orden de migración (el
ranking es «archivos chicos primero»). Gate CLI stdio (6 casos
deterministas: version/help/doctor JSON y humano, desconocido exit 2,
`not_ported` exit 1): `diff` 6/6, canary 6/6+6/6, **gate PASS**
(replay 6/6, differential 16/16 seed 42). Límites honestos: el
oráculo grabado es el propio binario Blood, no el CLI .NET (prueba
mecánica/estabilidad, no paridad; re-grabar contra .NET cuando el
CLI de lectura exista), el gate solo inspecciona `src/port.blood`
(salta los tests del layout multi-módulo) y stderr no se compara.

## Orden de slices

1. Toolchain pineado + smoke ✅ verificado (VM Linux x64).
2. Este mapa de paridad.
3. Fix install→ready en .NET + test ✅ verificado en VM Linux x64
   (regresión 2/2; ver sección del bug).
4. Scaffold `blood/` + dominio puro ✅ verificado: 12 archivos,
   2.601 líneas, `blood check` ok, `blood test` 46/46, `blood lint`
   exit 0 (3 advice), build Linux x64 corrido; IR linux-arm64 y
   windows-x64 emitidos (link cross sin sysroot/SDK en la VM).
5. CI Linux x64/arm64 + Windows x64 experimental
   (YAML en `docs/ci/`, pendiente de mover a `.github/workflows/`).
6. Storage JSON compatible (instancias/settings/mods, solo lectura) +
   CLI de lectura real ✅ verificado (2026-12-30): `blood test` 69/69,
   gate con oráculo .NET PASS (diff 15/15 byte a byte, JSON 13/13),
   IR linux-arm64/windows-x64 ok. Brechas: sin escritura de storage,
   settings portable/migraciones no portadas, `mods.json` leído pero
   sin comando hasta portar gate BLU + mod manager.
7. Catálogo SQLite (`bsqlite`) + generador CatalogBuilder ✅ verificado (2026-12-30): compatibilidad SQLite en ambos sentidos, `blood test` 91/91, gate lector 21/21 y generador 24/24 contra oráculo .NET, IR linux-arm64/windows-x64. Brechas: ingesta/enriquecimiento/PICS/community-stats en vivo (slice HTTP/Steam), `package.lock` de bsqlite pendiente (fetch `.Blood` timeout en VM; verificación con vendor exacto v0.0.28 en scratch), zstd sin nivel (+6% en fixture). Workflows del generador en `docs/ci/` sin activar.
8. HTTP/proveedores de manifests + cola de descargas sin motor ✅ verificado (2026-12-30): cola pura + proveedores/parsers + transporte `pkg/http` + historial persistido + CLI downloads, `blood test` 140/140, gate CLI contra oráculo .NET 14/14, IR linux-arm64/windows-x64. Ingesta HTTP pura del generador (GetAppList/GetItems/appdetails/community-stats/GitHub releases) como builders+parsers con fixtures. Brechas: ejecución `downloads start` (motor/runner), TLS auditado (`tls.awslc` sin probar), PICS/SteamKit2, `package.lock` http/tls pendiente como el de bsqlite.
9. Motor de depots: decisión tomada por Valen (2026-12-30):
   reimplementar en Rust GPL-3.0-or-later en
   `Coronitaa/DepotDownloaderMod` (`feat/rust-rewrite`), por
   inestabilidad/consumo/procesos no liberados del motor actual.
   9a ✅ verificado (2026-12-30): runner DirectHttp/archivos
   (`blood/src/downloads/runner.blood`, `downloads start` real para
   DirectArchive, pausa=cancelar con `.part`, resume con Range,
   validación tamaño+SHA-256, Zip-Slip, historial persistido,
   instancia Ready en el store; e2e loopback 28/28, `blood test`
   148/148). TLS `tls.awslc` verificado en linux-x64 contra servidor
   local (fail-closed, CA propia, SAN; GET público sin verificar por
   egress interceptado de la VM). `package.lock` generado y commiteado
   (7 deps incl. `zip`, grants transitivos de `http` agregados;
   `--frozen check` + test 148/148 con deps fetched reales, ya sin
   vendor de scratch). Motor Rust v0.1 en el repo de Valen (ver fila
   DepotDownloader). Brechas: Ready sin persistir en `instance.json`
   (writer byte-compatible), runner aún con `tls.Unaudited`, sin
   camino segmentado 4 conexiones, capa CM del motor Rust, CI
   arm64/Windows e integración Blood↔Rust.
   9b ✅ verificado (2026-12-30): wiring TLS a `tls.awslc`
   (fail-closed con binario real, package.lock 8 deps), writer
   `instance.json` byte-compatible con Ready persistido e
   `instancePersisted` real (gate .NET PASS, e2e 34/34), sidecar
   Blood↔Rust acotado (depot fixture 16 MiB en 0,63 s, RSS pico
   32,7 MiB, cancel/resume, timeout+kill garantizado, padre
   muerto sin huérfano, e2e 22/22; `blood test` 157/157, cargo
   test 4/4) y spike CM con recomendación aurelia GPL-3 tras
   adaptador propio (mock 4/4).
   9c ✅ verificado (2026-12-30, con aprobación explícita de Valen
   para compilar/probar aurelia e integrar en el árbol Rust):
   capa CM anónima integrada en el motor Rust (feature `cm`,
   adaptador propio, CONNECT tras proxy, retry rotando CM) y
   sidecar Blood sin manifest obligatorio; Spacewar 480/481 en
   vivo de punta a punta por CLI Rust (RSS 20 MiB, cancel+resume,
   validate 8/8 reusados) y por BlueStar Blood solo con
   `BLUESTAR_DEPOT_ENGINE` (Ready persistido, 4,5 s, sin
   residuales); `blood test` 159/159, cargo test 8/8, licencias
   del lock final limpias. Brechas: auth con cuenta/QR/2FA,
   Workshop, branch protegida, manifest v4/delta, FFI
   Blood↔Rust, camino segmentado, CI arm64/Windows (aws-lc-sys
   del árbol CM sin probar en esos targets), writer general de
   storage/settings.
10. Slice 10 integrado A+B (2026-12-30): mods/ReFix/Import
    DLCs/shortcuts/launcher sobre archivos (vía A,
    `feat/blood-migration`) + launcher/Proton/Steam/prerequisitos
    (vía B, `feat/blood-track-launcher`, con OK explícito de Valen
    para ese árbol). Vía A ✅ verificado: gate BLU offline + mods
    local con ledger, deploy/switch/uninstall emulador reducido e
    Import DLCs nativo/ini con secuencias entrelazadas, VDF binario
    con upsert/playtime, launcher plan+sesión; CLI conectado
    (emulator/dlc/mods/blu/shortcuts/launch/kill) con --yes/--dry-run.
    `blood test` 243/243 en vía A (1 flaky de timing del launcher bajo
    contención, pasa aislado). Gate CLI vs oráculo .NET en fixture:
    12 comandos, exits/códigos/campos núcleo idénticos; Blood agrega
    campos aditivos (slotLost/actions/notes/payloadAvailable) y
    ordena emulator options canónico vs ranking .NET. Vía B ✅:
    sesión+supervisor Linux, Compat puro, parsers Steam local,
    engine/prerequisitos puros, CLI launch/kill/engine/prerequisites.
    Brechas restantes de ambas en las filas del mapa: orquestación
    suite completa, perfiles/saves, online mods/Workshop, loaders,
    .lnk/registry Windows, machine-id BLU Windows, cableado
    Compat/Proton y Steam URL en launch, adopción Windows por main
    module, kill interactivo entre procesos, sesión/token Steam,
    doctor Steam, hechos reales de prerequisitos/redistribuibles.
    Integración A+B ✅ verificada (2026-12-30, con OK explícito de
    Valen): merge de `feat/blood-track-launcher` sobre
    `feat/blood-migration` conservando plan/anti-loop y CLI de A con
    supervisor/adopción y engine/prerequisitos de B, CLI único sin
    duplicados; `blood check` ok, `blood test` 278/278,
    `blood lint` exit 0 (warnings clone_in_loop de B corregidos en
    código), IR linux-arm64 257 shards y windows-x64 258 shards.
    Brecha nueva nombrada: el supervisor no drena stdout/stderr
    durante la sesión (juego verboso puede bloquearse en el pipe) ni
    hace stop_wineserver al matar; `services.launcher.run_session`
    queda como máquina paralela sin uso desde CLI.
10b. Vía F ✅ (2026-12-31, `feat/blood-track-online`, con OK
    explícito de Valen): mods online (Thunderstore/CurseForge/
    Nexus/Workshop metadata+CDN/loaders/claves/modpacks/
    GameModPathResolver reducido) con gate BLU y CLI search/
    communities/workshop reales; suite ReFix como SuitePlan
    tipado + detect puro + manifiesto payload SHA-256 +
    perfiles/saves UTF-16/ZIP transaccionales; catálogo en vivo
    cableado (GetAppList/GetItems/community-stats) con corrida
    temporal sin publicar. `blood check` ok, `blood test`
    334/334, `blood lint` exit 0, IR linux-arm64 260 shards.
    Brechas: PICS (decisión de Valen), Workshop depot/SteamCMD,
    pasos externos Windows sin ejecutar, red en vivo de la VM
    bloqueada para enriquecimiento/lecturas públicas (DNS fake-IP
    198.18/15 rechazado por allow_private_ips:false del builder;
    curl al mismo endpoint dio 200: relajar la política es
    decisión de seguridad no tomada, en CI con DNS público
    debería andar). Riesgo extra Workshop: el transporte manda
    body POST como JSON y GetPublishedFileDetails espera
    form-encoded; sin confirmar hasta egress real o body
    form/texto en el transporte.
10c. Vía E ✅ (2026-12-31, `feat/blood-track-settings`): writer
    settings.json byte-compatible + migraciones + CLI get/set,
    apariencia BLU como datos, i18n 2202×2 paridad total,
    secretos keyring/AEAD/bluestar.dat, updates check real.
    `blood test` 312/312, lint 0, IR arm64/windows.
    Integración D+E+F ✅ verificada (2026-12-31, con OK explícito
    de Valen): merges D (spike GUI) + E + F sobre
    `feat/blood-migration`; solapes cli.blood (E/F: quedan
    no-portados solo refix/blu verify) y mapa (filas de las tres
    vías conservadas). `blood check` ok, `blood test` 371/372
    en corrida entera con 1 flaky de timing del launcher que
    pasa aislado 1/1 (372 tests totales), `blood lint` exit 0,
    IR linux-arm64 274 shards y windows-x64 275 shards.
11. GUI/BigPicture: spike vía D verificado headless (Home + Horizon,
    4/4 FakeShell, suite 282/282, binario 1,18 MB, IR arm64/windows).
    Siguiente evidencia necesaria: render real con wgpu-native v29 en
    Linux con GPU/display y build+run Windows; gamepad por FFI.
    Estimación funcional 32–47 slices. Vía G: Home+Library reales +
    empaquetado wgpu Linux resuelto (387/387). WebView2: decisión de
    Valen de mantenerlo vía puente FFI por plataforma (descartados
    híbrido navegador externo y CEF); diseño futuro de la GUI. Vía I: 5 layouts BigPicture + OSK + power menu en `ui` (FakeShell) y gamepad físico evdev/XInput con máquina de estados .NET y adaptador evento→Msg; falta render real, build+run Windows y gamepad en hardware.

12. Vía H FFI+empaquetado ✅ (2026-12-31, `feat/blood-track-ffi-pack`
    + DepotDownloaderMod `feat/rust-track-ffi`): FFI Rust expone
    resolución CM anónima sin manifest local (evento `resolved`,
    exit 5 auth, branch_password solo en JSON en proceso, cancel
    durante resolución; cargo 65/65 con cm y 52/52 sin; e2e C
    Spacewar 481 completo + delta 8/8 reusados). Blood enlaza la
    librería (`downloads/depot_ffi.blood`, opt-in
    `BLUESTAR_DEPOT_FFI=1`, sidecar sigue default por aislamiento/
    kill garantizado; suite 377 con flaky launcher aislado ok;
    fixture FFI 0,13 s, Spacewar FFI 4,83 s RSS 27,7 MiB, cancel
    0,55 s). Empaquetado Linux x64 tar.gz+AppImage reproducibles
    verificados. Brechas: timeout/kill en proceso imposible en FFI
    (cooperativo), árbol limpio sin `blood/native/*.a` no enlaza
    (packaging debe producirla por target), Windows/arm64 solo IR,
    perfil release Rust OOM en VM (opt1 sin LTO), branch protegida
    FFI sin verificar en vivo.

13. Integración G+H+I ✅ (2026-12-31): merge de
    `feat/blood-track-gui-home` (a914ab7), `feat/blood-track-ffi-pack`
    (e71eaa6; motor en DepotDownloaderMod `feat/rust-track-ffi`
    04cbce1) y `feat/blood-track-gamepad` (f84d3c5) sobre
    `feat/blood-migration` (0c1bb2e). Solapes: mapa fusionado sin
    perder brechas y bloques `ffi:` de H/I unificados en
    `blood/package.blood` (símbolos ddm_* + XInputGetState, libs
    Windows con delay-load). Verificación del árbol integrado:
    `blood check` ok, `blood test` 420/420, `blood lint` exit 0
    (solo advices), IR linux-arm64 y windows-x64 275 shards c/u.
    Brechas: las de cada vía (GUI sin paridad visual ni executor,
    FFI opt-in con sidecar default y native/*.a por target,
    gamepad/render sin hardware ni build+run Windows/arm64).

14. Vía K paridad Home/portadas/executor (2026-12-31,
    `feat/blood-track-home-parity` sobre 5b88fc8): decoder PNG
    completo + JPEG baseline acotado en Blood puro
    (`gui/image_decode.blood`, límites anti-bomba, errores
    estructurados; progresivo/CMYK/12-bit = Unsupported honesto)
    y portadas reales desde banner custom/caché en disco en el
    entry GUI (descarga remota de portadas sigue brecha). Home/
    Library/Explore con shell tipo MainWindow (titlebar, rail/
    sidebar/barra según layout, pill BLU, saludo por hora, stats,
    banner de descarga, tarjetas con badge de origen/update,
    tema BLU gateado); divergencias: Explore con tarjetas
    locales, import/settings sin flujo, sin iconos vectoriales/
    hover/modales, banner sin % progreso. Executor GUI real:
    supervisor con adopción, playtime persistido byte-preserving,
    kill por presupuesto y primitiva de grupo, BLU resuelto en
    entry GUI, switch `--gui [--fixture]` en el entry del
    paquete. Evidencia: `blood check` ok, suite 436/437 (flaky
    launcher conocido, aislado 1/1), lint exit 0 solo advices.
    Brechas: sin botón Kill en Home, outcome al próximo mensaje,
    una sesión por vez, greeting_hour sin poblar desde host,
    arm64/Windows solo IR sin build+run.

15. Vía L Settings+Explore GUI (2026-12-31,
    `feat/blood-track-settings-gui` sobre ec1fe98): Settings real
    en `gui/settings.blood` (5 secciones agrupando los expanders
    XAML, toggles/ciclos con efectos estructurados sin IO,
    apariencia BLU gateada aplicada en vivo vía resolve_theme,
    idioma EN/ES) compuesta en `Screen.Settings`; Explore real en
    `gui/explore.blood` sobre filas CatalogApp del host (búsqueda
    nombre/developer/género/appId sin diacríticos, filtros
    género/NSFW/DRM, 11 sorts locales, grilla/lista, panel
    detalle, defaults desde settings). Host: filas desde catálogo
    local (top 200 reviews) o fixture, efectos drenados por el
    executor —persistencia settings con writer byte-preserving,
    alta de instancia Explore (record+card+instance.json),
    recarga de filas— y flags `--gui --settings|--explore`.
    Evidencia: check ok, suite 462/462, lint exit 0 (356 advice
    preexistentes), IR arm64/windows 278 shards, renders
    headless lavapipe de ambas pantallas exit 0. Brechas: online
    = host carga filas (store lists sin fetch propio), portadas
    Explore placeholder, API keys/BLU activación/cache como
    HostRequired, columnas modo .NET vs conteo Blood, sin
    modales ni paridad pixel, arm64/Windows solo IR.

16. Vía M diálogos/modales (2026-12-31,
    `0db05c0` sobre ec1fe98): sistema modal genérico en
    `gui/dialogs.blood` (pila como `ModalOverlay`,
    `ui.kit.dialog` con scrim/bloqueo/Esc/clic fuera, foco
    teclado+gamepad, i18n y tema; toasts propios con acción y
    cola cap 5/TTL) con variantes confirmación destructiva,
    import, activación BLU, disclaimer Import DLCs, errores,
    progreso de descarga, pickers como efecto host, install
    one-click reducido y elecciones, integradas en Home
    (import→fuente→picker, eliminar, gate de teclas de fondo)
    y Detail (install encola en la cola real, eliminar/
    desinstalar/mod con confirmación, disclaimer). Brechas:
    las de la fila Diálogos/modales del mapa (flujos import
    7–11, crear grupo, editores BLU, accesos, custom build,
    asociación, exportar, config/perfiles ReFix, navegador de
    mods, modpacks, ajustes UE4SS, install completo y
    superficies B1/B3/B5/B6/B8/B12; ejecución host de
    borrar/instalar/activar/picker nativo pendiente de
    cableado). Las páginas WebView2 tienda/mod (2–5) las
    cubre la vía N.

17. Vía N puente WebView2 (2026-12-31,
    `feat/blood-track-webview2` sobre ec1fe98): WebView2 se
    queda. Contrato/política Blood + shim C WebView2 COM
    (Windows) / WebKitGTK 6.0 (Linux) / stub honesto, GUI
    Detail store/workshop/nexus/mod page sustituyendo el stub
    `webview2_host_required`, gate BLU en superficies de mods,
    captura nxm sin token, sesión persistente en perfil
    compartido. Evidencia: check ok, suite 456/456, lint exit 0
    solo advices, IR linux-arm64/windows-x64 278 shards c/u,
    TU nativas compilan a stub en VM con 8 símbolos. Brechas:
    runtime real Windows/Linux sin verificar (sin SDK/headers
    en VM), embedding bloqueado por falta de HWND en `ui`
    (ventana propia del shim), cookie import DPAPI y ACL Fixed
    Runtime pendientes de packaging/prueba de Valen.

18. Integración L+M+N (2026-12-31, sobre ec1fe98): merge de
    Settings+Explore (L ab2a9b4), diálogos/modales (M
    0db05c0) y puente WebView2 (N ccd20e2). Solapes en
    gui/home, gui/detail, gui/main y mapa resueltos
    conservando las tres vías; idioma/tema de Settings ahora
    también llega a diálogos, Back desde Detail cierra el
    panel WebView. Evidencia del árbol integrado: check ok,
    suite 484/484, lint exit 0 solo advices, IR
    linux-arm64/windows-x64 278 shards c/u. Brechas: las de
    cada vía (runtime WebView2 sin verificar, embedding sin
    HWND, ejecución host de diálogos, Explore online por
    host, arm64/Windows solo IR).

19. Vía O cableado host + kill (2026-12-31,
    `feat/blood-track-host` sobre 88cd04a): canal de efectos
    Home/Detail→host (`host_effects`/`kill_log`/
    `detail_mutations` en el modelo, mailbox + `host_pump`/
    `apply_host_results` en `gui/main.blood`). Ejecutados en el
    host: delete_instance unlink/delete_all con guardas
    (id seguro, install_path no raíz/appData, no Running),
    uninstall_files, clear_cache (con manifiestos si checkbox),
    wipe_data (cache/settings/historial, instancias y juegos
    quedan), delete_mod y delete_modpack por sus servicios,
    install preparado y persistido (installPath/status/
    emulator/unlockedDlcIds, cola en Detail), picker nativo
    zenity/kdialog con respuesta `PickerPicked`, y mutaciones
    de Detail persistidas (campos record byte-preserving +
    `save_mod_ledger`). Kill real: flag compartido en el
    supervisor (`kill_box`, publica pid/adoptados), botón Kill
    en Home y Stop en Detail lo solicitan y el grupo entero se
    asienta sin residuales con playtime persistido.
    `greeting_hour` poblado desde el reloj del host
    (`date +%H`, 24 si no disponible) en ambos entries.
    Honestos sin servicio: activación BLU (sin endpoint/
    writer blu.lic/machine-id Windows; el código nunca se
    loguea ni se guarda), uninstall de mod loader, bulk
    delete (el diálogo no transporta ids), picker Windows.
    Evidencia: check ok, suite 486/486 (host pump + kill e2e
    nuevos), lint exit 0 solo advices, IR linux-arm64 y
    windows-x64 278 shards c/u.
20. Vía P superficies GUI (2026-12-31, sobre `88cd04a`,
    `feat/blood-track-surfaces`): command palette Ctrl+K con
    scoring WPF (exacto/prefijo/contiene/subtítulo/categoría/
    fuzzy, top 12 + búsqueda Explore), popups import/sort/
    grupos/filtros motor-estado/colour BLU, flyout de tareas,
    banner de actualización, toasts cap 3/TTL 20 s/tono
    Progress con tick del shell, grupos de sesión que filtran
    la biblioteca, install completo (ruta, emulador, depots
    base compatibles, DLC ninguno al abrir, Smoke/Cream +
    satélite forzar, disclaimer primera vez, versión
    Recomendada/Última/Custom con rama/build/manifiestos,
    identidad, accesos, prerrequisitos, avanzado, fixes) con
    `InstallPlan` aplicado al record (NotInstalled hasta
    completar) y cola real, modpacks crear/gestionar/aplicar/
    default/importar/exportar/borrar con gate BLU, navegador
    de mods nativo 4 proveedores con gate BLU y resultados
    host (`SetBrowserResults`), exportar instancia con INI
    editable y shortcuts Escritorio/Inicio/Steam como
    requests host estructurados. Divergencias deliberadas:
    bloqueo sin depots, DLC ninguno, depots con checkbox,
    espacio solo avisa, prerrequisitos `unavailable` no
    bloquean (plan host), grupos solo sesión como WPF.
    Evidencia VM: check ok, suite 511 tests (510/511 en
    corrida completa con 1 flaky de timing en launcher ajeno
    a P que pasa aislado 1/1; el fallo P previo corregido
    también 1/1), lint exit 0 con 405 advices, IR
    linux-arm64/windows-x64 277 shards c/u. Brechas:
    ejecución host de picker nativo, persistencia
    completa del plan/settings, modpack ZIP, búsqueda/
    instalación online desde GUI, export ZIP streaming,
    `.lnk`/artwork/restart Steam, update download/apply,
    presets/fixes/ramas/manifiestos conocidos y ejecutor de
    prerrequisitos; paridad pixel/animaciones BLU y
    build+run arm64/Windows siguen pendientes.

21. Vía Q Explore online (2026-12-31,
    `feat/blood-track-explore-online` sobre 88cd04a): store lists
    reales `popularnew`/`globaltopsellers`/`comingsoon` con el
    contrato .NET (search JSON `results_html`, sin `sort_by` para
    conservar ranking curado, timeout 12 s, cap 8 MiB, parseo de
    filas/tags/descriptores/plataformas/precio/reviews/release,
    merge con catálogo local sin perder orden, síntesis de filas
    ausentes y filtro `popularnew` de 365 días); `None` sigue
    siendo catálogo local. Fallo/429/403/HTML de rate limit cae al
    top local con aviso explícito y cooldown de 5 min para
    appdetails, nunca disfrazado de lista online. Host GUI:
    efectos con token/secuencia (solo la última carga/detalle se
    aplica), carga inicial según settings, polling Elm 250 ms,
    reactor estricto HTTPS sin IPs privadas en ambos entries GUI
    (sin relajar el builder ni copiar el reactor permisivo del
    CLI), portadas Explore/Home y screenshots de detalle
    descargadas a la caché compartida (`covers/<app_id>.jpg`,
    `screenshots/<app_id>-<i>.jpg`), validadas por magic +
    decoder PNG/JPEG acotado y aplicadas a slots `ui.ImageId`
    preasignados (48 portadas, 6 screenshots; Home reemplaza su
    slot existente). Appdetails ahora extrae capsule y screenshots
    (`path_full` > `path_thumbnail`) y alimenta developer/géneros/
    descripción/metadata de Explore e InstanceDetail. Workshop:
    `HttpRequestSpec.body_kind` explícito y transporte
    form/texto, cerrando el riesgo de la vía F —
    `GetPublishedFileDetails` viaja
    `application/x-www-form-urlencoded` con body texto, verificado
    en stub capturando headers/body/caps/timeout. Catálogo vivo:
    no se relajó seguridad ni se publicó nada; el generador sigue
    con reactor estricto y su corrida real queda para CI/dispatch
    de Valen. Lectura pública en vivo desde la VM con curl (no
    prueba del reactor Blood): las tres listas respondieron 200
    (`popularnew` total 413, `globaltopsellers` 6909,
    `comingsoon` 17385 en ese momento), appdetails 730 200 con 19
    screenshots y Workshop form POST 200 con 1 detalle/result 1.
    Brechas: egress Blood en VM puede seguir bloqueado por DNS
    fake-IP contra `allow_private_ips:false` (no verificado en
    vivo por GUI; stub sí), reemplazo directo `WindowHost.image`
    salta invalidación de ghosts de `Window.replace_image` hasta
    que `ui` exponga upload por comandos Elm, portadas más allá
    de las primeras 48/screenshots más allá de 6 no se suben,
    sin paginación/virtualización nueva, arm64/Windows solo IR
    sin build+run, y paridad visual WPF sigue pendiente.

22. Integración O+P+Q (2026-12-31, sobre 88cd04a): merge de
    cableado host + kill (O 970792d), superficies GUI (P
    b08a0b1) y Explore online/portadas (Q d5b339f). Solapes en
    gui/main, gui/home, gui/detail y este mapa resueltos
    conservando las tres vías: efectos host y mutaciones de
    Detail (O) coexisten con palette/popups/flyout/toasts/
    install/modpacks/navegador/exportar/shortcuts (P) y con
    store lists/portadas/screenshots/appdetails (Q);
    idioma/tema de Settings llega a diálogos y superficies
    (shell y Detail). Ajustes semánticos de la integración:
    la cadena SurfacesTick de toasts arranca también cuando
    aparece un toast sin flyout abierto ni tick previo (flag
    `surfaces_tick_armed`, una sola cadena, test nuevo), el
    import por picker de P encola el efecto host de O, y un
    kill que llega antes de que la sesión se registre como
    running queda pendiente y se aplica al arrancar el launch
    en vez de perderse (test de kill con espera por evento
    del pid publicado; `sleep_in_test` permitido en
    `blood/blood-lint.json` para ese test de sesión real). Evidencia del
    árbol integrado: check ok, suite 521/521 en la corrida
    completa final (corridas previas 520/521 por flakies de
    timing de launcher/kill ya conocidos, verdes aislados
    1/1), lint exit 0 con 417 advices, IR entry GUI
    linux-arm64/windows-x64 278 shards c/u. Brechas: las de
    cada vía (ejecución host de superficies/picker Windows,
    BLU sin endpoint, egress Blood en VM, runtime WebView2,
    build+run arm64/Windows, paridad pixel/animaciones BLU).

23. Vía R ejecución host de superficies (2026-12-31, sobre
    af434cd): los requests de Detail que la vía P dejaba como
    notices `host_required` ahora se ejecutan en el executor
    (`surface_queue`/`SurfaceResult` en gui/main, resultados
    aplicados como `HostResult`/`SetBrowserResults` con snapshot
    de modpacks refrescado). Servicios nuevos:
    `services/host_archive` (ZIP modpack import/export con gate
    BLU, límites y anti zip-slip; export de instancia streaming
    con writer ZIP stored propio por chunks + ZIP64, exclusiones
    cache/logs, symlinks salteados, progreso/cancelación,
    atómico), `services/host_desktop` (.desktop Linux con
    quoting freedesktop, .lnk Windows MS-SHLLINK mínimo puro,
    picker Linux zenity/kdialog + Windows PowerShell WinForms
    incl. SaveFileDialog con literales anti-inyección, update
    check real para el banner) y `services/host_mods`
    (búsqueda/instalación online despachando a los servicios
    existentes: Thunderstore y CurseForge reales, Workshop por
    id/URL, Nexus manual nxm con clave; pause-all/cancel sobre
    la Queue real). Cableado: modpack
    save/apply/default/delete/import/export/draft-import,
    browser search/load-more/install/manual, export instancia
    con INI extra, shortcuts desktop/start-menu/Steam (VDF),
    restart Steam `-shutdown`, ejecutable persistido
    (`executablePath`), picker por OS en el host de diálogos,
    banner de update poblado por check real al arrancar (sin
    fixtures), pause-all y cancel de tarea del flyout sobre la
    Queue. Brechas: update download/apply sigue sin existir
    (banner ofrece, apply es brecha nombrada); .lnk mínimo sin
    IDList nunca abierto por un shell Windows real; bit
    ejecutable .desktop sin chmod en la API Fs (declarado en el
    resultado); API keys desde entorno
    (`BLUESTAR_CURSEFORGE_API_KEY`/`BLUESTAR_NEXUSMODS_API_KEY`/
    `BLUESTAR_STEAM_API_KEY`, settings guarda solo flags; claves
    personales CurseForge/Nexus/Steam en secure storage desde la
    vía W, entrada 29); Nexus con búsqueda
    de texto vía GraphQL v2 (`POST /v2/graphql`, clave personal en
    header `apikey`, sin clave `api_key_required` y sin camino
    anónimo; instalación sigue manual nxm; sin verificar en vivo
    con clave real), Workshop con búsqueda de texto vía
    `IPublishedFileService/QueryFiles` solo con la clave personal
    de Steam del usuario (Valve la exige; sin clave, id/URL
    keyless y `api_key_required` honesto; sin verificar en vivo
    con clave real), nxm crudo nunca
    viaja por la GUI; export instancia sin compresión y doble
    lectura por archivo (CRC + copia); arm64/Windows solo IR.

24. Vía S BLU (2026-12-31, sobre integración O+P+Q fe01409):
    activación completa según `BluActivationService`/
    `BluMembershipService` .NET. Servicio nuevo
    `blood/src/services/blu_activation.blood`: POST JSON
    `{code,device}` (+`refresh:true`), endpoint env
    `BLUESTAR_BLU_ACTIVATE_URL` sin fallback si es inválida o
    bundled `bluActivateUrl`, UA `BlueStar`, timeout 15 s, cap
    4096, redirects a cero para este request, body manda sobre
    status, errores unknown/slot_lost/expired/revoked, token
    verificado offline (ECDSA P-256) antes de guardar,
    ClockWrong si el token fresco ya venció o viene del futuro;
    refresh solo Active/Expired debido (Expired o edad ≥48 h) o
    forzado, revoked borra, slot_lost preserva token/lastSeen/
    slots y marca flag, no pisa si ReFix cambió código+token
    durante el request; backoff transitorio 429/5xx solo en
    refresh (Retry-After delta/fecha HTTP clamp [5 min, 24 h],
    cuota 1 h, resto 15 min) + single-flight (anidado = Offline,
    el executor Blood es sincrónico). Writer `blu.lic` atómico
    5 líneas ASCII `\n` (temp hermano + rename durable, 0600,
    10 reintentos × 50 ms). Machine-id Windows por shim C propio
    `blood/native/machineid/` (MachineGuid registry vista 64-bit
    + SMBIOS RSMB hex, Wine `linux|` desde `Z:\etc\machine-id`;
    stub honesto fuera de Windows, símbolos en `package.blood`),
    ensamblado/parseo UUID en Blood; Linux `None` como .NET.
    Cableado: `resolve_blu` con machine-id real, CLI
    `blu activate` (stdin/env, nunca argv, scrub en estado GUI)
    y `blu verify` con reactor estricto (HTTPS, sin IPs
    privadas; downloads conserva el suyo), diálogo GUI Effect
    `blu_activation` ejecutado en host con membresía fresca
    aplicada a pill/tema/Settings/Detail, fila BLU en Settings
    Apariencia (estado + verify forzado con cooldown 30 min al
    abrir, como expandir la tarjeta .NET) y renovación al
    arranque en el executor. Transporte expone `Retry-After`.
    Divergencias nombradas: endpoint solo HTTPS sin userinfo
    (en .NET cualquier URI absoluta), clave bundled por env
    `BLUESTAR_SECRETS_KEY` hasta que packaging la embeba,
    licencia 0600. Evidencia: check ok, suite 529/529 (una
    corrida previa 528/529 por un flaky de timing de launcher
    ya conocido, verde aislado y en la corrida final; 8 tests
    nuevos BLU con clave efímera y
    transporte stub: activación ok/errores/offline, writer byte
    a byte, refresh slot_lost/revoked, backoff), lint exit 0
    con 417 advices (los preexistentes), IR `bluestar.main`
    linux-arm64 y windows-x64 278 shards c/u (TU Windows del
    shim seleccionada en el IR Windows, stub en arm64; TU
    Windows además compila con headers falsos en VM, sin
    mingw). Brechas: build+run Windows real y activación
    contra endpoint real sin verificar; en Linux `blu activate`
    responde ServerError como .NET.

25. Vía T packaging/CI readiness (2026-12-31, sobre af434cd):
    CI sin activar endurecida en `docs/ci/` (actions pineadas
    por SHA verificado, motor Rust pineado a 75969cf,
    checksums fail-closed de instaladores Blood/appimagetool,
    concurrency+timeout-minutes, fix del bug `set -e` de
    community-stats-sync que volvía código muerto el skip por
    snapshot vacío, headers coherentes y `docs/ci/README.md`
    con activación paso a paso de menor a mayor riesgo; ojo:
    el hash actual de install.sh difiere del auditado el
    2026-12-30, upstream lo rotó y falta re-auditar el script
    nuevo antes de activar). Packaging: orden fijo motor →
    `blood/native/<target>/` → `blood build` → stage en
    package-linux/windows, guarda de árbol limpio con mensaje
    claro, licencias siempre (GPL-3 del motor también con
    `--engine-bin`; wgpu/WebView2Loader como aviso honesto
    `notice-only` + `--strict-licenses` hasta vendorizar
    textos completos), WebView2Loader.dll junto al exe,
    reproducibilidad SOURCE_DATE_EPOCH (tar.gz idéntico en
    dos corridas) y SHA256SUMS solo de la corrida. Diseño
    Windows en `docs/PACKAGING_WINDOWS.md`: Inno primario
    con mismo AppId, stage compartido portable+Setup,
    Evergreen/Fixed, MSIX solo Store, firma y assets
    compatibles con el updater existente; brecha de código
    detectada: el sidecar solo se resuelve por
    `BLUESTAR_DEPOT_ENGINE`, sin resolución junto al exe.
    Evidencia: check ok, suite 520/521 con el flaky de
    launcher conocido verde aislado 1/1 (sin cambios de
    código Blood en esta vía), lint exit 0 solo advices, IR
    linux-arm64/windows-x64 278 shards c/u, YAML parsean,
    dry-runs y reproducibilidad verificados. Brechas:
    ningún workflow corrió en GitHub (sin activar), textos
    completos de licencias wgpu/WebView2Loader sin
    vendorizar, copia plana en `blood/native/` hasta que
    package.blood declare lib_dirs por target, .ps1 sin
    ejecutar (sin pwsh/Windows), dumpbin/ACL/firma y
    verificación Windows real pendientes.

26. Integración R+S+T (2026-12-31, sobre af434cd): merge de
    ejecución host de superficies (R 46e34ec), activación BLU
    (S 5efa9f6) y packaging/CI readiness (T b4a2483). Solapes
    en gui/main (campos `surface_queue`/`env_snapshot`/update
    de R y `blu_config`/`blu_state`/renovación de S conviven en
    `ExecutorBox`; structs `SurfaceJob`/`SurfaceResult` tras el
    cierre), gui/home (pause-all/cancel de R y
    `apply_membership`/scrub del código BLU de S) y esta
    cronología (R=23, S=24, T=25, sin perder filas); el resto
    auto-mergeó. Ajuste semántico de la integración, cerrando
    la brecha que detectó T: el sidecar Rust se resuelve junto
    al ejecutable (`DepotDownloaderMod[.exe]` staged por
    packaging/Setup, chequeado en disco, nunca contra el cwd)
    cuando `BLUESTAR_DEPOT_ENGINE` no está seteada, y la env
    var sigue ganando (`depot_sidecar.resolve_engine_program`
    + `beside_exe_candidate`, cableado en `main.blood`, test
    nuevo; mensajes de CLI/runner y docs de packaging
    actualizados). Evidencia del árbol integrado: check ok,
    suite 560/560 en la corrida completa (521 base + 30 R +
    8 S + 1 sidecar), lint exit 0 solo advices, IR
    `bluestar.main` linux-arm64 y windows-x64 278 shards c/u.
    Brechas: las de cada vía (update download/apply, .lnk sin
    shell Windows real, claves personales en secure storage,
    activación BLU contra endpoint real y build+run Windows/
    arm64 sin verificar, workflows `docs/ci/` sin activar y
    hash de install.sh por re-auditar, licencias
    wgpu/WebView2Loader sin texto completo, paridad
    pixel/animaciones BLU).
27. Vía U update download/apply (2026-12-31, sobre e8e842d):
    servicio `services/updates_apply.blood` (detección de canal,
    plan con digest obligatorio y URL de release validada,
    descarga verificada acotada, pending marker compatible .NET
    con reconciliación, portable ZIP staging+swap con journal/
    rollback, AppImage rename con rollback, Setup Inno silencioso
    detached, tar.gz `manual_required`, MSIX inhibido), banner
    GUI ejecutando Install now/After downloads en el executor,
    CLI `updates install --yes [--dry-run]`, reactor estricto
    para comandos updates. Evidencia: check ok, focalizados
    nativos updates 9/9, suite completa 568/568 en carril VM
    (BLOOD_JOBS=1 BLOOD_TEST_VM=1; el carril nativo completo
    murió OOM por vías hermanas en paralelo),
    lint exit 0 solo advices, IR linux-arm64 y windows-x64
    278 shards c/u. Brechas: sin resume, hash en memoria,
    restart manual tras swap, Later sin snooze, TTLs, apply
    build+run Windows/arm64 sin verificar.

28. Vía V CI/licencias (2026-12-31, sobre e8e842d): re-auditoría de
    `install.sh` cerrada — el hash rotado era el script del tag
    v0.0.29 (`aa370ee4…a6e`, pin ya vigente en los 4 workflows de
    `docs/ci/`); diff vs v0.0.28 solo en el mensaje final, red/
    checksums fail-closed/escrituras bajo `--root`/sin sudo ni
    telemetría re-auditados. v0.0.29 evaluado y no adoptado (717
    commits, 365 reglas de migración, 193 firmas removidas; hashes
    de `install.ps1` y riesgos documentados en `docs/ci/README.md`
    para cuando se haga la migración con `blood rewrite`).
    Licencias vendorizadas con textos oficiales y SHA-256 en cada
    NOTICE: wgpu-native v29.0.1.1 MIT
    (`c7fea58d…aeb4`) + Apache-2.0 (`a6cba85b…ff9`) en
    `blood/tools/licenses/wgpu-native/`, WebView2Loader BSD-3 del
    NuGet 1.0.2903.40 (`0af8f1b8…ca55`) en
    `blood/tools/licenses/WebView2Loader/`; `--strict-licenses`/
    `-StrictLicenses` en verde y exigido en
    `docs/ci/package-blood.yml` (Windows sigue continue-on-error).
    Sin workflows activados. Brechas: ningún workflow corrió en
    GitHub; strict Windows no bloquea por experimental; subir
    wgpu/WebView2/Blood exige re-vendorizar/re-auditar.

29. Vía W claves personales + búsquedas Nexus/Workshop
    (2026-12-31, sobre integración R+S+T 778aaef): claves API
    personales de CurseForge, Nexus Mods y Steam en secure
    storage (`blood/src/services/personal_keys.blood` sobre
    `services/secrets`: keyring Secret Service vía `secret-tool`
    con el valor por stdin o archivo AEAD ChaCha20-Poly1305 0600
    atado a la máquina, entrada `mod_api_key_<provider>`; nunca
    `settings.json` —los flags legacy `*_configured` quedan sin
    tocar y su valor plano nunca se lee—, nunca argv, logs ni
    errores con el valor). Resolución efectiva personal >
    entorno (`BLUESTAR_CURSEFORGE_API_KEY`/
    `BLUESTAR_NEXUSMODS_API_KEY`/`BLUESTAR_STEAM_API_KEY`) >
    bundled de `bluestar.dat` (solo CurseForge/Nexus; Steam
    personal > entorno, sin clave bundled embarcada), fresca en
    cada job de superficie (`host_mods_config` en `gui/main`) para
    que guardar/borrar aplique sin reiniciar. Settings Advanced
    suma las tres filas (estado configurada + fuente efectiva,
    editor inline con draft vacío descartado al
    guardar/cancelar/cambiar de sección, efectos host
    save/delete con el valor fuera del log de efectos y limpio
    al encolar en Home, estado que cambia solo con confirmación
    del host). Nexus suma búsqueda de texto GraphQL v2
    (`POST /v2/graphql` en el host allowlisted, filtro como
    variables JSON, clave en header `apikey`, errores GraphQL
    clasificados sin ecoar el mensaje del servidor; sin clave
    `missing_api_key`/`api_key_required` y sin camino anónimo;
    instalación sigue manual nxm). Workshop suma búsqueda de
    texto `IPublishedFileService/QueryFiles` con la clave
    personal de Steam del usuario (`ApiKeyProvider.Steam`,
    header `x-webapi-key`, nunca en la URL; Valve la exige; sin
    clave, metadata por id/URL keyless y `api_key_required`
    honesto con puntero a Settings/env). Todo tras el gate BLU
    en servicio y despachado desde `host_mods`. Evidencia del
    árbol integrado: `blood check` ok, suite completa 571/571
    (560 de R+S+T + 11 tests vía W; `BLOOD_JOBS=1`, flaky de
    launcher sin manifestarse en la corrida completa),
    `blood lint` exit 0 con 441 advices y 0 warnings (los 2
    `clone_in_loop` que introdujo el cableado de claves se
    corrigieron precomputando la fuente tras borrar fuera del
    loop), IR `bluestar.main` linux-arm64 y windows-x64 278
    shards c/u. Brechas: sin verificar en vivo con
    claves reales (Nexus GraphQL, Workshop QueryFiles y el
    guardado en keyring real solo con stub/fixtures sintéticos;
    ningún secreto real en el árbol), Windows DPAPI sin portar
    (guardar falla cerrado `dpapi_not_ported`, sin degradar a
    archivo plano), campo de clave en Settings sin enmascarar
    mientras se tipea (`ui` no tiene campo masked), mod.io y
    Thunderstore sin clave personal (sin servicio de
    búsqueda/descarga que la consuma: `unsupported_provider`),
    instalación Nexus manual nxm y Workshop depot/SteamCMD
    siguen como estaban, arm64/Windows solo IR.

30. Integración U+V+W (2026-12-31, sobre e8e842d): merge a tres
    vías de U f372250 (update download/apply), V 2e22384
    (re-auditoría CI/licencias) y W 2a4294e (claves personales/
    búsquedas), cronología renumerada U=27, V=28, W=29 con
    referencias internas de W actualizadas a la entrada 29.
    Solapes: mapa (cola de cronología) y `gui/main.blood` —
    la tupla de `screen_pump` y la siembra en `run` se
    resolvieron por unión-concatenación (campos de update de U
    y secret store/claves bundled de W conviviendo en el
    executor; banner Install now/After downloads y resolución
    fresca de claves en cada job vivos a la vez). Evidencia
    sobre el árbol integrado: `blood check` ok, suite completa
    579/579 (560 base + 8 U + 11 W; `BLOOD_JOBS=1`, sin
    flakies), `blood lint` exit 0 solo advices (450, sin
    warnings ni errores), IR `bluestar.main` linux-arm64 y
    windows-x64 278 shards c/u. Sin PR, merge a `main`,
    workflows activados ni releases; ramas track sin borrar.
    Brechas: las de cada vía (update sin resume/hash en
    memoria/restart manual y apply Windows/arm64 sin verificar;
    ningún workflow corrió en GitHub y strict-licenses Windows
    no bloquea; claves/búsquedas sin verificar en vivo con
    claves reales, DPAPI sin portar, campo de clave sin
    enmascarar; build+run arm64/Windows, runtime WebView2 real
    y paridad pixel siguen pendientes de CI y prueba física).

31. Vía X DPAPI/secretos Windows (2027-01-01, sobre 2872407):
    shim C propio `blood/native/dpapi/` (CryptProtectData/
    CryptUnprotectData CurrentUser, CRYPTPROTECT_UI_FORBIDDEN,
    sin entropía, strings UTF-8/hex, stub honesto no-Windows,
    crypt32 en package.blood), seam `Dpapi` Live/NoDpapi en
    `services/secrets.blood`, backend Windows escribiendo el
    blob crudo en `<hash>.dat` byte-compatible con
    SecureStorage .NET y lectura que distingue blob DPAPI de
    magic BSSE1; claves personales CurseForge/Nexus/Steam ya
    guardan en Windows sin degradar a plano (sin shim:
    `dpapi_unavailable`). `blu.lic` intacto (compartido con
    ReFix, no se cifra). Variante binaria
    `bs_dpapi_unprotect_to_hex`/`dpapi_unprotect_bytes` como
    primitiva para import de cookies (clave Chromium v10 no
    UTF-8); el importador (Cookies SQLite + AES-GCM v10 +
    rutas Steam) sigue sin portar. Campo masked: `ui` 0.0.28
    no tiene API, brecha del toolchain. Evidencia y brechas
    en el reporte de la vía; runtime Windows real pendiente
    de prueba física.
32. Vía Y Setup Inno (2026-12-31, sobre 2872407):
    `packaging/blood/installer-blood.iss` con el mismo AppId del
    Inno .NET (update in-place, queda unins000.exe), [Files]
    explícito desde el stage setup compartido (sin .portable ni
    README, exe instalado como BlueStar.exe, licencias completas,
    prerequisites Evergreen opcional que no aborta), [InstallDelete]
    solo rutas .NET exactas sin wildcards que maten el sidecar,
    registro nxm/bluestar idéntico, relaunch también en /VERYSILENT
    (cierra la brecha que updates_apply nombraba) y SignTool
    comentado hasta tener certificado. `package-windows.ps1
    -BuildSetup` deja stage-win-<arch>-setup persistente, regenera
    su SHA256SUMS interno, corre ISCC y suma el Setup al
    SHA256SUMS combinado; el portable pasó a llamarse
    BlueStar-v<ver>-Portable-win-<arch>.zip, el sufijo que el
    updater busca (antes -blood-...-portable no matcheaba).
    `docs/ci/package-blood.yml` instala Inno Setup 6.7.3 oficial
    pineado por SHA-256 fail-closed, compila portable+Setup con
    -StrictLicenses antes de ISCC y hace smoke de instalación/
    desinstalación silenciosa verificando unins000.exe y ausencia
    de .portable; sigue sin activar y el job Windows sigue
    continue-on-error. Brechas: .iss/ISCC sin compilar en Windows
    real, bootstrapper Evergreen no embebido por CI todavía
    (-WebView2Bootstrapper manual), firma/MSIX pendientes, AppMutex
    sin verificar, update in-place desde .NET v1.9.1 real sin probar.
33. Vía Z, auditoría de paridad (2026-12-31, sobre `2872407`):
    fan-out GUI/CLI-backend/plataforma contra el mapa; sección
    «Paridad restante» nueva que manda sobre las brechas viejas de
    las filas. Cerrado en la vía: multi-depot de `downloads start`
    (todos los depots seleccionados, Ready solo al final, overrides
    de un depot con varios = `usage`, test nuevo),
    `migrate_settings` aplicado en `load_settings` con persistencia
    best-effort, staticlib del motor en los tres workflows de
    `docs/ci/` que no la construían (runner limpio no linkeaba;
    siguen sin activar) y `blood/README.md` reescrito. Evidencia:
    `blood check` ok, suite completa 580/580 (`BLOOD_JOBS=1`),
    `blood lint` exit 0 solo advices, IR linux-arm64 y windows-x64
    278 shards c/u, YAML de `docs/ci/` parsean. Brechas que quedan:
    las de la sección de paridad restante (descargas GUI sin
    executor, instalación fresca sin catálogo/payloads, BigPicture
    e import inalcanzables, 14 comandos CLI `not_ported`, módulos
    puros sin caller, verificación Windows/arm64/claves reales).
34. Integración X+Y+Z (2027-01-01, sobre `2872407`): merge a
    tres vías de X `6f0f8f0` (DPAPI), Y `84aee2b` (Setup Inno) y
    Z `96fd774` (auditoría de paridad); único conflicto el mapa
    (cronología renumerada X=31, Y=32, Z=33), filas Secretos/
    Settings (X), Empaquetado (Y) y sección «Paridad restante»
    (Z) conviviendo. Ajuste de integración: en el loop multi-depot
    de Z, `run_depot` toma la instancia por view, así que el
    `instance.clone()` por depot era innecesario (warning
    `clone_in_loop` que dejaba lint en exit 1) y el closure de
    cancelación usa `_job`. Evidencia sobre el árbol integrado:
    `blood check` ok, suite completa 581/581 (579 base + 1 X +
    1 Z; `BLOOD_JOBS=1`, sin flakies), `blood lint` exit 0 solo
    advices (452), IR linux-arm64 y windows-x64 278 shards c/u
    con símbolos `bs_dpapi_*` en el IR Windows. Sin PR, merge a
    `main`, workflows activados ni releases; ramas track sin
    borrar. Próximo bloque según «Paridad restante» #1: pump de
    descargas GUI (cola global + runner/sidecar con progreso y
    cancel real + pantalla Downloads + post-pasos del
    InstallPlan). Brechas: las de cada vía (runtime DPAPI/Inno
    sin verificar en Windows real, import de cookies solo
    primitiva, firma/MSIX pendientes, bloqueantes de paridad
    restante y verificación arm64/Windows/claves reales).
35. Vía AA, pump GUI (2027-01-01, sobre `b521b87`): instalar
    desde la GUI ya descarga. Tres módulos nuevos
    (`services/download_pump.blood`: cola global FIFO
    concurrencia 1 con mailbox puro, progreso/pause/cancel
    reales, Ready+historial solo al completar todos los depots;
    `gui/downloads.blood`: pantalla Elm Downloads;
    `services/install_plan_apply.blood`: prepare/persist del
    plan y post-pasos emulador→Import DLCs→online fix→fixes→
    shortcuts→prereqs→finalize con fallo parcial honesto) y
    cableado completo: `Screen.Downloads` con nav/palette/
    banner/status-bar apuntando a la pantalla (flyout queda),
    snapshot del pump por seq en tick de 250 ms refrescando
    pantalla/cards/records/Detail a Ready sin reinicio,
    comandos de pantalla/Detail/flyout/palette como efectos al
    mailbox con `CommandResult` de vuelta (la cola pura de
    Detail desaparece), `InstallPlan` drenado como job del
    executor (prepare+persist status 0+disclaimer en settings+
    enqueue, adaptando `DownloadJobSpec`→`JobRequest` con pin
    solo si el plan lo pineó), post-pasos al Ready con shortcut
    dirs/Steam root/exe del outcome y efectos host como toast,
    engine/FFI/branch resueltos como el CLI (`Live` solo con
    `BLUESTAR_DEPOT_FFI`, si no `NoFfi`), `--downloads`, shutdown
    que cancela la descarga activa antes de parar el executor y
    fix del seed DLC (`SmokeAPI`→`smoke`, `CreamAPI`→`cream`).
    i18n: 16 claves nuevas de Downloads en las tablas EN/ES
    (2.202×2, paridad de placeholders); los XAML fuente no se
    pudieron tocar desde el checkout sparse, así que regenerar
    desde XAML sin agregarlas ahí las perdería — pendiente
    sincronizar `Strings.en/es.xaml` en un checkout completo.
    Evidencia: `blood check` ok, focalizados 4/4 de
    integración (Downloads/Detail/install→Ready/i18n) + 6/6 de
    los módulos nuevos, suite completa 603/603 (581 base + 22
    nuevos; un test de cadena de ticks actualizado a las dos
    cadenas de 250 ms), `blood lint` exit 0 solo advices, IR
    linux-arm64 y windows-x64 de 278 shards cada uno. Brechas
    honestas: proveedores de manifests sin orquestar en el
    camino GUI, pin de manifest/rama no pública exige FFI
    (sidecar falla honesto), cola activa solo en memoria
    (historial persiste), payloads frescos vía AB (solo los ya
    en disco), prereqs sin scan real de sistema, online
    fix/fixes extra como efecto host sin servicio, auth Steam
    con cuenta/QR y Workshop depot sin portar, executor
    bloqueado durante la descarga y runtime Windows/arm64 sin
    verificar.
36. Vía AB instalación fresca (2027-01-01, sobre `4c943a0`):
    nuevo `services/fresh_install.blood` — sync del snapshot del
    catálogo (`CheckAndUpdateSnapshotAsync`: gate semanal
    domingo 04:30 UTC / 7 días / conteo 0, manifest con default
    BlueStar-Catalog o `catalogManifestUrl`, descarga
    `catalog.sqlite.zst` con SHA-256 obligatorio —divergencia
    deliberada, .NET aceptaba sin digest—, zstd con cap,
    validación del candidato, promoción atómica
    staging/.bak/rollback retirando `-wal`/`-shm`, estampado de
    metadata + `catalog-state.json`, community-stats con
    frescura 12 h) encolado una vez al arrancar la GUI (nunca
    fixture) con recarga de filas de Explore tras importar;
    decisión `snapshot_update_needed` corregida (sha remoto
    vacío no dispara, comparación case-insensitive). Payloads:
    ReFix (Coronitaa/ReFix) y SmokeAPI (acidicoala/smoke) desde
    releases con digest SHA-256 obligatorio —.NET no verificaba
    nada—, extracción confinada anti Zip-Slip/duplicados con
    caps, swap atómico sobre `tools/ReFix_deploy` /
    `tools/dlc/smoke` y sellos de versión; CreamAPI por commit
    resuelto vía API (nunca la rama móvil) a `tools/dlc/cream`
    con hashes registrados. Cableado lazy en CLI
    `emulator deploy`/`dlc install` reales (dry-run sin red),
    fallback bundleado `<exe>/tools/ReFix_deploy` y roots DLC
    por método en el entry. Evidencia: `blood check` ok,
    focalizados fresh 11/11, suite completa 587/587 (581 base +
    6 nuevos), lint solo advices (1 nuevo menor), IR
    linux-arm64 y windows-x64 de 278 shards cada uno. Brechas:
    sin verificación en vivo contra la release real del
    catálogo ni releases ReFix/Smoke (stub/MemFs; egress VM con
    DNS fake-IP), descompresión/hash en memoria con caps
    1 GiB, progreso/bloqueo de Explore y retry forzado GUI sin
    portar, auto-update de suite al arranque y selector manual
    de versión sin portar, XStore/Scream sin instalador,
    bundlear la suite (~86 MB) sigue siendo decisión de
    packaging, Windows/arm64 solo IR.
37. Vía AC, alcanzabilidad (2027-01-01, sobre `4c943a0`):
    BigPicture alcanzable (Screen full-screen, nav + palette con
    gate de setting, datos reales biblioteca/catálogo con caps,
    vacío real sin fixtures, efectos launch/stop/install/search/
    settings/exit/drawer/sheet ruteados, coordinador gamepad
    evdev/XInput `shareable` con mailbox, tick 50 ms `StepHold` y
    hold Back/Guide fuera abriendo BigPicture; shutdown no se
    ejecuta, notice honesto del host), import que importa
    (servicio `import_instance`: Steam/Epic/Microsoft-XboxGames/
    carpeta/ZIP con validación zip-slip y duplicados, id
    determinístico, persistencia atómica, host pliega
    records/cards/covers; drag-and-drop sin API en `ui`) y
    acciones muertas ruteadas (Detail Import DLCs/deploy/
    uninstall emulador/prerequisites con lista/OpenFolder/
    FindSimilar/CopyLogs por stdin scrubbeado/LaunchAdditional;
    Settings clear-cache/download-dir/api-keys/download-server
    sin ids crudos; guard de duplicado en Explore AddInstance).
    Evidencia: `blood check` ok, suite completa 590/590
    (581 base + 9 nuevos; primera corrida 587/590 por overflow en
    `hash_hex` de import, corregido con `wrapping_add` y focales
    verdes antes de la corrida completa), `blood lint` exit 0
    solo advices (473), IR linux-arm64 y windows-x64 278 shards
    c/u con `XInputGetState` en el IR Windows. Brechas: artwork
    BigPicture (rects por hue), gamepad/clipboard/opener/Epic/
    Microsoft reales en hardware/Windows sin verificar, payloads
    de instalación fresca (vía AB), paridad pixel pendiente.
38. Integración AA+AB+AC (2027-01-01, sobre `4c943a0`): merge
    en orden AA (`ba5f517`, pump GUI) → AB (`e4a1da0`,
    instalación fresca) → AC (`adf570b`, alcanzabilidad),
    cronología renumerada AA=35, AB=36, AC=37. Solapes por
    unión: `Screen` con Downloads+BigPicture, dos cadenas de
    tick (250 ms pump, 50 ms gamepad) sin pisarse, `ExecutorBox`
    y tupla de `host_pump` con campos de las tres vías,
    `apply_downloads` + `drain_gamepad` en el loop Elm,
    `XInputSys` en ambas ramas FFI/NoFfi de los dos entries y
    tests de AA/AC reconstruidos desde cada lado. Pegamento
    semántico de payloads: la GUI buscaba Smoke/Cream plano en
    `tools/dlc` y no conocía `smoke64/32.dll`, así que el
    payload provisionado por AB (`tools/dlc/smoke|cream`) era
    invisible en instalación fresca; ahora
    `dlc_request_for_record` conoce esos nombres y los
    post-pasos AA + acciones AC (Import DLCs, deploy,
    restore en switch/uninstall) resuelven el root por método
    con `ensured_dlc_payload_root` /
    `ensured_emulator_payload_root` (provisión lazy
    digest-verificada vía AB, legacy plano como fallback,
    `payload_unavailable` honesto si la provisión falla).
    BigPicture refresca filas si el sync de catálogo de AB
    aterriza con la pantalla abierta; el fold de importados ya
    deduplicaba por id. Evidencia sobre el árbol final:
    `blood check` ok, suite completa 618/618 en una corrida
    (581 base + 22 AA + 6 AB + 9 AC), `blood lint` exit 0 solo
    advices (475), IR linux-arm64 y windows-x64 de 278 shards
    cada uno con `XInputGetState` en el IR Windows. Brechas:
    las de cada vía (proveedores de manifests sin orquestar en
    GUI, pin/rama no pública exige FFI, cola activa solo en
    memoria, prereqs sin scan real, online fix/fixes sin
    servicio, provisión y sync sin verificar en vivo, artwork
    BigPicture, gamepad/clipboard/opener/Epic/Microsoft en
    hardware/Windows, claves i18n de Downloads sin sincronizar
    en los XAML fuente, paridad pixel y runtime
    Windows/arm64 pendientes). Próximo bloque según «Paridad
    restante» #6/#7: CLI `not_ported` + paridad de mods
    GUI↔CLI y módulos puros sin caller, en paralelo a la
    prueba Windows de Valen y la activación de la CI de menor
    riesgo.
39. Frente AF-3, i18n XAML + artwork BigPicture (2027-01-01,
    sobre `2f88e63`): las 16 claves `String_Downloads*` de la vía
    AA entraron a la sección DOWNLOADS VIEW de
    `Strings.en.xaml`/`Strings.es.xaml` con los textos exactos de
    las tablas (2.202×2; no había otras claves ni valores
    divergentes entre XAML y tablas), así que regenerar con
    `blood/tools/generate_i18n.py` es idempotente y ya no las
    pierde; `missing_i18n_keys()` queda como fallback/ancla y su
    test verifica las 16 claves y textos contra la tabla cargada.
    Artwork real en BigPicture: `Fixture.cover_image` proyectado
    por Home desde la caché de portadas/decoder existente
    (poseídos) y `AppMeta` de Explore (catálogo no poseído),
    tiles y hero renderizan ese `ui.ImageId` y el rect por hue
    con iniciales queda solo como fallback sin artwork; si las
    portadas aterrizan con la pantalla abierta,
    `refresh_bigpicture_items` re-proyecta (los slots ya
    asignados se actualizan in-place sin refresh). Evidencia:
    `blood check` ok, focalizados 6/6 (artwork BigPicture,
    proyección Home, host items, tablas i18n, Downloads,
    apertura BigPicture), `blood lint` exit 0 con 475 advices
    (los mismos de la base), generador i18n sin diff en tablas.
    Brechas: render real wgpu/Windows y paridad pixel sin
    verificar, catálogo sin enriquecer de Explore sigue en
    fallback, suite completa no corrida en este frente (solo
    focalizados + check; una corrida ancha con `BLOOD_JOBS=2`
    murió por OOM de la VM compartida y se repitió acotada con
    `BLOOD_JOBS=1`).
40. Vía AF-2, import de cookies Steam (2027-01-01, sobre
    `2f88e63`): módulo nuevo
    `blood/src/services/steam_cookie_import.blood` sobre la
    primitiva binaria DPAPI de la vía X
    (`bs_dpapi_unprotect_to_hex` vía seam `secrets.Dpapi`).
    Candidatos en orden Steam CEF (`config/htmlcache` del root
    descubierto, `%LOCALAPPDATA%\Steam\htmlcache`, Program
    Files (x86)), Edge, Brave y Chrome con perfiles reales
    (`Default` + `Profile *`); `Local State` →
    `os_crypt.encrypted_key` base64 con prefijo `DPAPI` →
    clave AES; `Network/Cookies` (legacy `Cookies`) SQLite vía
    bsqlite copiado a scratch privado 0600 con su `-wal` y
    borrado tras la query (fallback lectura directa);
    `encrypted_value` v10/v11 AES-256-GCM
    (`std.crypto.aes_gcm_open`), prefijo SHA-256(host_key) de
    Chrome 127+ recortado, blob DPAPI pre-v10 y `value` plano
    legacy; solo hosts `steampowered.com`/`steamcommunity.com`,
    expiradas fuera, primera fuente con `steamLoginSecure`
    gana entera sin merge entre navegadores. Orquestación GUI
    tras `ready` (solo Store/Workshop, una vez por proceso):
    probe `CookieHas(steamLoginSecure)` — si ya hay sesión en
    el perfil WebView se salta para siempre; si no, import +
    `SetCookie` por cookie + `Reload`; timeout de probe y
    shim que rechaza el probe caen a import directo; evento
    `cookie_import` y logs solo con fuente/perfil/conteos,
    nunca valores. Fixtures 100% sintéticos (clave, Local
    State, SQLite y cookies inventados; layer DPAPI fixture):
    6 tests del importador + 1 de orquestación GUI con fake
    WebViewHost, `blood check` ok, `blood lint` exit 0 solo
    advices. Brechas: sin verificar contra perfil Windows
    real (DPAPI/CEF/Edge en hardware de Valen), cookies v20
    app-bound de Chrome 127+ no importables por diseño
    (reportadas `app_bound_only`, fallback login en el panel),
    Linux Chromium v11 keyring/peanuts no portado (fuera de
    Windows solo filas legacy planas), Nexus sin import
    equivalente.
41. Vía AF, restos (2027-01-01, sobre `2f88e63`): prereqs con
    scan real de sistema (registro/archivos Windows vía shim
    `bs_prereq_*` con WinVerifyTrust, hechos Linux reales,
    instaladores ejecutados con firma obligatoria) y online
    fix/fixes extra con servicio `game_fixes` (catálogo
    DepotBox/OnlineFix, deploy ZIP confinado con backup/
    rollback, post-pasos del plan ya no son efecto host);
    import de cookies Steam completo (entrada 40); i18n XAML
    sincronizado y artwork real en BigPicture (entrada 39).
    Brechas: runtime Windows sin verificar, fixes RAR/7z
    `unsupported_archive`, modal de fixes sin catálogo cargado,
    cookies v20 app-bound no importables.

42. Vía AE módulos sin caller (2027-01-01, sobre `2f88e63`):
    fan-out en tres frentes. `refix_suite` gana caller read-only
    en `services/emulator_dlc` (detección `gather_snapshot` +
    `detect` en status/deploy/switch/uninstall con warnings de
    app-id mismatch —excluye máscara Spacewar—, sin exe y
    SteamStub sospechado sin ejecutar; legacy `.refix_installed`
    parseado/validado y reportado sin borrar entradas ni saves;
    perfiles/saves y executor de pasos Windows siguen brecha
    declarada). `launcher/compat` y `steam_local` pasan a ser la
    capa de hechos del host: `main.blood` delega locator de
    umu-run (PATH + bundled, solo archivos regulares), Protons
    con orden natural sobre todas las bibliotecas +
    `umu/compatibilitytools`, runner carpeta/keyword, wineserver
    files/dist, raíz Steam validada por `libraryfolders.vdf` y
    health real de umu (python3 + sysctls userns/AppArmor);
    `services/launcher` delega merge/env/DLL overrides y suma
    `plan_launch_with_health` (fallback a ProtonDirect con
    motivo real), prefix y detección DLL case-insensitive. El
    consumo final de health en `cli.launch_request` y
    `gui.library.build_request` queda para AD/AF (funciones
    listas, sin inventar campos en archivos ajenos).
    Proveedores de manifests orquestados en
    `services/manifest_acquire` (caché validada → ManifestHub
    con discovery/clave → DepotBox contents+archive → Hubcap
    contents+archive, circuit breaker `RegistryState`,
    extracción ZIP acotada del `.manifest`, escritura atómica
    solo tras `validate_manifest_bytes`, claves solo en
    headers) y cableados en el pump: un pin de manifest con
    sidecar adquiere el archivo y sigue; rama no pública sigue
    exigiendo FFI. Loaders BepInEx/UE4SS listables vía
    `host_mods.loader_releases` con gate BLU y fallback builtin
    (instalar loader sigue sin superficie). Evidencia y
    brechas en el reporte de la vía; ratings de comunidad
    sigue `ratingsPorted:false`.
43. Vía AD, CLI restante (2027-01-01, sobre `2f88e63`): los 14
    comandos `not_ported` portados — `instances
    clone|delete|import|create|update`, `catalog
    suggest|metadata|dlc|events|tags` (nuevo
    `services/catalog_online.blood`: diccionario de tags y
    secciones featured de la tienda, parsers puros tolerantes),
    `refix show|check-update|releases|update-outdated` — más
    REPL interactivo (stdin a EOF, `json on|off`, comillas) y
    `--depotdownloader` reenviando argv al motor sidecar (sin
    engine, `not_ported` honesto). Paridad mods GUI↔CLI:
    `mods search --provider` (Thunderstore/CurseForge/Nexus/
    Workshop), `mods install-online`, `mods manual` (nxm por
    stdin/env, nunca argv) y grupo `modpack
    list|create|apply|default|delete|import|export`, todo tras
    gate BLU con claves personal>env>bundled resueltas en el
    entry y reactor estricto en grupos con claves/contenido.
    `docs/CLI.md` reescrito contra el dispatch real (incl.
    `catalog show|explore`, `settings get`, `updates install`
    y limitaciones reales). Evidencia: `blood check` ok, suite
    completa 622/622 (618 base + 4 nuevos), `blood lint` solo
    advices, IR linux-arm64 y windows-x64 de 278 shards cada
    uno. Brechas: verificación en vivo (appdetails/tags/
    events/releases y providers con claves reales), snapshot
    del REPL sin refresco entre comandos, auth cuenta/QR y
    Workshop depot siguen sin portar en el motor.
44. Integración AD+AE+AF (2027-01-01, sobre `2f88e63`):
    merge en orden AF (`a9cdff5`) → AE (`9d0b609`) → AD
    (`c82d826`), cronología renumerada AF=39/40/41, AE=42,
    AD=43. Pegamento: el REPL de AD y sus tests ganan la
    capability `PrereqProbe` de AF (entry provee
    `LivePrereqProbe` también en modo REPL); el health real
    de umu de AE se consume de verdad —el entry calcula
    `umu_health` y CLI/GUI lo llevan en
    Context/HostFacts/LaunchFacts hasta el plan, con el
    motivo real de fallback—; la clave DepotBox queda con
    una sola precedencia para pump de manifests (AE) y
    game fixes (AF): entorno sobre bundled, sin proveedor
    personal (settings solo expone el flag); el warning
    `silent_catch` del import de cookies se cierra nombrando
    las variantes `AeadError`. Evidencia sobre el árbol
    final: `blood check` ok, suite completa 658/658,
    `blood lint` exit 0 con 520 advices y sin warnings, IR
    linux-arm64 y windows-x64 de 278 shards cada uno.
    Brechas: fixes RAR/7z sin desplegar y catálogo de fixes
    sin cargar en el modal, ratings de comunidad, perfiles/
    executor ReFix, verificación en vivo con claves reales
    y runtime Windows/arm64/WebView2/gamepad/paridad pixel
    pendientes de CI y prueba física de Valen.
45. Vía AG, archivos (2027-01-01, sobre `cd46ad1`): nuevo
    `services/archive_extract.blood`, extracción confinada
    única para fixes, mods y update: ZIP por paquete `zip`,
    tar/tar.gz por lector puro Blood ustar/GNU/PAX (checksum,
    longname/longlink, PAX path/size, links/especiales/
    sparse/duplicados case-insensitive/reservados Windows/
    conflictos archivo-directorio rechazados, caps por
    caller), RAR/7z por extractor del sistema a staging
    privado revalidado caminando el árbol (Windows
    `tar.exe` libarchive lee RAR4/RAR5/7z, luego 7z/unrar;
    Linux bsdtar/7z/unrar; `BLUESTAR_ARCHIVE_EXTRACTOR`
    fija un programa bsdtar-style, resuelto en entry GUI/CLI
    y pasado como dato; sin extractor o con fallo del
    extractor —cifrado, solid RAR4, multivolumen, corrupto—
    `unsupported_archive` honesto sin tocar el juego; nada
    bundleado: licencias UnRAR/7-Zip incompatibles con
    enlazar en GPL-3). Fixes y mods (local y online GUI/CLI)
    despliegan .zip/.rar/.7z/.tar/.tar.gz/.tgz por esta vía
    con sus caps históricos. Catálogo de fixes en el modal
    de instalación: abrirlo emite `install_fixes_load` una
    vez, el host fetchea DepotBox+OnlineFix (fixtures no
    fetchea: `empty`), `split_catalog` elige online
    principal (pending redeploy si sigue online) y extras
    con preselección pending, label/detalle con
    provider/tags/tamaño y aviso RAR/7z; el modal muestra
    loading/empty/offline, preserva checks tocados al
    recargar y descarta resultados stale/cerrados/de otro
    juego. Update Linux tar.gz deja `manual_required`:
    staging+swap journaled como el portable, unwrap de
    wrapper, `SHA256SUMS` con `./` normalizado (también en
    el managed set viejo), bit ejecutable del tar
    restaurado en staging antes del swap (fallo aborta) y
    AppImage staged recupera +x. Evidencia: `blood check`
    ok, suite completa 666/666 (658 base + 8 nuevos),
    `blood lint` exit 0 con 526 advices y sin warnings, IR
    linux-arm64 y windows-x64 de 278 shards cada uno.
    Brechas: RAR/7z depende de extractor del sistema
    presente (Windows real sin verificar; cifrado/solid/
    multivolumen puede fallar honesto), extracción
    whole-buffer sin streaming, catálogo de fixes en vivo
    con clave real y apply tarball en instalación Linux
    real sin verificar.
46. Vía AI perfiles/ratings/loaders (2027-01-01, sobre
    `cd46ad1`): fan-out en 3 frentes con propiedad estricta
    (ratings `community_ratings`+CLI, perfiles/executor
    `refix_suite`+`emulator_dlc`, loaders
    `host_mods`+`mods_online`) y cableado del coordinador
    (CLI 65→72 comandos, botones loader en tab Mods, voto
    en tab Emulator, base de ratings bundleada vía
    `bundled_keys` 4-tupla y dedupe en el ExecutorBox).
    Evidencia: `blood check` ok, suite completa 679/679
    (658 base + 21 nuevos), `blood lint` exit 0 solo
    advices, IR linux-arm64 y windows-x64 de 278 shards
    cada uno. Brechas: sin verificar en vivo (POST de voto
    y descarga de loader reales, runtime Windows/arm64),
    runner externo Windows sin existir (el executor lo
    declara y bloquea), journal de rollback en memoria,
    toggle/versión instalada de loader y progreso/logros
    por perfil sin portar.
47. Vía AH paridad visual (2027-01-01, sobre `cd46ad1`):
    auditoría WPF (Themes) vs Blood GUI en tres frentes.
    Arreglo mayor: el radio de cards era el factor de escala
    usado como puntos (classic 1.0pt vs RadiusLg 12 de WPF);
    ahora el draw usa `12.0 * theme.radius` como BigPicture
    en Home/Library/Explore/Downloads/Detail/Settings/
    diálogos/surfaces y `radius_lg` escala con el estilo BLU.
    `GuiTheme` deja de descartar `effect`/`border_w`/`skin_*`
    del estilo y suma `bottom_bar`/`floating`: layout bottom
    es dock inferior real (antes ≡ top), theater con nav
    etiquetada y floating con padding/gap del shell. Nav con
    marcador de pantalla activa; card pad 16 y cover 140
    (WPF Card/SkeletonCard); Detail/Settings tematizan
    border/muted con tokens WPF (#262630/#8E8E9E), hero
    Detail sin bloque accent plano, tamaños a escala
    tipográfica (Settings 26/19, Detail 26, Downloads 15);
    swatches circulares 38pt en filas Style/Accent/Secondary
    de Settings; flag `--bigpicture` en ambos entries para
    captura headless. Evidencia: `blood check` ok, suite
    completa 658/658, `blood lint` exit 0 solo advices, IR
    linux-arm64 y windows-x64 de 278 shards cada uno.
    Brechas: sin hover/pressed ni Play aqua (botones del kit
    `ui` sin estilo por botón), iconos vectoriales, toggles/
    tiles visuales de Settings, neutros classic fijos por
    pantalla, `animations_enabled` sin consumir en el draw
    (sin API de transición conocida en `ui` 0.0.28) y
    paridad pixel sin verificar en Windows real.
48. Integración AG+AH+AI (2027-01-01, sobre `cd46ad1`):
    merge en orden AG (`a787126`, archives) → AI
    (`267d704`, perfiles/ratings/loaders) → AH (`4cd7275`,
    paridad visual), cronología renumerada AG=45, AI=46,
    AH=47. Conflictos: `gui/main.blood` (tupla de
    `host_pump` con campos de AG y AI, brazos
    `install_fixes_load` + `loader_install`/`loader_uninstall`/
    `emulator_vote`, whitelist de env con
    `BLUESTAR_ARCHIVE_EXTRACTOR` y `BLUESTAR_RATINGS_URL`) y
    el mapa; el resto auto-mergeó. Pegamento: botones
    loader/voto de AI y modal de fixes de AG heredan el tema
    AH (radio `12.0 * theme.radius`, tokens border/muted);
    `install_loader` conserva su extracción ZIP propia con
    manifiesto/rollback/digest, sin reencaminarse por
    `archive_extract`; `ratings_state` se persiste de vuelta
    al ExecutorBox y `bundled.3` convive con la clave
    DepotBox. La integración cerró el único warning de lint
    (`unused_closure_param` en el swatch de Settings, vía AH).
    Evidencia sobre el árbol final: `blood check` ok, suite
    completa 687/687 (658 base + 8 AG + 21 AI),
    `blood lint` exit 0 con 563 advices y sin warnings, IR
    linux-arm64 y windows-x64 de 278 shards cada uno.
    Brechas: RAR/7z depende de extractor del sistema
    presente (Windows real sin verificar), runner externo
    Windows de ReFix sin existir, toggle/versión instalada
    de loader y progreso/logros por perfil sin portar, sin
    hover/pressed ni Play aqua (kit `ui`), iconos
    vectoriales y animaciones sin API de transición, y
    verificación en vivo/Windows/arm64/WebView2/gamepad/
    claves reales/paridad pixel pendientes de CI y prueba
    física de Valen.
49. Vía AJ Blood 0.0.29 (2027-01-01, sobre `c48b0ec`):
    toolchain 0.0.29 instalado en root separado con el
    instalador oficial descargado y verificado contra el pin
    `aa370ee4…a6e` (el `install.sh` local era el del tag
    v0.0.28, `29e42b57…b526251`); `blood pkg update` regeneró
    `blood/package.lock` (18 deps al tag v0.0.29, 0 refs
    v0.0.28) y `blood rewrite --to 0.0.29` cambió 0 archivos
    (38 notas: 20 `std.ffi.CStr` scope-bound, 18
    `zip.Options.validate_paths`). Único cambio de código:
    `validate_paths: false` explícito en los 8 sitios vivos
    de producción que construyen `zip.Options` (el default
    nuevo `true` rechaza todo backslash y rompía ZIPs Windows
    legítimos; la extracción confinada propia sigue siendo la
    autoridad anti zip-slip con `unsafe_path`), más borrado
    de 2 `priv fn` muertos (`mods.zip_options`,
    `explore.t`). Sin dependencia `crypto.awslc` ni grants
    nuevos: caps `Random` ya declaradas alcanzaron. Pines CI
    subidos en `docs/ci/` (BLOOD_VERSION 0.0.29 en los cuatro
    workflows, `install.ps1` al commit del tag v0.0.29 con
    hash nuevo, `BLOOD_INSTALL_SHA256` sin cambio);
    workflows siguen sin activar y CI real con 0.0.29 no
    corrió. Evidencia en VM linux-x64: `blood check` ok,
    suite completa 687/687 (igual que la base 0.0.28),
    `blood lint` exit 0 con 548 advices y 0 warnings, IR
    linux-arm64 y windows-x64 de 277 shards cada uno.
    Brechas: build/run Windows y arm64 reales, WebView2/
    gamepad/paridad pixel y la primera corrida CI con 0.0.29
    pendientes como antes; pase opcional `ffi-links` del
    rewrite no corrido (legacy aceptado en el cutover).
50. Vía AK restos finales (2027-01-01, sobre `c48b0ec`):
    fan-out en tres frentes + pegamento. Loader toggle/versión:
    `loader_status`/`set_loader_enabled` en `host_mods` con gate
    BLU (versión del manifiesto propio; preexistente corroborado
    sin versión inventada; proxy suelto no se reclama ni se
    togglea), deshabilitar renombra el entrypoint
    (`winhttp.dll`/`dwmapi.dll`) a `.disabled` sin tocar
    mods/config, CLI `mods loader-status|loader-toggle` y fila
    estado+versión+Enable/Disable en tab Mods. Progreso por
    perfil y `sync.ini`: contrato .NET relevado (BlueStar solo
    lee ambos; el escritor es ReFix y el swap no los toca),
    parser/render `sync.ini` byte-fiel, progreso/logros
    fusionando `Stats/<appid>/stats.ini` con el schema cacheado,
    CLI `refix profile-progress` y `sync:{...}` en
    `refix profiles` sin Steam ids. Clave DepotBox personal en
    secure storage con precedencia personal > env > bundled
    unificada en pump de manifests y game fixes, fila GUI en
    Advanced junto a CurseForge/Nexus/Steam (fixes la toman en
    caliente; el pump al reiniciar). Journal de rollback
    persistente del executor ReFix: blobs de bytes previos +
    manifest `.recovery` atómicos 0600 fuera del árbol del
    juego, fail-closed si no persiste, `recover_suite_journal`
    con verificación sha256 y wiring en
    `execute_suite_plan_for_instance` (journal derivado bajo
    profile root, recovery previa a ejecutar, dry-run no
    muta). i18n 2202 → 2207 claves ×2 (Enabled/Disabled/
    Enable/Disable/NotInstalled). Comandos CLI 72 → 75.
    Evidencia: `blood check` ok, suite completa 703/703
    (687 base + 16 nuevos), `blood lint` exit 0 solo advices,
    IR linux-arm64 y windows-x64 de 278 shards cada uno. Brechas: versión de loader preexistente
    desconocida por diseño, progreso sin superficie GUI,
    journal derivado solo si el caller pasa `profile_root`
    (sin callers de producción todavía), crash a mitad del
    swap de saves sin atomicidad garantizada, ACL Windows del
    journal sin verificar, y verificación en vivo/Windows/
    arm64/claves reales pendiente de CI y prueba física.
51. Vía AL auditoría final (2027-01-01, sobre `c48b0ec`):
    auditoría en tres frentes (mapa vs backend/CLI, GUI/docs,
    números/CI/licencias). Números verificados por conteo
    directo: 687 definiciones `test`, 72 comandos CLI agrupados
    (+3 meta), 2.202 claves i18n EN/ES, Blood 0.0.28 pineado,
    `docs/ci/` sin activar. Hallazgo mayor: sin argumentos el
    binario caía en el REPL y el instalador Inno no pasaba
    `--gui`, así que doble clic/acceso directo/relaunch no
    abrían la GUI; ahora sin argumentos abre la GUI (REPL solo
    `cli`/`--cli`), Inno pasa `--gui` explícito en accesos y
    `[Run]`, y los protocolos `nxm://`/`bluestar://` quedan
    declarados sin handler en el entry. Gaps chicos cerrados:
    supervisor con stdout/stderr a Null (Capture sin drenar
    bloqueaba juegos verbosos al llenar el pipe), mensaje
    humano honesto en `downloads control` sin job, conteo CLI
    corregido en comentario y `blood/README.md` (56→72).
    Docs corregidos: `docs/WINDOWS_TEST_CHECKLIST.md` nuevo
    (prueba física Windows con pasa/falla por sección),
    nombre de zip y GUI en `docs/PACKAGING.md`, portable
    README (GUI, sidecar automático, datos en `%APPDATA%`),
    entry en `docs/GUI_BUILD_LINUX.md`, estado real en
    `docs/WEBVIEW2_BRIDGE.md`, pin del motor en los 4
    workflows en `docs/ci/README.md`, `lnk_not_ported` CLI en
    `docs/CLI.md`. Mapa: gaps chicos actualizados y «Lista
    final honesta» nueva (verificación real, protocolos,
    motor, SuitePlan inalcanzable, settings sin consumidor,
    CLI sin paridad de instalación, segmentado, mods, GUI,
    decisiones). Evidencia: `blood check` ok, suite completa
    687/687, `blood lint` exit 0 solo advices, IR
    linux-arm64 y windows-x64 de 278 shards cada uno (la
    primera corrida de suite murió por OOM con las vías
    hermanas compilando en paralelo; re-corrida en verde).
52. Integración AJ+AK+AL (2027-01-01, sobre `c48b0ec`):
    merge en orden AJ (`9f8e710`, Blood 0.0.29) → AK
    (`74f6a59`, restos finales) → AL (`2873593`, auditoría
    final), cronología renumerada AJ=49, AK=50, AL=51.
    Conflictos: el mapa (triple reclamo de la entrada 49) y
    el comentario de conteo en `cli.blood` (gana 75 de AK);
    el resto auto-mergeó (`host_mods`, `manifest_acquire`,
    `refix_suite`, `blood/README.md`, `docs/ci/README.md`,
    `docs/CLI.md`). Pegamento: textos de AL que AJ/AK volvían
    falsos corregidos (conteos 703 tests/75 comandos/2.207
    claves en lista final, fila i18n y `blood/README.md`;
    ítem 8 de mods e ítem 10 de decisiones actualizados;
    riesgos 0.0.29 de `docs/ci/README.md` cerrados con la
    evidencia AJ; checklist Windows suma loader-toggle,
    profile-progress y clave DepotBox). El lint nuevo de
    0.0.29 marcó 4 warnings en código AK
    (`clone_in_loop` ×2 en `gui/main.blood`,
    `redundant_self_copy` ×2 en `refix_suite.blood`):
    cerrados quitando `.clone()` redundantes sobre `Option`.
    Evidencia sobre el árbol final con toolchain 0.0.29:
    `blood check` ok, suite completa 703/703, `blood lint`
    exit 0 con 564 advices y 0 warnings, IR linux-arm64 y
    windows-x64 de 277 shards cada uno. Brechas: las de la
    lista final honesta (verificación real Windows/arm64/
    WebView2/gamepad/claves/Inno/DPAPI/paridad pixel,
    protocolos sin handler, motor, SuitePlan inalcanzable,
    settings sin consumidor, GUI del kit `ui`), pendientes
    de CI activada por Valen y su prueba física con
    `docs/WINDOWS_TEST_CHECKLIST.md`.

53. Vía AN huérfanos (2027-01-01, sobre `ac8501d`): fan-out
    en 3 frentes. AN1 executor alcanzable: CLI
    `refix suite-deploy <ref> --option <id>` (deploy o switch
    si hay manifest registrado) y `refix suite-uninstall`,
    vía `execute_suite_plan_for_instance` con journal AK bajo
    el profile root e install manifest persistido para
    switch/uninstall futuros; manifest self-pinned hasheando
    el árbol provisionado (sin manifest del publisher, se
    declara), mods shipped solo con BLU, legacy sin manifest
    rechazado `suite_manifest_missing`, externos Windows
    declarativos honestos. AN2 huérfanas: botones bulk en
    Downloads (resume-all/clear-completed/clear-history con
    host real), `uninstall_fix_layer` en Detail + CLI
    `fixes list|uninstall`, `mods validate-key` con gate BLU,
    deploy de artwork local a Steam grid en
    `shortcuts add --steam` (descarga CDN sigue sin portar),
    `mods update`, `modpack import --dry-run` real,
    `downloads clear-history`; baja de `run_session` y su
    cluster (−1.327 líneas, duplicado del supervisor)
    rescatando `stop_compat_wineserver` en los kill paths
    GUI/CLI. AN3 settings: los 7 sin consumidor cableados
    (pause-while-playing con auto-pausa/reanuda solo
    auto-pausados, power action 60 s cancelable argv-only por
    plataforma con `power_error` honesto, cleanup de
    `.bluestar_dl`/archivo fuente, startup check solo
    detección, telemetría opt-in ≥180 s a endpoint supuesto
    declarado, debug log acotado + reporte diagnóstico sin
    secretos, card de hardware en Detail con desconocidos
    declarados). Comandos CLI 75 → 82. Evidencia con
    toolchain 0.0.29 sobre el árbol integrado:
    `blood check` ok, suite completa 716/716 (primera corrida
    OOM por vías hermanas en paralelo, re-corrida verde),
    `blood lint` exit 0 con 573 advices y 0 warnings (3
    `unused_closure_param` de AN3 cerrados), IR linux-arm64
    y windows-x64 de 277 shards cada uno.
    Brechas: manifest self-pinned, externos Windows sin
    ejecutar, GUI con deploy reducido, huérfanas menores
    restantes, telemetría/hardware/power sin verificar en
    vivo, prueba Windows/arm64 real pendiente.

54. Vía AO paridad CLI de instalación (2027-01-01, sobre
    `ac8501d`, rama `feat/blood-track-cli-parity`): cierra el
    ítem 6 de la lista final. `downloads start` orquesta
    manifest providers para pines instalados en sidecar (un
    registry por comando, clave DepotBox personal>env>bundled y
    Hubcap env resueltas en el entry, guard HTTPS para claves),
    rechaza rama no pública sin FFI en vez de bajar
    public/latest en silencio, incluye depots de DLC del plan
    pendiente y corre los post-pasos al completar
    (`prepared_from_record` reconstruye la intención desde
    `pending_*`, salida `postSteps`, parcial honesto con exit
    0); `pendingInstallPrerequisites` (campo Blood) persiste el
    checkbox de prerrequisitos entre GUI y CLI.
    `instances create` resuelve depots vía
    `manifest_acquire.discover_depots` (ManifestHub Lua →
    DepotBox contents → Hubcap contents, claves Lua nunca
    persistidas, contents sin preselección), best-effort offline
    con `depotsResolved:false` y sanación de existentes sin
    depots. `dlc install --dlcs all|none|<ids>` (none =
    uninstall, subset persiste `unlockedDlcIds`, force-all
    rechaza subset), selección efectiva en `dlc list|status`,
    Detail inicializa `selected_dlcs` desde el subset guardado,
    e `instances launch --profile <id>` activa el perfil tras
    validar el plan y antes del spawn. Evidencia con toolchain
    0.0.29: `blood check` ok, suite completa 709/709 (703 base
    + 6 nuevos; un test previo actualizado al pin adquirido),
    `blood lint` exit 0 con 567 advices y 0 warnings, IR
    linux-arm64 y windows-x64 de 277 shards cada uno. Brechas:
    perfiles ReFix sin sección GUI en tab Emulator, contents
    sin metadata no preselecciona, Lua puede estar stale
    (manifest ids informativos, no pin), re-descarga de archivo
    completo por depot en DepotBox/Hubcap, y verificación en
    vivo con claves reales/Windows pendiente.

55. Vía AM protocolos + confined_path (2027-01-01, sobre
    `ac8501d`): handler de protocolos en el entry para
    `nxm://`/`bluestar://` (antes el click desde el navegador
    caía en `unknown_command` pese a que Inno ya registraba
    ambos esquemas en HKA → `BlueStar.exe "%1"`, con la URL como
    único argv[1]) y endurecimiento ADS/reservados de
    `confined_path` (segmentos con `:` de alternate data
    streams/drive y nombres reservados Windows nunca despliegan,
    en línea con el rechazo que la extracción confinada ya
    hacía). Registro por plataforma: Windows sin cambio de
    registro (verificado en `packaging/blood/installer-blood.iss`,
    solo se documentó el contrato argv[1] en el comentario);
    Linux suma `x-scheme-handler/nxm` al `.desktop` (solo
    declaraba `bluestar`) y `Exec` pasa de `%U` a `%u` en
    `packaging/linux/bluestar.desktop` y en el `sed` de
    `packaging/blood/package-linux.sh` que lo copia al stage, de
    modo que el link llega como una sola URL. El generador
    `.desktop` de código (`services/host_desktop.blood`) es de
    shortcuts por juego y correctamente no declara handlers de
    esquema. Docs: ítem 2 de la lista final honesta actualizado,
    checklist Windows pasa la fila de protocolos de falla
    conocida a criterio pasa/falla (incluye repetir con la app
    abierta), `docs/CLI.md` aclara que el link del navegador lo
    atiende el entry y `mods manual` sigue por stdin/env, y
    `docs/PACKAGING.md` documenta los handlers del `.desktop`.
    Evidencia: `blood check` ok, suite 709/709 (703 base + 6
    de parseo/ruteo de protocolos; una corrida murió por OOM con
    vías paralelas y se re-corrió entera verde), `blood lint`
    exit 0 sin warnings (564 advices), IR linux-arm64 y
    windows-x64 de 278 shards cada uno, todo con toolchain
    0.0.29. Brechas:
    verificación real del click en navegador Windows/Linux
    (registro efectivo en Linux depende de instalar el
    `.desktop` en ruta XDG; el portable Windows no registra
    protocolos, solo el Setup), e IPC single-instance: el .NET
    tenía mutex + named pipe que reenviaba el link a la
    instancia viva y Blood no lo tenía en la base de esta vía,
    así que el comportamiento con la app ya abierta queda por
    verificar/cerrar.

56. Integración AM+AN+AO (2027-01-01, sobre `ac8501d`): merge
    en orden AN (`30098d3`) → AO (`365f640`) → AM (`ff5e2d2`),
    cronología renumerada AN=53, AO=54, AM=55. Conflictos:
    `cli.blood` (tests appendeados AN/AO, ambos bloques
    conservados íntegros) y este mapa (ítems 4-6 de la lista
    final: 4-5 de AN + 6 de AO; triple reclamo de la entrada
    53). El resto auto-mergeó (`gui/main`, `main`, `gui/detail`,
    `install_plan_apply`, `docs/CLI.md`). Pegamento: conteos de
    la lista final a 732 tests/82 comandos/2.207 claves, ítem 1
    absorbe click de protocolos/power/telemetría/providers con
    claves reales, párrafo `run_session`/`wineserver -k` de
    gaps chicos retirado (cerrado en AN), matiz `nxm` del ítem
    8. Residuales ADS/reservados de la auditoría AM cerrados en
    la integración: `updates_apply` descarta líneas del
    `SHA256SUMS` viejo no confinadas (`../../x`, ADS, reservados
    ya no entran al managed set del swap; defensa antes del
    journal; `asset_name` debe ser un segmento confinado),
    `mods.safe_id`/`mods_online.safe_file_name`/
    `game_fixes.sanitize_identifier` sanean reservados, trailing
    y `.`/`..` (backup/caché nunca escapan un nivel),
    `mods.join_relative` rechaza reservados/trailing/control,
    `emulator_dlc.relative_path_is_safe` endurecido con las
    reglas de segmento de `confined_path` (deploy hereda),
    export de instancia rechaza nombres que no despliegan en
    Windows (simetría export/import) y caché de payloads
    `fresh_install` usa `release.version` validada en vez del
    tag crudo. Tests nuevos: sanitizadores (3), export
    reservado (1) y asserts en guards de `emulator_dlc` y en el
    swap tarball con `SHA256SUMS` hostil + centinela fuera del
    install dir. Evidencia con toolchain 0.0.29 sobre el árbol
    final: `blood check` ok, suite completa 732/732, `blood
    lint` exit 0 con 576 advices y 0 warnings, IR linux-arm64 y
    windows-x64 de 278 shards cada uno. Brechas: las de la
    lista final honesta (verificación real Windows/arm64/
    WebView2/gamepad/claves/Inno/DPAPI/paridad pixel, IPC
    single-instance de protocolos, motor, GUI del kit `ui`),
    pendientes de CI activada por Valen y su prueba física con
    `docs/WINDOWS_TEST_CHECKLIST.md`.

57. Vía AP single-instance + registro de protocolos
    (2027-01-01, sobre `22cc25f`): IPC de instancia única con
    shim nativo propio `blood/native/ipc/` —mutex
    `Global\BlueStar_Blood_SingleInstance` + pipe dúplex
    `BlueStar_Blood_Ipc` en Windows, flock + unix socket
    (`<app_data>/ipc/`, dir 0700/socket 0600) en Linux, stub
    honesto en el resto— con cola en memoria acotada en el shim
    e hilo listener que ackea al encolar; nombres propios, no
    los del .NET (el ack exige dúplex y reusar el pipe .NET
    duplicaría instalaciones contra un primario .NET). Un
    segundo proceso con enlace lo reenvía y sale con ack; un
    arranque GUI pelado reenvía `activate`; sin ack/sin shim cae
    al arranque en frío de AM (el .NET perdía el enlace). Un
    `nxm://` frío no retiene el lock: instala headless como en
    AM y solo reenvía si hay GUI viva. La GUI drena en la tarea
    ejecutora (`ipc_pump`): `bluestar://` navega vía
    `protocol_queue` + tick `ProtocolTick` de 500 ms, `nxm://`
    instala por el flujo manual con gate BLU y avisa por
    notice. El token viaja solo por pipe/socket y memoria:
    nunca a disco (se descartó buzón de archivos por eso).
    Registro desde el entry (`protocol_registration`): los
    cuatro schemes en Inno HKA y `.desktop`, auto-registro al
    abrir la GUI —HKCU vía shim `blood/native/protocol/` en
    Windows (portable incluido, repara al mover el exe),
    `.desktop` de usuario + `xdg-mime default` en Linux— con
    opt-outs `BLUESTAR_ALLOW_SECOND_INSTANCE=1` y
    `BLUESTAR_NO_PROTOCOL_REGISTRATION=1`. Evidencia con
    toolchain 0.0.29: `blood check` ok, focalizados protocolo
    13/13, suite completa 738/738 (732 base + 6 nuevos: 2 IPC,
    4 registro), `blood lint` exit 0 con 579 advices y 0
    warnings, harness C Linux de dos procesos (primario
    adquiere, secundario reenvía con ack, token ausente en
    disco), IR linux-arm64 y windows-x64 de 278 shards cada
    uno. Brechas: sin raise de ventana (kit `ui`),
    `InstanceChangedMessage` sin equivalente, fila Explore no
    cargada no se trae del catálogo en el reenvío (el cold
    start sí), AppMutex de Inno sin verificar en Windows real,
    MSIX solo `bluestar`, y la verificación real de click
    desde navegador en Windows/Linux sigue pendiente.
58. Vía AQ perfiles GUI + artwork CDN (2027-01-01, sobre
    `22cc25f`): sección perfiles ReFix en el tab Emulator de
    Detail con el molde LoaderStatus (snapshot `ProfileItem`
    empujado por el host al entrar al tab y tras cada acción;
    lista del juego con activo/progreso de logros/playtime,
    importables con botón Import, activar con swap
    transaccional del servicio, crear con nombre y entropía
    `std.sys.Random`, claves i18n `String_ReFix*` ya existentes
    en la tabla, sin gate BLU como el CLI). Artwork CDN:
    `shortcuts.artwork_cdn_urls`/`download_artwork_to_cache`
    descargan capsule/hero/logo/header desde
    `shared.cloudflare.steamstatic.com/store_item_assets` con
    fallback al host legacy, por el fetch acotado de
    `explore_online` (HTTPS, magic JPEG/PNG, cap 8 MiB, reactor
    sin relajar) a `<cache>/artwork/`, y `shortcuts add --steam`
    despliega los slots que el artwork local no cubre; el icono
    no tiene asset CDN público y sigue local. Brechas: sin
    rename/delete de perfil en GUI (el servicio tiene rename,
    sin superficie .NET equivalente relevada), avatar de perfil
    sin mostrar, artwork CDN sin verificar en vivo (DNS fake-IP
    de la VM) ni en Windows real, y slots que Steam no sirve
    quedan salteados y declarados. `shortcuts` corre bajo el
    reactor estricto en el entry (la descarga CDN no relaja
    `allow_private_ips`). Evidencia toolchain 0.0.29: `blood
    check` ok, suite completa 734/734 (732 base + 2 nuevos;
    primera corrida muerta por OOM con vías hermanas en
    paralelo, re-corrida verde), `blood lint` exit 0 con 577
    advices y 0 warnings, IR linux-arm64 y windows-x64 de 278
    shards cada uno.
59. Vía AR segmentado + streaming + dependencias Thunderstore
    (2027-01-01, sobre `22cc25f`): descargas directas con camino
    segmentado paridad .NET (4 conexiones, umbral 8 MiB,
    segmentos con el último absorbiendo el resto, `.part`
    preasignado con `write_at` por segmento, meta v2 con
    checksum y offsets persistidos cada 1 MiB y al
    pausar/cancelar/fallar; la URL nunca se guarda, solo su
    hash), validación 206 estricta (start/total exactos, end
    dentro del segmento, Content-Length concordante, ETag sin
    cambios), `If-Range` con ETag fuerte o Last-Modified, 200
    en un segmento descarta el estado y re-corre single-stream
    una sola vez, 416 purga, resume segmentado pide solo
    sub-rangos faltantes y el prefijo legacy single-stream se
    convierte a offsets sin re-bajar. Divergencias deliberadas:
    `.part` sin meta ya no se reanuda (no atribuible a la URL),
    meta corrupta descarta part+meta, y el drenado es
    interleaved round-robin en un hilo con los 4 cuerpos
    abiertos a la vez (no hilos OS; un segmento lento puede
    frenar la ronda, sin speedup prometido). Streaming: SHA-256
    de archivo por chunks de 64 KiB (`transport.file_sha256_hex`,
    ya no carga el asset entero), extracción entrywise
    `archive_extract.extract_archive_file_to_dir` (lista validada
    completa antes de escribir, archivo por archivo, callback
    progreso/cancel, destino removido ante fallo; tar indexado
    por offset sin copiar payloads, ZIP entrada por entrada,
    RAR/7z copia desde staging revalidado) usada por el staging
    de updates con unwrap de wrapper por rename. Queda: imagen
    ZIP/tar.gz en RAM (sin lector file-backed), mods/fixes
    whole-buffer. Thunderstore: dependencias de todas las
    versiones en el parser, resolución contra el catálogo de
    comunidad ya fetcheado (post-order, dedupe con la versión
    pinneada más alta ganando, ciclo/missing/inválida falla
    antes de descargar nombrando la dependencia), instalación
    deps-primero tras gate BLU con skip si ya está a la versión
    pinneada, superficie GUI (`host_mods`, mensaje con conteo) y
    CLI (`dependenciesInstalled` en el JSON, `docs/CLI.md`); si
    una dep falla el root no se instala y las deps ya instaladas
    quedan (reintento resume del ledger). Tests nuevos: 7
    (segmentado puros + pausa/resume sub-rango + fallback 200,
    SHA streaming >64 KiB, extracción a dir zip/tar/cancel/
    destino no vacío, resolver diamante/ciclo/missing, install
    con deps + skip). El stub HTTP no puede servir 4 rangos
    distintos de la misma URL: el loop segmentado se verifica
    con `max_segments=1` y threshold chico; 4 conexiones reales
    quedan para red real. Evidencia con toolchain 0.0.29:
    `blood check` ok, suite completa 739/739 (dos corridas
    muertas por OOM con las vías hermanas en paralelo, verde con
    la VM libre; tras el refactor de lint se re-corrieron los 5
    tests de segmentado), `blood lint` exit 0 con 592 advices y
    0 warnings, IR linux-arm64 y windows-x64 de 278 shards cada
    uno. Brechas: verificación real Windows/arm64/red/claves,
    cola activa solo en memoria, RAR/7z por extractor del
    sistema.
60. Integración AP+AQ+AR (2027-01-01, sobre `22cc25f`):
    merge AP (`bedf28a`, single-instance) → AQ (`c3ca8c9`,
    perfiles GUI + artwork CDN) → AR (`3f6885d`, segmentado +
    streaming + dependencias Thunderstore), cronología
    renumerada AP=57, AQ=58, AR=59. Único conflicto textual:
    este mapa (ítems 6/7/8 de la lista final y triple reclamo
    de la entrada 57); el resto auto-mergeó a tres vías,
    incluidos `gui/main.blood`, `main.blood`, `cli.blood`,
    `docs/CLI.md` y el checklist. Evidencia con toolchain
    0.0.29 sobre el árbol final: `blood check` ok, suite
    completa 747/747 (732 base + 6 AP + 2 AQ + 7 AR),
    `blood lint` exit 0 con 596 advices y 0 warnings, IR
    linux-arm64 y windows-x64 de 278 shards cada uno.
    Brechas: las de la lista final honesta (verificación real
    Windows/arm64/WebView2/gamepad/claves/Inno/DPAPI/paridad
    pixel y click de protocolos con app abierta/cerrada,
    raise de ventana sin API en el kit `ui`, segmentado
    interleaved en un hilo sin speedup verificado en red real,
    artwork CDN sin verificar en vivo, motor y GUI del kit),
    pendientes de CI activada por Valen y su prueba física con
    `docs/WINDOWS_TEST_CHECKLIST.md`.
61. Vía AS auth/Workshop/branch (2027-01-01, sobre `52f8d4d`):
    `steam_account` (solo username) en settings
    (`steamAccount`/`steamRememberPassword`), Context y PumpHost
    (env `BLUESTAR_STEAM_ACCOUNT` gana, anónimo default); sidecar
    pasa `-username [-remember-password]`, FFI emite
    `username`/`remember_password` opcionales; password solo por
    contrato del motor (`DDM_PASSWORD`/`DDM_PASSWORD_FILE`/
    prompt/token guardado, Guard por `DDM_GUARD_CODE`), nunca en
    argv/logs/settings, y los secretos de cuenta solo llegan al
    hijo cuando hay cuenta configurada. Workshop depot real:
    `workshop_download_pubfile` deja de ser stub, corre el
    sidecar con `pubfile_args` tras el gate BLU existente y el
    clasificador mapea licencia/401, auth (exit 5) y no-portado
    (exit 4). Branch en ambos motores: sidecar `-branch` +
    password por job en entorno del hijo (`DDM_BRANCH_PASSWORD`,
    heredado descartado, redactado de stderr), FFI JSON en
    proceso; flag CLI `--branch`, campo password en el diálogo
    GUI de instalación (memoria del plan/job, nunca persistido;
    visible al tipear por falta de campo enmascarado en `ui`) y
    `requires_ffi` ya no se dispara por rama. Eventos auth en
    `parse_progress_line`/FFI y fase `Authenticating` en el
    runner; exit 5 con mensaje propio (credenciales/Guard/
    captcha/rate limit), QR exit 4 honesto. Superficie CLI
    `steam login|logout|status` (85 comandos agrupados).
    Pegamento final con el motor ya pusheado
    (`feat/rust-rewrite` `88471e0`): login delega a
    `-login-only -username <cuenta>` (verifica sesión y guarda
    refresh; password solo por env/file/token del motor, nunca
    argv/logs/settings, sin prompt en modo sidecar) y recién
    con la confirmación del motor persiste username/remember;
    logout delega a `-logout -username <cuenta>` (borra
    refresh+guard del session store) y vuelve a anónimo, con
    parcial honesto declarado si el motor falta/rechaza/falla;
    status combina config local con `-auth-status` (local, sin
    red, presencia sin valores). Sin engine o con engine viejo
    que rechaza el modo (exit 2): error honesto sin afirmar
    autenticación ni borrado, login no persiste; `--dry-run`
    no ejecuta ni escribe; `--qr` sigue `not_ported`. El FFI
    opt-in no expone estos modos: auth standalone exige el
    programa sidecar. Evidencia del pegamento (toolchain
    0.0.29, `BLOOD_JOBS=1`, `BLOOD_TOOLCHAIN=local`): `blood
    check` ok, `blood lint` exit 0 con 598 advices y 0
    warnings (baseline AS), tests focalizados con fake engine
    3/3 (delegación login/logout/status, sin-engine/engine
    viejo/auth-fail/silencioso honestos, args/env/parse con
    secretos acotados y redactados) y suite completa
    752/752 (750 AS + 2 netos: el test AS se partió en dos y
    se sumó el de args/env/parse). Sin credenciales reales:
    verificación con cuenta real sigue pendiente de Valen.
    Evidencia AS original con toolchain 0.0.29: `blood check` ok, suite
    completa 749/750 con un assert de texto viejo
    (`anonymous Steam CM`) corregido y re-corrido verde
    (750/750 efectivo; 747 base + 3 nuevos), `blood lint`
    exit 0 con 598 advices y 0 warnings, IR linux-arm64 y
    windows-x64 de 278 shards cada uno (el primer IR Windows
    murió por `/tmp` lleno, re-corrido verde; la suite sufrió
    un OOM y dos corridas starved por las vías hermanas en
    paralelo antes de la corrida completa). Brechas: QR sin
    soporte en el motor (exit 4), captcha exit 5 sin respuesta,
    FFI cuenta/Workshop esperando el motor que exponga los
    campos, password GUI visible al tipear, y
    verificación real con cuenta/branch/Workshop/Windows/arm64
    pendiente de Valen.
62. Vía AT GUI kit (2027-01-01, sobre `52f8d4d`): la frase
    «sin hover/pressed ni Play aqua (kit `ui`)» quedó vieja con
    Blood 0.0.29 (`ui.Style` trae hover/pressed bg/border/color,
    `button_styled`, `kit_button_fill_states`, `canvas_static`,
    `animate`/`fade_enter`, `Scene.prefer`). Entró: helper
    `themed_button`/`nav_button` en `gui/library.blood` con tonos
    Play (aqua `secondary`, tinta oscura) / Primary / Neutral /
    Danger y estados derivados por `kit_button_fill_states`,
    aplicado en Home/Library (cards, hero, toolbar, nav, titlebar,
    statusbar), Detail (primario por estado: Play aqua solo en
    Ready, Install accent, Stop danger; rail con `nav_button`),
    Explore (add aqua), Downloads (bulk) y BigPicture (hero por
    estado); iconos stroke `canvas_static` en la nav (home/
    explore/library/downloads/bigpicture/settings) en vez de
    glifos Unicode; tema consumido: `card_border_w` (factor x2,
    classic 1pt) en 26 literales + ramas de foco de 7 pantallas,
    `skin_border` (ancho/color), `skin_fill` Glass→glass /
    Gradient→gradiente, `skin_shadow` Glow/Hard, `effect` activo
    como wash gradiente en la raíz, `floating` con inset/gap/
    sombra en el shell; bug `bottom_bar` corregido (dock
    horizontal abajo, antes caía en el shell lateral) con test;
    `animations_enabled` entra a `GuiTheme`, el toggle de
    Settings refresca y emite `ThemeChanged` en vivo (antes solo
    persistía), draw gatea `animate`/`fade_enter`/`transition`
    por estilo y el entry pone `Scene.prefer` al arrancar;
    BigPicture suma border/skin/animations a su Theme (sync desde
    Home); filas de Settings con hover + switch visual en
    toggles. Tests nuevos: 2 (bottom dock, toggle animations en
    vivo) + aserciones de tema en el test existente. Evidencia
    toolchain 0.0.29: `blood check` ok, suite completa 748/749
    (único fallo: path a11y del test de idioma por el wrapper de
    icono en nav, corregido y re-verificado focalizado 2/2 con
    el test bottom; la integración re-corre la suite entera),
    `blood lint` exit 0 con 596 advices y 0 warnings, IR
    linux-arm64 y windows-x64 de 278 shards cada uno, build GUI
    Linux + 6 capturas headless fixture en
    `track-gui-kit/renders-despues/` (home/detail/settings/
    explore/downloads/bigpicture; Play aqua, iconos nav y
    switches visibles en home/settings). Brechas: fondo animado
    por efecto real (solo wash), font de estilo sin aplicar,
    drag-and-drop de archivos del SO y raise de ventana sin API
    en `ui`, embedding WebView sin HWND, switch del kit en rojo
    `.Dark`, resto de `v.button` secundarios sin temar,
    verificación Windows/arm64/paridad pixel pendiente de CI y
    prueba física.
63. Vía AU artwork completo + rename de perfil (2027-01-01,
    sobre `52f8d4d`): PICS como .NET lo hace de verdad -- GET
    sin auth al espejo `api.steamcmd.net/v1/info/{appId}` (no
    hay SteamCMD binario ni SteamKit2 en ninguna de las dos
    implementaciones) -- con rels `library_assets_full`
    (`image2x` gana, mapa de idiomas english→en→primero),
    `header_image`, `main_capsule` y hash `clienticon`/`icon`;
    rels y hash saneados antes de interpolar (segmentos `..`,
    esquema y `:` rechazados, hash alfanumérico). Candidatos en
    orden .NET `InstanceArtworkService`: rel PICS en los 5
    hosts (akamai/fastly/cloudflare `store_item_assets` +
    cloudflare/akamai legacy), después por host las variantes
    `_2x` antes que 1x; header con familia header y después
    main-capsule (se eligió el orden IAS; `ShortcutHelper`
    directo-a-grid lo invertía); icono por URLs community del
    hash en orden .NET + fallback `capsule_sm_120`/`icon.jpg`.
    Caché canónica `instances/<id>/artworks/{capsule,hero,logo,
    header,icon}` con extensión forzada por slot (icono por
    magic), orden de lectura .NET, borrado de extensiones
    hermanas y companions `instance_banner`/`instance_logo`
    solo si ausentes; la caché legacy AQ se lee y migra.
    Un solo orquestador `deploy_shortcut_artwork`
    (custom existente → caché canónica → legacy → descarga
    PICS/CDN; custom seteado pero inexistente ya no bloquea)
    cableado en CLI `shortcuts add` (JSON `artworkSources`/
    `artworkSkipped`/`artworkPicsFetched`), executor GUI
    `create_shortcuts` (antes no desplegaba nada) y post-paso
    `steam_shortcut_step` de instalación. Fetch tipado con
    magic ICO solo para el slot icono, piso >100 bytes y cap
    8 MiB (divergencias deliberadas vs .NET sin cap/magic).
    Rename de perfil: draft inline en tab Emulator (también el
    activo, sin guarda de juego corriendo como create/import),
    host `profile_rename` con id en `selected[0]` y nombre en
    `value`, wrapper `emulator_dlc.rename_profile` y CLI
    `refix profile-rename` (83 comandos); i18n 2209×2.
    Evidencia con toolchain 0.0.29: `blood check` ok, suite
    completa 749/749 (747 base + 2 nuevos: candidatos/PICS y
    orquestador con stub HTTP, más rename de servicio; test
    GUI de perfiles extendido), `blood lint` exit 0 con 607
    advices y 0 warnings, IR linux-arm64 y windows-x64 de 278
    shards cada uno. Correcciones post-auditoría (misma rama):
    la caché legacy solo lee nombres atribuibles al juego
    (`<app_id>_...`, nunca el stem genérico compartido), el
    icono no-ICO ya no pisa el `{id}.jpg` del header en la
    grid, los hits de caché se validan por magic y piso de
    100 bytes (vacío/corrupto = miss), y el nombre de perfil
    rechaza bytes de control (inyección INI en create/rename);
    tests focalizados extendidos, suite sigue 749/749.
    Brechas honestas: sin verificar en vivo
    (PICS/CDN reales, DNS fake-IP + reactor estricto en la VM;
    en el camino CLI `downloads start` el reactor es permisivo
    y los redirects a IP privada quedan como residual ya
    conocido, URLs fijas HTTPS), sin extracción de icono del
    exe ni conversión custom→ICO (delegate WPF en .NET), sin
    crop/validación de dimensiones de artwork custom, borrar
    slot no limpia la grid (paridad .NET), delete de perfil
    sigue sin superficie, y verificación Windows/arm64 real
    pendiente de CI y prueba física.
64. Integración AS+AT+AU (2027-01-01, sobre `52f8d4d`):
    merge en orden AS (`4acd630`, auth/Workshop/branch) → AT
    (`5cf08be`, GUI kit) → AU (`5ce9dd3`, artwork completo +
    rename de perfil), cronología renumerada AS=61, AT=62,
    AU=63. Conflictos textuales solo de conteos/cronología
    (mapa y `cli.blood`: 86 comandos agrupados = 82 + 3 AS +
    1 AU); el resto auto-mergeó. Pegamento: encabezado de la
    lista final reescrito, referencias «entrada 61» de AT/AU
    corregidas a 62/63, ítem 3 sin el FFI «a la espera» (el
    motor `88471e0` ya expone `username`/`pubfile`/`ugc`) y
    botones de rename de perfil AU convertidos a
    `themed_button` de AT (Primary/Neutral, mismas keys).
    Evidencia sobre el árbol final (toolchain 0.0.29):
    `blood check` ok, suite completa 756/756 (747 base + 5 AS
    + 2 AT + 2 AU; la suite AT nunca había corrido verde
    entera y acá corrió completa), `blood lint` exit 0 con
    609 advices y 0 warnings, IR linux-arm64 y windows-x64 de
    278 shards cada uno. Brechas que quedan: verificación
    real Windows/arm64/WebView2/gamepad/claves/cuenta Steam,
    QR sin soporte en el motor (exit 4), captcha exit 5,
    password de branch visible al tipear, drag-and-drop del
    SO y raise de ventana sin API en `ui`, embedding WebView
    sin HWND, PICS/CDN sin verificar en vivo, delete de
    perfil sin superficie; CI diseñada sin activar en
    `docs/ci/` y checklist en
    `docs/WINDOWS_TEST_CHECKLIST.md`.
65. Vía AV, login QR y captcha (2027-01-02, sobre `9b3d210`
    en `feat/blood-track-qr`; motor sobre `88471e0` en
    `feat/rust-rewrite`): aurelia-steam-vent 0.9.0 no expone
    QR, así que el motor implementa begin/poll propio
    cleanroom GPL-3 contra `IAuthenticationService`
    (HTTP + protobuf de `aurelia-steam-vent-proto`, MIT),
    con rotación de challenge, deadline/cancelación y
    entrada al CM por el refresh token obtenido
    (`login_with_refresh_token_and_logon_id` existente).
    El evento `qr_challenge` lleva la challenge URL
    (secreto efímero: solo canal de display, nunca
    logs/disco/settings) y el QR renderizado en ASCII por
    el motor (crate `qrcode` 0.14, MIT OR Apache-2.0,
    sin stack de imagen), así BlueStar no necesita
    encoder propio. BlueStar: `steam login --qr`
    streaming con `spawn_io` (callback por rotación,
    ASCII+URL en humano, evento JSON en `--json`),
    cuenta aprendida persistida solo con login
    confirmado y token guardado; FFI `qr:true` con
    evento en vivo al host. Captcha: inviable
    responderlo en este flujo — el protocolo de
    credenciales no tiene campos captcha y el gid/imagen
    solo existe en el login web legacy (cookies, no
    refresh token CM); el DepotDownloader original
    tampoco lo soporta. Queda exit 5 sin reintento,
    sugiriendo QR. Evidencia: begin QR verificado en
    vivo sin credenciales el 2027-01-01 (200,
    `x-eresult: 1`, challenge `s.team`); fixture HTTP
    loopback de begin/poll con rotación y éxito; cargo
    test 74/74 con CM y 59/59 sin default features;
    `blood check` ok, suite 756/756 (tests existentes
    extendidos), `blood lint` exit 0 con 609 advices y
    0 warnings, IR linux-arm64 281 shards y windows-x64
    283 shards. Brechas honestas: el escaneo real y el
    scope del refresh token para logon CM quedan para
    la prueba física de Valen (checklist Windows);
    la GUI todavía no tiene superficie de login Steam
    (CLI primero); captcha sin respuesta por diseño del
    protocolo.
66. Vía AW delete de perfil + masked + notices i18n
    (2027-01-02, sobre `9b3d210`): delete de perfil ReFix
    GUI+CLI (sin equivalente .NET): servicio
    `refix_suite.delete_profile` + wrapper `emulator_dlc`
    borra `Profiles/<id>` entero (ini, stash de saves, Stats,
    avatar) y la sección `[<id>]` de `sync.ini`, y rechaza
    `_pc`, id inseguro/inexistente y cualquier puntero vivo
    (`profiles.ini [General] LastProfile`/`[LastProfile]`,
    `saves.ini [Owners]` → `profile_active`: activar otro
    primero, nunca punteros colgando ni saves vivos
    huérfanos). GUI: botón Delete solo en no-activos,
    confirmación inline en la fila (precedente rename, sin
    modal), guardas activo/juego corriendo en Start y
    Confirm y en el host; CLI `refix profile-delete
    <profileId> --yes [--dry-run]` (sin `--yes` exit 2
    `confirmation_required`; 87 comandos). Campo enmascarado
    propio (`library.masked_display`/`masked_apply`, diff
    prefijo/sufijo en escalares: la escena solo ve bullets)
    en branch password del modal, código BLU (cap 64 sobre
    el valor real, seguro en escalares) y claves personales
    de Settings; `ui` 0.0.29 no tiene campo password.
    Notices del host por i18n (`host_notice` con la tabla en
    el idioma de settings): perfiles
    crear/activar/importar/renombrar/borrar, claves
    personales guardar/borrar y picker; 21 claves nuevas
    EN/ES (2.230×2, tablas regeneradas). Evidencia con
    toolchain 0.0.29: `blood check` ok, suite completa
    758/758 (756 base + delete de servicio + masked; test
    GUI de perfiles extendido; una corrida murió por OOM con
    vías hermanas en paralelo y la re-corrida dio verde),
    `blood lint` exit 0 con 609 advices y 0 warnings, IR
    linux-arm64 y windows-x64 de 278 shards cada uno. Brechas honestas: masked degrada caret/undo al
    insertar en el medio (el engine resetea al diferir el
    display), un bullet literal en el secreto puede
    atribuir mal una edición, la longitud se ve, IME sin
    verificar; notices que nacen en servicios
    (`error.message`, post-steps, loader/fix, surfaces)
    siguen en inglés hasta que devuelvan código+args;
    delete sin papelera/backup (la confirmación es la
    guarda) y verificación Windows/arm64 real pendiente de
    CI y prueba física (checklist actualizado).
67. Vía AX release prep (2027-01-02, sobre `9b3d210`): sin
    publicar nada. Nuevos `docs/RELEASE_NOTES_DRAFT.md`
    (borrador preview opt-in, v1.9.1 sigue estable; novedades,
    plataformas, limitaciones honestas y pendientes de
    decisión) y `docs/CUTOVER_CHECKLIST.md` (fases 0-6 con
    gates go/no-go: decisiones de Valen, CI menor a mayor
    riesgo, prueba física, catálogo/community, firma/MSIX,
    merge/publicación solo con OK explícito, post-corte y
    rollback por capa). Auditoría de docs desfasados corregida
    en `PACKAGING_WINDOWS.md`, `GUI_BUILD_LINUX.md`, `CLI.md`,
    checklist Windows y lista final de este mapa (residuales
    AU/AT, sidecar obligatorio para `steam login|logout|status`).
    Artefacto local construido en la VM con
    `packaging/blood/package-linux.sh` y motor precompilado de
    la vía AS (`88471e0`): `BlueStar-v1.9.1-blood-linux-x64.tar.gz`
    (22 MiB, sha256 `5651f4b8…d6d`, fuera de git en
    `dist/blood/`), smoke del extraído ok (`bluestar cli
    version` → `BlueStar 1.9.1 (cli v1)`, sidecar responde
    `--help`, `VERSION` con toolchain 0.0.29 y
    `engine=sidecar`). Brecha del artefacto local:
    `wgpu_lib_packaged=0` (sin `WGPU_LIB` en la VM; la GUI
    puede no arrancar sin wgpu-native del sistema — el job CI
    debe instalarlo pineado, anotado en el checklist de
    corte). Versión sigue `1.9.1` en `blood/package.blood`:
    bumpearla es decisión de la Fase 0, no de esta vía.
    Auditoría final del mapa contra el código con conteos
    verificados al momento de la vía (756 tests, 86 comandos
    +3 meta, 2.209 claves ×2; la integración los actualiza) e
    higiene documental (residuales AT/AU/AS, `docs/CLI.md`,
    checklist, `PACKAGING_WINDOWS.md`, `GUI_BUILD_LINUX.md`).
    Un primer artefacto `--no-engine --strict-licenses`
    (12,7 MB, sin sidecar) quedó superado por el de abajo; el
    icono tampoco viajó (la ruta de asset que busca el script
    no existe en el árbol).
    Evidencia (toolchain 0.0.29): `blood check` ok, suite
    completa 756/756, `blood lint` exit 0 con 609 advices y
    0 warnings, IR linux-arm64 y windows-x64 de
    278 shards cada uno. Sin PR, merge a `main`, issues, workflows
    activados ni releases.
68. Integración AV+AW+AX (2027-01-02, sobre `9b3d210`):
    merge en orden AV (`dda9ba4`, login QR; motor
    `feat/rust-rewrite` `3a53a3d`) → AW (`55cf7f6`, delete de
    perfil + masked + notices i18n) → AX (`7ced5b1`, release
    prep sin publicar), cronología renumerada AV=65, AW=66,
    AX=67. Conflictos textuales solo documentales: mapa
    (triple reclamo de la entrada 65, entrada AX duplicada y
    contradictoria fusionada en una sola 67 con el artefacto
    de 22 MiB con motor como final y el de 12,7 MB
    `--no-engine` marcado superado) y `docs/CLI.md` (QR de AV
    conviviendo con el REPL sin refresco de AX); el código
    auto-mergeó, incluido `cli.blood` AV∩AW. Pegamento:
    lista final con conteos 758 tests / 87 comandos / 2.230
    claves ×2 y referencias a entradas 65-67, pin del motor
    `3a53a3d` en el ítem 3, fila Settings/i18n del inventario
    actualizada (masked desde AW) y notas de release sin las
    brechas que AV/AW cerraron (QR sin soporte, password
    visible; perfiles con delete). Evidencia sobre el árbol
    final (toolchain 0.0.29): `blood check` ok, suite
    completa 758/758 (756 base + 2 AW; AV extendió tests
    existentes y AX es solo docs), `blood lint` exit 0 con
    609 advices y 0 warnings, IR linux-arm64 y windows-x64
    de 278 shards cada uno (281/283 archivos). Brechas que
    quedan: verificación real Windows/arm64/WebView2/gamepad/
    BLU/claves/cuenta Steam (escaneo QR real incluido),
    Inno/DPAPI/cookies/`.lnk`/update apply y paridad pixel;
    GUI sin superficie de login Steam (QR es CLI primero);
    captcha sin respuesta por diseño del protocolo (exit 5
    sugiriendo QR); masked con caret/undo degradados; notices
    nacidos en servicios siguen en inglés; corte de release
    entero pendiente de decisiones de Valen (versión/canal,
    BLU en Linux, firma/MSIX/Store, activar CI) según
    `docs/CUTOVER_CHECKLIST.md`; CI diseñada sin activar en
    `docs/ci/` y checklist en `docs/WINDOWS_TEST_CHECKLIST.md`.
69. Vía AY — login Steam GUI QR en Settings (2027-01-02, sobre
    `d8683c3`): panel «Steam account» en Advanced (control
    `steam_account` antes de la clave API de Steam) con estado
    anónimo/configurada + presencia de sesión guardada (check
    `-auth-status` al abrir, presencia local no validada),
    «Sign in with QR» que pinta el challenge del motor en
    canvas (grilla decodificada del `qr_ascii` half-blocks con
    quiet zone, runs horizontales negros sobre blanco para
    escaneo en tema oscuro, clave con contador de rotación;
    fallback a la URL del challenge como texto si el ascii no
    parsea), Cancel, «Sign out» y «Check session». Host: las
    acciones `steam_login_qr|steam_logout|steam_auth_status|
    steam_login_cancel` viajan Home → `host_effects` → cola
    auth del `ExecutorBox` y corren en tarea fork propia
    (`auth_pump`), nunca en el executor secuencial, para que
    el polling QR de minutos no frene descargas ni launches;
    el challenge intermedio y el resultado se pliegan por
    `host_results` y el tick host se mantiene vivo mientras el
    login está pendiente. Cancelación real: variante
    `run_engine_auth_qr_cancellable` en `depot_sidecar` (la
    original delega con `false`, CLI intacto) que manda
    `cancel` + kill con gracia al apretar Cancel o al cerrar
    la ventana (`executor_request_stop`), sin dejar el motor
    polleando un challenge que nadie va a escanear. Semántica
    espejo del CLI AS/AV: la cuenta se persiste en
    `settings.json` solo si exit 0 + evento login + username
    válido (misma validación que el CLI) + `token_saved`,
    sobre el snapshot de settings más fresco (un login de
    minutos no pisa cambios hechos mientras tanto), y se
    propaga en vivo a `pump_host` y al pump de descargas
    (`pump_set_steam_account`) sin reiniciar; logout borra la
    sesión del motor y la config local declarando parciales;
    sin programa motor o en modo fixture, notice honesto y
    nada se reclama. La challenge URL/ascii vive solo en
    memoria de display (se descarta al salir de la sección,
    al settle y al cancelar; nunca a disco ni logs). i18n:
    18 claves `String_SteamAccount*|SteamLogin*|SteamLogout*|
    SteamAuth*` EN/ES, tablas regeneradas (2.248 ×2). Tests
    nuevos: ciclo de vida del panel en Settings (abrir/status/
    login pendiente/doble arranque rechazado/challenge solo
    pendiente/cancel/settle éxito y fallo/logout/render) y
    decodificación de grilla QR (half-blocks, recorte cuadrado,
    formas inválidas). Residuales documentales QR corregidos
    (`docs/CLI.md`, checklist K2 con ítem GUI, notas de release
    y headers de `cli.blood`/`gui/main.blood`/`runner.blood`/
    `download_pump.blood`/`main.blood` que aún decían QR sin
    soporte). Evidencia (toolchain 0.0.29): `blood check` ok,
    suite completa 760/760 (758 base + 2 nuevos; el conteo i18n
    del test de tablas actualizado a 2.248), `blood lint` exit 0
    con 609 advices y 0 warnings (mismo conteo que la base),
    IR linux-arm64 y windows-x64 de 278 shards cada uno
    (281/283 archivos). Sin PR, merge a `main`, issues,
    workflows activados ni releases. Brechas: escaneo real con la app
    de Steam y runtime Windows sin verificar (checklist K2);
    captcha sigue exit 5 por diseño del protocolo; el QR en
    canvas no tiene paridad pixel verificada contra la app
    WPF actual (superficie nueva, sin equivalente .NET).
70. Vía AZ notices de servicios i18n (2027-01-02, sobre
    `d8683c3`): cierra la brecha de AW (notices nacidos en
    servicios en inglés) sin tocar servicios ni CLI.
    `notice_in(language, …)` generaliza `host_notice` para
    callers con idioma en mano (Elm, snapshots de pumps) y
    `service_notice(language, code, message)` localiza por
    el `code` estable que los servicios ya devolvían:
    códigos estáticos (blu_required, api_key_required,
    offline, rate_limited, steam_auth_required,
    not_cancelable, unsupported_loader, paused/resumed/
    queued/completed, …) con frase completa localizada, y
    códigos con detalle dinámico (io_error, invalid_archive,
    download_failed, dependency_*, unsafe_path, installed/
    deployed, …) con marco localizado y el `message` inglés
    como detalle `{0}` (rutas/conteos/errores del SO siguen
    en inglés dentro del marco: los servicios no devuelven
    args estructurados); código desconocido y `ok` pasan el
    mensaje tal cual. Cableado en los puntos de
    estrangulamiento: loader/fix/catalog_sync/update/pump
    commands, surfaces al construir el resultado
    (browser/manual/modpacks), warnings de plan y resumen
    de post-steps construido desde `outcome.steps` con
    `service_notice` por paso fallido/parcial (el
    `outcome_summary` del servicio queda inglés para el
    JSON del CLI). Además los 143 sitios con literal inglés
    en `gui/main.blood` pasan a claves `String_Host*`:
    launch, install/post-steps, downloads, host_pump
    (instancia/settings/mods/DLC/emulador/prereqs/loader/
    fix/voto), surfaces/modpacks/shortcuts, screen/explore/
    update, protocolo/IPC y WebView, con plumbing de idioma
    desde `box.current_settings` en download_post_pump,
    screen_pump, ipc_pump y webview_pump_once, y parámetro
    `language` en execute_surface_job/create_shortcuts_host/
    ipc_install_nxm. 210 claves nuevas EN/ES en los XAML
    (2.230 → 2.440×2, tablas regeneradas, conteo del test
    i18n actualizado). Bug `box_spanish` corregido en los
    tres sitios (`gui/main.blood` ×2, `cli.blood`): comparaba
    exacto contra `"es"` y un `es-419` guardado caía a
    inglés en prereqs/perfiles/post-steps; ahora normaliza
    como las tablas. Test nuevo de `service_notice`/
    `notice_in` (estático, detalle, desconocido, es-419);
    tres asserts GUI que esperaban el literal inglés aceptan
    el texto localizado (fixture en español). Evidencia con
    toolchain 0.0.29: `blood check` ok, suite completa
    759/759 (758 base + 1 nuevo de
    service_notice; primera corrida 756/759 por tres
    asserts que esperaban el literal inglés, corregidos y
    focalizados 3/3 antes de la re-corrida entera verde), `blood lint` exit 0 con 607 advices y
    0 warnings, IR linux-arm64 y windows-x64 de 278 shards
    cada uno (el primer IR Windows murió por `/tmp` lleno;
    re-corrido en workspace). Brechas honestas: detalle
    dinámico de servicios sigue en inglés dentro del marco
    localizado (sin args estructurados en origen);
    `outcome.error`/`plan.notice` de launch y
    `found.error` de descarga viajan sin código y quedan
    textuales; notices de status/logs WebView y el head
    standalone (sin settings cargados) quedan fuera;
    verificación Windows/arm64 real pendiente de CI y
    prueba física, como el resto del bloque.
71. Vía BA README + wgpu CI (2027-01-02, sobre `d8683c3`):
    README raíz en dos tiempos, sin publicar nada ni invertir
    el frente antes del corte: v1.9.1 (.NET/WPF) sigue siendo
    la descarga estable recomendada (badges, tabla de
    paquetes, screenshots rotuladas WPF) y se suma banner de
    estado + sección «Blood rewrite (preview, in
    development)» sin tabla de descargas Blood, sin paridad
    prometida y con brechas visibles (BLU `None` en Linux con
    mods inutilizables ahí, Windows/arm64 sin verificar en
    hardware, WebView en ventana separada, sin drag-and-drop
    del SO ni raise, QR CLI+GUI (vía AY) con escaneo pendiente, captcha
    exit 5, cola en memoria, RAR/7z por extractor del sistema,
    sin firma/MSIX definidos, backup antes de probar y
    downgrade no garantizado). Correcciones también en el
    frente estable: «unlocks DLCs» → Import DLCs con el
    disclaimer exacto de producto, mods como membresía BLU,
    versión de ReFix sin hardcodear, catálogo snapshot
    `catalog.sqlite.zst` vs base local `catalog.db`, enlaces
    rotos `skills/`/`agent-harness/` fuera, CLI 87 comandos
    Blood vs set menor estable, requisitos y build desde
    fuente separados (.NET y Blood 0.0.29 con staticlib del
    motor y wgpu), layout con `blood/`/`packaging/blood/`/
    `docs/` y créditos Blood/wgpu-native/WebView2Loader/
    aurelia. wgpu en CI: asset aarch64 de wgpu-native
    v29.0.1.1 pineado en `blood/tools/build-gui-linux.sh`
    (SHA-256 `015fcdf1…b47a`, verificado descargando el asset
    oficial el 2027-01-02; x86_64 `95a4d90c…c5a` ya estaba) y
    modo `--install-only` para que el pin viva solo ahí; los
    jobs Linux de `docs/ci/blood-migration.yml` y
    `docs/ci/package-blood.yml` lo instalan antes de
    compilar/empaquetar, el empaquetador suma
    `--require-wgpu` (falla si `libwgpu_native.so` no viaja
    en `lib/`) y `package-blood.yml` pasa
    `WGPU_LIB=/usr/local/lib/libwgpu_native.so` y verifica
    `wgpu_lib_packaged=1` + `lib/libwgpu_native.so` + DT_NEEDED
    (`readelf -d`) en el smoke —`wgpu_lib_packaged=1` solo no
    prueba renderer compilado con `WGPU_LIB` explícita— y los
    jobs instalan `unzip`/`binutils` explícitos: un portable
    Linux sin wgpu ya no sale en silencio
    con la GUI degradada (brecha de la vía AX). De paso, los
    6 pins del motor Rust en `docs/ci/` subieron de `75969cf`
    a `3a53a3d` (vía AV, QR; verificados por ls-remote) y los
    scripts se invocan con `sh` en CI (en git son 644).
    Higiene: `blood/README.md` 82→87 comandos y sin rutas
    internas de la VM, `docs/CLI.md` sin la contradicción QR
    exit 4, `docs/ci/README.md`/`CUTOVER_CHECKLIST.md`/
    `PACKAGING.md`/`GUI_BUILD_LINUX.md` al día. Evidencia
    (toolchain 0.0.29): `blood check` ok, suite completa
    758/758, `blood lint` exit 0 con 609 advices y 0
    warnings, IR linux-arm64 y windows-x64 de 278 shards
    cada uno, YAML de los 4 workflows parseado,
    `build-gui-linux.sh --install-only` verificado en la VM
    con el zip x86_64 pineado y enlaces locales del README
    chequeados. Brechas honestas: CI real todavía no corrió
    (workflows sin activar en `docs/ci/`; arm64 con wgpu
    pineado pero sin runner/hardware), Windows sigue sin
    empaquetar `wgpu_native.dll` hasta el `dumpbin` real, y
    la inversión del README al frente Blood queda para la
    Fase 5 del corte con OK de Valen.

72. Integración AY+AZ+BA (2027-01-02, sobre `d8683c3`): merge
    en orden AY (`e56d5a8`, login Steam GUI QR) → AZ
    (`4eab021`, notices de servicios i18n) → BA (`aab1c2b`,
    README raíz + wgpu CI), renumerando las entradas 69/70/71
    que las tres vías reclamaban como 69. Conflictos solo en
    i18n (`localization.blood` a 2.458 en sus 3 sitios y
    `tables.blood` regenerado con `generate_i18n.py` desde los
    XAML unidos: 2.230 + 18 AY + 210 AZ = 2.458 claves ×2),
    el mapa (resumen de la lista final reescrito una sola vez
    con 761 tests / 87 comandos / 2.458 claves, fila
    Settings+i18n a 2.458) y `docs/CLI.md` (párrafo QR fundido:
    streaming vía AV + panel GUI vía AY + exit 4 de motor
    viejo + captcha exit 5). `gui/main.blood` auto-mergeó:
    `auth_pump` top-level, firma `host_notice(settings, …)`
    preservada por AZ y 210 claves `String_Host*|String_Service*`
    + 18 `String_Steam*` referenciadas. Pegamento: README raíz
    declara QR en CLI y GUI, CUTOVER a entradas 69-71. Las
    brechas de la entrada 68 («GUI sin superficie de login»,
    «notices nacidos en servicios siguen en inglés») quedan
    superadas por las entradas 69-70. Evidencia sobre el árbol
    integrado (toolchain 0.0.29): `blood check` ok, suite
    completa 761/761 (758 base + 2 AY + 1 AZ), `blood lint`
    exit 0 con 607 advices y 0 warnings, IR linux-arm64 y
    windows-x64 de 278 shards cada uno. Sin PR, merge a
    `main`, issues, workflows activados ni releases. Brechas:
    escaneo QR real y runtime Windows/arm64/WebView2/gamepad/
    claves reales pendientes de CI y prueba física; detalle
    dinámico de notices sigue en inglés dentro del marco
    localizado; CI diseñada sin activar en `docs/ci/` y corte
    de release pendiente de decisiones de Valen según
    `docs/CUTOVER_CHECKLIST.md`.

73. Vía BC (2027-01-02, sobre `2e9f2c8`): args estructurados de
    notices + códigos launch/download/import. Contrato
    `code + detail_key + args + message` en resultados de
    servicios/host (install plan, mods/dependencias Thunderstore,
    extracción y host archive, transporte, runner/pump de
    descargas, import, launch/supervisor): `message`/`notice`
    inglés intacto para CLI/JSON, args sin secretos y sin
    serializar. Productores migrados: dependencias, archivo
    inseguro/duplicado/tamaños, familia io `cannot_*`, destino
    existente, Zip-Slip, export cambiado; launch con códigos y
    args reales (install/executable not found, unsupported,
    compat arch, Proton, already running, not ready, handoff
    Steam, spawn, notice ProtonDirect con código de razón umu
    localizado antes de interpolar); descarga con códigos en
    runner (`settle_fail` codificado: motor, slot, schedule,
    transporte/HTTP/range/size/incomplete/SHA-256, Ready) y pump
    (segmentos sin depots/motor, manifest pin, slot ocupado,
    selección cambiada) propagados a `JobSnapshot`; import con
    detalle para importado/no nuevo/ZIP/carpeta/fuentes
    Steam/Epic/Microsoft. Host: `library.notice_text` (detalle
    gana, luego código, fallback mensaje) + `service_notice_detail`
    en `gui/main` con fallback al marco AZ; render localizado en
    `apply_outcomes`, Home/Detail launch, Downloads/Detail/Home
    descarga, post-pasos e import. i18n +108 claves ×2
    (`String_Detail*`/`String_HostLaunch*`/`String_HostImport*`,
    tablas regeneradas, 2.566 ×2). Evidencia (toolchain 0.0.29):
    `blood check` ok, suite completa 761/761 (test de notices
    extendido con detalle/fallback/launch/download/import),
    `blood lint` exit 0 con 607 advices y 0 warnings, IR
    linux-arm64 y windows-x64 de 278 shards cada uno.
    Sin PR, merge a `main`, issues, workflows activados ni
    releases. Brechas honestas: quedan plantillas dinámicas sin
    `detail_key` en la cola larga de servicios (caen al marco
    localizado AZ con detalle inglés), historial de descargas
    persistido sigue en inglés, y verificación real
    Windows/arm64/WebView2/gamepad/claves sigue pendiente de CI
    y prueba física.
74. Vía BB paridad visual profunda (2027-01-02, sobre
    `2e9f2c8`): fan-out de auditoría XAML WPF vs Blood en
    Home/Library/Explore, Detail/Downloads y
    Settings/BigPicture/diálogos. La paleta clásica ya era
    exacta; los errores eran de layout/densidad. Corregidos:
    tokens de botón WPF (Neutral surface con borde subtle,
    Primary/Play sin borde e ink blanco, Danger translúcido,
    hover/pressed por mezcla acotada, fuente Medium),
    `compact_button` de densidad shell, sidebar con icono
    dentro del contenedor activo (sin cápsula vacía),
    titlebar/statusbar compactas con fondo `#0E0E12`,
    search pill con Ctrl+K, recientes/idioma compactos,
    switch Settings propio accent (el kit `.Dark` pintaba ON
    en rojo), rail de secciones con `nav_button`, filas
    Settings con borde permanente sin glifos ●/○ ni chevron
    en toggles, hero Detail en card pad 24 con cover
    192×110 radio 8, fact-rows label fijo + valor a la
    izquierda, toolbar Explore temada, hero BigPicture
    ancho, títulos de sección fijos 15.5 Bold, tabs pill,
    Play de Home en tono neutro si no está Ready y escala
    tipográfica con Bold/Medium/Regular reales. Evidencia
    (toolchain 0.0.29): `blood check` ok, suite completa
    761/761, `blood lint` exit 0 con 607 advices y
    0 warnings. Brechas honestas: cards todavía con artwork
    inset (WPF flush), Home sin carrusel/scroll de página,
    Explore sin panel de filtros 296, Settings sin
    expanders 2 columnas, BigPicture sin backdrop
    full-bleed ni tiles overlay, diálogos del kit sin
    geometría propia y paridad pixel pendiente de la
    prueba física de Valen en Windows.
75. Vía BD font/effect (2027-01-02, sobre `2e9f2c8`, rama
    `feat/blood-track-font-effect`): `GuiTheme.font` deja de
    perderse en `resolve_theme` (también en el `Theme` de
    BigPicture) y `library.theme_font` lo consume en botones
    tematizados/nav/switch —mono para terminal/matrix/blueprint,
    tamaño ajustado para condensed, peso para classical/slab;
    el kit 0.0.29 no registra familias en la superficie que
    usa la GUI, así que no se promete una tipografía que no
    existe—. Fondo por efecto: `effect_gradient` por familia
    (aurora/neon/matrix/inferno/sakura/…) reemplaza el wash
    genérico de la raíz y `effect_strip` dibuja el patrón del
    efecto (grid/scanlines/dots/bands) en canvas sobre el shell
    con `ui.canvas.Drift` (Slide/Breathe/Spin por familia, sin
    re-correr draw; frame estático con animaciones off, como
    WPF). Las 24 escenas ilustradas WPF no son portables 1:1
    con strokes+Drift (sin drift de traslación, cap 256). Switch de Settings:
    `themed_switch` propio con el primary del estilo en vez del
    `ui.kit.switch_compact` `.Dark` rojo. Botones secundarios:
    los 107 `v.button`/`ui.kit.button` restantes de
    Detail/DetailSurfaces/Dialogs/Downloads/Explore/Settings/
    Surfaces pasan a `themed_button` (Neutral, Danger en
    delete/uninstall/remove, Primary en acciones de avance);
    quedan badges/callouts/dialog del kit en `.Dark`.
    Evidencia (toolchain 0.0.29): `blood check` ok, suite
    completa 761/761 (una corrida muerta por OOM con vías
    hermanas en paralelo, re-corrida verde), `blood lint` exit
    0 con 607 advices y 0 warnings, IR linux-arm64 y
    windows-x64 de 278 shards cada uno (el primer IR Windows
    también murió por OOM y se re-corrió). Brechas: familia
    tipográfica real sin API en el kit, patrón de efecto en
    franja (no fondo completo animado por frame), badges/
    callouts/dialog del kit siguen `.Dark`, verificación
    visual real pendiente de hardware/CI como el resto.

76. Integración BB+BC+BD (2027-01-02, sobre `2e9f2c8`):
    merge en orden BC (`493f871`, notice args estructurados) →
    BB (`c60bc2f`, paridad visual profunda) → BD (`8ee2ecc`,
    font/effect), renumerando las entradas que las tres vías
    reclamaban como 73 a BC=73, BB=74, BD=75 y corrigiendo la
    referencia interna de BD en el ítem 9. Conflictos: mapa
    (entradas al final) y BB∩BD en `explore` (8 sitios de
    filtros quedan `compact_button` BB), `library`
    (`theme_font(theme, 13.0, FACE_MEDIUM)` en
    `themed_button`/`nav_button` y
    `theme_font(theme, 11.5, FACE_SEMIBOLD)` en
    `compact_button`: geometría/densidad BB + font BD) y
    `settings` (switch único `themed_switch` BD con geometría
    BB radio 11/pad 6,3/glifo WPF y hover derivado del track,
    back compacto y rail `nav_button` BB sin marcador doble).
    BC mergeó limpio en código; `tables.blood` regenerado con
    `generate_i18n.py` sin diff (2.566 claves ×2). La brecha de
    la entrada 72 «detalle dinámico de notices sigue en inglés»
    queda parcialmente superada por la 73 (launch/download/
    import localizados; cola larga de plantillas e historial
    persistido siguen en inglés). Evidencia sobre el árbol
    integrado (toolchain 0.0.29): `blood check` ok, suite
    completa 761/761, `blood lint` exit 0 con 607 advices y
    0 warnings, IR linux-arm64 y windows-x64 de 278 shards
    cada uno. Sin PR, merge a `main`, issues, workflows
    activados ni releases. Brechas: verificación real
    Windows/arm64/WebView2/gamepad/claves y paridad pixel
    pendientes de CI y prueba física de Valen; familia
    tipográfica real sin API en el kit; fondo por efecto en
    franja, no escena completa; BigPicture sin consumir
    font/effect BD.

77. Vía BF diálogos/toasts/palette/badges/placeholder
    (2027-01-02, sobre `922b53f`, rama
    `feat/blood-track-dialog-geom`): chrome modal propio sin
    `ui.kit.dialog .Dark` (scrim `#B3000000`, card elevada
    `#24242E` radio 12, borde `#383848`, título 19 semibold +
    cierre ghost, ancho/pad por tipo WPF —delete 540/28,
    install 780/840 con scroll, import 640, default 480/28—,
    clic en backdrop y Esc a `.Close` gateados por
    `dismissible`, orden visual/foco cancelar→confirmar sin
    renumerar índices y foco sin repintar Cancel como Primary);
    `detail_surfaces` con el mismo scrim y card centrada por
    superficie (delete modpack 420, export 600, browser 960,
    resto 520) en vez de overlay opaco a pantalla completa;
    z-order modal arriba de surfaces/detail_surfaces en Home y
    Detail. Toasts WPF abajo-derecha margen 24/36, card 400
    `#16161B` radio 8 pad 14,10, borde y chip 26 por tono
    (Progress verde `#1BD96A` como Success), título 12 bold,
    detalle 12 secundario, descarte ghost compacto. Palette
    top 68, card 622 radio 13 sobre `#0B0B0E`, borde fuerte
    1.5, bandas header/footer `#101014` con chip de búsqueda y
    chip Esc, lista cap 380, filas con tile tintado por
    `color_hex` (poblado en Home con la paleta WPF), título/
    subtítulo y chip de categoría, selección translúcida con
    stripe en vez de Primary sólido, sin `· Esc` duplicado.
    Badges/callouts propios en `library.blood`
    (`themed_badge`/`themed_callout`, tonos Ok/Cyan/Accent/
    Purple/Warn/Danger/Neutral/Blu/UpdateSolid; Running cyan,
    Paused/Updating purple, BLU sólido `#B3126F`, update
    sólido `#C2410C`) reemplazando todos los
    `ui.kit.badge/callout .Dark`. Placeholder de cover WPF
    `#202028` con glifo gamepad muted centrado
    (`cover_placeholder`, `placeholder_rgba` plano) sin
    iniciales ni gradiente por hue en Home/Explore/Detail/
    BigPicture. Brechas: paridad pixel y runtime Windows/
    arm64 pendientes de CI/prueba física; animación de escala
    0.96 del modal WPF sin API de transform en `ui` (solo
    fade); banner de install y botones de igual ancho
    `*|12|*` sin portar; acción de toast sigue descartando y
    error sigue sticky (divergencias previas, no tocadas).
    Evidencia (toolchain 0.0.29): `blood check` ok, suite
    completa 762/762 (761 base + 1 geometría/orden BF; tres
    tests de foco/a11y actualizados al orden visual y al nuevo
    árbol de overlay), `blood lint` exit 0 con 607 advices y
    0 warnings, IR linux-arm64/windows-x64 278 shards.
