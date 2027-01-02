# Checklist de corte BlueStar Blood

Fases ordenadas con gate go/no-go al final de cada una. Nada
avanza con un gate rojo sin decisión explícita de Valen registrada
acá. Estado al crear este checklist (vía AX, sobre `9b3d210`):
suite 756/756 en VM Linux x64, Blood 0.0.29 pineado, CI diseñada
sin activar en `docs/ci/`, sin artefactos publicados desde Blood.
Actualizado vías AY/AZ/BA (entradas 69-71, sobre `d8683c3`):
login Steam GUI QR en Settings, notices de servicios/host por
i18n (2.458 claves ×2), README raíz en dos tiempos (estable
v1.9.1 + Blood preview) y wgpu-native pineado en los jobs
Linux de CI (sin activar); suite 761/761 tras la integración
AY+AZ+BA (entrada 72 del mapa). Actualizado vías BB/BC/BD
(entradas 73-75, sobre `2e9f2c8`): notices con args
estructurados (2.566 claves ×2), paridad visual profunda y
font/effect de tema; suite 761/761 tras la integración
BB+BC+BD (entrada 76 del mapa).

## Fase 0 — Decisiones previas (Valen)

- [ ] Versión y canal: pre-release opt-in vs estable; v1.9.1
      queda Latest hasta nuevo aviso. La versión en
      `blood/package.blood` sigue `1.9.1`: bumpearla es parte
      de esta decisión, no un detalle de build.
- [ ] BLU en Linux (habilitar o declarar mods no disponibles) y
      clave bundleada embebida por packaging.
- [ ] Firma/MSIX/Store (Fase 4), nombre canónico del exe
      portable (`bluestar.exe` vs `BlueStar.exe`) y avisos de
      licencia de dependencias Blood/crates en el portable.

Gate: decisiones registradas o explícitamente diferidas con su
impacto declarado en las notas (`docs/RELEASE_NOTES_DRAFT.md`).

## Fase 1 — CI (orden de `docs/ci/README.md`, menor a mayor riesgo)

- [ ] `blood-migration.yml` → `.github/workflows/`, dispatch
      manual. Gate: Linux x64/arm64 verdes; Windows experimental
      sin tapar fallos.
- [ ] `package-blood.yml` → dispatch manual, **sin tag** (un tag
      `v*` dispara el empaquetado solo). Revisar artefactos
      linux-x64/arm64 y win-x64, `--strict-licenses`, `VERSION`,
      sidecar y WebView2Loader presentes, hashes reproducibles.
      El job Linux ya instala wgpu-native pineado antes de
      empaquetar (vía BA: `build-gui-linux.sh --install-only`,
      `WGPU_LIB` + `--require-wgpu` y smoke con
      `wgpu_lib_packaged=1`); verificar en la primera corrida
      que el artefacto trae `lib/libwgpu_native.so` en x64 y
      arm64.
- [ ] Confirmar pins vigentes (Blood 0.0.29, motor Rust
      `feat/rust-rewrite` `3a53a3d` con QR —los 6 pins de
      `docs/ci/` ya apuntan ahí desde la vía BA—, wgpu-native
      v29.0.1.1 por arch en `build-gui-linux.sh`, Inno, actions
      por SHA) antes de la primera corrida; el artefacto local
      de la vía AX traía el sidecar `88471e0`, regenerarlo.

Gate: artefactos de CI inspeccionados; ningún workflow publica
releases todavía.

## Fase 2 — Prueba física

- [ ] `docs/WINDOWS_TEST_CHECKLIST.md` completo con tabla
      pasa/falla/bloqueado y evidencia (hash, `VERSION`,
      `dumpbin`, capturas). Bloqueantes mínimos: GUI abre sin
      argumentos, descarga real llega a Ready sin reiniciar,
      portable sin sidecar falla honesto, Inno limpio e in-place
      sobre v1.9.1 con backup, BLU/DPAPI con clave real, WebView2
      y protocolos con la app cerrada y abierta, cuenta
      Steam/branch protegida/Workshop depot.
- [ ] Linux arm64 en hardware o CI arm64 verde; WebKitGTK real
      si se declara soporte Linux completo.
- [ ] Loop de fixes: todo fix re-empaqueta desde el mismo commit
      candidato y repite el ítem fallado; no se publica un
      artefacto distinto del probado.

Gate: bloqueantes en verde o aceptados por escrito por Valen.

## Fase 3 — Catálogo/community

- [ ] Secrets presentes (`STEAM_API_KEY`,
      `BLUESTAR_COMMUNITY_STATS_URL`, `BLUESTAR_RATINGS_URL`,
      `CATALOG_PUBLISH_TOKEN`).
- [ ] En el **mismo cambio**: desactivar los workflows .NET
      equivalentes y copiar los Blood a la rama default (el cron
      solo corre desde ahí y publica solo: domingo 04:00 UTC
      catálogo, diario 06:00 UTC community).
- [ ] Corrida manual de prueba antes del primer cron; verificar
      el release `catalog-latest` en `Coronitaa/BlueStar-Catalog`
      y que la app lee el snapshot. Sin semilla PICS +
      enriquecer, el generador sale exit 1 honesto; un snapshot
      vacío se saltea sin pisar el bueno.

Gate: primera publicación Blood verificada a mano.

## Fase 4 — Firma / MSIX / Store (no bloquea la beta)

- [ ] Sin firmar: las notas declaran SmartScreen y se publican
      hashes; `Get-AuthenticodeSignature` documentado.
- [ ] Firmado: exe + sidecar + Setup con timestamp, cadena
      verificada y smoke silent install en verde.
- [ ] MSIX solo vía Store: declara solo `bluestar://`, update
      inhibido en packaged; la sumisión es un gate separado.

## Fase 5 — Merge y publicación (solo con OK explícito de Valen)

- [ ] OK explícito de Valen registrado. Sin PR ni merge a `main`
      sin ese pedido.
- [ ] README invertido al frente Blood (la vía BA lo dejó en
      dos tiempos: estable v1.9.1 primero + sección Blood
      preview; al corte pasan descargas/requisitos/build Blood
      al frente) y `RELEASE_NOTES_DRAFT.md` cerrado como
      notas finales.
- [ ] Tag recién ahora (dispara `package-blood`); assets con los
      nombres que el updater busca
      (`BlueStar-v<ver>-Setup-win-x64.exe`,
      `-Portable-win-x64.zip`, tar.gz/AppImage Linux) +
      `SHA256SUMS`; pre-release si ese fue el canal; v1.9.1 sigue
      accesible.
- [ ] Anuncio en coronas.studio/community con link a las notas y
      a cómo probar.

## Fase 6 — Post-corte

- [ ] Primera corrida cron de catálogo/community vigilada.
- [ ] Update in-place real desde v1.9.1 (canal Setup y Portable;
      un digest que no coincide rechaza).
- [ ] Triage de issues de la preview con la regla de siempre:
      borrador corto, publicación solo con aprobación de Valen.

## Rollback (por capa, en orden inverso)

- Catálogo: *Disable workflow* frena el cron al instante;
  re-subir el asset previo a `catalog-latest`.
- Release: marcar la nueva como pre-release o retirarla de
  Latest y re-apuntar a v1.9.1; no borrar assets que el updater
  ya pudo bajar sin avisar.
- Código: revert del merge en `main`; `feat/blood-migration`
  queda intacta como historia.
- Usuarios: reinstalar v1.9.1 y restaurar el backup de
  `%APPDATA%`; verificar que los handlers de protocolo vuelven a
  apuntar a la instalación .NET (hoy sin verificar: ítem
  explícito del rollback).
